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

namespace Sellora.IntegrationTests.Api;

/// <summary>
/// R3b (price levels, branch prices, per-branch reorder level) over real HTTP on Postgres: the level-first resolution at a branch (all four steps and the MRP fallback), the
/// cheaper-level refusal, company price access (DQ1), branch scoping of prices and reorder levels (400 branchId / 403), clearing rules, audit rows (parsed, never matched as text:
/// the audit columns are jsonb), the per-branch low-stock list on the dashboard and stock overview, the price-level list and the customer default level.
/// Every test makes its own product and customers (unique names), so the shared world's other documents never leak into an assertion.
/// </summary>
[Collection(PostgresCollection.Name)]
public class PriceLevelsApiTests(PostgresFixture postgres)
{
    private sealed record LvProduct(Guid Id, Guid UnitId, string Name, string Sku, Guid? BoxUnitId = null);

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>A fresh base-unit-only product (tax 0%, tax-exclusive prices) with the given company Retail price (null = none) and product reorder level.</summary>
    private static async Task<LvProduct> NewProductAsync(BranchApiWorld w, decimal? retail = 100m, decimal reorder = 0m, bool withBox = false)
    {
        var tag = Tag();
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST 0% " + tag, RatePercent = 0m };
        var profile = await TaxFixtures.UseAsProfileAsync(db, tax, companyDefault: false);
        var baseUnitId = await db.ProductUnits.Where(p => p.ProductId == w.ProductId && p.IsBaseUnit).Select(p => p.UnitId).SingleAsync();
        var name = "Level Pen " + tag;
        var created = await new ProductService(db).CreateProductAsync(new UpsertProductInput("LV-" + tag, name, null, null, baseUnitId, reorder,
            withBox
                ? [new ProductUnitInputItem(null, baseUnitId, null, 1m, null, null, true, true, false, false, true),
                   new ProductUnitInputItem(null, await db.Units.Where(u => u.MeasurementCategory == MeasurementCategory.Packaging && u.IsActive).OrderBy(u => u.ShortCode).Select(u => u.Id).FirstAsync(), baseUnitId, 10m, null, null, true, true, false, false, true)]
                : [new ProductUnitInputItem(null, baseUnitId, null, 1m, null, null, true, true, false, false, true)], SalesTaxProfileId: profile.Id));
        var unitId = await db.ProductUnits.Where(p => p.ProductId == created.Id && p.IsBaseUnit).Select(p => p.Id).SingleAsync();
        var boxId = withBox ? await db.ProductUnits.Where(p => p.ProductId == created.Id && !p.IsBaseUnit).Select(p => (Guid?)p.Id).SingleAsync() : null;
        var product = new LvProduct(created.Id, unitId, name, "LV-" + tag, boxId);
        if (retail is { } price) Check(await SetPriceAsync(w, product, price), "set the company Retail price");
        return product;
    }

    private static Task<HttpResponseMessage> SetPriceAsync(BranchApiWorld w, LvProduct p, decimal price, PriceLevel level = PriceLevel.Retail, Guid? branch = null, HttpClient? client = null) =>
        (client ?? w.Admin).PutAsJsonAsync($"/api/v1/pricing/{p.UnitId}", new SetPriceRequest(price, level, branch), ApiHost.Json);

    private static Task<HttpResponseMessage> ClearPriceAsync(BranchApiWorld w, LvProduct p, PriceLevel level, Guid? branch = null, HttpClient? client = null) =>
        (client ?? w.Admin).DeleteAsync($"/api/v1/pricing/{p.UnitId}?level={level}" + (branch is { } b ? $"&branchId={b}" : ""));

    private static async Task StockAsync(BranchApiWorld w, LvProduct p, Guid branch, decimal qty)
    {
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        await StockSeed.AddAsync(db, await StockSeed.StoreOfAsync(db, branch), p.Id, qty, 5m, w.AdminId);
    }

    private static async Task<decimal> OnHandAsync(BranchApiWorld w, LvProduct p)
    {
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        return await db.StockItems.AsNoTracking().Where(s => s.ProductId == p.Id).SumAsync(s => s.QuantityOnHand);
    }

    private static async Task<Guid> CustomerAsync(BranchApiWorld w, PriceLevel? level)
    {
        var response = await w.Admin.PostAsJsonAsync("/api/v1/customers", new UpsertCustomerRequest("Level Trade " + Tag(), null, null, DefaultPriceLevel: level), ApiHost.Json);
        Check(response, "create a customer");
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> SellAsync(BranchApiWorld w, LvProduct p, Guid customer, decimal price, PriceLevel? level = null, Guid? branch = null, HttpClient? client = null,
        decimal qty = 1m, bool overridePrice = false) =>
        w.SendAsync(HttpMethod.Post, "/api/v1/sales", new CreateSaleRequest(customer, Today, PaymentMethod.Cash, 0m,
            [new CreateSaleLineRequest(p.Id, p.UnitId, qty, price, 0m, overridePrice)], PriceLevel: level), branch, client);

    private static async Task<JsonElement> CatalogUnitAsync(BranchApiWorld w, LvProduct p, PriceLevel level, Guid? branch, HttpClient? client = null)
    {
        var response = await w.SendAsync(HttpMethod.Get, $"/api/v1/sales/catalog?search={p.Sku}&priceLevel={level}", null, branch, client);
        Check(response, "catalog");
        var product = (await JsonAsync(response)).EnumerateArray().Single(x => x.GetProperty("productId").GetGuid() == p.Id);
        return product.GetProperty("units").EnumerateArray().Single(u => u.GetProperty("productUnitId").GetGuid() == p.UnitId);
    }

    private static (decimal? Price, string? LevelUsed, string? Scope) Resolved(JsonElement unit) =>
        (unit.GetProperty("currentPrice").ValueKind == JsonValueKind.Null ? null : unit.GetProperty("currentPrice").GetDecimal(),
         unit.GetProperty("priceLevelUsed").GetString(), unit.GetProperty("priceScope").GetString());

    private static JsonElement Field(string? json, string name) =>
        JsonDocument.Parse(json ?? throw new Xunit.Sdk.XunitException("Audit JSON is missing.")).RootElement.GetProperty(name).Clone();

    // ---- scoped users (branch roles) ------------------------------------------------------------------------------------------

    private sealed record Member(Guid Id, HttpClient Client);

    /// <summary>
    /// A user whose access is limited to <paramref name="accessible"/> (AssignedBranches) and who holds <paramref name="codes"/> through a company role. Inventory.Price and Inventory.Edit
    /// are company-only codes (a branch role cannot hold them), so this is how a "branch-scoped pricing user" exists at all.
    /// </summary>
    private static async Task<Member> BranchUserAsync(BranchApiWorld w, Guid[] accessible, params string[] codes)
    {
        const string pw = "Passw0rd!99";
        var role = await w.Admin.PostAsJsonAsync("/api/v1/roles", new CreateRoleRequest("Lv " + Tag(), null, codes, null, null), ApiHost.Json);
        Check(role, "create a company role");
        var username = "lv" + Tag();
        var created = await w.Admin.PostAsJsonAsync("/api/v1/users", new CreateUserRequest("Lv", "User", username, username + "@selloramart.in", null, pw, pw,
            (await JsonAsync(role)).GetProperty("id").GetGuid(), CompanyAccessScope.AssignedBranches, accessible, accessible[0]), ApiHost.Json);
        Check(created, "create a branch user");
        return new Member((await JsonAsync(created)).GetProperty("id").GetGuid(), w.Host.NewClient((await w.Host.LoginAsync(username, pw)).AccessToken));
    }

    private static async Task AssertFieldAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(field.ToLowerInvariant(), await ErrorFieldsAsync(response));
    }

    // ---- resolution (AC-2..AC-7, AC-24) ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Catalog_AtABranch_ResolvesBranchLevel_CompanyLevel_BranchRetail_CompanyRetail_InThatOrder()
    {
        var w = await GetAsync(postgres);
        var (b1, _) = await w.NewBranchAsync();
        var (b2, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w, retail: 100m);

        // Step 4: only the company Retail price exists; a Wholesale bill falls back to it and records the level actually used.
        Assert.Equal((100m, "Retail", "Company"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Wholesale, b1)));

        // Step 3: a branch Retail price beats the company Retail price (AC-3), only at that branch (the company price stays at the other).
        Check(await SetPriceAsync(w, p, 105m, PriceLevel.Retail, b1), "branch retail");
        Assert.Equal((105m, "Retail", "Branch"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Wholesale, b1)));
        Assert.Equal((105m, "Retail", "Branch"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Retail, b1)));
        Assert.Equal((100m, "Retail", "Company"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Retail, b2)));

        // Step 2: a company Wholesale price beats a branch Retail price (the level comes first, OQ2) (AC-2).
        Check(await SetPriceAsync(w, p, 90m, PriceLevel.Wholesale), "company wholesale");
        Assert.Equal((90m, "Wholesale", "Company"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Wholesale, b1)));
        Assert.Equal((105m, "Retail", "Branch"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Retail, b1)));

        // Step 1: a branch Wholesale price beats everything at that branch (AC-4); the other branch still gets the company price.
        Check(await SetPriceAsync(w, p, 88m, PriceLevel.Wholesale, b1), "branch wholesale");
        Assert.Equal((88m, "Wholesale", "Branch"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Wholesale, b1)));
        Assert.Equal((90m, "Wholesale", "Company"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Wholesale, b2)));

        // Special has nothing of its own: it falls through to this branch's Retail price.
        Assert.Equal((105m, "Retail", "Branch"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Special, b1)));

        // The same answer for every level in one catalog read, so the POS can switch the bill level without reloading.
        var levelPrices = (await CatalogUnitAsync(w, p, PriceLevel.Retail, b1)).GetProperty("levelPrices").EnumerateArray()
            .ToDictionary(x => x.GetProperty("level").GetString()!, x => (x.GetProperty("price").GetDecimal(), x.GetProperty("levelUsed").GetString(), x.GetProperty("scope").GetString()));
        Assert.Equal((88m, "Wholesale", "Branch"), levelPrices["Wholesale"]);
        Assert.Equal((105m, "Retail", "Branch"), levelPrices["Retail"]);
        Assert.Equal((105m, "Retail", "Branch"), levelPrices["Special"]);

        // AC-5: the branch prices removed -> the company prices again; AC-16: the company rows were never touched.
        Check(await ClearPriceAsync(w, p, PriceLevel.Wholesale, b1), "clear branch wholesale");
        Check(await ClearPriceAsync(w, p, PriceLevel.Retail, b1), "clear branch retail");
        Assert.Equal((90m, "Wholesale", "Company"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Wholesale, b1)));
        Assert.Equal((100m, "Retail", "Company"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Retail, b1)));
    }

    [Fact]
    public async Task Catalog_NoListPriceAtAnyLevel_FallsBackToTheMrpSuggestion_WithNoLevelOnTheLine()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w, retail: null);
        Check(await w.SendAsync(HttpMethod.Post, "/api/v1/purchases", new CreatePurchaseRequest(w.SupplierId, Today, null, null, PaymentMethod.Cash, 0m,
            [new CreatePurchaseLineRequest(p.Id, p.UnitId, 5m, 5m, 0, 0, null, 50m)], null)), "stock with an MRP");
        var customer = await CustomerAsync(w, PriceLevel.Wholesale);

        var unit = await CatalogUnitAsync(w, p, PriceLevel.Wholesale, null);
        Assert.Equal((null, null, null), Resolved(unit));
        Assert.Equal(50m, unit.GetProperty("suggestedPrice").GetDecimal());

        var response = await SellAsync(w, p, customer, 50m);
        Check(response, "MRP-suggested sale");
        var line = (await JsonAsync(response)).GetProperty("lines").EnumerateArray().Single();
        Assert.Equal("Mrp", line.GetProperty("priceSource").GetString());
        Assert.Equal(JsonValueKind.Null, line.GetProperty("priceLevel").ValueKind);
        Assert.Equal(JsonValueKind.Null, line.GetProperty("priceScope").ValueKind);
    }

    [Fact]
    public async Task CreateSale_AtABranchWithABranchWholesalePrice_SnapshotsLevelAndScope_AndStockMovesLikeAnyOtherPrice()
    {
        var w = await GetAsync(postgres);
        var (b1, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w, retail: 100m);
        await StockAsync(w, p, b1, 10m);
        Check(await SetPriceAsync(w, p, 90m, PriceLevel.Wholesale), "company wholesale");
        Check(await SetPriceAsync(w, p, 88m, PriceLevel.Wholesale, b1), "branch wholesale");
        var trade = await CustomerAsync(w, PriceLevel.Wholesale);

        var stale = await SellAsync(w, p, trade, 90m, branch: b1);   // a catalog loaded before the branch price was set
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
        Assert.Contains("lines[0].unitprice", await ErrorFieldsAsync(stale));
        Assert.Equal(10m, await OnHandAsync(w, p));                  // AC-11: nothing moved

        var response = await SellAsync(w, p, trade, 88m, branch: b1, qty: 2m);
        Check(response, "sale at the branch wholesale price");
        var sale = await JsonAsync(response);
        var line = sale.GetProperty("lines").EnumerateArray().Single();
        Assert.Equal(("Wholesale", "Branch", "List", 88m), (line.GetProperty("priceLevel").GetString(), line.GetProperty("priceScope").GetString(),
            line.GetProperty("priceSource").GetString(), line.GetProperty("listUnitPrice").GetDecimal()));
        Assert.Equal("Wholesale", sale.GetProperty("priceLevel").GetString());
        Assert.Equal(8m, await OnHandAsync(w, p));                   // AC-24: base quantity only, whatever the price source

        // AC-12: later price and level changes leave the saved invoice and its snapshot alone.
        Check(await SetPriceAsync(w, p, 70m, PriceLevel.Wholesale, b1), "later price change");
        Check(await w.Admin.PutAsJsonAsync($"/api/v1/customers/{trade}", new UpsertCustomerRequest("Level Trade renamed " + Tag(), null, null, DefaultPriceLevel: PriceLevel.Special), ApiHost.Json), "later level change");
        var again = await JsonAsync(await w.SendAsync(HttpMethod.Get, "/api/v1/sales/" + sale.GetProperty("id").GetGuid(), null, b1));
        var kept = again.GetProperty("lines").EnumerateArray().Single();
        Assert.Equal(("Wholesale", "Branch", 88m), (kept.GetProperty("priceLevel").GetString(), kept.GetProperty("priceScope").GetString(), kept.GetProperty("unitPrice").GetDecimal()));
        Assert.Equal("Wholesale", again.GetProperty("priceLevel").GetString());
    }

    // ---- cheaper level (AC-22, DQ2) ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateSale_ACheaperLevelThanTheCustomerDefault_NeedsSalesPriceOverride()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w, retail: 100m);
        await StockAsync(w, p, w.MainId, 10m);
        Check(await SetPriceAsync(w, p, 90m, PriceLevel.Wholesale), "company wholesale");
        var retailCustomer = await CustomerAsync(w, null);
        var cashier = await w.Host.LimitedClientAsync(w.Admin, "Sales.View", "Sales.Create", "Inventory.View", "Customers.View");

        var refused = await SellAsync(w, p, retailCustomer, 90m, PriceLevel.Wholesale, client: cashier);

        await AssertFieldAsync(refused, "priceLevel");
        Assert.Contains("You are not allowed to bill", await refused.Content.ReadAsStringAsync());
        Assert.Equal(10m, await OnHandAsync(w, p));

        Check(await SellAsync(w, p, retailCustomer, 90m, PriceLevel.Wholesale), "the administrator holds Sales.PriceOverride");
        Assert.Equal(9m, await OnHandAsync(w, p));

        // A level that is not cheaper for any line needs no permission, and the customer's own default never does.
        Check(await SellAsync(w, p, retailCustomer, 100m, PriceLevel.Special, client: cashier), "Special has no price: Retail applies, not cheaper");
        Check(await SellAsync(w, p, retailCustomer, 100m, client: cashier), "the default level");
    }

    // ---- company prices, branch prices and scope (DQ1, AC-14, AC-15) ----------------------------------------------------------

    /// <summary>
    /// R3b-DQ1: "A branch-scoped pricing user edits only their branches' prices"; company prices (no branchId) are not theirs to change. Inventory.Price is a company-only code, so a user
    /// limited to some branches can only hold it through a company role: the controller's company-level check (<c>HasCompanyLevel</c>) is then true for them.
    /// </summary>
    [Fact]
    public async Task SetPrice_AUserLimitedToSomeBranches_CannotSetOrClearCompanyPrices_DQ1()
    {
        var w = await GetAsync(postgres);
        var (b1, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w, retail: 100m);
        Check(await SetPriceAsync(w, p, 90m, PriceLevel.Wholesale), "company wholesale");
        var user = await BranchUserAsync(w, [b1], "Inventory.View", "Inventory.Price");

        Assert.Equal(HttpStatusCode.Forbidden, (await SetPriceAsync(w, p, 99m, PriceLevel.Retail, null, user.Client)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SetPriceAsync(w, p, 80m, PriceLevel.Wholesale, null, user.Client)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ClearPriceAsync(w, p, PriceLevel.Wholesale, null, user.Client)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SetPriceAsync(w, p, 105m, PriceLevel.Retail, b1, user.Client)).StatusCode);   // their own branch is fine
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        Assert.Equal([100m, 90m], await db.SellingPrices.AsNoTracking().Where(s => s.ProductUnitId == p.UnitId && s.BranchId == null && s.EffectiveTo == null).OrderByDescending(s => s.Price).Select(s => s.Price).ToArrayAsync());
    }

    [Fact]
    public async Task SetPrice_TheSamePriceTwice_AtCompanyAndBranchScope_ClosesTheOpenRowBeforeInsertingTheNext()
    {
        var w = await GetAsync(postgres);
        var (b1, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w, retail: 100m);

        foreach (var price in new[] { 110m, 120m })
        {
            Check(await SetPriceAsync(w, p, price, PriceLevel.Retail), "company retail");
            Check(await SetPriceAsync(w, p, price + 1m, PriceLevel.Retail, b1), "branch retail");
        }

        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var rows = await db.SellingPrices.AsNoTracking().Where(s => s.ProductUnitId == p.UnitId && s.PriceLevel == PriceLevel.Retail).ToListAsync();
        Assert.Equal([120m], rows.Where(s => s.BranchId == null && s.EffectiveTo == null).Select(s => s.Price));
        Assert.Equal([121m], rows.Where(s => s.BranchId == b1 && s.EffectiveTo == null).Select(s => s.Price));
        Assert.Equal(3, rows.Count(s => s.BranchId == null));   // 100, 110, 120
        Assert.Equal(2, rows.Count(s => s.BranchId == b1));
    }

    [Fact]
    public async Task SetPrice_ABranchPrice_IsAuditedWithBeforeAndAfter_AndNeverTouchesTheCompanyPrice()
    {
        var w = await GetAsync(postgres);
        var (b1, _) = await w.NewBranchAsync();
        var (b2, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w, retail: 100m);
        var user = await BranchUserAsync(w, [b1, b2], "Inventory.View", "Inventory.Price");

        Assert.Equal(HttpStatusCode.NoContent, (await SetPriceAsync(w, p, 105m, PriceLevel.Retail, b1, user.Client)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SetPriceAsync(w, p, 107m, PriceLevel.Retail, b1, user.Client)).StatusCode);
        Assert.Equal((107m, "Retail", "Branch"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Retail, b1)));
        Assert.Equal((100m, "Retail", "Company"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Retail, b2)));   // AC-16
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var audits = await db.AuditEvents.AsNoTracking().Where(a => a.Action == PriceAuditActions.Changed && a.TargetId == p.Id && a.ActorUserId == user.Id).OrderBy(a => a.OccurredAt).ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.Null(audits[0].Before);
        Assert.Equal(107m, Field(audits[1].After, "price").GetDecimal());
        Assert.Equal(105m, Field(audits[1].Before, "price").GetDecimal());
        Assert.Equal(b1, Field(audits[1].After, "branchId").GetGuid());
        Assert.Equal("Retail", Field(audits[1].After, "level").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await ClearPriceAsync(w, p, PriceLevel.Retail, b1, user.Client)).StatusCode);
        var cleared = await db.AuditEvents.AsNoTracking().SingleAsync(a => a.Action == PriceAuditActions.Cleared && a.TargetId == p.Id && a.ActorUserId == user.Id);
        Assert.Equal(107m, Field(cleared.Before, "price").GetDecimal());
        Assert.Equal((100m, "Retail", "Company"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Retail, b1)));
        Assert.Equal(100m, (await db.SellingPrices.AsNoTracking().SingleAsync(s => s.ProductUnitId == p.UnitId && s.BranchId == null && s.EffectiveTo == null)).Price);
    }

    [Fact]
    public async Task SetPrice_ABranchTheUserCannotUse_Is400OnBranchId_ForPutDeleteAndHistory()
    {
        var w = await GetAsync(postgres);
        var (b1, _) = await w.NewBranchAsync();
        var (b2, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w, retail: 100m);
        var user = await BranchUserAsync(w, [b1], "Inventory.View", "Inventory.Price");

        await AssertFieldAsync(await SetPriceAsync(w, p, 99m, PriceLevel.Retail, b2, user.Client), "branchId");
        await AssertFieldAsync(await ClearPriceAsync(w, p, PriceLevel.Retail, b2, user.Client), "branchId");
        await AssertFieldAsync(await SetPriceAsync(w, p, 99m, PriceLevel.Retail, Guid.NewGuid()), "branchId");   // unknown: the same answer for the administrator
        Assert.Equal(HttpStatusCode.NoContent, (await SetPriceAsync(w, p, 99m, PriceLevel.Retail, b1, user.Client)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync($"/api/v1/pricing/{p.UnitId}/history?branchId={b1}")).StatusCode);
        await AssertFieldAsync(await user.Client.GetAsync($"/api/v1/pricing/{p.UnitId}/history?branchId={b2}"), "branchId");
        await AssertFieldAsync(await user.Client.GetAsync($"/api/v1/pricing?search={p.Sku}&branchId={b2}"), "branchId");

        // A deactivated branch is refused for writes.
        var (closed, _) = await w.NewBranchAsync();
        await TestData.CompanyMigrations.ExecuteAsync(w.Host.Database, $"""UPDATE "Branches" SET "IsActive" = false WHERE "Id" = '{closed}'""");
        await AssertFieldAsync(await SetPriceAsync(w, p, 99m, PriceLevel.Retail, closed), "branchId");
    }

    [Fact]
    public async Task ClearPrice_CompanyRetailIsRefusedOnLevel_OthersCloseAndAreIdempotent()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w, retail: 100m);
        Check(await SetPriceAsync(w, p, 90m, PriceLevel.Wholesale), "company wholesale");

        var refused = await ClearPriceAsync(w, p, PriceLevel.Retail);
        await AssertFieldAsync(refused, "level");
        Assert.Contains("The company Retail price cannot be removed.", await refused.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await ClearPriceAsync(w, p, PriceLevel.Wholesale)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ClearPriceAsync(w, p, PriceLevel.Wholesale)).StatusCode);   // nothing open: still 204
        Assert.Equal(HttpStatusCode.NoContent, (await ClearPriceAsync(w, p, PriceLevel.Special)).StatusCode);
        await AssertFieldAsync(await w.Admin.DeleteAsync($"/api/v1/pricing/{p.UnitId}"), "level");
        Assert.Equal((100m, "Retail", "Company"), Resolved(await CatalogUnitAsync(w, p, PriceLevel.Wholesale, null)));
    }

    [Fact]
    public async Task PricingGrid_AtABranch_ShowsTheOwnRowTheCompanyRowAndWhatTheTillCharges_AndHistoryCarriesLevelAndBranch()
    {
        var w = await GetAsync(postgres);
        var (b1, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w, retail: 100m);
        Check(await SetPriceAsync(w, p, 90m, PriceLevel.Wholesale), "company wholesale");
        Check(await SetPriceAsync(w, p, 105m, PriceLevel.Retail, b1), "branch retail");
        Check(await SetPriceAsync(w, p, 110m, PriceLevel.Retail), "company retail changes");

        var rows = await JsonAsync(await w.Admin.GetAsync($"/api/v1/pricing?search={p.Sku}&level=Wholesale&branchId={b1}"));
        var row = rows.EnumerateArray().Single(r => r.GetProperty("productUnitId").GetGuid() == p.UnitId);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("currentPrice").ValueKind);           // this branch has no Wholesale row of its own
        Assert.Equal(90m, row.GetProperty("companyPrice").GetDecimal());
        Assert.Equal((90m, "Wholesale", "Company"), (row.GetProperty("effectivePrice").GetDecimal(), row.GetProperty("effectiveLevel").GetString(), row.GetProperty("effectiveScope").GetString()));
        var retail = (await JsonAsync(await w.Admin.GetAsync($"/api/v1/pricing?search={p.Sku}&level=Retail&branchId={b1}"))).EnumerateArray().Single(r => r.GetProperty("productUnitId").GetGuid() == p.UnitId);
        Assert.Equal((105m, 110m, 105m, "Branch"), (retail.GetProperty("currentPrice").GetDecimal(), retail.GetProperty("companyPrice").GetDecimal(),
            retail.GetProperty("effectivePrice").GetDecimal(), retail.GetProperty("effectiveScope").GetString()));

        var all = (await JsonAsync(await w.Admin.GetAsync($"/api/v1/pricing/{p.UnitId}/history?all=true"))).EnumerateArray().ToList();
        Assert.Equal(4, all.Count);   // company Retail x2 (one closed), company Wholesale, branch Retail
        Assert.Single(all, h => h.GetProperty("branchId").ValueKind != JsonValueKind.Null && h.GetProperty("branchId").GetGuid() == b1 && h.GetProperty("level").GetString() == "Retail");
        Assert.All(all, h => Assert.False(string.IsNullOrWhiteSpace(h.GetProperty("createdByName").GetString())));
        var companyRetail = (await JsonAsync(await w.Admin.GetAsync($"/api/v1/pricing/{p.UnitId}/history?level=Retail"))).EnumerateArray().ToList();
        Assert.Equal([110m, 100m], companyRetail.Select(h => h.GetProperty("price").GetDecimal()).ToArray());

        await AssertFieldAsync(await w.Admin.GetAsync($"/api/v1/pricing?search={p.Sku}&level=Bogus"), "level");
    }

    [Fact]
    public async Task SetPrice_AboveTheMrp_SucceedsAndTheGridWarns_AC21()
    {
        var w = await GetAsync(postgres);
        var (b1, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w, retail: 40m);
        await TestData.CompanyMigrations.ExecuteAsync(w.Host.Database, $"""UPDATE "ProductUnits" SET "Mrp" = 50 WHERE "Id" = '{p.UnitId}'""");

        Check(await SetPriceAsync(w, p, 60m, PriceLevel.Wholesale), "a level price above the MRP is saved");
        Check(await SetPriceAsync(w, p, 55m, PriceLevel.Retail, b1), "a branch price above the MRP is saved");

        async Task<bool> AboveMrpAsync(PriceLevel level, Guid? branch) =>
            (await JsonAsync(await w.Admin.GetAsync($"/api/v1/pricing?search={p.Sku}&level={level}" + (branch is { } b ? $"&branchId={b}" : ""))))
                .EnumerateArray().Single(r => r.GetProperty("productUnitId").GetGuid() == p.UnitId).GetProperty("aboveMrp").GetBoolean();
        Assert.False(await AboveMrpAsync(PriceLevel.Retail, null));       // 40 <= 50
        Assert.True(await AboveMrpAsync(PriceLevel.Wholesale, null));     // 60 > 50
        Assert.True(await AboveMrpAsync(PriceLevel.Retail, b1));          // evaluated on the effective branch price 55
    }

    [Fact]
    public async Task Catalog_ADeactivatedProductUnit_IsNotSellableAndShowsNoPrices_AC23()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w, retail: 100m, withBox: true);
        var box = p.BoxUnitId!.Value;
        Check(await w.Admin.PutAsJsonAsync($"/api/v1/pricing/{box}", new SetPriceRequest(950m), ApiHost.Json), "box retail");
        Check(await w.Admin.PutAsJsonAsync($"/api/v1/pricing/{box}", new SetPriceRequest(900m, PriceLevel.Wholesale), ApiHost.Json), "box wholesale");

        async Task<List<JsonElement>> UnitsAsync() =>
            (await JsonAsync(await w.SendAsync(HttpMethod.Get, $"/api/v1/sales/catalog?search={p.Sku}&priceLevel=Wholesale"))).EnumerateArray()
                .Where(x => x.GetProperty("productId").GetGuid() == p.Id).SelectMany(x => x.GetProperty("units").EnumerateArray()).ToList();
        var before = await UnitsAsync();
        Assert.Contains(before, u => u.GetProperty("productUnitId").GetGuid() == box && u.GetProperty("currentPrice").GetDecimal() == 900m);

        await TestData.CompanyMigrations.ExecuteAsync(w.Host.Database, $"""UPDATE "ProductUnits" SET "IsActive" = false WHERE "Id" = '{box}'""");

        var after = await UnitsAsync();
        Assert.DoesNotContain(after, u => u.GetProperty("productUnitId").GetGuid() == box);
        Assert.Contains(after, u => u.GetProperty("productUnitId").GetGuid() == p.UnitId);   // the base unit is still sold
        var sale = await w.SendAsync(HttpMethod.Post, "/api/v1/sales", new CreateSaleRequest(await CustomerAsync(w, null), Today, PaymentMethod.Cash, 0m,
            [new CreateSaleLineRequest(p.Id, box, 1m, 950m, 0m)]));
        Assert.Equal(HttpStatusCode.BadRequest, sale.StatusCode);
    }

    // ---- price levels and customers (AC-1) -------------------------------------------------------------------------------------

    [Fact]
    public async Task PriceLevels_AnySignedInUserReadsTheThreeSeededLabelsInOrder()
    {
        var w = await GetAsync(postgres);
        var nobody = await w.Host.LimitedClientAsync(w.Admin, "Sales.View");

        foreach (var client in new[] { w.Admin, nobody })
        {
            var levels = (await JsonAsync(await client.GetAsync("/api/v1/price-levels"))).EnumerateArray().ToList();
            Assert.Equal(["Retail", "Wholesale", "Special"], levels.Select(l => l.GetProperty("code").GetString()).ToArray());
            Assert.Equal([1, 2, 3], levels.Select(l => l.GetProperty("sortOrder").GetInt32()).ToArray());
            Assert.All(levels, l => Assert.False(string.IsNullOrWhiteSpace(l.GetProperty("name").GetString())));
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.Host.NewClient().GetAsync("/api/v1/price-levels")).StatusCode);
    }

    [Fact]
    public async Task Customer_DefaultLevelIsRetail_CanBeChanged_AndTheWalkInCustomerStaysRetail()
    {
        var w = await GetAsync(postgres);
        var id = await CustomerAsync(w, null);
        Assert.Equal("Retail", (await JsonAsync(await w.Admin.GetAsync($"/api/v1/customers/{id}"))).GetProperty("defaultPriceLevel").GetString());

        Check(await w.Admin.PutAsJsonAsync($"/api/v1/customers/{id}", new UpsertCustomerRequest("Level Trade " + Tag(), null, null, DefaultPriceLevel: PriceLevel.Wholesale), ApiHost.Json), "set Wholesale");
        Assert.Equal("Wholesale", (await JsonAsync(await w.Admin.GetAsync($"/api/v1/customers/{id}"))).GetProperty("defaultPriceLevel").GetString());

        Check(await w.Admin.PutAsJsonAsync($"/api/v1/customers/{id}", new UpsertCustomerRequest("Level Trade " + Tag(), null, null), ApiHost.Json), "a PUT without a level changes nothing");
        Assert.Equal("Wholesale", (await JsonAsync(await w.Admin.GetAsync($"/api/v1/customers/{id}"))).GetProperty("defaultPriceLevel").GetString());

        var walkIn = (await QueryWalkInAsync(w));
        var refused = await w.Admin.PutAsJsonAsync($"/api/v1/customers/{walkIn}", new UpsertCustomerRequest("Walk-in Customer", null, null, DefaultPriceLevel: PriceLevel.Wholesale), ApiHost.Json);
        await AssertFieldAsync(refused, "defaultPriceLevel");
        Assert.Contains("The walk-in customer always uses Retail prices.", await refused.Content.ReadAsStringAsync());
        Assert.Equal("Retail", await TestData.CompanyMigrations.ScalarAsync<string>(w.Host.Database, $"""SELECT "DefaultPriceLevel" FROM "Customers" WHERE "Id" = '{walkIn}'"""));
    }

    private static async Task<Guid> QueryWalkInAsync(BranchApiWorld w) =>
        (await TestData.CompanyMigrations.QueryAsync(w.Host.Database, """SELECT "Id" FROM "Customers" WHERE "IsWalkIn" LIMIT 1""", r => r.GetGuid(0))).Single();

    // ---- per-branch reorder level (AC-17..AC-19) -------------------------------------------------------------------------------

    [Fact]
    public async Task BranchSettings_PutIsScopedValidatedAndAudited_AndGetShowsTheEffectiveLevel()
    {
        var w = await GetAsync(postgres);
        var (b1, _) = await w.NewBranchAsync();
        var (b2, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w, reorder: 10m);
        var editor = await BranchUserAsync(w, [b1, b2], "Inventory.View", "Inventory.Edit");
        var url = (Guid branch) => $"/api/v1/products/{p.Id}/branch-settings/{branch}";
        static Task<HttpResponseMessage> Put(HttpClient c, string u, decimal? level) => c.PutAsJsonAsync(u, new SetProductBranchSettingRequest(level), ApiHost.Json);

        Assert.Equal(HttpStatusCode.NoContent, (await Put(editor.Client, url(b1), 20m)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Put(editor.Client, url(b1), 0m)).StatusCode);          // explicit 0: no alert
        Assert.Equal(HttpStatusCode.NoContent, (await Put(editor.Client, url(b1), 20m)).StatusCode);

        var list = (await JsonAsync(await editor.Client.GetAsync($"/api/v1/products/{p.Id}/branch-settings"))).EnumerateArray().ToList();
        var mine = list.Single(x => x.GetProperty("branchId").GetGuid() == b1);
        Assert.Equal((20m, 20m, true), (mine.GetProperty("reorderLevel").GetDecimal(), mine.GetProperty("effectiveReorderLevel").GetDecimal(), mine.GetProperty("canEdit").GetBoolean()));
        var other = list.Single(x => x.GetProperty("branchId").GetGuid() == b2);
        Assert.Equal((JsonValueKind.Null, 10m, true), (other.GetProperty("reorderLevel").ValueKind, other.GetProperty("effectiveReorderLevel").GetDecimal(), other.GetProperty("canEdit").GetBoolean()));

        // Without Inventory.Edit: 403 (reads stay open with Inventory.View). Negative / too many decimals: 400 on reorderLevel.
        var viewer = await BranchUserAsync(w, [b1, b2], "Inventory.View");
        Assert.Equal(HttpStatusCode.Forbidden, (await Put(viewer.Client, url(b1), 5m)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.Client.GetAsync($"/api/v1/products/{p.Id}/branch-settings")).StatusCode);
        var negative = await Put(w.Admin, url(b1), -1m);
        await AssertFieldAsync(negative, "reorderLevel");
        Assert.Contains("Reorder level cannot be negative.", await negative.Content.ReadAsStringAsync());
        var decimals = await Put(w.Admin, url(b1), 1.2345m);
        await AssertFieldAsync(decimals, "reorderLevel");
        Assert.Contains("Reorder level can have at most 3 decimal places.", await decimals.Content.ReadAsStringAsync());
        await AssertFieldAsync(await Put(w.Admin, url(Guid.NewGuid()), 5m), "branchId");
        Assert.Equal(HttpStatusCode.NotFound, (await Put(w.Admin, $"/api/v1/products/{Guid.NewGuid()}/branch-settings/{b1}", 5m)).StatusCode);

        // A user who cannot use the branch at all gets 400 on branchId, and the list shows only their branches.
        var narrow = await BranchUserAsync(w, [b1], "Inventory.View", "Inventory.Edit");
        await AssertFieldAsync(await Put(narrow.Client, url(b2), 5m), "branchId");
        Assert.Equal([b1], (await JsonAsync(await narrow.Client.GetAsync($"/api/v1/products/{p.Id}/branch-settings"))).EnumerateArray().Select(x => x.GetProperty("branchId").GetGuid()).ToArray());

        // Clearing means "use the product level" (NULL); the audit rows are parsed, not matched as text.
        Assert.Equal(HttpStatusCode.NoContent, (await Put(editor.Client, url(b1), null)).StatusCode);
        var cleared = (await JsonAsync(await editor.Client.GetAsync($"/api/v1/products/{p.Id}/branch-settings"))).EnumerateArray().Single(x => x.GetProperty("branchId").GetGuid() == b1);
        Assert.Equal((JsonValueKind.Null, 10m), (cleared.GetProperty("reorderLevel").ValueKind, cleared.GetProperty("effectiveReorderLevel").GetDecimal()));
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var audits = await db.AuditEvents.AsNoTracking().Where(a => a.Action == PriceAuditActions.BranchSettingChanged && a.TargetId == p.Id).OrderBy(a => a.OccurredAt).ToListAsync();
        Assert.Equal(4, audits.Count);   // 20, 0, 20, null: one audit row per change
        Assert.All(audits, a => Assert.Equal(editor.Id, a.ActorUserId));
        Assert.Equal(JsonValueKind.Null, Field(audits[0].Before, "reorderLevel").ValueKind);
        Assert.Equal(20m, Field(audits[0].After, "reorderLevel").GetDecimal());
        Assert.Equal(0m, Field(audits[1].After, "reorderLevel").GetDecimal());
        Assert.Equal(b1, Field(audits[3].After, "branchId").GetGuid());
        Assert.Equal(20m, Field(audits[3].Before, "reorderLevel").GetDecimal());
        Assert.Equal(JsonValueKind.Null, Field(audits[3].After, "reorderLevel").ValueKind);
    }

    [Fact]
    public async Task LowStock_UsesTheBranchLevel_PerBranchInTheCompanyView_AndTheStockOverviewAgrees()
    {
        var w = await GetAsync(postgres);
        var (b1, _) = await w.NewBranchAsync();
        var (b2, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w, reorder: 10m);
        await StockAsync(w, p, b1, 15m);
        await StockAsync(w, p, b2, 15m);
        // The dashboard lists the 10 worst rows: a deficit this large keeps the row in the list whatever else the shared world holds.
        Check(await w.Admin.PutAsJsonAsync($"/api/v1/products/{p.Id}/branch-settings/{b1}", new SetProductBranchSettingRequest(500000m), ApiHost.Json), "branch level");

        async Task<List<JsonElement>> LowAsync(string url, Guid? branch)
        {
            var dashboard = await JsonAsync(await w.SendAsync(HttpMethod.Get, url, null, branch));
            return dashboard.GetProperty("lowStockItems").EnumerateArray().Where(x => x.GetProperty("productId").GetGuid() == p.Id).ToList();
        }

        // AC-17/19: B1 holds 15 against its own level 500000 (low); B2 has no row, so the product level 10 applies (not low).
        var company = await LowAsync("/api/v1/dashboard?scope=company", null);
        var row = Assert.Single(company);
        Assert.Equal((b1, 500000m, 15m), (row.GetProperty("branchId").GetGuid(), row.GetProperty("reorderLevel").GetDecimal(), row.GetProperty("quantityOnHand").GetDecimal()));

        // The branch view of B1 shows the same row; B2's view shows none.
        Assert.Equal(500000m, Assert.Single(await LowAsync("/api/v1/dashboard", b1)).GetProperty("reorderLevel").GetDecimal());
        Assert.Empty(await LowAsync("/api/v1/dashboard", b2));

        // AC-18: the stock overview in each branch view reports the same status.
        async Task<string> StatusAsync(Guid branch)
        {
            var page = await JsonAsync(await w.SendAsync(HttpMethod.Get, $"/api/v1/stock/overview?search={p.Sku}", null, branch));
            return page.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("productId").GetGuid() == p.Id).GetProperty("status").GetString()!;
        }
        Assert.Equal("Low", await StatusAsync(b1));
        Assert.Equal("Normal", await StatusAsync(b2));

        // An explicit 0 on the branch means no alert; clearing it falls back to the product level 10 (15 >= 10: not low).
        Check(await w.Admin.PutAsJsonAsync($"/api/v1/products/{p.Id}/branch-settings/{b1}", new SetProductBranchSettingRequest(0m), ApiHost.Json), "no alert");
        Assert.Empty(await LowAsync("/api/v1/dashboard", b1));
        Assert.Equal("Normal", await StatusAsync(b1));
        Check(await w.Admin.PutAsJsonAsync($"/api/v1/products/{p.Id}/branch-settings/{b1}", new SetProductBranchSettingRequest(null), ApiHost.Json), "inherit");
        Assert.Empty(await LowAsync("/api/v1/dashboard?scope=company", null));
    }
}
