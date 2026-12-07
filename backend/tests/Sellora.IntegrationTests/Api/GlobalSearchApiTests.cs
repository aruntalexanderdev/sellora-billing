using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Search;
using Sellora.Domain.Entities;
using Sellora.Domain.Features;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using static Sellora.IntegrationTests.Api.BranchApiWorld;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Api;

/// <summary>
/// Global search through the real pipeline on PostgreSQL (GS-D5): the feature switch and platform toggle (BR15, AC27, AC28), authentication codes (AC22),
/// the rate limiter (AC23), branch and company scope (AC3, AC4), the per-type permission wall (AC5, AC6, AC29), contact data never matched or returned
/// (BR16, AC13), literal wildcards (AC20), tiers and HasMore (AC7), barcode jump (AC11, AC12) and no cost data on products (AC30). Cross-company cases
/// are in <see cref="CompanyIsolationApiTests"/> (IsolationCases.Reads, Search_*).
/// </summary>
[Collection(PostgresCollection.Name)]
public class GlobalSearchApiTests(PostgresFixture postgres)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static SearchWorld? _world;

    private const string Marker = "Zqmatch";
    private const string Barcode = "ZQBAR0001";

    private sealed record SearchWorld(
        BranchApiWorld W, RestrictedUserWorld R, Guid B1, Guid B2, Guid Invoice1, string InvoiceNo1, Guid Invoice2, string InvoiceNo2,
        Guid TransferId, string TransferNo, Guid ExpenseId, string MainInvoiceNo);

    private async Task<SearchWorld> WorldAsync()
    {
        await Gate.WaitAsync();
        try { return _world ??= await BuildAsync(); }
        finally { Gate.Release(); }
    }

    private async Task<SearchWorld> BuildAsync()
    {
        var w = await BranchApiWorld.CreateDedicatedAsync(postgres);
        var r = await RestrictedUserWorld.CreateDedicatedAsync(w);
        await EnableAsync(w.Host, w.CompanyId);

        // Names / contact data used by the term cases. The phone and address must never be matched or returned (BR16).
        await ExecuteAsync(w.Host.Database, $"""
            UPDATE "Customers" SET "Name" = '{Marker} Customer', "Phone" = '+91 98765 43210', "Address" = 'Zqstreet 12' WHERE "Id" = '{w.CustomerId}';
            UPDATE "Suppliers" SET "Name" = '{Marker} Supplier' WHERE "Id" = '{w.SupplierId}';
            UPDATE "Products" SET "Name" = '{Marker} Pen' WHERE "Id" = '{w.ProductId}';
            UPDATE "ProductUnits" SET "Barcode" = '{Barcode}' WHERE "Id" = '{w.ProductUnitId}';
            """);

        var (b1, _) = await w.NewBranchAsync();
        var (b2, _) = await w.NewBranchAsync();
        var s1 = await JsonAsync(await CheckedAsync(await w.SaleAsync(b1), "sale b1"));
        var s2 = await JsonAsync(await CheckedAsync(await w.SaleAsync(b2), "sale b2"));
        var expense = await JsonAsync(await CheckedAsync(await w.ExpenseAsync(), "expense"));
        var main = await JsonAsync(await CheckedAsync(await w.SaleAsync(null), "sale main"));

        // One stock transfer (Main store -> a new warehouse) for the transfer cases.
        var warehouse = await JsonAsync(await CheckedAsync(await w.SendAsync(HttpMethod.Post, "/api/v1/warehouses",
            new CreateWarehouseRequest("ZW" + Guid.NewGuid().ToString("N")[..6], "Search warehouse", w.MainId)), "warehouse"));
        Guid store;
        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId)) store = await StockSeed.StoreOfAsync(db, w.MainId);
        var transfer = await JsonAsync(await CheckedAsync(await w.SendAsync(HttpMethod.Post, "/api/v1/stock-transfers",
            new CreateStockTransferRequest(store, warehouse.GetProperty("stockLocationId").GetGuid(), "search", true,
                [new StockTransferLineRequest(w.ProductId, w.ProductUnitId, 1m)])), "transfer"));

        return new SearchWorld(w, r, b1, b2, s1.GetProperty("id").GetGuid(), s1.GetProperty("invoiceNo").GetString()!,
            s2.GetProperty("id").GetGuid(), s2.GetProperty("invoiceNo").GetString()!,
            transfer.GetProperty("id").GetGuid(), transfer.GetProperty("transferNo").GetString()!, expense.GetProperty("id").GetGuid(), main.GetProperty("invoiceNo").GetString()!);
    }

    private static async Task<HttpResponseMessage> CheckedAsync(HttpResponseMessage response, string what)
    {
        Check(response, what);
        return response;
    }

    internal static Task EnableAsync(ApiHost host, Guid company) => ExecuteAsync(host.Database, $"""
        INSERT INTO "CompanyFeatures" ("Id", "CompanyId", "FeatureCode", "IsEnabled", "CreatedAt", "UpdatedAt")
        VALUES ('{Guid.NewGuid()}', '{company}', 'GlobalSearch', true, now(), now())
        """);

    private static string Url(string q, string? types = null, string? scope = null) =>
        $"/api/v1/search?q={Uri.EscapeDataString(q)}{(types is null ? "" : "&types=" + types)}{(scope is null ? "" : "&scope=" + scope)}";

    private static async Task<(HttpStatusCode Status, JsonElement Body, string Raw)> GetAsync(SearchWorld s, string route, HttpClient? client = null, Guid? branch = null)
    {
        var response = await s.W.SendAsync(HttpMethod.Get, route, branch: branch, client: client);
        var raw = await response.Content.ReadAsStringAsync();
        var body = raw.Length > 0 && raw[0] is '{' or '[' ? JsonSerializer.Deserialize<JsonElement>(raw) : default;
        return (response.StatusCode, body, raw);
    }

    private static string[] GroupTypes(JsonElement body) => body.GetProperty("groups").EnumerateArray().Select(g => g.GetProperty("type").GetString()!).ToArray();

    private static JsonElement Group(JsonElement body, string type) => body.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("type").GetString() == type);

    private static Guid[] ItemIds(JsonElement body, string type) => Group(body, type).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToArray();

    private static string[] ItemTitles(JsonElement body, string type) => Group(body, type).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()!).ToArray();

    // ---- every provider runs on PostgreSQL --------------------------------------------------------------------------------------

    [Fact]
    public async Task Admin_SearchingADocumentFragment_RunsEveryProviderWithoutFailure_AndFindsDocuments()
    {
        var s = await WorldAsync();

        var (status, body, raw) = await GetAsync(s, Url("0001", scope: "company"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body.GetProperty("partial").GetBoolean(), raw); // no provider failed: all eleven translate and execute on PostgreSQL
        Assert.DoesNotContain(true, body.GetProperty("groups").EnumerateArray().Select(g => g.GetProperty("failed").GetBoolean()));
        var types = GroupTypes(body);
        Assert.Contains(SearchTypes.Invoices, types);
        Assert.Contains(SearchTypes.Purchases, types);
        Assert.Contains(SearchTypes.Expenses, types);
        Assert.Contains(s.Invoice1, ItemIds(body, SearchTypes.Invoices));
        Assert.Contains(s.Invoice2, ItemIds(body, SearchTypes.Invoices));
    }

    [Fact]
    public async Task AllTypes_QueriedExplicitly_AllExecute_IncludingTheOnesWithNoData()
    {
        var s = await WorldAsync();
        var all = string.Join(',', SearchTypes.All);

        var (status, body, raw) = await GetAsync(s, Url("zz9", all, "company"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body.GetProperty("partial").GetBoolean(), raw);
        Assert.Empty(body.GetProperty("groups").EnumerateArray());
    }

    [Fact]
    public async Task StockTransfers_AreFoundByNumber_InSearchAndInTheListSearchParameter()
    {
        var s = await WorldAsync();

        var (_, body, _) = await GetAsync(s, Url(s.TransferNo, SearchTypes.Transfers));
        Assert.Equal([s.TransferId], ItemIds(body, SearchTypes.Transfers));

        var (status, list, raw) = await GetAsync(s, "/api/v1/stock-transfers?search=" + Uri.EscapeDataString(s.TransferNo[1..^1]));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(s.TransferId, list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));

        var (_, none, _) = await GetAsync(s, "/api/v1/stock-transfers?search=" + Uri.EscapeDataString("%"));   // literal, not a wildcard
        Assert.Equal(0, none.GetProperty("total").GetInt32());
        var (_, unknown, _) = await GetAsync(s, "/api/v1/stock-transfers?search=ZZNOPE");
        Assert.Equal(0, unknown.GetProperty("total").GetInt32());
        Assert.Contains("items", raw);
    }

    // ---- GS-D31: categories and subcategories ----------------------------------------------------------------------------------

    [Fact]
    public async Task Categories_ByNameAndCode_SubcategoryCarriesItsCategory_AndNeedInventoryView()
    {
        var s = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var category = await JsonAsync(await CheckedAsync(await s.W.SendAsync(HttpMethod.Post, "/api/v1/product-categories",
            new UpsertProductClassificationRequest("ZC" + tag, "Zqcat Beverages " + tag, 0)), "category"));
        var categoryId = category.GetProperty("id").GetGuid();
        var subcategory = await JsonAsync(await CheckedAsync(await s.W.SendAsync(HttpMethod.Post, $"/api/v1/product-categories/{categoryId}/subcategories",
            new UpsertProductClassificationRequest("ZS" + tag, "Zqcat Juices " + tag, 0)), "subcategory"));
        var subcategoryId = subcategory.GetProperty("id").GetGuid();

        // Searches run as an Inventory.View user (own rate-limit bucket: the limit is per membership, BR13).
        var inventory = await s.W.Host.LimitedClientAsync(s.W.Admin, "Inventory.View");

        // Name (contains): the category first, then the subcategory, which carries its category in parentId.
        var (status, body, raw) = await GetAsync(s, Url("Zqcat", SearchTypes.Categories), inventory);
        Assert.Equal(HttpStatusCode.OK, status);
        var items = Group(body, SearchTypes.Categories).GetProperty("items").EnumerateArray().ToList();
        var cat = items.Single(i => i.GetProperty("id").GetGuid() == categoryId);
        var sub = items.Single(i => i.GetProperty("id").GetGuid() == subcategoryId);
        Assert.Equal(JsonValueKind.Null, cat.GetProperty("parentId").ValueKind);
        Assert.Equal(categoryId, sub.GetProperty("parentId").GetGuid());
        Assert.StartsWith("Subcategory", sub.GetProperty("badge").GetString());
        Assert.True(items.IndexOf(cat) < items.IndexOf(sub), raw);

        // Code: exact (as typed or upper/lower case).
        var (_, byCode, _) = await GetAsync(s, Url("zs" + tag.ToLowerInvariant(), SearchTypes.Categories), inventory);
        Assert.Equal([subcategoryId], ItemIds(byCode, SearchTypes.Categories));

        // BR2 hard wall: without Inventory.View there is no categories group and an explicit request is refused.
        var sales = await s.W.Host.LimitedClientAsync(s.W.Admin, "Sales.View");
        var (_, none, _) = await GetAsync(s, Url("Zqcat"), sales);
        Assert.DoesNotContain(SearchTypes.Categories, GroupTypes(none));
        var (denied, _, _) = await GetAsync(s, Url("Zqcat", SearchTypes.Categories), sales);
        Assert.Equal(HttpStatusCode.Forbidden, denied);

        var (_, allowed, _) = await GetAsync(s, Url("Zqcat"), inventory);
        Assert.Contains(categoryId, ItemIds(allowed, SearchTypes.Categories));
    }

    [Fact]
    public async Task Categories_MoreThanFive_ShowFiveWithHasMore_AndPercentMatchesLiterally()
    {
        var s = await WorldAsync();
        var tag = Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();
        for (var i = 1; i <= 6; i++)
            await CheckedAsync(await s.W.SendAsync(HttpMethod.Post, "/api/v1/product-categories",
                new UpsertProductClassificationRequest($"ZF{tag}{i}", $"Zqfill {tag} {i}", i)), "category " + i);
        await CheckedAsync(await s.W.SendAsync(HttpMethod.Post, "/api/v1/product-categories",
            new UpsertProductClassificationRequest($"ZP{tag}", $"Zqpct {tag} 50% off", 0)), "percent category");

        var inventory = await s.W.Host.LimitedClientAsync(s.W.Admin, "Inventory.View"); // own rate-limit bucket (BR13)
        var (_, many, raw) = await GetAsync(s, Url("Zqfill " + tag, SearchTypes.Categories), inventory);
        var group = Group(many, SearchTypes.Categories);
        Assert.Equal(5, group.GetProperty("items").GetArrayLength());
        Assert.True(group.GetProperty("hasMore").GetBoolean(), raw);

        // "%" is literal: "Zqfill%" would match the six fill rows if it were a wildcard.
        var (_, literal, _) = await GetAsync(s, Url("50%", SearchTypes.Categories), inventory);
        Assert.Equal([$"Zqpct {tag} 50% off"], ItemTitles(literal, SearchTypes.Categories).Where(t => t.Contains(tag)).ToArray());
        var (_, wildcard, _) = await GetAsync(s, Url($"Zqfill%{tag}", SearchTypes.Categories), inventory);
        Assert.DoesNotContain(GroupTypes(wildcard), t => t == SearchTypes.Categories);
    }

    // ---- AC3 / AC4: branch and company scope -----------------------------------------------------------------------------------

    [Fact]
    public async Task Ac3_UserAuthorisedForBranchB1Only_NeverSeesBranchB2Documents()
    {
        var s = await WorldAsync();
        var user = await s.R.CreateAtAsync(s.B1);

        var (_, body, _) = await GetAsync(s, Url("-0001"), user.Client);
        var (_, exact, _) = await GetAsync(s, Url(s.InvoiceNo2), user.Client);
        var (denied, _, _) = await GetAsync(s, Url("-0001", scope: "company"), user.Client);

        Assert.Contains(s.Invoice1, ItemIds(body, SearchTypes.Invoices));
        Assert.DoesNotContain(s.Invoice2, ItemIds(body, SearchTypes.Invoices));
        Assert.DoesNotContain(SearchTypes.Invoices, GroupTypes(exact)); // the other branch's number answers like a number that does not exist
        Assert.Equal(HttpStatusCode.OK, denied);                         // company view still limited to the allowed branches
        var (_, widened, _) = await GetAsync(s, Url("-0001", scope: "company"), user.Client);
        Assert.DoesNotContain(s.Invoice2, ItemIds(widened, SearchTypes.Invoices));
    }

    [Fact]
    public async Task Ac4_UserOnTwoBranches_SeesTheActiveBranchOnly_AndBothInCompanyView()
    {
        var s = await WorldAsync();
        var user = await s.R.CreateAtAsync(s.B1, s.B2);

        var (_, atB1, _) = await GetAsync(s, Url("-0001"), user.Client, s.B1);
        var (_, atB2, _) = await GetAsync(s, Url("-0001"), user.Client, s.B2);
        var (_, company, _) = await GetAsync(s, Url("-0001", scope: "company"), user.Client, s.B1);

        Assert.Equal([s.Invoice1], ItemIds(atB1, SearchTypes.Invoices));
        Assert.Equal([s.Invoice2], ItemIds(atB2, SearchTypes.Invoices));
        Assert.Contains(s.Invoice1, ItemIds(company, SearchTypes.Invoices));
        Assert.Contains(s.Invoice2, ItemIds(company, SearchTypes.Invoices));
    }

    [Fact]
    public async Task CompanyView_ResultDetails_StockTransfer_IsReadableAtCompanyScope_ButOnlyForCompanyLevelHolders()
    {
        var s = await WorldAsync();

        // Company-level administrator working in branch B1: the Main-branch transfer is hidden by the active-branch filter, visible in the company view.
        var (hidden, _, _) = await GetAsync(s, $"/api/v1/stock-transfers/{s.TransferId}", branch: s.B1);
        var (shown, detail, raw) = await GetAsync(s, $"/api/v1/stock-transfers/{s.TransferId}?scope=company", branch: s.B1);
        Assert.Equal(HttpStatusCode.NotFound, hidden);
        Assert.Equal(HttpStatusCode.OK, shown);
        Assert.Equal(s.TransferNo, detail.GetProperty("transferNo").GetString());
        Assert.Contains(s.TransferNo, raw);
        // The transfer list accepts the company view too.
        var (listStatus, list, _) = await GetAsync(s, "/api/v1/stock-transfers?pageSize=100&scope=company", branch: s.B1);
        Assert.Equal(HttpStatusCode.OK, listStatus);
        Assert.Contains(s.TransferId, list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));

        // A branch-level holder (permissions only through a branch role at B1) never widens: the company view is refused (403 company_scope_denied) on every
        // detail endpoint and on the list, and the plain read stays branch-scoped (the Main-branch transfer is a 404).
        var user = await BranchRoleUserAsync(s, "StockTransfers.View", "Shipments.View", "StockTransfers.Receive");
        foreach (var route in new[]
        {
            $"/api/v1/stock-transfers/{s.TransferId}", $"/api/v1/shipments/{Guid.NewGuid()}", $"/api/v1/consignments/{Guid.NewGuid()}", "/api/v1/stock-transfers",
        })
        {
            var (status, _, denied) = await GetAsync(s, route + "?scope=company", user.Client, s.B1);
            Assert.True(status == HttpStatusCode.Forbidden, route + " -> " + status);
            Assert.Contains("company_scope_denied", denied);
        }
        var (plain, _, _) = await GetAsync(s, $"/api/v1/stock-transfers/{s.TransferId}", user.Client, s.B1);
        Assert.Equal(HttpStatusCode.NotFound, plain);

        // A user holding the permissions company-level for their assigned branches (B1 only) may ask for the company view, but it does not widen beyond B1:
        // the Main-branch transfer stays a 404 there.
        var staff = await s.R.CreateAtAsync(s.B1);
        var (staffStatus, _, _) = await GetAsync(s, $"/api/v1/stock-transfers/{s.TransferId}?scope=company", staff.Client, s.B1);
        Assert.Equal(HttpStatusCode.NotFound, staffStatus);

        // For a company-level holder the company view on a shipment / consignment detail is accepted (unknown id: 404, not 400/403).
        foreach (var route in new[] { $"/api/v1/shipments/{Guid.NewGuid()}?scope=company", $"/api/v1/consignments/{Guid.NewGuid()}?scope=company" })
        {
            var (status, _, _) = await GetAsync(s, route, branch: s.B1);
            Assert.Equal(HttpStatusCode.NotFound, status);
        }
    }

    private static async Task<RestrictedUser> BranchRoleUserAsync(SearchWorld s, params string[] codes)
    {
        var role = await s.W.SendAsync(HttpMethod.Post, "/api/v1/roles", new CreateRoleRequest("GS BR " + Guid.NewGuid().ToString("N")[..8], null, codes, RoleScope.Branch, s.B1));
        Check(role, "create branch role");
        var roleId = (await JsonAsync(role)).GetProperty("id").GetGuid();
        var harmless = await s.W.SendAsync(HttpMethod.Post, "/api/v1/roles", new CreateRoleRequest("GS CO " + Guid.NewGuid().ToString("N")[..8], null, ["Sales.View"]));
        Check(harmless, "create company role");
        var user = await s.R.CreateAsync("gsbu", (await JsonAsync(harmless)).GetProperty("id").GetGuid(), CompanyAccessScope.AssignedBranches, [s.B1], s.B1);
        var assigned = await s.W.SendAsync(HttpMethod.Post, $"/api/v1/users/{user.Id}/roles", new AssignRoleRequest(roleId, null));
        Assert.Equal(HttpStatusCode.Created, assigned.StatusCode);
        return user;
    }

    [Fact]
    public async Task ScopeParameter_Validation_Is400ScopeInvalid()
    {
        var s = await WorldAsync();

        var (status, _, raw) = await GetAsync(s, Url("0001", scope: "branch"));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("scope_invalid", raw);
    }

    // ---- AC5 / AC6 / AC29: the permission wall -----------------------------------------------------------------------------------

    [Fact]
    public async Task Ac6_UserWithOnlyInventoryView_GetsOnlyProducts_ForATermMatchingCustomerSupplierAndProduct()
    {
        var s = await WorldAsync();
        var client = await s.W.Host.LimitedClientAsync(s.W.Admin, "Inventory.View");

        var (status, body, _) = await GetAsync(s, Url(Marker), client);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal([SearchTypes.Products], GroupTypes(body));
    }

    [Fact]
    public async Task Ac5_WithoutCustomersView_NoCustomerGroup_AndAnExplicitTypeRequestIs403()
    {
        var s = await WorldAsync();
        var client = await s.W.Host.LimitedClientAsync(s.W.Admin, "Sales.View", "Inventory.View");

        var (_, body, _) = await GetAsync(s, Url(Marker), client);
        var (status, _, raw) = await GetAsync(s, Url(Marker, SearchTypes.Customers), client);

        Assert.DoesNotContain(SearchTypes.Customers, GroupTypes(body));
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("search_types_denied", raw);
    }

    [Fact]
    public async Task Ac29_SalespersonWithoutPurchaseOrSupplierView_GetsNoSupplierOrPurchaseGroup()
    {
        var s = await WorldAsync();
        var client = await s.W.Host.LimitedClientAsync(s.W.Admin, "Sales.View", "Customers.View");

        var (_, suppliers, _) = await GetAsync(s, Url(Marker), client);
        var (_, purchases, _) = await GetAsync(s, Url("PUR-0001"), client);
        var (explicitStatus, _, _) = await GetAsync(s, Url(Marker, SearchTypes.Suppliers + "," + SearchTypes.Purchases), client);

        Assert.Equal([SearchTypes.Customers], GroupTypes(suppliers));
        Assert.Empty(GroupTypes(purchases));
        Assert.Equal(HttpStatusCode.Forbidden, explicitStatus);
    }

    [Fact]
    public async Task Ac24_EveryTypeNeedsItsOwnViewPermission_AUserWithOnlyThatPermissionSearchesItAndNothingElse()
    {
        var s = await WorldAsync();
        var permissionOf = new Dictionary<string, string>
        {
            [SearchTypes.Invoices] = "Sales.View", [SearchTypes.SalesReturns] = "Sales.View", [SearchTypes.Purchases] = "Purchase.View",
            [SearchTypes.PurchaseReturns] = "Purchase.View", [SearchTypes.Transfers] = "StockTransfers.View", [SearchTypes.Shipments] = "Shipments.View",
            [SearchTypes.Consignments] = "Shipments.View", [SearchTypes.Expenses] = "Expenses.View", [SearchTypes.Customers] = "Customers.View",
            [SearchTypes.Suppliers] = "Suppliers.View", [SearchTypes.Products] = "Inventory.View",
        };

        foreach (var code in permissionOf.Values.Append("StockTransfers.Receive").Distinct())
        {
            var client = await s.W.Host.LimitedClientAsync(s.W.Admin, code);
            foreach (var (type, required) in permissionOf)
            {
                var (status, body, raw) = await GetAsync(s, Url("0001", type), client);
                // Consignments follow the existing consignment visibility: Shipments.View, or StockTransfers.View / Receive for incoming.
                var allowed = required == code || (type == SearchTypes.Consignments && code is "StockTransfers.View" or "StockTransfers.Receive");
                if (allowed)
                {
                    Assert.True(status == HttpStatusCode.OK, $"{type} with {code}: {(int)status} {raw}");
                    Assert.False(body.GetProperty("partial").GetBoolean(), $"{type}: {raw}");
                }
                else
                {
                    Assert.True(status == HttpStatusCode.Forbidden, $"{type} must be denied with only {code}: {(int)status} {raw}");
                    Assert.Contains("search_types_denied", raw);
                }
            }
        }
    }

    [Fact]
    public async Task CompanyView_WithoutAnyCompanyLevelType_Is403CompanyScopeDenied()
    {
        var s = await WorldAsync();
        var user = await s.R.CreateAtAsync(s.B1);
        var onlyBranchRole = await s.W.Host.LimitedClientAsync(s.W.Admin, "Sales.View");

        // A company-level role (the limited client) may use the company view; a user with no search-relevant permission at all may not.
        var (okStatus, _, _) = await GetAsync(s, Url("0001", scope: "company"), onlyBranchRole);
        var none = await s.W.Host.LimitedClientAsync(s.W.Admin, "Reports.Tax");
        var (status, _, raw) = await GetAsync(s, Url("0001", scope: "company"), none);

        Assert.Equal(HttpStatusCode.OK, okStatus);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("company_scope_denied", raw);
        Assert.NotNull(user);
    }

    // ---- BR16 / AC13 / AC20 / AC30 ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("9876543210")]
    [InlineData("98765")]
    [InlineData("+91 98765 43210")]
    [InlineData("Zqstreet")]
    public async Task Ac13_ContactDataIsNeverMatched_EvenForAnAdministrator(string term)
    {
        var s = await WorldAsync();

        var (status, body, raw) = await GetAsync(s, Url(term, scope: "company"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.DoesNotContain(SearchTypes.Customers, GroupTypes(body));
        Assert.DoesNotContain(SearchTypes.Suppliers, GroupTypes(body));
        Assert.DoesNotContain("98765", raw);
    }

    [Fact]
    public async Task Br16_ARowShowsOnlyTheContractFields_NoPhoneEmailAddressOrPrice()
    {
        var s = await WorldAsync();

        var (_, body, raw) = await GetAsync(s, Url(Marker));

        Assert.Equal(new[] { SearchTypes.Customers, SearchTypes.Suppliers, SearchTypes.Products }.Order(), GroupTypes(body).Order());
        foreach (var item in body.GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("items").EnumerateArray()))
            Assert.Equal(new[] { "amount", "badge", "currencyCode", "date", "id", "parentId", "subtitle", "title" }, item.EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.DoesNotContain("98765", raw);
        Assert.DoesNotContain("Zqstreet", raw);
        // AC30: products carry no price or cost (amount is null on every product row).
        Assert.All(Group(body, SearchTypes.Products).GetProperty("items").EnumerateArray(), i => Assert.Equal(JsonValueKind.Null, i.GetProperty("amount").ValueKind));
        Assert.DoesNotContain("price", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cost", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RowsWithAnAmount_CarryTheirCurrencyCode_AndRowsWithoutAnAmountDoNot()
    {
        var s = await WorldAsync();

        var (_, body, raw) = await GetAsync(s, Url("-0001", scope: "company"));

        var amountRows = body.GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("items").EnumerateArray())
            .Where(i => i.GetProperty("amount").ValueKind != JsonValueKind.Null).ToList();
        Assert.NotEmpty(amountRows);
        Assert.All(amountRows, i => Assert.False(string.IsNullOrWhiteSpace(i.GetProperty("currencyCode").GetString()), raw));
        var (_, products, _) = await GetAsync(s, Url(Marker, SearchTypes.Products));
        Assert.All(Group(products, SearchTypes.Products).GetProperty("items").EnumerateArray(), i => Assert.Equal(JsonValueKind.Null, i.GetProperty("currencyCode").ValueKind));
    }

    [Fact]
    public async Task InvoiceRows_ShowTheCustomerName_OnlyWithCustomersView()
    {
        var s = await WorldAsync();
        var withCustomers = await s.W.Host.LimitedClientAsync(s.W.Admin, "Sales.View", "Customers.View");
        var salesOnly = await s.W.Host.LimitedClientAsync(s.W.Admin, "Sales.View");

        var (_, with, _) = await GetAsync(s, Url(s.MainInvoiceNo), withCustomers);
        var (_, without, raw) = await GetAsync(s, Url(s.MainInvoiceNo), salesOnly);

        Assert.Equal("Customer", Group(without, SearchTypes.Invoices).GetProperty("items")[0].GetProperty("subtitle").GetString());
        Assert.DoesNotContain(Marker, raw);
        Assert.Equal(Marker + " Customer", Group(with, SearchTypes.Invoices).GetProperty("items")[0].GetProperty("subtitle").GetString());
    }

    [Fact]
    public async Task Ac20_PercentUnderscoreAndBackslash_MatchLiterally()
    {
        var s = await WorldAsync();
        foreach (var name in new[] { "Zqw50%Off", "Zqw50XOff", "Zqw_ab", "ZqwXab", @"Zqw\end", "Zqwxend" })
            Check(await s.W.SendAsync(HttpMethod.Post, "/api/v1/customers", new UpsertCustomerRequest(name, null, null)), "customer " + name);

        var (_, percent, _) = await GetAsync(s, Url("Zqw50%"));
        var (_, underscore, _) = await GetAsync(s, Url("Zqw_a"));
        var (_, backslash, _) = await GetAsync(s, Url(@"Zqw\e"));
        var (_, onlyWildcards, _) = await GetAsync(s, Url("%%%"));

        Assert.Equal(["Zqw50%Off"], ItemTitles(percent, SearchTypes.Customers));
        Assert.Equal(["Zqw_ab"], ItemTitles(underscore, SearchTypes.Customers));
        Assert.Equal([@"Zqw\end"], ItemTitles(backslash, SearchTypes.Customers));
        Assert.Empty(GroupTypes(onlyWildcards)); // not "match everything"
    }

    // ---- AC7: tiers and HasMore ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Ac7_MoreThanFiveMatches_ShowFiveWithHasMore_ExactBeforePrefixBeforeContains()
    {
        var s = await WorldAsync();
        foreach (var name in new[] { "Zqm many", "Zqm many 1", "Zqm many 2", "Zqm many 3", "Zqm many 4", "Big Zqm many" })
            Check(await s.W.SendAsync(HttpMethod.Post, "/api/v1/customers", new UpsertCustomerRequest(name, null, null)), "customer " + name);
        Check(await s.W.SendAsync(HttpMethod.Post, "/api/v1/customers", new UpsertCustomerRequest("Zqm many 5", null, null)), "customer 5");

        var (_, body, _) = await GetAsync(s, Url("Zqm many"));

        var group = Group(body, SearchTypes.Customers);
        Assert.Equal(5, group.GetProperty("items").GetArrayLength());
        Assert.True(group.GetProperty("hasMore").GetBoolean());
        Assert.Equal("Zqm many", ItemTitles(body, SearchTypes.Customers)[0]); // exact first
        Assert.DoesNotContain("Big Zqm many", ItemTitles(body, SearchTypes.Customers)); // contains tier is only reached when fewer than 6 were found

        var (_, contains, _) = await GetAsync(s, Url("g Zqm many"));
        Assert.Equal(["Big Zqm many"], ItemTitles(contains, SearchTypes.Customers)); // 3+ characters: the contains tier
    }

    [Fact]
    public async Task OneAndTwoCharacterTerms_FollowTheTierRules()
    {
        var s = await WorldAsync();

        var (_, oneChar, _) = await GetAsync(s, Url("Z"));
        var (_, twoChar, _) = await GetAsync(s, Url("Zq", SearchTypes.Customers));

        Assert.DoesNotContain(SearchTypes.Customers, GroupTypes(oneChar)); // names need 2+ characters
        Assert.NotEmpty(ItemTitles(twoChar, SearchTypes.Customers));       // prefix tier at two characters
    }

    // ---- AC11 / AC12: barcode ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Ac11_AnExactBarcode_ReturnsTheProductIdForTheJump_AndUnknownOnesDont()
    {
        var s = await WorldAsync();

        var (_, hit, _) = await GetAsync(s, Url(Barcode));
        var (_, near, _) = await GetAsync(s, Url(Barcode[..^1]));
        var (_, miss, _) = await GetAsync(s, Url("ZQBAR9999"));

        Assert.Equal(s.W.ProductId, hit.GetProperty("barcodeProductId").GetGuid());
        Assert.Contains(s.W.ProductId, ItemIds(hit, SearchTypes.Products));
        Assert.Equal(JsonValueKind.Null, near.GetProperty("barcodeProductId").ValueKind); // exact only, never a prefix
        Assert.Equal(JsonValueKind.Null, miss.GetProperty("barcodeProductId").ValueKind);
        Assert.Empty(GroupTypes(miss));
    }

    // ---- AC22: authentication codes -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Ac22_Unauthenticated_Is401_NoCompanyClaim_IsCompanyContextInvalid_NoBranch_IsBranchRequired()
    {
        var s = await WorldAsync();

        using var anonymous = s.W.Host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Url("0001"))).StatusCode);

        using var noCompany = s.W.Host.NewClient(ApiHost.SignToken(s.W.AdminId, null));
        var noCompanyResponse = await noCompany.GetAsync(Url("0001"));
        Assert.Equal(HttpStatusCode.Unauthorized, noCompanyResponse.StatusCode);
        Assert.Equal("company_context_invalid", await noCompanyResponse.ProblemCodeAsync());

        var user = await s.R.CreateAtAsync(s.B1);
        await ExecuteAsync(s.W.Host.Database, $"""DELETE FROM "UserBranchAssignments" WHERE "UserCompanyMembershipId" IN (SELECT "Id" FROM "UserCompanyMemberships" WHERE "UserId" = '{user.Id}')""");
        var noBranch = await user.Client.GetAsync(Url("0001"));
        Assert.Equal(HttpStatusCode.Forbidden, noBranch.StatusCode);
        Assert.Equal("branch_required", await noBranch.ProblemCodeAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("%20%20")]
    public async Task EmptyQuery_Is400(string q)
    {
        var s = await WorldAsync();

        var (status, _, raw) = await GetAsync(s, "/api/v1/search?q=" + q);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("\"q\"", raw);
    }

    [Fact]
    public async Task TooLongQuery_AndUnknownType_Are400()
    {
        var s = await WorldAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync(s, Url(new string('a', 101)))).Status);
        var (status, _, raw) = await GetAsync(s, Url("abc", "widgets"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("types", raw);
    }

    // ---- BR15 / AC27 / AC28 / AC23: the feature switch and the limiter ----------------------------------------------------------------

    [Fact]
    public async Task Ac27_Ac28_DisabledByDefault_ThenEnabledByThePlatformAdmin_AuditedAndPerCompany()
    {
        var host = await ApiHost.StartAsync(postgres);
        await using var disposeHost = host;
        var ops = await Phase6Support.AddUserAsync(host, "ops.search", administrator: true, company: null);
        await Phase6Support.GrantPlatformAdminAsync(host, ops);
        var platform = await Phase6Support.PlatformClientAsync(host, "ops.search");
        using var company = await host.LoginClientAsync();
        var companyId = Guid.Parse(DefaultCompany);

        // Default: disabled (existing and new companies), nothing in auth/me.
        var disabled = await company.GetAsync(Url("0001"));
        Assert.Equal(HttpStatusCode.Forbidden, disabled.StatusCode);
        Assert.Equal("feature_disabled", await disabled.ProblemCodeAsync());
        Assert.False(EnabledFeatures(await JsonAsync(await company.GetAsync("/api/v1/auth/me"))).Contains(CompanyFeatureCatalog.GlobalSearch));

        // The platform console lists the whole catalogue.
        var list = await JsonAsync(await platform.GetAsync($"/api/v1/platform/companies/{companyId}/features"));
        Assert.Equal(CompanyFeatureCatalog.GlobalSearch, list[0].GetProperty("code").GetString());
        Assert.False(list[0].GetProperty("isEnabled").GetBoolean());

        // Enable: 204, immediate for this instance (cache removed), visible in auth/me, endpoint works, audited once.
        var enable = await platform.PutAsJsonAsync($"/api/v1/platform/companies/{companyId}/features/GlobalSearch", new SetCompanyFeatureRequest(true, "pilot"), ApiHost.Json);
        Assert.Equal(HttpStatusCode.NoContent, enable.StatusCode);
        Assert.Contains(CompanyFeatureCatalog.GlobalSearch, EnabledFeatures(await JsonAsync(await company.GetAsync("/api/v1/auth/me"))));
        Assert.Equal(HttpStatusCode.OK, (await company.GetAsync(Url("0001"))).StatusCode);
        var again = await platform.PutAsJsonAsync($"/api/v1/platform/companies/{companyId}/features/GlobalSearch", new SetCompanyFeatureRequest(true, "again"), ApiHost.Json);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(1L, await ScalarAsync<long>(host.Database, """SELECT COUNT(*) FROM "PlatformAuditEvents" WHERE "Action" = 'platform.company_feature_changed'"""));
        Assert.Equal(1L, await ScalarAsync<long>(host.Database, $"""SELECT COUNT(*) FROM "CompanyFeatures" WHERE "CompanyId" = '{companyId}' AND "IsEnabled" """));
        var audit = await ScalarAsync<string>(host.Database, """SELECT "Reason" || '|' || "Before" || '|' || "After" FROM "PlatformAuditEvents" WHERE "Action" = 'platform.company_feature_changed'""");
        Assert.Contains("pilot", audit);
        var compact = audit.Replace(" ", ""); // jsonb prints "key": value
        Assert.Contains("\"isEnabled\":false", compact);
        Assert.Contains("\"isEnabled\":true", compact);

        // Disable again: the endpoint refuses immediately and a second audit row exists.
        Assert.Equal(HttpStatusCode.NoContent, (await platform.PutAsJsonAsync($"/api/v1/platform/companies/{companyId}/features/GlobalSearch", new SetCompanyFeatureRequest(false, "off"), ApiHost.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await company.GetAsync(Url("0001"))).StatusCode);
        Assert.Equal(2L, await ScalarAsync<long>(host.Database, """SELECT COUNT(*) FROM "PlatformAuditEvents" WHERE "Action" = 'platform.company_feature_changed'"""));
    }

    private static string[] EnabledFeatures(JsonElement me) =>
        me.TryGetProperty("enabledFeatures", out var f) && f.ValueKind == JsonValueKind.Array ? f.EnumerateArray().Select(x => x.GetString()!).ToArray() : [];

    [Fact]
    public async Task PlatformFeatureEndpoints_Validate_AndRefuseCompanySessions()
    {
        var host = await ApiHost.StartAsync(postgres);
        await using var disposeHost = host;
        var ops = await Phase6Support.AddUserAsync(host, "ops.search2", administrator: true, company: null);
        await Phase6Support.GrantPlatformAdminAsync(host, ops);
        var platform = await Phase6Support.PlatformClientAsync(host, "ops.search2");
        var company = Guid.Parse(DefaultCompany);
        string Route(Guid id, string code = "GlobalSearch") => $"/api/v1/platform/companies/{id}/features/{code}";

        Assert.Equal(HttpStatusCode.NotFound, (await platform.GetAsync($"/api/v1/platform/companies/{Guid.NewGuid()}/features")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await platform.PutAsJsonAsync(Route(Guid.NewGuid()), new SetCompanyFeatureRequest(true, "x"), ApiHost.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await platform.PutAsJsonAsync(Route(company, "NoSuchFeature"), new SetCompanyFeatureRequest(true, "x"), ApiHost.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await platform.PutAsJsonAsync(Route(company), new SetCompanyFeatureRequest(true, ""), ApiHost.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await platform.PutAsJsonAsync(Route(company), new SetCompanyFeatureRequest(true, new string('x', 501)), ApiHost.Json)).StatusCode);
        Assert.Equal(0L, await ScalarAsync<long>(host.Database, """SELECT COUNT(*) FROM "PlatformAuditEvents" WHERE "Action" = 'platform.company_feature_changed'"""));

        // An unchanged value (disabled -> disabled) is 204 without an audit row or a feature row.
        Assert.Equal(HttpStatusCode.NoContent, (await platform.PutAsJsonAsync(Route(company), new SetCompanyFeatureRequest(false, "noop"), ApiHost.Json)).StatusCode);
        Assert.Equal(0L, await ScalarAsync<long>(host.Database, """SELECT COUNT(*) FROM "PlatformAuditEvents" WHERE "Action" = 'platform.company_feature_changed'"""));
        Assert.Equal(0L, await ScalarAsync<long>(host.Database, """SELECT COUNT(*) FROM "CompanyFeatures" """));

        // A company session (even the administrator) and an anonymous caller never reach them.
        using var companyClient = await host.LoginClientAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await companyClient.GetAsync($"/api/v1/platform/companies/{company}/features")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await companyClient.PutAsJsonAsync(Route(company), new SetCompanyFeatureRequest(true, "x"), ApiHost.Json)).StatusCode);
        using var anonymous = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/v1/platform/companies/{company}/features")).StatusCode);
    }

    [Fact]
    public async Task Ac23_ExceedingTheRateLimit_Is429RateLimited_WithRetryAfter_PerMembership()
    {
        var host = await ApiHost.StartAsync(postgres, new Dictionary<string, string> { ["Search:PermitLimit"] = "3", ["Search:WindowSeconds"] = "60" });
        await using var disposeHost = host;
        await EnableAsync(host, Guid.Parse(DefaultCompany));
        using var admin = await host.LoginClientAsync();

        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(Url("0001"))).StatusCode);
        var limited = await admin.GetAsync(Url("0001"));

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("rate_limited", await limited.ProblemCodeAsync());
        Assert.True(limited.Headers.TryGetValues("Retry-After", out var retry) && int.Parse(retry.Single()) > 0);
        // The window is per membership: another user is not limited by the admin's calls, and other endpoints are never counted.
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/v1/auth/me")).StatusCode);
        var other = await host.LimitedClientAsync(admin, "Sales.View");
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync(Url("0001"))).StatusCode);
    }

    // ---- AC15 sidebar etc. are frontend; the endpoint never mutates ----------------------------------------------------------------

    [Fact]
    public async Task Search_NeverChangesAnything()
    {
        var s = await WorldAsync();
        string Snapshot() => string.Join("|", new[] { "SalesInvoices", "StockMovements", "PurchaseOrders", "Customers", "StockItems", "AuditEvents" }
            .Select(t => ScalarAsync<long>(s.W.Host.Database, $"""SELECT COUNT(*) FROM "{t}" """).Result));
        var before = Snapshot();

        await GetAsync(s, Url("0001", scope: "company"));
        await GetAsync(s, Url(Marker));

        Assert.Equal(before, Snapshot());
        Assert.NotEqual(Guid.Empty, s.ExpenseId);
    }
}
