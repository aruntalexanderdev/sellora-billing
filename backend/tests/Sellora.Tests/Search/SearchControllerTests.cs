using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Api.Search;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Features;
using Sellora.Infrastructure.Data;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Search;

/// <summary>
/// Global search endpoint rules with provider doubles (no database): per-type permission wall (BR2, AC5, AC6, AC29), branch vs company view (BR4, AC4),
/// the feature switch (BR15, AC27), partial results, BR16, AC30 and logging without the term (OQ8).
/// </summary>
public class SearchControllerTests
{
    private static readonly Guid BranchA = Guid.Parse("a0000000-0000-4000-8000-00000000000a");
    private static readonly Guid BranchB = Guid.Parse("b0000000-0000-4000-8000-00000000000b");

    private sealed class FakeProvider(string type, string[] codes, SearchPermissionScope scope, SearchGroup? group = null, Func<CancellationToken, Task<SearchGroup>>? run = null) : ISearchProvider
    {
        public int Calls { get; private set; }
        public string Type => type;
        public IReadOnlyList<string> RequiredPermissions => codes;
        public SearchPermissionScope PermissionScope => scope;

        public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope s, CancellationToken ct)
        {
            Calls++;
            if (run is not null) return run(ct);
            return Task.FromResult(group ?? new SearchGroup([new SearchItemDto(Guid.NewGuid(), type + " hit", null, null, null, null)], false));
        }
    }

    private sealed class TestProblemFactory : ProblemDetailsFactory
    {
        public override ProblemDetails CreateProblemDetails(HttpContext httpContext, int? statusCode = null, string? title = null, string? type = null, string? detail = null, string? instance = null) =>
            new() { Status = statusCode, Title = title, Type = type, Detail = detail, Instance = instance };

        public override ValidationProblemDetails CreateValidationProblemDetails(HttpContext httpContext, Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary modelStateDictionary,
            int? statusCode = null, string? title = null, string? type = null, string? detail = null, string? instance = null)
        {
            var d = new ValidationProblemDetails { Status = statusCode ?? 400, Title = title };
            foreach (var (key, entry) in modelStateDictionary) d.Errors[key] = entry.Errors.Select(e => e.ErrorMessage).ToArray();
            return d;
        }
    }

    private sealed class CaptureLogger : ILogger<SearchController>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception) + " " + (exception?.ToString() ?? ""));
    }

    /// <summary>All eleven doubles with the real type → permission map (BR2).</summary>
    private static List<FakeProvider> AllProviders() =>
    [
        new(SearchTypes.Invoices, ["Sales.View"], SearchPermissionScope.BranchScoped),
        new(SearchTypes.SalesReturns, ["Sales.View"], SearchPermissionScope.BranchScoped),
        new(SearchTypes.Purchases, ["Purchase.View"], SearchPermissionScope.BranchScoped),
        new(SearchTypes.PurchaseReturns, ["Purchase.View"], SearchPermissionScope.BranchScoped),
        new(SearchTypes.Transfers, ["StockTransfers.View"], SearchPermissionScope.BranchScoped),
        new(SearchTypes.Shipments, ["Shipments.View"], SearchPermissionScope.BranchScoped),
        new(SearchTypes.Consignments, ["Shipments.View", "StockTransfers.Receive", "StockTransfers.View"], SearchPermissionScope.BranchScoped),
        new(SearchTypes.Expenses, ["Expenses.View"], SearchPermissionScope.BranchScoped),
        new(SearchTypes.Customers, ["Customers.View"], SearchPermissionScope.CompanyWide),
        new(SearchTypes.Suppliers, ["Suppliers.View"], SearchPermissionScope.CompanyWide),
        new(SearchTypes.Products, ["Inventory.View"], SearchPermissionScope.CompanyWide),
    ];

    private static (SearchController Controller, BranchContext Branch) Build(
        IEnumerable<ISearchProvider> providers, IEffectivePermissionService permissions, Guid? active = null, string query = "",
        SearchOptions? options = null, ILogger<SearchController>? logger = null, TimeProvider? clock = null)
    {
        var branch = new BranchContext();
        branch.Set(active, null);
        var controller = new SearchController(providers, permissions, branch, Options.Create(options ?? new SearchOptions()), logger ?? new CaptureLogger(),
            clock ?? TimeProvider.System)
        {
            ProblemDetailsFactory = new TestProblemFactory(),
        };
        var http = new DefaultHttpContext();
        http.Request.QueryString = new QueryString(query);
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return (controller, branch);
    }

    private static T Ok<T>(ActionResult<T> result) => Assert.IsType<T>(Assert.IsType<OkObjectResult>(result.Result).Value);

    private static ProblemDetails Problem(ActionResult<SearchResponse> result, int status)
    {
        var obj = Assert.IsAssignableFrom<ObjectResult>(result.Result);
        Assert.Equal(status, obj.StatusCode);
        return Assert.IsAssignableFrom<ProblemDetails>(obj.Value);
    }

    private static string[] Types(SearchResponse r) => r.Groups.Select(g => g.Type).ToArray();

    private static FakeProvider Provider(List<FakeProvider> all, string type) => all.Single(p => p.Type == type);

    // ---- BR2 permission wall -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Ac5_WithoutCustomersView_CustomerProviderIsNeverInvoked_AndExplicitTypeIsDenied()
    {
        var all = AllProviders();
        var (controller, _) = Build(all, new FakeEffectivePermissions("Sales.View", "Inventory.View"), BranchA);

        var response = Ok(await controller.Search("acme", null, null, default));

        Assert.DoesNotContain(SearchTypes.Customers, Types(response));
        Assert.Equal(0, Provider(all, SearchTypes.Customers).Calls);

        var (explicitController, _) = Build(all, new FakeEffectivePermissions("Sales.View", "Inventory.View"), BranchA);
        var denied = Problem(await explicitController.Search("acme", "customers", null, default), 403);
        Assert.Equal("search_types_denied", denied.Extensions["code"]);
        Assert.Equal(0, Provider(all, SearchTypes.Customers).Calls);
    }

    [Fact]
    public async Task Ac6_OnlyInventoryView_ReturnsOnlyProducts_AndNoOtherProviderRuns()
    {
        var all = AllProviders();
        var (controller, _) = Build(all, new FakeEffectivePermissions("Inventory.View"), BranchA);

        var response = Ok(await controller.Search("rice", null, null, default));

        Assert.Equal([SearchTypes.Products], Types(response));
        Assert.Equal([SearchTypes.Products], all.Where(p => p.Calls > 0).Select(p => p.Type).ToArray());
    }

    [Fact]
    public async Task Ac29_SalespersonWithoutPurchaseOrSupplierView_GetsNoPurchaseOrSupplierGroups_AndNothingIsQueried()
    {
        var all = AllProviders();
        var (controller, _) = Build(all, new FakeEffectivePermissions("Sales.View", "Customers.View"), BranchA);

        var response = Ok(await controller.Search("bill-77", null, null, default));

        Assert.Equal([SearchTypes.Invoices, SearchTypes.SalesReturns, SearchTypes.Customers], Types(response));
        foreach (var type in new[] { SearchTypes.Purchases, SearchTypes.PurchaseReturns, SearchTypes.Suppliers })
            Assert.Equal(0, Provider(all, type).Calls);

        var (explicitController, _) = Build(all, new FakeEffectivePermissions("Sales.View", "Customers.View"), BranchA);
        Assert.Equal(403, Problem(await explicitController.Search("bill-77", "suppliers,purchases", null, default), 403).Status);
        Assert.Equal(0, Provider(all, SearchTypes.Suppliers).Calls + Provider(all, SearchTypes.Purchases).Calls);
    }

    [Fact]
    public async Task NoPermissionForAnyType_ImplicitTypes_ReturnsAnEmptyResult_NotAnError()
    {
        var all = AllProviders();
        var (controller, _) = Build(all, new FakeEffectivePermissions(), BranchA);

        var response = Ok(await controller.Search("x1", null, null, default));

        Assert.Empty(response.Groups);
        Assert.False(response.Partial);
        Assert.All(all, p => Assert.Equal(0, p.Calls));
    }

    [Fact]
    public async Task ExplicitTypes_RunsOnlyTheAllowedOnes_AndOmitsTheRestSilently()
    {
        var all = AllProviders();
        var (controller, _) = Build(all, new FakeEffectivePermissions("Sales.View"), BranchA);

        var response = Ok(await controller.Search("x1", "invoices,suppliers", null, default));

        Assert.Equal([SearchTypes.Invoices], Types(response)); // OQ7: omitted, 403 only when none is allowed
        Assert.Equal(0, Provider(all, SearchTypes.Suppliers).Calls);
    }

    [Fact]
    public async Task Consignments_AreAllowedByAnyOfTheirCodes()
    {
        foreach (var code in new[] { "Shipments.View", "StockTransfers.Receive", "StockTransfers.View" })
        {
            var all = AllProviders();
            var (controller, _) = Build(all, new FakeEffectivePermissions(code), BranchA);

            var response = Ok(await controller.Search("c1", "consignments", null, default));

            Assert.Equal([SearchTypes.Consignments], Types(response));
        }
    }

    // ---- BR4 branch view vs company view -----------------------------------------------------------------------------------

    [Fact]
    public async Task BranchView_BranchScopedTypesNeedTheCodeAtTheActiveBranch_CompanyWideTypesAnywhere()
    {
        var permissions = new FakeScopedPermissions([], new Dictionary<Guid, string[]> { [BranchB] = ["Sales.View", "Customers.View"] });

        var atA = AllProviders();
        var (a, _) = Build(atA, permissions, BranchA);
        var responseA = Ok(await a.Search("x1", null, null, default));
        // Sales.View is held at B only: invoices are not queried while A is active; Customers.View (company-wide type) is held somewhere.
        Assert.Equal([SearchTypes.Customers], Types(responseA));
        Assert.Equal(0, Provider(atA, SearchTypes.Invoices).Calls);

        var atB = AllProviders();
        var (b, _) = Build(atB, permissions, BranchB);
        Assert.Equal([SearchTypes.Invoices, SearchTypes.SalesReturns, SearchTypes.Customers], Types(Ok(await b.Search("x1", null, null, default))));
    }

    [Fact]
    public async Task Ac4_CompanyView_ServesOnlyTypesHeldCompanyLevel_AndWidensTheBranchContext()
    {
        var all = AllProviders();
        var permissions = new FakeScopedPermissions(["Sales.View"], new Dictionary<Guid, string[]> { [BranchA] = ["Purchase.View", "Customers.View"] });
        var (controller, branch) = Build(all, permissions, BranchA, "?scope=company");

        var response = Ok(await controller.Search("x1", null, "company", default));

        Assert.True(branch.IsCompanyScope);
        Assert.Equal([SearchTypes.Invoices, SearchTypes.SalesReturns], Types(response)); // purchases / customers are branch-role only: omitted
        Assert.Equal(0, Provider(all, SearchTypes.Purchases).Calls + Provider(all, SearchTypes.Customers).Calls);
    }

    [Fact]
    public async Task BranchView_DoesNotWidenTheBranchContext()
    {
        var (controller, branch) = Build(AllProviders(), new FakeEffectivePermissions("Sales.View"), BranchA);

        await controller.Search("x1", null, null, default);

        Assert.False(branch.IsCompanyScope);
    }

    [Fact]
    public async Task CompanyView_WhenNoTypeIsHeldCompanyLevel_Is403CompanyScopeDenied_WithoutWidening()
    {
        var all = AllProviders();
        var permissions = FakeScopedPermissions.AtBranch(BranchA, "Sales.View", "Inventory.View");
        var (controller, branch) = Build(all, permissions, BranchA, "?scope=company");

        var problem = Problem(await controller.Search("x1", null, "company", default), 403);

        Assert.Equal("company_scope_denied", problem.Extensions["code"]);
        Assert.False(branch.IsCompanyScope);
        Assert.All(all, p => Assert.Equal(0, p.Calls));
    }

    [Theory]
    [InlineData("?scope=branch")]
    [InlineData("?scope=Company")]
    [InlineData("?scope=company&scope=company")]
    public async Task CompanyView_AnyOtherScopeValue_Is400ScopeInvalid(string query)
    {
        var (controller, _) = Build(AllProviders(), new FakeEffectivePermissions("Sales.View"), BranchA, query);

        var problem = Problem(await controller.Search("x1", null, "branch", default), 400);

        Assert.Equal("scope_invalid", problem.Extensions["code"]);
    }

    // ---- request validation ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task EmptyQuery_Is400OnTheQField(string? q)
    {
        var all = AllProviders();
        var (controller, _) = Build(all, new FakeEffectivePermissions("Sales.View"), BranchA);

        var result = await controller.Search(q, null, null, default);

        var obj = Assert.IsAssignableFrom<ObjectResult>(result.Result);
        Assert.Contains("q", Assert.IsType<ValidationProblemDetails>(obj.Value).Errors.Keys);
        Assert.All(all, p => Assert.Equal(0, p.Calls));
    }

    [Fact]
    public async Task QueryOver100Characters_AndUnknownType_Are400()
    {
        var (c1, _) = Build(AllProviders(), new FakeEffectivePermissions("Sales.View"), BranchA);
        var tooLong = Assert.IsAssignableFrom<ObjectResult>((await c1.Search(new string('a', 101), null, null, default)).Result);
        Assert.Contains("q", Assert.IsType<ValidationProblemDetails>(tooLong.Value).Errors.Keys);

        var (c2, _) = Build(AllProviders(), new FakeEffectivePermissions("Sales.View"), BranchA);
        var unknown = Assert.IsAssignableFrom<ObjectResult>((await c2.Search("abc", "invoices,widgets", null, default)).Result);
        Assert.Contains("types", Assert.IsType<ValidationProblemDetails>(unknown.Value).Errors.Keys);
    }

    // ---- execution: failures, timeouts, barcode ---------------------------------------------------------------------------

    [Fact]
    public async Task AFailingProvider_FlagsItsGroupFailed_AndTheResponsePartial_WhileOthersStillAnswer()
    {
        var providers = new List<ISearchProvider>
        {
            new FakeProvider(SearchTypes.Invoices, ["Sales.View"], SearchPermissionScope.BranchScoped, run: _ => throw new InvalidOperationException("boom")),
            new FakeProvider(SearchTypes.Products, ["Inventory.View"], SearchPermissionScope.CompanyWide),
        };
        var (controller, _) = Build(providers, new FakeEffectivePermissions("Sales.View", "Inventory.View"), BranchA);

        var response = Ok(await controller.Search("x1", null, null, default));

        Assert.True(response.Partial);
        var invoices = response.Groups.Single(g => g.Type == SearchTypes.Invoices);
        Assert.True(invoices.Failed);
        Assert.Empty(invoices.Items);
        Assert.False(response.Groups.Single(g => g.Type == SearchTypes.Products).Failed);
    }

    [Fact]
    public async Task ASlowProvider_IsCancelledAtItsBudget_AndFlaggedFailed()
    {
        // Simulated time (no wall clock): the slow provider uses just over its 50 ms, far inside the 1.5 s total budget.
        var clock = new FakeTimeProvider();
        var providers = new List<ISearchProvider>
        {
            new FakeProvider(SearchTypes.Invoices, ["Sales.View"], SearchPermissionScope.BranchScoped,
                run: async ct => { clock.Advance(TimeSpan.FromMilliseconds(51)); await Task.Delay(Timeout.Infinite, ct); return SearchGroup.Empty; }),
            new FakeProvider(SearchTypes.Products, ["Inventory.View"], SearchPermissionScope.CompanyWide),
        };
        var (controller, _) = Build(providers, new FakeEffectivePermissions("Sales.View", "Inventory.View"), BranchA,
            options: new SearchOptions { ProviderTimeoutMs = 50 }, clock: clock);

        var response = Ok(await controller.Search("x1", null, null, default));

        Assert.True(response.Partial);
        Assert.True(response.Groups.Single(g => g.Type == SearchTypes.Invoices).Failed);
        Assert.Contains(response.Groups, g => g.Type == SearchTypes.Products && !g.Failed);
    }

    [Fact]
    public async Task TheTotalBudget_SkipsLaterProviders_AsFailed()
    {
        // Simulated time: the first provider uses exactly the 60 ms total budget, so none is left for the second.
        var clock = new FakeTimeProvider();
        var providers = new List<ISearchProvider>
        {
            new FakeProvider(SearchTypes.Invoices, ["Sales.View"], SearchPermissionScope.BranchScoped,
                run: async ct => { clock.Advance(TimeSpan.FromMilliseconds(60)); await Task.Delay(Timeout.Infinite, ct); return SearchGroup.Empty; }),
            new FakeProvider(SearchTypes.Products, ["Inventory.View"], SearchPermissionScope.CompanyWide),
        };
        var (controller, _) = Build(providers, new FakeEffectivePermissions("Sales.View", "Inventory.View"), BranchA,
            options: new SearchOptions { ProviderTimeoutMs = 5_000, TotalBudgetMs = 60 }, clock: clock);

        var response = Ok(await controller.Search("x1", null, null, default));

        Assert.True(response.Partial);
        Assert.All(response.Groups, g => Assert.True(g.Failed)); // the first used the whole budget, the second never started
        Assert.Equal(0, ((FakeProvider)providers[1]).Calls);
    }

    [Fact]
    public async Task ACancelledRequest_Propagates_InsteadOfBecomingAFailedGroup()
    {
        using var cts = new CancellationTokenSource();
        var providers = new List<ISearchProvider>
        {
            new FakeProvider(SearchTypes.Invoices, ["Sales.View"], SearchPermissionScope.BranchScoped,
                run: ct => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.FromResult(SearchGroup.Empty); }),
        };
        var (controller, _) = Build(providers, new FakeEffectivePermissions("Sales.View"), BranchA);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.Search("x1", null, null, cts.Token));
    }

    [Fact]
    public async Task BarcodeProductId_IsTakenFromTheProductGroup_AndGroupsKeepContractOrder()
    {
        var productId = Guid.NewGuid();
        var providers = new List<ISearchProvider>
        {
            new FakeProvider(SearchTypes.Products, ["Inventory.View"], SearchPermissionScope.CompanyWide,
                new SearchGroup([new SearchItemDto(productId, "Rice", "SKU1 · kg", null, null, null)], true, productId)),
            new FakeProvider(SearchTypes.Invoices, ["Sales.View"], SearchPermissionScope.BranchScoped),
        };
        var (controller, _) = Build(providers, new FakeEffectivePermissions("Sales.View", "Inventory.View"), BranchA);

        var response = Ok(await controller.Search("8901234567890", null, null, default));

        Assert.Equal(productId, response.BarcodeProductId);
        Assert.Equal([SearchTypes.Invoices, SearchTypes.Products], Types(response));
        Assert.True(response.Groups.Single(g => g.Type == SearchTypes.Products).HasMore);
    }

    [Fact]
    public async Task EmptyGroups_AreNotReturned()
    {
        var providers = new List<ISearchProvider> { new FakeProvider(SearchTypes.Invoices, ["Sales.View"], SearchPermissionScope.BranchScoped, SearchGroup.Empty) };
        var (controller, _) = Build(providers, new FakeEffectivePermissions("Sales.View"), BranchA);

        var response = Ok(await controller.Search("nomatch", null, null, default));

        Assert.Empty(response.Groups);
        Assert.Null(response.BarcodeProductId);
    }

    [Fact]
    public async Task CustomerNameVisibility_IsHandedToProvidersFromCustomersView()
    {
        SearchScope? seen = null;
        var spy = new FakeProvider(SearchTypes.Invoices, ["Sales.View"], SearchPermissionScope.BranchScoped, run: _ => Task.FromResult(SearchGroup.Empty));
        var capture = new CapturingProvider(spy, s => seen = s);

        var (with, _) = Build([capture], new FakeEffectivePermissions("Sales.View", "Customers.View"), BranchA);
        await with.Search("x1", null, null, default);
        Assert.True(seen!.CanSeeCustomerNames);

        var (without, _) = Build([capture], new FakeEffectivePermissions("Sales.View"), BranchA);
        await without.Search("x1", null, null, default);
        Assert.False(seen!.CanSeeCustomerNames);
    }

    private sealed class CapturingProvider(ISearchProvider inner, Action<SearchScope> capture) : ISearchProvider
    {
        public string Type => inner.Type;
        public IReadOnlyList<string> RequiredPermissions => inner.RequiredPermissions;
        public SearchPermissionScope PermissionScope => inner.PermissionScope;
        public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct) { capture(scope); return inner.SearchAsync(query, scope, ct); }
    }

    // ---- OQ8 logging -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Logging_NeverContainsTheTerm_EvenWhenAProviderFails()
    {
        var logger = new CaptureLogger();
        var providers = new List<ISearchProvider>
        {
            new FakeProvider(SearchTypes.Invoices, ["Sales.View"], SearchPermissionScope.BranchScoped, run: _ => throw new InvalidOperationException("failed for zq-secret-term")),
            new FakeProvider(SearchTypes.Products, ["Inventory.View"], SearchPermissionScope.CompanyWide),
        };
        var (controller, _) = Build(providers, new FakeEffectivePermissions("Sales.View", "Inventory.View"), BranchA, logger: logger);

        await controller.Search("zq-secret-term", null, null, default);

        Assert.NotEmpty(logger.Messages);
        Assert.All(logger.Messages, m => Assert.DoesNotContain("zq-secret-term", m));
        Assert.Contains(logger.Messages, m => m.Contains("queryLength=14"));
    }

    // ---- BR16 / AC30 -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Br16_NoSearchContractCarriesContactData()
    {
        var banned = new Regex("phone|mobile|email|address|gst|tax|city|price|cost|margin", RegexOptions.IgnoreCase);
        foreach (var type in new[] { typeof(SearchResponse), typeof(SearchGroupDto), typeof(SearchItemDto), typeof(SearchGroup), typeof(SearchScope) })
            foreach (var property in type.GetProperties())
                Assert.False(banned.IsMatch(property.Name), $"{type.Name}.{property.Name} must not carry contact or cost data.");
    }

    [Fact]
    public void Br16_Ac30_SearchSourceNeverTouchesContactOrCostFields()
    {
        var dir = Directory.GetParent(AppContext.BaseDirectory)!;
        while (!Directory.Exists(Path.Combine(dir.FullName, "src", "Sellora.Api", "Search"))) dir = dir.Parent!;
        var field = new Regex(@"\b(Phone|PhoneNumber|Email|Address|AddressLine|Gstin|TaxNumber|CustomerPhone|CustomerAddress|CustomerGstin|CustomerStateName|SupplierGstin|SupplierCity|SupplierStateName|City|Mobile|CostPrice|PurchasePrice|AverageCost|UnitCost|SellingPrice|Price)\b");

        foreach (var file in Directory.EnumerateFiles(Path.Combine(dir.FullName, "src", "Sellora.Api", "Search"), "*.cs"))
        {
            var code = File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//") && !l.TrimStart().StartsWith("///") && !l.TrimStart().StartsWith("/*") && !l.TrimStart().StartsWith("*"));
            foreach (var line in code)
                Assert.False(field.IsMatch(line), $"{Path.GetFileName(file)} references a contact/cost field: {line.Trim()}");
        }
    }

    [Fact]
    public void ProvidersDeclareTheContractPermissionMatrix()
    {
        var api = typeof(SearchController).Assembly;
        var providers = api.GetTypes().Where(t => typeof(ISearchProvider).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface).ToList();
        Assert.Equal(12, providers.Count); // GS-D31: + categories
        Assert.Equal(SearchTypes.All.Count, SearchTypes.All.Distinct().Count());
        Assert.Equal(providers.Count, SearchTypes.All.Count);
        var categories = new CategorySearchProvider(null!);
        Assert.Equal(SearchTypes.Categories, categories.Type);
        Assert.Equal(["Inventory.View"], categories.RequiredPermissions);
        Assert.Equal(SearchPermissionScope.CompanyWide, categories.PermissionScope);
    }

    [Fact]
    public void SearchOptions_DefaultToTheApprovedContract()
    {
        var o = new SearchOptions();
        Assert.Equal((30, 60, 300, 1500), (o.PermitLimit, o.WindowSeconds, o.ProviderTimeoutMs, o.TotalBudgetMs));
        Assert.Equal("search", SearchRateLimit.PolicyName);
        Assert.Equal("rate_limited", SearchRateLimit.RateLimitedCode);
    }

    // ---- BR15 feature switch -----------------------------------------------------------------------------------------------

    private sealed class FakeFeatures(bool enabled) : ICompanyFeatureService
    {
        public Task<bool> IsEnabledAsync(Guid companyId, string code, CancellationToken ct = default) => Task.FromResult(enabled);
        public Task<IReadOnlyList<string>> GetEnabledAsync(Guid companyId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(enabled ? [CompanyFeatureCatalog.GlobalSearch] : []);
        public Task<IReadOnlyList<CompanyFeatureState>?> ListAsync(Guid companyId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CompanyFeatureOutcome> SetAsync(Guid companyId, string code, bool enabled, string reason, Guid actorUserId, string? correlationId = null, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static async Task<(bool NextCalled, ObjectResult? Result)> RunFeatureFilterAsync(Guid? companyId, bool enabled)
    {
        var services = new ServiceCollection()
            .AddSingleton<ICompanyContext>(companyId is { } id ? CompanyContext.For(id) : new CompanyContext())
            .AddSingleton<ICompanyFeatureService>(new FakeFeatures(enabled))
            .AddSingleton<ProblemDetailsFactory>(new TestProblemFactory())
            .BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        var actionContext = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var executing = new ActionExecutingContext(actionContext, [], new Dictionary<string, object?>(), new object());
        var nextCalled = false;
        ActionExecutionDelegate next = () => { nextCalled = true; return Task.FromResult(new ActionExecutedContext(actionContext, [], new object())); };

        await new RequireCompanyFeatureAttribute(CompanyFeatureCatalog.GlobalSearch).OnActionExecutionAsync(executing, next);
        return (nextCalled, executing.Result as ObjectResult);
    }

    [Fact]
    public async Task Ac27_FeatureDisabled_Is403FeatureDisabled_AndTheActionNeverRuns()
    {
        var (nextCalled, result) = await RunFeatureFilterAsync(Guid.NewGuid(), enabled: false);

        Assert.False(nextCalled);
        Assert.Equal(403, result!.StatusCode);
        Assert.Equal("feature_disabled", Assert.IsAssignableFrom<ProblemDetails>(result.Value).Extensions["code"]);
    }

    [Fact]
    public async Task FeatureEnabled_LetsTheActionRun()
    {
        var (nextCalled, result) = await RunFeatureFilterAsync(Guid.NewGuid(), enabled: true);

        Assert.True(nextCalled);
        Assert.Null(result);
    }

    [Fact]
    public async Task NoCompanyContext_FailsClosed_AsFeatureDisabled()
    {
        var (nextCalled, result) = await RunFeatureFilterAsync(null, enabled: true);

        Assert.False(nextCalled);
        Assert.Equal("feature_disabled", Assert.IsAssignableFrom<ProblemDetails>(result!.Value).Extensions["code"]);
    }
}
