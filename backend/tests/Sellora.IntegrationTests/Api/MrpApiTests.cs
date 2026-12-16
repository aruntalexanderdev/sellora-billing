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
/// R3a (MRP) over real HTTP on Postgres: the above-MRP sale (flags, audit, block setting), the split of a line across batches with different MRPs, the stale POS total on a split,
/// the Above-MRP report (branch scope, filters, permission), the audited batch MRP correction and the audited policy toggle.
/// Every test makes its own product (unique name), so the shared world's other documents never leak into an assertion.
/// </summary>
[Collection(PostgresCollection.Name)]
public class MrpApiTests(PostgresFixture postgres)
{
    private sealed record MrpProduct(Guid Id, Guid UnitId, string Name);

    /// <summary>A fresh base-unit-only product priced at 20 (tax 18%, tax-exclusive prices), no stock.</summary>
    private static async Task<MrpProduct> NewProductAsync(BranchApiWorld w)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST 18% " + tag, RatePercent = 18m };
        var profile = await TaxFixtures.UseAsProfileAsync(db, tax, companyDefault: false);
        var baseUnitId = await db.ProductUnits.Where(p => p.ProductId == w.ProductId && p.IsBaseUnit).Select(p => p.UnitId).SingleAsync();
        var name = "MRP Pen " + tag;
        var created = await new ProductService(db).CreateProductAsync(new UpsertProductInput("MRP-" + tag, name, null, null, baseUnitId, 0m,
            [new ProductUnitInputItem(null, baseUnitId, null, 1m, null, null, true, true, false, false, true)], SalesTaxProfileId: profile.Id));
        var unitId = await db.ProductUnits.Where(p => p.ProductId == created.Id && p.IsBaseUnit).Select(p => p.Id).SingleAsync();
        Check(await w.Admin.PutAsJsonAsync($"/api/v1/pricing/{unitId}", new SetPriceRequest(20m), ApiHost.Json), "set price");
        return new MrpProduct(created.Id, unitId, name);
    }

    private static Task<HttpResponseMessage> BuyAsync(BranchApiWorld w, MrpProduct p, decimal qty, decimal? mrp, Guid? branch = null) =>
        w.SendAsync(HttpMethod.Post, "/api/v1/purchases", new CreatePurchaseRequest(w.SupplierId, Today, null, null, PaymentMethod.Cash, 0m,
            [new CreatePurchaseLineRequest(p.Id, p.UnitId, qty, 5m, 0, 0, null, mrp)], null), branch);

    private static Task<HttpResponseMessage> SellAsync(BranchApiWorld w, MrpProduct p, decimal qty, decimal price = 20m, string? reason = null, Guid? branch = null,
        decimal? expectedGrandTotal = null, HttpClient? client = null) =>
        w.SendAsync(HttpMethod.Post, "/api/v1/sales", new CreateSaleRequest(w.CustomerId, Today, PaymentMethod.Cash, 0m,
            [new CreateSaleLineRequest(p.Id, p.UnitId, qty, price, 0m, false, reason)], ExpectedGrandTotal: expectedGrandTotal), branch, client);

    private static async Task<decimal> OnHandAsync(BranchApiWorld w, MrpProduct p)
    {
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        return await db.StockItems.AsNoTracking().Where(s => s.ProductId == p.Id).SumAsync(s => s.QuantityOnHand);
    }

    // ---- sale: above MRP ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateSale_AboveMrpWithReason_SavesTheLineFlagsAndWritesTheAuditEvent()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        Check(await BuyAsync(w, p, 10m, mrp: 10m), "stock");

        var noReason = await SellAsync(w, p, 1m);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Contains(await ErrorFieldsAsync(noReason), f => f.Contains("abovemrpreason"));
        Assert.Equal(10m, await OnHandAsync(w, p)); // nothing saved

        var response = await SellAsync(w, p, 2m, reason: "old stock, loose sale");
        Check(response, "above-MRP sale");
        var sale = await JsonAsync(response);

        var line = sale.GetProperty("lines").EnumerateArray().Single();
        Assert.Equal(10m, line.GetProperty("mrp").GetDecimal());
        Assert.True(line.GetProperty("aboveMrp").GetBoolean());
        Assert.Equal("old stock, loose sale", line.GetProperty("aboveMrpReason").GetString());
        Assert.True(line.GetProperty("mrpCheckUnitPrice").GetDecimal() > 10m);
        Assert.Equal(8m, await OnHandAsync(w, p));

        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var invoiceId = sale.GetProperty("id").GetGuid();
        var audit = await db.AuditEvents.AsNoTracking().SingleAsync(a => a.Action == "sales.above_mrp" && a.TargetId == invoiceId);
        Assert.Equal("old stock, loose sale", audit.Reason);
        Assert.Equal(w.AdminId, audit.ActorUserId);
        Assert.Equal(10m, Field(audit.After, "mrp").GetDecimal());
    }

    [Fact]
    public async Task CreateSale_AboveMrpWithoutThePriceOverridePermission_Is400AndNothingIsSaved()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        Check(await BuyAsync(w, p, 5m, mrp: 10m), "stock");
        var cashier = await w.Host.LimitedClientAsync(w.Admin, "Sales.View", "Sales.Create", "Inventory.View", "Customers.View");

        var response = await SellAsync(w, p, 1m, reason: "because", client: cashier);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(await ErrorFieldsAsync(response), f => f.Contains("unitprice"));
        Assert.Equal(5m, await OnHandAsync(w, p));
    }

    [Fact]
    public async Task CreateSale_NoMrpAnywhere_SavesWithoutFlagsAndWithoutAuditEvent()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        Check(await BuyAsync(w, p, 5m, mrp: null), "stock");

        var response = await SellAsync(w, p, 1m);
        Check(response, "sale");

        var sale = await JsonAsync(response);
        var line = sale.GetProperty("lines").EnumerateArray().Single();
        Assert.Equal(JsonValueKind.Null, line.GetProperty("mrp").ValueKind);
        Assert.False(line.GetProperty("aboveMrp").GetBoolean());
        var invoiceId = sale.GetProperty("id").GetGuid();
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        Assert.False(await db.AuditEvents.AnyAsync(a => a.Action == "sales.above_mrp" && a.TargetId == invoiceId));
    }

    // ---- sale: split by MRP ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateSale_DrawingTwoBatchesWithDifferentMrps_IsTwoLinesWithPerBatchConsumptionAndConsistentTotals()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        Check(await BuyAsync(w, p, 3m, mrp: 100m), "batch 100");
        Check(await BuyAsync(w, p, 2m, mrp: 110m), "batch 110");

        var response = await SellAsync(w, p, 5m);
        Check(response, "split sale");
        var sale = await JsonAsync(response);

        var lines = sale.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(2, lines.Count);
        var first = lines.Single(l => l.GetProperty("mrp").GetDecimal() == 100m);
        var second = lines.Single(l => l.GetProperty("mrp").GetDecimal() == 110m);
        Assert.Equal((3m, 2m), (first.GetProperty("qty").GetDecimal(), second.GetProperty("qty").GetDecimal()));
        Assert.Equal(sale.GetProperty("grandTotal").GetDecimal(), lines.Sum(l => l.GetProperty("lineTotal").GetDecimal()));
        Assert.Equal(sale.GetProperty("subtotal").GetDecimal() - sale.GetProperty("discountTotal").GetDecimal() + sale.GetProperty("taxTotal").GetDecimal(), sale.GetProperty("grandTotal").GetDecimal());
        Assert.All(lines, l => Assert.False(l.GetProperty("aboveMrp").GetBoolean()));

        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var invoiceId = sale.GetProperty("id").GetGuid();
        var consumed = await db.SalesInvoiceLineBatchConsumptions.AsNoTracking()
            .Where(c => c.SalesInvoiceLine.SalesInvoiceId == invoiceId)
            .Select(c => new { c.PurchaseBatch.Mrp, c.QtyBaseUnits }).ToListAsync();
        Assert.Equal([(100m, 3m), (110m, 2m)], consumed.OrderBy(c => c.Mrp).Select(c => (c.Mrp!.Value, c.QtyBaseUnits)).ToArray());
        Assert.Equal(0m, await OnHandAsync(w, p));
        Assert.Equal(0m, await db.PurchaseBatches.Where(b => b.ProductId == p.Id).SumAsync(b => b.RemainingBaseQty));
    }

    [Fact]
    public async Task CreateSale_StaleExpectedGrandTotalOnASplit_Is400WithTheTotalIsNowMessageAndNoStockMoves()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        Check(await BuyAsync(w, p, 3m, mrp: 100m), "batch 100");
        Check(await BuyAsync(w, p, 2m, mrp: 110m), "batch 110");

        var response = await SellAsync(w, p, 5m, expectedGrandTotal: 1m);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await JsonAsync(response)).GetProperty("errors");
        var message = errors.EnumerateObject().Single(e => e.Name.Equals("expectedGrandTotal", StringComparison.OrdinalIgnoreCase)).Value[0].GetString();
        Assert.StartsWith("The total is now ", message);
        Assert.Equal(5m, await OnHandAsync(w, p));
    }

    // ---- block setting + policy audit -----------------------------------------------------------------------------------------

    private static async Task<HttpResponseMessage> PutBlockAsync(BranchApiWorld w, bool block)
    {
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var s = await db.BusinessSettings.AsNoTracking().SingleAsync();
        return await w.SendAsync(HttpMethod.Put, "/api/v1/settings", new UpdateBusinessSettingsRequest(s.BusinessName, s.AddressLine, s.City, s.State, s.Gstin, s.Phone, s.Email, s.InvoicePrefix, s.BaseCurrencyId,
            SellingPricesIncludeTax: false, BlockSalesAboveMrp: block));
    }

    [Fact]
    public async Task BlockSalesAboveMrp_DefaultsOff_WhenOnRefusesEveryoneAndTheToggleIsAudited_WhenUnchangedWritesNothing()
    {
        var w = await CreateDedicatedAsync(postgres); // the setting is company-wide, so it gets a world of its own
        var p = await NewProductAsync(w);
        Check(await BuyAsync(w, p, 10m, mrp: 10m), "stock");
        Assert.False((await JsonAsync(await w.SendAsync(HttpMethod.Get, "/api/v1/settings"))).GetProperty("blockSalesAboveMrp").GetBoolean());

        Check(await PutBlockAsync(w, true), "block on");
        var blocked = await SellAsync(w, p, 1m, reason: "old stock");
        Check(await PutBlockAsync(w, true), "block on again");   // no change: no second event

        Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);
        Assert.Contains(await ErrorFieldsAsync(blocked), f => f.Contains("unitprice"));
        Assert.Equal(10m, await OnHandAsync(w, p));

        Check(await PutBlockAsync(w, false), "block off");
        Check(await SellAsync(w, p, 1m, reason: "old stock"), "sale after unblocking");

        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var events = await db.AuditEvents.AsNoTracking().Where(a => a.Action == "settings.mrp_policy_changed").OrderBy(a => a.OccurredAt).ToListAsync();
        Assert.Equal(2, events.Count);
        Assert.False(Field(events[0].Before, "blockSalesAboveMrp").GetBoolean());
        Assert.True(Field(events[0].After, "blockSalesAboveMrp").GetBoolean());
        Assert.True(Field(events[1].Before, "blockSalesAboveMrp").GetBoolean());
        Assert.All(events, e => Assert.Equal(w.AdminId, e.ActorUserId));
    }

    // ---- Above-MRP report -----------------------------------------------------------------------------------------------------

    private static async Task<JsonElement> ReportAsync(BranchApiWorld w, string query, Guid? branch = null, HttpClient? client = null) =>
        await RestrictedUserWorld.JsonOkAsync(await w.SendAsync(HttpMethod.Get, "/api/v1/reports/above-mrp-sales" + query, branch: branch, client: client));

    private static List<string> Products(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productName").GetString()!).ToList();

    [Fact]
    public async Task AboveMrpReport_ListsTheLineWithItsFieldsAndFiltersByDateUserAndSearch()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        Check(await BuyAsync(w, p, 10m, mrp: 10m), "stock");
        Check(await SellAsync(w, p, 2m, reason: "re-sticker pending"), "sale");
        var search = "?search=" + Uri.EscapeDataString(p.Name);

        var all = await ReportAsync(w, search);

        var row = all.GetProperty("items").EnumerateArray().Single();
        Assert.Equal((p.Name, 10m, "re-sticker pending"), (row.GetProperty("productName").GetString(), row.GetProperty("mrp").GetDecimal(), row.GetProperty("reason").GetString()));
        Assert.Equal(row.GetProperty("price").GetDecimal() - 10m, row.GetProperty("excessPerUnit").GetDecimal());
        Assert.Equal(row.GetProperty("excessPerUnit").GetDecimal() * 2m, row.GetProperty("excessAmount").GetDecimal());

        Assert.Single((await ReportAsync(w, search + $"&dateFrom={Today:yyyy-MM-dd}&dateTo={Today:yyyy-MM-dd}")).GetProperty("items").EnumerateArray());
        Assert.Empty(Products(await ReportAsync(w, search + $"&dateFrom={Today.AddDays(1):yyyy-MM-dd}")));
        Assert.Empty(Products(await ReportAsync(w, search + $"&dateTo={Today.AddDays(-1):yyyy-MM-dd}")));
        Assert.Single(Products(await ReportAsync(w, search + $"&userId={w.AdminId}")));
        Assert.Empty(Products(await ReportAsync(w, search + $"&userId={Guid.NewGuid()}")));
    }

    [Fact]
    public async Task AboveMrpReport_BranchLimitedUser_SeesOwnBranchOnly_AndIsDeniedAnotherBranchFilter()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (x, _) = await w.NewBranchAsync(); var (y, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w);
        Check(await BuyAsync(w, p, 5m, mrp: 10m, branch: x), "stock x");
        Check(await BuyAsync(w, p, 5m, mrp: 10m, branch: y), "stock y");
        Check(await SellAsync(w, p, 1m, reason: "x reason", branch: x), "sale x");
        Check(await SellAsync(w, p, 2m, reason: "y reason", branch: y), "sale y");
        var user = await r.CreateAtAsync(x);
        var search = "?search=" + Uri.EscapeDataString(p.Name);

        var own = await ReportAsync(w, search, client: user.Client);
        var atY = await ReportAsync(w, search, branch: y);
        var denied = await w.SendAsync(HttpMethod.Get, "/api/v1/reports/above-mrp-sales" + search + "&branchId=" + y, client: user.Client);

        Assert.Equal(["x reason"], own.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("reason").GetString()).ToArray());
        Assert.Equal(["y reason"], atY.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("reason").GetString()).ToArray());
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task AboveMrpReport_WithoutReportsSales_Is403()
    {
        var w = await GetAsync(postgres);
        var limited = await w.Host.LimitedClientAsync(w.Admin, "Sales.View");

        var response = await w.SendAsync(HttpMethod.Get, "/api/v1/reports/above-mrp-sales", client: limited);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ---- batch MRP correction -------------------------------------------------------------------------------------------------

    private static async Task<Guid> BatchOfAsync(BranchApiWorld w, MrpProduct p)
    {
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        return await db.PurchaseBatches.AsNoTracking().Where(b => b.ProductId == p.Id).Select(b => b.Id).SingleAsync();
    }

    [Fact]
    public async Task CorrectBatchMrp_NeedsInventoryPrice_AndAReason_AuditsBeforeAndAfter_AndLeavesSavedInvoicesAlone()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        Check(await BuyAsync(w, p, 10m, mrp: 30m), "stock");
        var sold = await JsonAsync(await SellAsync(w, p, 1m)); // under the MRP of 30: snapshot 30
        var batchId = await BatchOfAsync(w, p);
        var viewer = await w.Host.LimitedClientAsync(w.Admin, "Inventory.View");

        var forbidden = await w.SendAsync(HttpMethod.Put, $"/api/v1/stock/batches/{batchId}/mrp", new CorrectBatchMrpRequest(p.UnitId, 40m, "typo"), client: viewer);
        var noReason = await w.SendAsync(HttpMethod.Put, $"/api/v1/stock/batches/{batchId}/mrp", new CorrectBatchMrpRequest(p.UnitId, 40m, " "));
        var corrected = await w.SendAsync(HttpMethod.Put, $"/api/v1/stock/batches/{batchId}/mrp", new CorrectBatchMrpRequest(p.UnitId, 40m, "sticker said 40"));

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Contains(await ErrorFieldsAsync(noReason), f => f.Contains("reason"));
        Check(corrected, "correction");
        var dto = await JsonAsync(corrected);
        Assert.Equal((40m, 1m), (dto.GetProperty("mrp").GetDecimal(), dto.GetProperty("mrpUnitFactor").GetDecimal()));

        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var audit = await db.AuditEvents.AsNoTracking().SingleAsync(a => a.Action == "purchase_batch.mrp_corrected" && a.TargetId == batchId);
        Assert.Equal("sticker said 40", audit.Reason);
        Assert.Equal(30m, Field(audit.Before, "mrp").GetDecimal());
        Assert.Equal(40m, Field(audit.After, "mrp").GetDecimal());

        var reread = await JsonAsync(await w.SendAsync(HttpMethod.Get, $"/api/v1/sales/{sold.GetProperty("id").GetGuid()}"));
        Assert.Equal(30m, reread.GetProperty("lines").EnumerateArray().Single().GetProperty("mrp").GetDecimal()); // the snapshot stays
    }

    /// <summary>One property of an audit event's JSON (jsonb reformats spacing and keeps decimal scale, so compare values, not text).</summary>
    private static JsonElement Field(string? json, string name) =>
        JsonDocument.Parse(json ?? throw new Xunit.Sdk.XunitException("Audit JSON is missing.")).RootElement.GetProperty(name).Clone();
}
