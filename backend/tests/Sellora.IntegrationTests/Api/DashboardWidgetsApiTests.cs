using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Infrastructure.Services;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using static Sellora.IntegrationTests.Api.BranchApiWorld;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Api;

/// <summary>
/// R4 dashboard widget data and layout flows over real HTTP on Postgres: low stock (Company view rows, branch reorder level), Above-MRP and Cost variance figures,
/// parity with the deprecated endpoint, concurrent first save, oversize input, BR-4 end to end, branch switch (AC-14), AC-26 and AC-13 (one user, two companies).
/// Every test works in its own new branches/products so the shared world's other documents never leak into an assertion.
/// </summary>
[Collection(PostgresCollection.Name)]
public class DashboardWidgetsApiTests(PostgresFixture postgres)
{
    private const string Layout = "/api/v1/dashboard/layout";
    private const string Widgets = "/api/v1/dashboard/widgets/";
    private sealed record Prod(Guid Id, Guid UnitId, string Name);

    private static async Task<Prod> NewProductAsync(BranchApiWorld w, decimal reorder = 0m)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST 18% " + tag, RatePercent = 18m };
        var profile = await TaxFixtures.UseAsProfileAsync(db, tax, companyDefault: false);
        var baseUnitId = await db.ProductUnits.Where(p => p.ProductId == w.ProductId && p.IsBaseUnit).Select(p => p.UnitId).SingleAsync();
        var name = "Dash Pen " + tag;
        var created = await new ProductService(db).CreateProductAsync(new UpsertProductInput("DSH-" + tag, name, null, null, baseUnitId, reorder,
            [new ProductUnitInputItem(null, baseUnitId, null, 1m, null, null, true, true, false, false, true)], SalesTaxProfileId: profile.Id));
        var unitId = await db.ProductUnits.Where(p => p.ProductId == created.Id && p.IsBaseUnit).Select(p => p.Id).SingleAsync();
        Check(await w.Admin.PutAsJsonAsync($"/api/v1/pricing/{unitId}", new SetPriceRequest(20m), ApiHost.Json), "set price");
        return new Prod(created.Id, unitId, name);
    }

    private static async Task SeedStockAsync(BranchApiWorld w, Prod p, Guid branch, decimal qty)
    {
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        await StockSeed.AddAsync(db, await StockSeed.StoreOfAsync(db, branch), p.Id, qty, 5m, w.AdminId);
    }

    private static async Task<JsonElement> SellAsync(BranchApiWorld w, Prod p, Guid branch, decimal qty, decimal price, string? reason)
    {
        var r = await w.SendAsync(HttpMethod.Post, "/api/v1/sales", new CreateSaleRequest(w.CustomerId, Today, PaymentMethod.Cash, 0m,
            [new CreateSaleLineRequest(p.Id, p.UnitId, qty, price, 0m, false, reason)]), branch);
        Check(r, "sale");
        return await JsonAsync(r);
    }

    private static async Task<JsonElement> WidgetAsync(BranchApiWorld w, string key, Guid? branch, bool company = false, HttpClient? client = null)
    {
        var r = await w.SendAsync(HttpMethod.Get, Widgets + key + (company ? "?scope=company" : ""), branch: branch, client: client);
        Check(r, key);
        return await JsonAsync(r);
    }

    private static string[] Keys(JsonElement layout) => layout.GetProperty("widgets").EnumerateArray().Select(x => x.GetProperty("key").GetString()!).ToArray();

    private static Task<HttpResponseMessage> Put(HttpClient c, Guid? branch, params (string Key, string Size)[] widgets)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, Layout) { Content = JsonContent.Create(new SaveDashboardLayoutRequest(1, widgets.Select(x => new DashboardWidgetPlacementDto(x.Key, x.Size)).ToList()), options: ApiHost.Json) };
        if (branch is { } b) request.Headers.Add("X-Branch-Id", b.ToString());
        return c.SendAsync(request);
    }

    private static async Task<JsonElement> GetLayoutAsync(BranchApiWorld w, HttpClient c, Guid? branch = null)
    {
        var r = await w.SendAsync(HttpMethod.Get, Layout, branch: branch, client: c);
        Check(r, "get layout");
        return await JsonAsync(r);
    }

    // ---- low stock (AC-15, AC-17, BR-7) ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task LowStockWidget_CompanyView_IsOneRowPerProductPerBranchWithBranchAndNoTotalRow_AndBranchViewUsesTheBranchLevelLikeTheStockReport()
    {
        var w = await GetAsync(postgres);
        var (b1, _) = await w.NewBranchAsync(); var (b2, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w, reorder: 900000m);
        await SeedStockAsync(w, p, b1, 3m);
        await SeedStockAsync(w, p, b2, 4m);

        var company = (await WidgetAsync(w, "low-stock", null, company: true)).EnumerateArray().Where(x => x.GetProperty("productId").GetGuid() == p.Id).ToList();

        Assert.Equal(2, company.Count); // a total row would be a third row for the product
        Assert.Equal(new[] { b1, b2 }.Order(), company.Select(x => x.GetProperty("branchId").GetGuid()).Order());
        Assert.All(company, x => Assert.False(string.IsNullOrWhiteSpace(x.GetProperty("branchName").GetString())));
        Assert.All(company, x => Assert.Equal(900000m, x.GetProperty("reorderLevel").GetDecimal()));
        Assert.Equal([3m, 4m], company.Select(x => x.GetProperty("quantityOnHand").GetDecimal()).Order());

        // AC-17: B1 has its own level; the single-branch widget row and the stock detail (the stock report) use the same level and status.
        Check(await w.Admin.PutAsJsonAsync($"/api/v1/products/{p.Id}/branch-settings/{b1}", new SetProductBranchSettingRequest(800000m), ApiHost.Json), "branch level");
        var row = Assert.Single((await WidgetAsync(w, "low-stock", b1)).EnumerateArray().Where(x => x.GetProperty("productId").GetGuid() == p.Id));
        var detail = await JsonAsync(await w.SendAsync(HttpMethod.Get, $"/api/v1/stock/{p.Id}", branch: b1));
        Assert.Equal(800000m, row.GetProperty("reorderLevel").GetDecimal());
        Assert.Equal(row.GetProperty("reorderLevel").GetDecimal(), detail.GetProperty("reorderLevel").GetDecimal());
        Assert.Equal(row.GetProperty("status").ToString(), detail.GetProperty("status").ToString());
        Assert.Equal(900000m, Assert.Single((await WidgetAsync(w, "low-stock", b2)).EnumerateArray().Where(x => x.GetProperty("productId").GetGuid() == p.Id)).GetProperty("reorderLevel").GetDecimal());
    }

    // ---- above MRP (R4-DQ3) ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AboveMrpWidget_CountsCompletedFlaggedLinesOnly_WithExcess_NarrowsToTheBranch_AndExcludesCancelledInvoices()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (x, _) = await w.NewBranchAsync(); var (y, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w);
        foreach (var branch in new[] { x, y })
            Check(await w.SendAsync(HttpMethod.Post, "/api/v1/purchases", new CreatePurchaseRequest(w.SupplierId, Today, null, null, PaymentMethod.Cash, 0m,
                [new CreatePurchaseLineRequest(p.Id, p.UnitId, 20m, 5m, 0, 0, null, 10m)], null), branch), "stock");
        var baseline = await WidgetAsync(w, "above-mrp-sales", null, company: true);

        var one = await SellAsync(w, p, x, 2m, 20m, "old stock");
        var two = await SellAsync(w, p, x, 1m, 20m, "old stock 2");
        var plain = await NewProductAsync(w);              // no MRP anywhere: never flagged
        Check(await w.SendAsync(HttpMethod.Post, "/api/v1/purchases", new CreatePurchaseRequest(w.SupplierId, Today, null, null, PaymentMethod.Cash, 0m,
            [new CreatePurchaseLineRequest(plain.Id, plain.UnitId, 5m, 5m, 0, 0, null, null)], null), x), "plain stock");
        await SellAsync(w, plain, x, 1m, 20m, null);
        await SellAsync(w, p, y, 1m, 20m, "other branch");

        static decimal Excess(JsonElement sale)
        {
            var l = sale.GetProperty("lines").EnumerateArray().Single();
            Assert.True(l.GetProperty("aboveMrp").GetBoolean());
            return Math.Max(0m, l.GetProperty("mrpCheckUnitPrice").GetDecimal() - l.GetProperty("mrp").GetDecimal()) * l.GetProperty("qty").GetDecimal();
        }
        var atX = await WidgetAsync(w, "above-mrp-sales", x);
        Assert.Equal((2, 2), (atX.GetProperty("lineCount").GetInt32(), atX.GetProperty("invoiceCount").GetInt32()));
        Assert.Equal(Excess(one) + Excess(two), atX.GetProperty("excessAmount").GetDecimal());
        Assert.True(atX.GetProperty("excessAmount").GetDecimal() > 0m);
        var user = await r.CreateAtAsync(y);
        Assert.Equal(1, (await WidgetAsync(w, "above-mrp-sales", y, client: user.Client)).GetProperty("lineCount").GetInt32());
        var company = await WidgetAsync(w, "above-mrp-sales", null, company: true);
        Assert.Equal(3, company.GetProperty("lineCount").GetInt32() - baseline.GetProperty("lineCount").GetInt32());

        // R4-DQ3: a cancelled invoice drops out of the figures.
        Assert.Equal(HttpStatusCode.NoContent, (await w.SendAsync(HttpMethod.Post, $"/api/v1/sales/{two.GetProperty("id").GetGuid()}/cancel", branch: x)).StatusCode);
        var after = await WidgetAsync(w, "above-mrp-sales", x);
        Assert.Equal((1, 1), (after.GetProperty("lineCount").GetInt32(), after.GetProperty("invoiceCount").GetInt32()));
        Assert.Equal(Excess(one), after.GetProperty("excessAmount").GetDecimal());
    }

    [Fact]
    public async Task AboveMrpAndCostVarianceWidgets_NeedTheirOwnPermission_AndAnswerWithoutData()
    {
        var w = await GetAsync(postgres);
        var salesReport = await w.Host.LimitedClientAsync(w.Admin, "Reports.Sales");
        var profit = await w.Host.LimitedClientAsync(w.Admin, "Reports.Profit");

        Assert.Equal(HttpStatusCode.OK, (await salesReport.GetAsync(Widgets + "above-mrp-sales")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await profit.GetAsync(Widgets + "cost-variance")).StatusCode);
        foreach (var (client, key) in new[] { (salesReport, "cost-variance"), (profit, "above-mrp-sales") })
        {
            var denied = await client.GetAsync(Widgets + key);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.DoesNotContain("lineCount", await denied.Content.ReadAsStringAsync());
        }
    }

    // ---- cost variance (R3c) --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CostVarianceWidget_SumsOnlyThisMonthsRows_NarrowsToTheBranch_AndIsEmptyOtherwise()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (x, _) = await w.NewBranchAsync(); var (y, _) = await w.NewBranchAsync(); var (z, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w);
        await SeedStockAsync(w, p, x, 5m);
        await SeedStockAsync(w, p, y, 5m);
        var baseline = await WidgetAsync(w, "cost-variance", null, company: true);
        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId))
        {
            var batch = await db.PurchaseBatches.Where(b => b.ProductId == p.Id).Select(b => b.Id).FirstAsync();
            var now = DateTimeOffset.UtcNow;
            void Add(Guid branch, decimal amount, DateTimeOffset at) => db.CostVariances.Add(new CostVariance
            {
                Id = Guid.NewGuid(), CompanyId = w.CompanyId, BranchId = branch, ProductId = p.Id, PurchaseBatchId = batch, SourceType = CostVarianceSourceType.LandedCost,
                SourceId = Guid.NewGuid(), SourceNo = "T-" + Guid.NewGuid().ToString("N")[..6], BaseQty = 1m, Amount = amount, OccurredAt = at, UserId = w.AdminId,
            });
            Add(x, 20m, now); Add(x, -5m, now); Add(x, 100m, now.AddMonths(-2)); Add(y, 7m, now);
            await db.SaveChangesAsync();
        }

        var atX = await WidgetAsync(w, "cost-variance", x);
        Assert.Equal((15m, 2), (atX.GetProperty("amount").GetDecimal(), atX.GetProperty("count").GetInt32()));
        Assert.EndsWith("-01", atX.GetProperty("from").GetString());
        var atY = await WidgetAsync(w, "cost-variance", y);
        Assert.Equal((7m, 1), (atY.GetProperty("amount").GetDecimal(), atY.GetProperty("count").GetInt32()));
        var atZ = await WidgetAsync(w, "cost-variance", z);
        Assert.Equal((0m, 0), (atZ.GetProperty("amount").GetDecimal(), atZ.GetProperty("count").GetInt32()));
        var user = await r.CreateAtAsync(x);
        Assert.Equal(15m, (await WidgetAsync(w, "cost-variance", x, client: user.Client)).GetProperty("amount").GetDecimal());
        var company = await WidgetAsync(w, "cost-variance", null, company: true);
        Assert.Equal((22m, 3), (company.GetProperty("amount").GetDecimal() - baseline.GetProperty("amount").GetDecimal(), company.GetProperty("count").GetInt32() - baseline.GetProperty("count").GetInt32()));
    }

    // ---- parity with the deprecated endpoint ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Widgets_WithRealData_ReturnTheSameFiguresAsTheDeprecatedDashboard_InBranchAndCompanyView()
    {
        var w = await GetAsync(postgres);
        var (x, _) = await w.NewBranchAsync();
        Check(await w.PurchaseAsync(x, qty: 3m), "purchase");
        Check(await w.SaleAsync(x, qty: 2m), "sale");

        foreach (var company in new[] { false, true })
        {
            var branch = company ? (Guid?)null : x;
            var old = await w.SendAsync(HttpMethod.Get, "/api/v1/dashboard" + (company ? "?scope=company" : ""), branch: branch);
            Assert.Equal("true", Assert.Single(old.Headers.GetValues("Deprecation")));
            var dto = await JsonAsync(old);
            var sales = await WidgetAsync(w, "today-sales", branch, company);
            var purchases = await WidgetAsync(w, "today-purchases", branch, company);
            Assert.Equal(dto.GetProperty("todaysSales").ToString(), sales.ToString());
            Assert.Equal(dto.GetProperty("todaysPurchases").ToString(), purchases.ToString());
            Assert.Equal(dto.GetProperty("currentStockValue").GetDecimal(), (await WidgetAsync(w, "stock-value", branch, company)).GetProperty("amount").GetDecimal());
            Assert.Equal(dto.GetProperty("outstandingCustomerDue").GetDecimal(), (await WidgetAsync(w, "customer-due", branch, company)).GetProperty("amount").GetDecimal());
            Assert.Equal(dto.GetProperty("recentSales").ToString(), (await WidgetAsync(w, "recent-sales", branch, company)).ToString());
            Assert.Equal(dto.GetProperty("recentPurchases").ToString(), (await WidgetAsync(w, "recent-purchases", branch, company)).ToString());
            Assert.Equal(dto.GetProperty("lowStockItems").ToString(), (await WidgetAsync(w, "low-stock", branch, company)).ToString());
            if (!company)
            {
                Assert.True(sales.GetProperty("transactionCount").GetInt32() == 1 && sales.GetProperty("amount").GetDecimal() > 0m);
                Assert.Equal(1, purchases.GetProperty("transactionCount").GetInt32());
                Assert.True(dto.GetProperty("currentStockValue").GetDecimal() > 0m);
                Assert.True(dto.GetProperty("outstandingCustomerDue").GetDecimal() > 0m);
            }
            var widget = await w.SendAsync(HttpMethod.Get, Widgets + "today-sales", branch: branch);
            Assert.False(widget.Headers.Contains("Deprecation"));
        }
    }

    // ---- layout ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Layout_TwoParallelFirstSaves_NeverFail500_AndLeaveOneRow()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        for (var round = 0; round < 5; round++)
        {
            var user = await r.CreateAsync("dc");
            var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => Put(user.Client, null, i == 0 ? [("today-sales", "S"), ("recent-sales", "M")] : [("recent-sales", "L")])));

            Assert.All(results, res => Assert.True((int)res.StatusCode < 500, $"round {round}: {(int)res.StatusCode} {res.Content.ReadAsStringAsync().Result}"));
            Assert.Contains(results, res => res.StatusCode == HttpStatusCode.OK);
            Assert.All(results, res => Assert.Equal(HttpStatusCode.OK, res.StatusCode));
            Assert.Equal(1L, await ScalarAsync<long>(w.Host.Database, $"""SELECT COUNT(*) FROM "UserDashboardLayouts" WHERE "UserId" = '{user.Id}'"""));
            Assert.False((await GetLayoutAsync(w, user.Client)).GetProperty("isDefault").GetBoolean());
        }
    }

    [Fact]
    public async Task Layout_OversizeOrTooManyEntries_Is400NotAServerError_AndStoresNothing()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var user = await r.CreateAsync("do");

        var big = await user.Client.PutAsJsonAsync(Layout, new { version = 1, widgets = new[] { new { key = "today-sales", size = "S", settings = new { x = new string('a', 20000) } } } }, ApiHost.Json);
        Assert.Equal(HttpStatusCode.BadRequest, big.StatusCode);
        Assert.Contains("widgets[0].settings", await big.Content.ReadAsStringAsync());
        var many = await user.Client.PutAsJsonAsync(Layout, new SaveDashboardLayoutRequest(1, Enumerable.Range(0, 11).Select(_ => new DashboardWidgetPlacementDto("today-sales", "S")).ToList()), ApiHost.Json);
        Assert.Equal(HttpStatusCode.BadRequest, many.StatusCode);
        Assert.Contains("widgets", await many.Content.ReadAsStringAsync());

        Assert.Equal(0L, await ScalarAsync<long>(w.Host.Database, $"""SELECT COUNT(*) FROM "UserDashboardLayouts" WHERE "UserId" = '{user.Id}'"""));
        Assert.True((await GetLayoutAsync(w, user.Client)).GetProperty("isDefault").GetBoolean());
    }

    [Fact]
    public async Task Layout_WhenAPermissionIsRemovedAndGrantedAgain_HidesTheWidgetKeepsItStoredAndRestoresItInPlace_AC8_AC9()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var name = RestrictedUserWorld.NewName("role");
        var created = await w.Admin.PostAsJsonAsync("/api/v1/roles", new CreateRoleRequest(name, null, ["Sales.View", "Inventory.View"]), ApiHost.Json);
        Check(created, "role");
        var roleId = (await JsonAsync(created)).GetProperty("id").GetGuid();
        var user = await r.CreateAsync("dp", roleId);
        Task SetRole(params string[] codes) => w.Admin.PutAsJsonAsync($"/api/v1/roles/{roleId}", new UpdateRoleRequest(name, null, codes), ApiHost.Json).ContinueWith(t => Check(t.Result, "update role"));

        Check(await Put(user.Client, null, ("stock-value", "M"), ("today-sales", "S"), ("recent-sales", "M")), "save");

        await SetRole("Sales.View");
        Assert.Equal(["today-sales", "recent-sales"], Keys(await GetLayoutAsync(w, user.Client)));
        Assert.Equal(HttpStatusCode.Forbidden, (await user.Client.GetAsync(Widgets + "stock-value")).StatusCode);
        Check(await Put(user.Client, null, ("recent-sales", "M"), ("today-sales", "S")), "save while hidden");
        Assert.Contains("stock-value", await ScalarAsync<string>(w.Host.Database, $"""SELECT "LayoutJson"::text FROM "UserDashboardLayouts" WHERE "UserId" = '{user.Id}'"""));

        await SetRole("Sales.View", "Inventory.View");
        var back = await GetLayoutAsync(w, user.Client);
        Assert.Equal(["stock-value", "recent-sales", "today-sales"], Keys(back));
        Assert.Equal("M", back.GetProperty("widgets")[0].GetProperty("size").GetString());
    }

    [Fact]
    public async Task Layout_SwitchingTheActiveBranch_KeepsTheLayout_AndTheWidgetsFollowTheBranch_AC14()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (a, _) = await w.NewBranchAsync(); var (b, _) = await w.NewBranchAsync();
        Check(await w.SaleAsync(a), "sale at a");
        var user = await r.CreateAsync("db", r.StaffRoleId, CompanyAccessScope.AssignedBranches, [a, b], primary: a);

        Check(await Put(user.Client, a, ("recent-sales", "L"), ("today-sales", "M")), "save at a");

        Assert.Equal(["recent-sales", "today-sales"], Keys(await GetLayoutAsync(w, user.Client, b)));
        Assert.Equal(1, (await WidgetAsync(w, "today-sales", a, client: user.Client)).GetProperty("transactionCount").GetInt32());
        Assert.Equal(0, (await WidgetAsync(w, "today-sales", b, client: user.Client)).GetProperty("transactionCount").GetInt32());
    }

    [Fact]
    public async Task Layout_FreshUser_GetsTheSystemDefaultWithoutCreatingARow_AC26()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var full = await r.CreateAsync("df");
        var salesOnly = await w.Host.LimitedClientAsync(w.Admin, "Sales.View");

        var layout = await GetLayoutAsync(w, full.Client);
        Assert.True(layout.GetProperty("isDefault").GetBoolean());
        Assert.Equal(["pending-actions", "today-sales", "today-purchases", "stock-value", "customer-due", "low-stock", "recent-sales", "recent-purchases"], Keys(layout));
        Assert.Equal(["pending-actions", "today-sales", "customer-due", "recent-sales"], Keys(await GetLayoutAsync(w, salesOnly)));
        Assert.Equal(0L, await ScalarAsync<long>(w.Host.Database, $"""SELECT COUNT(*) FROM "UserDashboardLayouts" WHERE "UserId" = '{full.Id}'"""));
    }

    // ---- AC-13: one user in two companies --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Layout_OneUserInTwoCompanies_HasASeparateLayoutPerCompany_AC13()
    {
        await using var host = await ApiHost.StartAsync(postgres);
        var companyB = Guid.NewGuid();
        Guid adminId;
        await using (var db = host.Database.CreateDbContext())
        {
            adminId = await db.Users.Where(u => u.Email == ApiHost.AdminEmail).Select(u => u.Id).SingleAsync();
            db.Companies.Add(new Company { Id = companyB, Code = "C" + companyB.ToString("N")[^4..], Name = "Company B", IsActive = true });
            await db.SaveChangesAsync();
            db.UserCompanyMemberships.Add(new UserCompanyMembership { Id = Guid.NewGuid(), UserId = adminId, CompanyId = companyB, Status = MembershipStatus.Active });
            await db.SaveChangesAsync();
        }
        await using (var db = host.Database.CreateDbContext(companyB))
        {
            var membership = await db.UserCompanyMemberships.SingleAsync(m => m.UserId == adminId && m.CompanyId == companyB);
            var role = RbacSeed.AddAdministratorRole(db);
            RbacSeed.Assign(db, membership, role.Id);
            await db.SaveChangesAsync();
        }

        var inA = await host.LoginAsync();
        using var clientA = host.NewClient(inA.AccessToken);
        Check(await Put(clientA, null, ("recent-sales", "L")), "save in A");

        var switchB = await clientA.PostAsJsonAsync("/api/v1/auth/switch-company", new SwitchCompanyRequest(companyB, inA.RefreshToken), ApiHost.Json);
        Check(switchB, "switch to B");
        var inB = (await switchB.Content.ReadFromJsonAsync<AuthResponse>(ApiHost.Json))!;
        using var clientB = host.NewClient(inB.AccessToken);
        var layoutB = await JsonAsync(await clientB.GetAsync(Layout));
        Assert.True(layoutB.GetProperty("isDefault").GetBoolean());                 // B shows the default, not A's layout
        Check(await Put(clientB, null, ("customer-due", "S")), "save in B");

        var switchA = await clientB.PostAsJsonAsync("/api/v1/auth/switch-company", new SwitchCompanyRequest(Guid.Parse(inA.User.CompanyId.ToString()), inB.RefreshToken), ApiHost.Json);
        Check(switchA, "switch back to A");
        using var againA = host.NewClient((await switchA.Content.ReadFromJsonAsync<AuthResponse>(ApiHost.Json))!.AccessToken);
        Assert.Equal(["recent-sales"], Keys(await JsonAsync(await againA.GetAsync(Layout))));
        Assert.Equal(["customer-due"], Keys(await JsonAsync(await clientB.GetAsync(Layout))));
    }
}
