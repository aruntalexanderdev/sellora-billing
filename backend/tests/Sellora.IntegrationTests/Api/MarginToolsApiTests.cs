using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Services;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using static Sellora.IntegrationTests.Api.BranchApiWorld;

namespace Sellora.IntegrationTests.Api;

/// <summary>
/// R3c over real HTTP on Postgres: typed purchase charges and their allocations, late landed cost (capitalised vs variance, AverageCost per location, sold COGS unchanged), reversal, cancel
/// blocked, purchase-return and sales-return variances, a sale CANCELLED after a re-cost, markup rules (DQ1), bulk price runs (cap, stale, below cost, resume, scope), the price-change and
/// cost-variance reports, the profit summary's costVariance, and the permissions of every new endpoint. Each test makes its own products (unique names) so the shared world's documents never
/// leak into an assertion; audit JSON is jsonb and is parsed, never matched as text.
/// </summary>
[Collection(PostgresCollection.Name)]
public class MarginToolsApiTests(PostgresFixture postgres)
{
    private sealed record Prod(Guid Id, Guid UnitId, string Sku, string Name);

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    // ---- fixtures -----------------------------------------------------------------------------------------------------------

    private static async Task<Prod> NewProductAsync(BranchApiWorld w, Guid? categoryId = null, Guid? subcategoryId = null, decimal? price = 20m)
    {
        var tag = Tag();
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST 0% " + tag, RatePercent = 0m };
        var profile = await TaxFixtures.UseAsProfileAsync(db, tax, companyDefault: false);
        var baseUnitId = await db.ProductUnits.Where(p => p.ProductId == w.ProductId && p.IsBaseUnit).Select(p => p.UnitId).SingleAsync();
        var name = "Margin Pen " + tag;
        var created = await new ProductService(db).CreateProductAsync(new UpsertProductInput("MG-" + tag, name, categoryId, subcategoryId, baseUnitId, 0m,
            [new ProductUnitInputItem(null, baseUnitId, null, 1m, null, null, true, true, false, false, true)], SalesTaxProfileId: profile.Id));
        var unitId = await db.ProductUnits.Where(p => p.ProductId == created.Id && p.IsBaseUnit).Select(p => p.Id).SingleAsync();
        var product = new Prod(created.Id, unitId, "MG-" + tag, name);
        if (price is { } value) Check(await SetPriceAsync(w, product, value), "set the Retail price");
        return product;
    }

    private static Task<HttpResponseMessage> SetPriceAsync(BranchApiWorld w, Prod p, decimal price, Guid? branch = null, HttpClient? client = null, PriceChangeSource? source = null) =>
        (client ?? w.Admin).PutAsJsonAsync($"/api/v1/pricing/{p.UnitId}", new SetPriceRequest(price, PriceLevel.Retail, branch, source), ApiHost.Json);

    private static Task<HttpResponseMessage> BuyAsync(BranchApiWorld w, Prod p, decimal qty, decimal rate, PurchaseChargeRequest[]? charges = null, decimal billCharges = 0m, Guid? branch = null, HttpClient? client = null) =>
        BuyManyAsync(w, [(p, qty, rate)], charges, billCharges, branch, client);

    private static Task<HttpResponseMessage> BuyManyAsync(BranchApiWorld w, (Prod P, decimal Qty, decimal Rate)[] lines, PurchaseChargeRequest[]? charges = null, decimal billCharges = 0m, Guid? branch = null, HttpClient? client = null) =>
        w.SendAsync(HttpMethod.Post, "/api/v1/purchases", new CreatePurchaseRequest(w.SupplierId, Today, null, null, PaymentMethod.Cash, 0,
            lines.Select(l => new CreatePurchaseLineRequest(l.P.Id, l.P.UnitId, l.Qty, l.Rate, 0, 0)).ToArray(), BillCharges: billCharges, Charges: charges), branch, client);

    /// <summary>A purchase of one line that must succeed: (purchase id, line id).</summary>
    private static async Task<(Guid PurchaseId, Guid LineId)> PurchaseOkAsync(BranchApiWorld w, Prod p, decimal qty, decimal rate, Guid? branch = null, HttpClient? client = null)
    {
        var response = await BuyAsync(w, p, qty, rate, branch: branch, client: client);
        Check(response, "purchase");
        var json = await JsonAsync(response);
        return (json.GetProperty("id").GetGuid(), json.GetProperty("lines")[0].GetProperty("id").GetGuid());
    }

    private static async Task<Guid> TypeIdAsync(BranchApiWorld w, string code)
    {
        var response = await w.Admin.GetAsync("/api/v1/purchase-charge-types?includeInactive=true");
        Check(response, "charge types");
        return (await JsonAsync(response)).EnumerateArray().Single(t => t.GetProperty("code").GetString() == code).GetProperty("id").GetGuid();
    }

    private static async Task<PurchaseChargeRequest> ChargeAsync(BranchApiWorld w, string code, decimal amount, AllocationBasis basis = AllocationBasis.Value) =>
        new(await TypeIdAsync(w, code), amount, basis);

    private static async Task<HttpResponseMessage> LateAsync(BranchApiWorld w, Guid purchaseId, decimal amount, string code = "Freight", Guid? branch = null, HttpClient? client = null, string? key = null, string path = "cost-adjustments")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/purchases/{purchaseId}/{path}")
        {
            Content = JsonContent.Create(new CostAdjustmentRequest(Today, "Late freight bill", [await ChargeAsync(w, code, amount)]), options: ApiHost.Json),
        };
        if (branch is { } b) request.Headers.Add("X-Branch-Id", b.ToString());
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return await (client ?? w.Admin).SendAsync(request);
    }

    private static async Task<JsonElement> LateOkAsync(BranchApiWorld w, Guid purchaseId, decimal amount)
    {
        var response = await LateAsync(w, purchaseId, amount);
        Check(response, "late landed cost");
        return await JsonAsync(response);
    }

    private static Task<HttpResponseMessage> ReverseAsync(BranchApiWorld w, Guid adjustmentId, HttpClient? client = null, Guid? branch = null) =>
        w.SendAsync(HttpMethod.Post, $"/api/v1/purchase-cost-adjustments/{adjustmentId}/reverse", new ReverseCostAdjustmentRequest("Billed twice"), branch, client);

    private static async Task<(Guid InvoiceId, Guid LineId)> SellOkAsync(BranchApiWorld w, Prod p, decimal qty, decimal price = 20m)
    {
        var response = await w.SendAsync(HttpMethod.Post, "/api/v1/sales", new CreateSaleRequest(w.CustomerId, Today, PaymentMethod.Cash, 0m, [new CreateSaleLineRequest(p.Id, p.UnitId, qty, price, 0m)]));
        Check(response, "sale");
        var json = await JsonAsync(response);
        return (json.GetProperty("id").GetGuid(), json.GetProperty("lines")[0].GetProperty("id").GetGuid());
    }

    private static async Task<JsonElement> GetOkAsync(BranchApiWorld w, string route, HttpClient? client = null)
    {
        var response = await (client ?? w.Admin).GetAsync(route);
        Check(response, "GET " + route);
        return await JsonAsync(response);
    }

    private static async Task AssertFieldAsync(HttpResponseMessage response, string field)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"expected 400 on {field}, was {(int)response.StatusCode}: {body}");
        Assert.True((await ErrorFieldsAsync(response)).Contains(field.ToLowerInvariant()), $"expected an error on {field}: {body}");
    }

    private static async Task<string> TitleAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("title").GetString() ?? "";

    private static JsonElement Field(string? json, string name) =>
        JsonDocument.Parse(json ?? throw new Xunit.Sdk.XunitException("Audit JSON is missing.")).RootElement.GetProperty(name).Clone();

    private static string Range => $"dateFrom={Today.AddDays(-1):yyyy-MM-dd}&dateTo={Today.AddDays(1):yyyy-MM-dd}";

    private sealed record Member(Guid Id, HttpClient Client);

    /// <summary>A user limited to <paramref name="accessible"/> branches (AssignedBranches) who holds <paramref name="codes"/> through a company role.</summary>
    private static async Task<Member> BranchUserAsync(BranchApiWorld w, Guid[] accessible, params string[] codes)
    {
        const string pw = "Passw0rd!99";
        var role = await w.Admin.PostAsJsonAsync("/api/v1/roles", new CreateRoleRequest("Mg " + Tag(), null, codes, null, null), ApiHost.Json);
        Check(role, "create a company role");
        var username = "mg" + Tag();
        var created = await w.Admin.PostAsJsonAsync("/api/v1/users", new CreateUserRequest("Mg", "User", username, username + "@selloramart.in", null, pw, pw,
            (await JsonAsync(role)).GetProperty("id").GetGuid(), CompanyAccessScope.AssignedBranches, accessible, accessible[0]), ApiHost.Json);
        Check(created, "create a branch user");
        return new Member((await JsonAsync(created)).GetProperty("id").GetGuid(), w.Host.NewClient((await w.Host.LoginAsync(username, pw)).AccessToken));
    }

    private static async Task<(Guid CategoryId, Guid SubcategoryId)> CategoryAsync(BranchApiWorld w)
    {
        var tag = Tag();
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var category = new ProductCategory { Id = Guid.NewGuid(), Code = "C" + tag.ToUpperInvariant(), Name = "Grocery " + tag, CreatedAt = DateTime.UtcNow };
        var sub = new ProductSubcategory { Id = Guid.NewGuid(), CategoryId = category.Id, Code = "S" + tag.ToUpperInvariant(), Name = "Rice " + tag, CreatedAt = DateTime.UtcNow };
        db.AddRange(category, sub);
        await db.SaveChangesAsync();
        return (category.Id, sub.Id);
    }

    private static async Task<(decimal Qoh, decimal Cost, decimal BatchCost, decimal BatchRemaining)> StockOfAsync(BranchApiWorld w, Prod p)
    {
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var items = await db.StockItems.AsNoTracking().Where(s => s.ProductId == p.Id && s.QuantityOnHand > 0).ToListAsync();
        var batch = await db.PurchaseBatches.AsNoTracking().SingleAsync(b => b.ProductId == p.Id);
        return (items.Sum(i => i.QuantityOnHand), items.Max(i => i.AverageCost), batch.UnitCost, batch.RemainingBaseQty);
    }

    // ---- typed charges ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Purchase_TypedCharges_AllocationsAddUpPerChargeAndPerLine_AndTheLinesCarryTheirShare_AC27_AC28_AC29()
    {
        var w = await GetAsync(postgres);
        var a = await NewProductAsync(w);
        var b = await NewProductAsync(w);
        var response = await BuyManyAsync(w, [(a, 60m, 10m), (b, 40m, 10m)],
            [await ChargeAsync(w, "Freight", 100m), await ChargeAsync(w, "LoadingUnloading", 30m, AllocationBasis.Quantity), await ChargeAsync(w, "Other", 20m)]);
        Check(response, "typed purchase");
        var purchase = await JsonAsync(response);

        Assert.Equal(150m, purchase.GetProperty("billCharges").GetDecimal()); // AC-28: the header number is the sum
        var lines = purchase.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal([90m, 60m], lines.Select(l => l.GetProperty("billChargeShare").GetDecimal()));   // freight 60/40 by value, loading 18/12 by quantity, other 12/8 by value
        Assert.Equal([11.5m, 11.5m], lines.Select(l => l.GetProperty("unitCost").GetDecimal()));         // AC-27: (taxable incl. share) / base quantity
        Assert.Equal([11.5m, 11.5m], lines.Select(l => l.GetProperty("batchUnitCostNow").GetDecimal()));
        var charges = purchase.GetProperty("charges").EnumerateArray().ToList();
        Assert.Equal(["Freight", "Loading / Unloading", "Other"], charges.Select(c => c.GetProperty("chargeTypeName").GetString()).OrderBy(x => x == "Other" ? 2 : x == "Freight" ? 0 : 1)); // each keeps its type
        foreach (var charge in charges)
        {
            Assert.Equal(charge.GetProperty("amount").GetDecimal(), charge.GetProperty("allocations").EnumerateArray().Sum(x => x.GetProperty("amount").GetDecimal())); // no rounding gap
            Assert.Equal(JsonValueKind.Null, charge.GetProperty("costAdjustmentNo").ValueKind);
        }
        var byLine = lines.ToDictionary(l => l.GetProperty("id").GetGuid(), l => l.GetProperty("billChargeShare").GetDecimal());
        foreach (var (lineId, share) in byLine)
        {
            Assert.Equal(share, charges.SelectMany(c => c.GetProperty("allocations").EnumerateArray()).Where(x => x.GetProperty("purchaseOrderLineId").GetGuid() == lineId).Sum(x => x.GetProperty("amount").GetDecimal()));
        }
        var loading = charges.Single(c => c.GetProperty("chargeTypeName").GetString() == "Loading / Unloading");
        Assert.Equal("Quantity", loading.GetProperty("allocationBasis").GetString());
        Assert.Equal([18m, 12m], loading.GetProperty("allocations").EnumerateArray().Select(x => x.GetProperty("amount").GetDecimal()).OrderByDescending(x => x)); // AC-29: 60 : 40 base units

        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        await StockInvariants.AssertHoldAsync(db);
    }

    [Fact]
    public async Task Purchase_OnlyBillCharges_IsStoredAsOneOtherChargeByValue_AndAMismatchWithTheTypedSumIsRejected_Q16()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        var response = await BuyAsync(w, p, 50m, 10m, billCharges: 50m);
        Check(response, "legacy-shaped purchase");

        var purchase = await JsonAsync(response);
        var charge = Assert.Single(purchase.GetProperty("charges").EnumerateArray());
        Assert.Equal(("Other", 50m, "Value"), (charge.GetProperty("chargeTypeName").GetString(), charge.GetProperty("amount").GetDecimal(), charge.GetProperty("allocationBasis").GetString()));
        Assert.Equal(50m, Assert.Single(charge.GetProperty("allocations").EnumerateArray()).GetProperty("amount").GetDecimal());
        Assert.Equal(50m, purchase.GetProperty("lines")[0].GetProperty("billChargeShare").GetDecimal());

        var mismatch = await BuyAsync(w, p, 5m, 10m, [await ChargeAsync(w, "Freight", 100m)], billCharges: 60m);
        await AssertFieldAsync(mismatch, "billCharges");
    }

    [Fact]
    public async Task Purchase_WithoutCharges_ReturnsAnEmptyChargeList_AndNoShare_AC35()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        var purchase = await JsonAsync(await BuyAsync(w, p, 10m, 10m));

        var detail = await GetOkAsync(w, $"/api/v1/purchases/{purchase.GetProperty("id").GetGuid()}");

        Assert.Empty(detail.GetProperty("charges").EnumerateArray());
        Assert.Equal(0m, detail.GetProperty("lines")[0].GetProperty("billChargeShare").GetDecimal());
        Assert.Equal(10m, detail.GetProperty("lines")[0].GetProperty("batchUnitCostNow").GetDecimal());
    }

    [Fact]
    public async Task Purchase_NegativeUnknownAndInactiveChargeTypes_AreRejectedOnTheCharge_AndNothingIsCreated_AC36()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        var freight = await TypeIdAsync(w, "Freight");
        var created = await w.Admin.PostAsJsonAsync("/api/v1/purchase-charge-types", new SavePurchaseChargeTypeRequest("Tmp" + Tag(), "Temp " + Tag()), ApiHost.Json);
        Check(created, "create a charge type");
        var tmp = (await JsonAsync(created)).GetProperty("id").GetGuid();
        var tmpJson = await JsonAsync(created);
        var off = await w.Admin.PutAsJsonAsync($"/api/v1/purchase-charge-types/{tmp}", new SavePurchaseChargeTypeRequest(tmpJson.GetProperty("code").GetString()!, tmpJson.GetProperty("name").GetString()!, false), ApiHost.Json);
        Check(off, "deactivate it");
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var before = await db.PurchaseOrders.CountAsync();

        await AssertFieldAsync(await BuyAsync(w, p, 1m, 10m, [new PurchaseChargeRequest(freight, -5m)]), "charges[0].amount");
        await AssertFieldAsync(await BuyAsync(w, p, 1m, 10m, [new PurchaseChargeRequest(Guid.NewGuid(), 5m)]), "charges[0].chargeTypeId");
        await AssertFieldAsync(await BuyAsync(w, p, 1m, 10m, [new PurchaseChargeRequest(tmp, 5m)]), "charges[0].chargeTypeId");

        Assert.Equal(before, await db.PurchaseOrders.CountAsync());
        Assert.Equal(0, await db.PurchaseBatches.CountAsync(x => x.ProductId == p.Id));
    }

    [Fact]
    public async Task ChargeTypes_AreSeededPerCompany_AdminsAddThem_AndOtherIsFixed_DQ10()
    {
        var w = await GetAsync(postgres);
        var list = (await GetOkAsync(w, "/api/v1/purchase-charge-types")).EnumerateArray().ToList();
        Assert.Equal(["Freight", "LoadingUnloading", "Packing", "Other"], list.Select(t => t.GetProperty("code").GetString()).Take(4));
        var other = list.Single(t => t.GetProperty("code").GetString() == "Other");
        Assert.True(other.GetProperty("isSystem").GetBoolean());

        var code = "Ins" + Tag();
        var created = await w.Admin.PostAsJsonAsync("/api/v1/purchase-charge-types", new SavePurchaseChargeTypeRequest(code, "Insurance " + code), ApiHost.Json);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        await AssertFieldAsync(await w.Admin.PostAsJsonAsync("/api/v1/purchase-charge-types", new SavePurchaseChargeTypeRequest(code.ToUpperInvariant(), "Another " + code), ApiHost.Json), "code");
        await AssertFieldAsync(await w.Admin.PutAsJsonAsync($"/api/v1/purchase-charge-types/{other.GetProperty("id").GetGuid()}", new SavePurchaseChargeTypeRequest("Other", "Other", false), ApiHost.Json), "name");
        Assert.Equal(HttpStatusCode.NotFound, (await w.Admin.PutAsJsonAsync($"/api/v1/purchase-charge-types/{Guid.NewGuid()}", new SavePurchaseChargeTypeRequest("X", "X"), ApiHost.Json)).StatusCode);
    }

    // ---- late landed cost ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task LateCharge_OnAPartlySoldPurchase_CapitalisesTheRemainingStock_WritesTheSoldShareAsVariance_AndLeavesSoldCogsAlone_AC30_AC37()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        var (purchaseId, _) = await PurchaseOkAsync(w, p, 100m, 10m);
        var summaryBefore = await GetOkAsync(w, $"/api/v1/reports/profit-summary?{Range}");
        var (invoiceId, _) = await SellOkAsync(w, p, 40m);

        var preview = await w.SendAsync(HttpMethod.Post, $"/api/v1/purchases/{purchaseId}/cost-adjustments/preview", new CostAdjustmentRequest(Today, "Late freight bill", [await ChargeAsync(w, "Freight", 50m)]));
        Check(preview, "preview");
        var previewJson = await JsonAsync(preview);
        Assert.Equal((50m, 30m, 20m), (previewJson.GetProperty("total").GetDecimal(), previewJson.GetProperty("capitalised").GetDecimal(), previewJson.GetProperty("variance").GetDecimal()));
        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId))
        {
            Assert.Equal(0, await db.PurchaseCostAdjustments.CountAsync(a => a.PurchaseOrderId == purchaseId)); // the preview wrote nothing
            Assert.Equal(10m, (await db.PurchaseBatches.AsNoTracking().SingleAsync(x => x.ProductId == p.Id)).UnitCost);
        }

        var adjustment = await LateOkAsync(w, purchaseId, 50m);

        Assert.Equal((50m, 30m, 20m, "Charge"), (adjustment.GetProperty("totalAmount").GetDecimal(), adjustment.GetProperty("capitalisedAmount").GetDecimal(), adjustment.GetProperty("varianceAmount").GetDecimal(), adjustment.GetProperty("kind").GetString()));
        Assert.StartsWith("LCA-", adjustment.GetProperty("adjustmentNo").GetString());
        var stock = await StockOfAsync(w, p);
        Assert.Equal((60m, 10.5m, 10.5m, 60m), stock);  // AC-30: remaining units re-costed (+0.50), quantity untouched; AverageCost revalued in the same transaction
        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId))
        {
            Assert.Equal(400m, (await db.SalesInvoiceLines.AsNoTracking().SingleAsync(l => l.SalesInvoiceId == invoiceId)).CostOfGoodsSold); // sold COGS unchanged
            var variance = await db.CostVariances.AsNoTracking().SingleAsync(v => v.ProductId == p.Id);
            Assert.Equal((CostVarianceSourceType.LandedCost, 20m, 40m), (variance.SourceType, variance.Amount, variance.BaseQty));
            Assert.Equal(2, await db.StockMovements.CountAsync(m => m.ProductId == p.Id)); // DQ3: purchase + sale only
            var audit = await db.AuditEvents.AsNoTracking().SingleAsync(a => a.Action == MarginAuditActions.CostAdjustmentPosted && a.TargetId == adjustment.GetProperty("id").GetGuid());
            Assert.Equal((50m, purchaseId), (Field(audit.After, "total").GetDecimal(), Field(audit.After, "purchaseId").GetGuid()));
            await StockInvariants.AssertHoldAsync(db);
        }
        var detail = await GetOkAsync(w, $"/api/v1/purchases/{purchaseId}");
        Assert.Equal(10.5m, detail.GetProperty("lines")[0].GetProperty("batchUnitCostNow").GetDecimal());
        Assert.Equal(10m, detail.GetProperty("lines")[0].GetProperty("unitCost").GetDecimal()); // the receipt cost is history
        Assert.Equal(adjustment.GetProperty("adjustmentNo").GetString(), Assert.Single(detail.GetProperty("charges").EnumerateArray()).GetProperty("costAdjustmentNo").GetString());

        // AC-37: a sale after the adjustment consumes the new batch cost; the report separates COGS from the variance.
        var (laterId, _) = await SellOkAsync(w, p, 10m);
        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId))
        {
            Assert.Equal(105m, (await db.SalesInvoiceLines.AsNoTracking().SingleAsync(l => l.SalesInvoiceId == laterId)).CostOfGoodsSold);
            Assert.Equal(400m, (await db.SalesInvoiceLines.AsNoTracking().SingleAsync(l => l.SalesInvoiceId == invoiceId)).CostOfGoodsSold);
        }
        var summaryAfter = await GetOkAsync(w, $"/api/v1/reports/profit-summary?{Range}");
        Assert.Equal(505m, summaryAfter.GetProperty("costOfGoodsSold").GetDecimal() - summaryBefore.GetProperty("costOfGoodsSold").GetDecimal());
        Assert.Equal(20m, summaryAfter.GetProperty("costVariance").GetDecimal() - summaryBefore.GetProperty("costVariance").GetDecimal());

        var report = await GetOkAsync(w, $"/api/v1/reports/cost-variances?{Range}&productId={p.Id}");
        Assert.Equal(20m, report.GetProperty("totalAmount").GetDecimal());
        var row = Assert.Single(report.GetProperty("page").GetProperty("items").EnumerateArray());
        Assert.Equal(("LandedCost", 20m, 40m), (row.GetProperty("sourceType").GetString(), row.GetProperty("amount").GetDecimal(), row.GetProperty("baseQty").GetDecimal()));
    }

    [Fact]
    public async Task LateCharge_WithTheSameIdempotencyKey_PostsOnce_AndTheNumbersAreUniqueBetweenDocuments()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        var (purchaseId, _) = await PurchaseOkAsync(w, p, 10m, 10m);
        var key = "lca-" + Tag();

        var first = await LateAsync(w, purchaseId, 5m, key: key);
        var second = await LateAsync(w, purchaseId, 5m, key: key);
        var third = await LateAsync(w, purchaseId, 7m);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.True(second.IsSuccessStatusCode);
        Assert.Equal((await JsonAsync(first)).GetProperty("id").GetGuid(), (await JsonAsync(second)).GetProperty("id").GetGuid());
        var numbers = (await GetOkAsync(w, $"/api/v1/purchases/{purchaseId}/cost-adjustments")).EnumerateArray().Select(a => a.GetProperty("adjustmentNo").GetString()).ToList();
        Assert.Equal(2, numbers.Count);
        Assert.Equal(2, numbers.Distinct().Count());
        Assert.True(third.IsSuccessStatusCode);
        Assert.Equal(11.2m, (await GetOkAsync(w, $"/api/v1/purchases/{purchaseId}")).GetProperty("lines")[0].GetProperty("batchUnitCostNow").GetDecimal()); // 10 + 0.5 + 0.7: the repeated key posted once
    }

    [Fact]
    public async Task LateCharge_Validation_IsA400OnTheField_AndAnUnknownPurchaseIs404()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        var (purchaseId, _) = await PurchaseOkAsync(w, p, 10m, 10m);
        var freight = await TypeIdAsync(w, "Freight");

        await AssertFieldAsync(await w.SendAsync(HttpMethod.Post, $"/api/v1/purchases/{purchaseId}/cost-adjustments", new CostAdjustmentRequest(Today, "No charges", [])), "charges");
        await AssertFieldAsync(await w.SendAsync(HttpMethod.Post, $"/api/v1/purchases/{purchaseId}/cost-adjustments", new CostAdjustmentRequest(Today, "Zero", [new PurchaseChargeRequest(freight, 0m)])), "charges[0].amount");
        await AssertFieldAsync(await w.SendAsync(HttpMethod.Post, $"/api/v1/purchases/{purchaseId}/cost-adjustments", new CostAdjustmentRequest(Today, "  ", [new PurchaseChargeRequest(freight, 5m)])), "reason");
        await AssertFieldAsync(await w.SendAsync(HttpMethod.Post, $"/api/v1/purchases/{purchaseId}/cost-adjustments", new CostAdjustmentRequest(Today.AddDays(30), "Future", [new PurchaseChargeRequest(freight, 5m)])), "adjustmentDate");
        await AssertFieldAsync(await w.SendAsync(HttpMethod.Post, $"/api/v1/purchases/{purchaseId}/cost-adjustments", new CostAdjustmentRequest(Today.AddDays(-400), "Before the purchase", [new PurchaseChargeRequest(freight, 5m)])), "adjustmentDate");
        Assert.Equal(HttpStatusCode.NotFound, (await LateAsync(w, Guid.NewGuid(), 5m)).StatusCode);
        Assert.Equal(10m, (await StockOfAsync(w, p)).BatchCost);
    }

    [Fact]
    public async Task Reversal_TakesTheIncrementOffTheRemainingStock_ZeroesTheVarianceTotal_AndASecondReversalIsRefused()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        var (purchaseId, _) = await PurchaseOkAsync(w, p, 100m, 10m);
        await SellOkAsync(w, p, 40m);
        var adjustment = await LateOkAsync(w, purchaseId, 50m);
        var id = adjustment.GetProperty("id").GetGuid();

        var reversal = await ReverseAsync(w, id);

        Assert.Equal(HttpStatusCode.Created, reversal.StatusCode);
        var json = await JsonAsync(reversal);
        Assert.Equal(("Reversal", id, -50m, -30m, -20m), (json.GetProperty("kind").GetString(), json.GetProperty("reversesAdjustmentId").GetGuid(), json.GetProperty("totalAmount").GetDecimal(),
            json.GetProperty("capitalisedAmount").GetDecimal(), json.GetProperty("varianceAmount").GetDecimal()));
        Assert.Equal((60m, 10m, 10m, 60m), await StockOfAsync(w, p));
        Assert.Equal(HttpStatusCode.BadRequest, (await ReverseAsync(w, id)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReverseAsync(w, json.GetProperty("id").GetGuid())).StatusCode); // a reversal is not itself reversible
        Assert.Equal(HttpStatusCode.NotFound, (await ReverseAsync(w, Guid.NewGuid())).StatusCode);
        Assert.NotEqual(JsonValueKind.Null, (await GetOkAsync(w, $"/api/v1/purchase-cost-adjustments/{id}")).GetProperty("reversedAt").ValueKind);

        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        Assert.Equal(0m, await db.CostVariances.Where(v => v.ProductId == p.Id).SumAsync(v => v.Amount)); // +20 then -20
        Assert.Equal([CostVarianceSourceType.LandedCost, CostVarianceSourceType.LandedCostReversal], await db.CostVariances.Where(v => v.ProductId == p.Id).OrderBy(v => v.OccurredAt).Select(v => v.SourceType).ToListAsync());
        Assert.Contains(await db.AuditEvents.AsNoTracking().Where(a => a.TargetId == id).Select(a => a.Action).ToListAsync(), a => a == MarginAuditActions.CostAdjustmentReversed);
        var detail = await GetOkAsync(w, $"/api/v1/purchases/{purchaseId}");
        Assert.Contains(detail.GetProperty("charges").EnumerateArray(), c => c.GetProperty("amount").GetDecimal() < 0 && c.GetProperty("costAdjustmentNo").GetString() == json.GetProperty("adjustmentNo").GetString());
        await StockInvariants.AssertHoldAsync(db);
    }

    [Fact]
    public async Task PurchaseCancel_IsRefusedWhileALandedCostAdjustmentIsNotReversed_AC32_AndWorksAfterTheReversal()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        var (purchaseId, _) = await PurchaseOkAsync(w, p, 10m, 10m);
        var adjustment = await LateOkAsync(w, purchaseId, 5m);

        var blocked = await w.SendAsync(HttpMethod.Post, $"/api/v1/purchases/{purchaseId}/cancel");

        Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);
        var title = await TitleAsync(blocked);
        Assert.Contains("reverse landed-cost adjustment " + adjustment.GetProperty("adjustmentNo").GetString(), title);
        Check(await ReverseAsync(w, adjustment.GetProperty("id").GetGuid()), "reverse");
        Assert.Equal(HttpStatusCode.NoContent, (await w.SendAsync(HttpMethod.Post, $"/api/v1/purchases/{purchaseId}/cancel")).StatusCode);
        Assert.Equal("Cancelled", (await GetOkAsync(w, $"/api/v1/purchases/{purchaseId}")).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await LateAsync(w, purchaseId, 5m)).StatusCode); // no landed cost on a cancelled purchase
    }

    [Fact]
    public async Task PurchaseReturn_AfterAnAdjustment_CreditsTheOriginalValue_RecordsTheLandedShareAsVariance_AndNeverExceedsTheRemainingQuantity_AC33()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        var (purchaseId, lineId) = await PurchaseOkAsync(w, p, 100m, 10m);
        await LateOkAsync(w, purchaseId, 100m); // batch cost 11

        var response = await w.SendAsync(HttpMethod.Post, "/api/v1/purchase-returns", new CreatePurchaseReturnRequest(purchaseId, Today, "Damaged", [new PurchaseReturnLineRequest(lineId, null, 10m)]));
        Check(response, "purchase return");

        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId))
        {
            var line = await db.PurchaseReturnLines.AsNoTracking().SingleAsync(l => l.PurchaseOrderLineId == lineId);
            Assert.Equal((110m, 100m), (line.CostRemoved, line.TaxableValue)); // stock leaves at 11, the supplier credits 10 x 10
            var variance = await db.CostVariances.AsNoTracking().SingleAsync(v => v.ProductId == p.Id && v.SourceType == CostVarianceSourceType.PurchaseReturn);
            Assert.Equal((10m, 10m), (variance.Amount, variance.BaseQty));
        }
        Assert.Equal(90m, (await StockOfAsync(w, p)).Qoh);
        var tooMuch = await w.SendAsync(HttpMethod.Post, "/api/v1/purchase-returns", new CreatePurchaseReturnRequest(purchaseId, Today, "Too much", [new PurchaseReturnLineRequest(lineId, null, 95m)]));
        Assert.Equal(HttpStatusCode.BadRequest, tooMuch.StatusCode);
        var rows = await GetOkAsync(w, $"/api/v1/reports/cost-variances?{Range}&productId={p.Id}&sourceType=PurchaseReturn");
        Assert.Equal(10m, rows.GetProperty("totalAmount").GetDecimal());
    }

    [Fact]
    public async Task SalesReturn_OfUnitsSoldBeforeTheReCost_WritesANegativeVariance_DQ4()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        var (purchaseId, _) = await PurchaseOkAsync(w, p, 100m, 10m);
        var (invoiceId, lineId) = await SellOkAsync(w, p, 10m);
        await LateOkAsync(w, purchaseId, 100m); // 90 remaining: batch cost 11; the 10 sold carry a variance of 10

        var response = await w.SendAsync(HttpMethod.Post, "/api/v1/sales-returns", new CreateSaleReturnRequest(invoiceId, Today, "Wrong item", [new SaleReturnLineRequest(lineId, null, 5m)]));
        Check(response, "sales return");

        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var rows = await db.CostVariances.AsNoTracking().Where(v => v.ProductId == p.Id).OrderBy(v => v.OccurredAt).ToListAsync();
        Assert.Equal([(CostVarianceSourceType.LandedCost, 10m), (CostVarianceSourceType.SalesReturn, -5m)], rows.Select(v => (v.SourceType, v.Amount)));
        Assert.Equal(5m, Assert.Single(rows, v => v.SourceType == CostVarianceSourceType.SalesReturn).BaseQty);
        Assert.Equal(50m, (await db.SalesReturnLines.AsNoTracking().SingleAsync(l => l.SalesInvoiceLineId == lineId)).CostRestored); // COGS gives back the invoice's own cost
        Assert.Equal(95m, (await StockOfAsync(w, p)).Qoh);
    }

    /// <summary>
    /// DEFECT (reported to the lead): a sale CANCELLED after a re-cost puts all units back at the new batch cost (inventory value 1,050 = 1,000 + the whole 50 freight) but leaves the 20 variance
    /// written for the 40 sold units, so that share of the freight is counted twice (a sales RETURN writes the offsetting negative variance, DQ4; a cancellation writes none).
    /// </summary>
    [Fact]
    public async Task SaleCancel_AfterAReCost_RestoresStockAtTheNewCost_AndNetsTheVarianceToZero()
    {
        var w = await GetAsync(postgres);
        var p = await NewProductAsync(w);
        var (purchaseId, _) = await PurchaseOkAsync(w, p, 100m, 10m);
        var (invoiceId, _) = await SellOkAsync(w, p, 40m);
        await LateOkAsync(w, purchaseId, 50m); // capitalised 30 on the 60 left, variance 20 for the 40 sold

        var cancel = await w.SendAsync(HttpMethod.Post, $"/api/v1/sales/{invoiceId}/cancel");

        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        var stock = await StockOfAsync(w, p);
        Assert.Equal((100m, 10.5m, 10.5m, 100m), stock);
        Assert.Equal(1050m, stock.Qoh * stock.Cost);
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var netVariance = await db.CostVariances.Where(v => v.ProductId == p.Id).SumAsync(v => v.Amount);
        Assert.Equal(0m, netVariance); // inventory already holds the whole freight, so no write-off may remain
    }

    [Fact]
    public async Task LateCharge_RevaluesTheAverageCostAtEachLocationHoldingTheBatch_AndAdjustsEachByItsOwnQuantity()
    {
        var w = await BranchApiWorld.CreateDedicatedAsync(postgres); // hand-moves stock between stores, so the shared world's reconciliation is not touched
        var p = await NewProductAsync(w);
        var (purchaseId, _) = await PurchaseOkAsync(w, p, 100m, 10m);
        var (branch2, _) = await w.NewBranchAsync();
        Guid main, store2;
        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId))
        {
            main = await StockSeed.StoreOfAsync(db, w.MainId);
            store2 = await StockSeed.StoreOfAsync(db, branch2);
            var batch = await db.PurchaseBatches.SingleAsync(b => b.ProductId == p.Id);
            (await db.StockItems.SingleAsync(s => s.StockLocationId == main && s.ProductId == p.Id)).QuantityOnHand -= 30m;
            (await db.BatchLocationBalances.SingleAsync(x => x.PurchaseBatchId == batch.Id && x.StockLocationId == main)).RemainingBaseQty -= 30m;
            db.StockItems.Add(new StockItem { CompanyId = w.CompanyId, StockLocationId = store2, ProductId = p.Id, QuantityOnHand = 30m, AverageCost = 10m });
            await db.SaveChangesAsync();
            db.BatchLocationBalances.Add(new BatchLocationBalance { CompanyId = w.CompanyId, PurchaseBatchId = batch.Id, StockLocationId = store2, ProductId = p.Id, RemainingBaseQty = 30m });
            await db.SaveChangesAsync();
        }

        var adjustment = await LateOkAsync(w, purchaseId, 100m);

        Assert.Equal((100m, 0m), (adjustment.GetProperty("capitalisedAmount").GetDecimal(), adjustment.GetProperty("varianceAmount").GetDecimal()));
        var perLocation = adjustment.GetProperty("lines").EnumerateArray().Where(l => l.GetProperty("stockLocationId").ValueKind != JsonValueKind.Null)
            .ToDictionary(l => l.GetProperty("stockLocationId").GetGuid(), l => (Qty: l.GetProperty("baseQty").GetDecimal(), Change: l.GetProperty("valueChange").GetDecimal()));
        Assert.Equal((70m, 70m), perLocation[main]);
        Assert.Equal((30m, 30m), perLocation[store2]);
        await using var check = w.Host.Database.CreateDbContext(w.CompanyId);
        Assert.Equal([11m, 11m], await check.StockItems.AsNoTracking().Where(s => s.ProductId == p.Id && s.QuantityOnHand > 0).Select(s => s.AverageCost).ToListAsync());
        Assert.Equal(11m, (await check.PurchaseBatches.AsNoTracking().SingleAsync(b => b.ProductId == p.Id)).UnitCost);
    }

    // ---- markup rules -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MarkupRules_CreateListUpdateDeactivate_AreAudited_AndTheKeyIsUniqueAndFixed_AC1_AC3_AC4()
    {
        var w = await GetAsync(postgres);
        var (category, sub) = await CategoryAsync(w);

        var created = await w.Admin.PostAsJsonAsync("/api/v1/markup-rules", new SaveMarkupRuleRequest(category, null, null, 12m, MarkupRoundingMode.Nearest1, RoundingDirection.Nearest), ApiHost.Json);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var rule = await JsonAsync(created);
        var id = rule.GetProperty("id").GetGuid();
        Assert.Equal((12m, "Nearest1", true), (rule.GetProperty("markupPercent").GetDecimal(), rule.GetProperty("roundingMode").GetString(), rule.GetProperty("isActive").GetBoolean()));
        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId))
        {
            var audit = await db.AuditEvents.AsNoTracking().SingleAsync(a => a.Action == MarginAuditActions.MarkupRuleCreated && a.TargetId == id);
            Assert.Equal(w.AdminId, audit.ActorUserId);
            Assert.Equal(12m, Field(audit.After, "markupPercent").GetDecimal());
        }

        await AssertFieldAsync(await w.Admin.PostAsJsonAsync("/api/v1/markup-rules", new SaveMarkupRuleRequest(category, null, null, 15m), ApiHost.Json), "categoryId"); // AC-4
        await AssertFieldAsync(await w.Admin.PostAsJsonAsync("/api/v1/markup-rules", new SaveMarkupRuleRequest(category, sub, PriceLevel.Wholesale, -5m), ApiHost.Json), "markupPercent"); // AC-3
        await AssertFieldAsync(await w.Admin.PostAsJsonAsync("/api/v1/markup-rules", new SaveMarkupRuleRequest(category, sub, PriceLevel.Wholesale, 1000.5m), ApiHost.Json), "markupPercent");
        await AssertFieldAsync(await w.Admin.PostAsJsonAsync("/api/v1/markup-rules", new SaveMarkupRuleRequest(category, sub, PriceLevel.Wholesale, 5.00001m), ApiHost.Json), "markupPercent");
        var (otherCategory, otherSub) = await CategoryAsync(w);
        await AssertFieldAsync(await w.Admin.PostAsJsonAsync("/api/v1/markup-rules", new SaveMarkupRuleRequest(category, otherSub, null, 5m), ApiHost.Json), "subcategoryId");
        Assert.Equal(1, (await GetOkAsync(w, $"/api/v1/markup-rules?categoryId={category}")).GetArrayLength());

        // The Rice rule beside the Grocery rule is a different key; the key cannot change on PUT.
        var subRule = await JsonAsync(await w.Admin.PostAsJsonAsync("/api/v1/markup-rules", new SaveMarkupRuleRequest(category, sub, null, 8m), ApiHost.Json));
        var updated = await w.Admin.PutAsJsonAsync($"/api/v1/markup-rules/{id}", new SaveMarkupRuleRequest(category, null, null, 20m, MarkupRoundingMode.EndIn9, RoundingDirection.Up), ApiHost.Json);
        Check(updated, "update");
        Assert.Equal((20m, "EndIn9", "Up"), ((await JsonAsync(updated)).GetProperty("markupPercent").GetDecimal(), (await JsonAsync(updated)).GetProperty("roundingMode").GetString(), (await JsonAsync(updated)).GetProperty("roundingDirection").GetString()));
        var moved = await w.Admin.PutAsJsonAsync($"/api/v1/markup-rules/{id}", new SaveMarkupRuleRequest(otherCategory, null, null, 20m), ApiHost.Json);
        Assert.Equal(HttpStatusCode.BadRequest, moved.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Admin.PutAsJsonAsync($"/api/v1/markup-rules/{Guid.NewGuid()}", new SaveMarkupRuleRequest(category, null, null, 1m), ApiHost.Json)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.DeleteAsync($"/api/v1/markup-rules/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.DeleteAsync($"/api/v1/markup-rules/{id}")).StatusCode); // idempotent
        Assert.Equal(HttpStatusCode.NotFound, (await w.Admin.DeleteAsync($"/api/v1/markup-rules/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal([subRule.GetProperty("id").GetGuid()], (await GetOkAsync(w, $"/api/v1/markup-rules?categoryId={category}&active=true")).EnumerateArray().Select(r => r.GetProperty("id").GetGuid()));
        Assert.Equal(1, (await GetOkAsync(w, $"/api/v1/markup-rules?categoryId={category}&active=false")).GetArrayLength());
        // A deactivated rule frees its key.
        Assert.Equal(HttpStatusCode.Created, (await w.Admin.PostAsJsonAsync("/api/v1/markup-rules", new SaveMarkupRuleRequest(category, null, null, 9m), ApiHost.Json)).StatusCode);
        await using var check = w.Host.Database.CreateDbContext(w.CompanyId);
        Assert.Contains(await check.AuditEvents.AsNoTracking().Where(a => a.TargetId == id).Select(a => a.Action).ToListAsync(), a => a == MarginAuditActions.MarkupRuleDeactivated);
        Assert.Contains(await check.AuditEvents.AsNoTracking().Where(a => a.TargetId == id).Select(a => a.Action).ToListAsync(), a => a == MarginAuditActions.MarkupRuleUpdated);
    }

    [Fact]
    public async Task MarkupRules_AUserLimitedToSomeBranches_CanReadButNotWrite_DQ1()
    {
        var w = await GetAsync(postgres);
        var (branch, _) = await w.NewBranchAsync();
        var (category, _) = await CategoryAsync(w);
        var rule = await JsonAsync(await w.Admin.PostAsJsonAsync("/api/v1/markup-rules", new SaveMarkupRuleRequest(category, null, null, 10m), ApiHost.Json));
        var limited = await BranchUserAsync(w, [branch], "Inventory.Price", "Inventory.View");

        Assert.Equal(HttpStatusCode.OK, (await limited.Client.GetAsync($"/api/v1/markup-rules?categoryId={category}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.Client.PostAsJsonAsync("/api/v1/markup-rules", new SaveMarkupRuleRequest(category, null, PriceLevel.Special, 5m), ApiHost.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.Client.PutAsJsonAsync($"/api/v1/markup-rules/{rule.GetProperty("id").GetGuid()}", new SaveMarkupRuleRequest(category, null, null, 99m), ApiHost.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await limited.Client.DeleteAsync($"/api/v1/markup-rules/{rule.GetProperty("id").GetGuid()}")).StatusCode);
        var unchanged = (await GetOkAsync(w, $"/api/v1/markup-rules?categoryId={category}")).EnumerateArray().Single();
        Assert.Equal((10m, true), (unchanged.GetProperty("markupPercent").GetDecimal(), unchanged.GetProperty("isActive").GetBoolean()));
    }

    [Fact]
    public async Task Pricing_TheGridSuggestsTheRulePriceNextToTheCurrentOne_AndAPurchaseNeverChangesAPrice_AC5_AC6()
    {
        var w = await GetAsync(postgres);
        var (category, _) = await CategoryAsync(w);
        var p = await NewProductAsync(w, category, null, price: 99m);
        Check(await w.Admin.PostAsJsonAsync("/api/v1/markup-rules", new SaveMarkupRuleRequest(category, null, null, 25m, MarkupRoundingMode.Nearest1), ApiHost.Json), "rule");

        await PurchaseOkAsync(w, p, 10m, 80m); // cost 80 per base unit

        var row = (await GetOkAsync(w, $"/api/v1/pricing?search={p.Sku}")).EnumerateArray().Single(r => r.GetProperty("productUnitId").GetGuid() == p.UnitId);
        Assert.Equal(99m, row.GetProperty("currentPrice").GetDecimal()); // AC-6: receiving goods changed no price
        Assert.Equal(80m, row.GetProperty("latestCostPerUnit").GetDecimal());
        Assert.Equal(100m, row.GetProperty("rulePrice").GetDecimal()); // AC-5: 80 x 1.25
        Assert.NotEqual(JsonValueKind.Null, row.GetProperty("ruleId").ValueKind);
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        Assert.Equal(1, await db.SellingPrices.CountAsync(s => s.ProductUnitId == p.UnitId));
    }

    // ---- bulk price runs ----------------------------------------------------------------------------------------------------

    private static BulkPreviewRequest Preview(IEnumerable<Prod> products, PriceChangeMethod method = PriceChangeMethod.AdjustPercent, decimal? percent = -25m, Guid? branch = null) =>
        new(PriceLevel.Retail, branch, method, percent, null, null, new BulkFiltersRequest(ProductIds: products.Select(p => p.Id).ToList()), "Season change");

    private static async Task<(Guid BatchId, JsonElement Json)> PreviewOkAsync(BranchApiWorld w, BulkPreviewRequest request, HttpClient? client = null)
    {
        var response = await (client ?? w.Admin).PostAsJsonAsync("/api/v1/pricing/bulk/previews", request, ApiHost.Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await JsonAsync(response);
        return (json.GetProperty("batchId").GetGuid(), json);
    }

    private static async Task<decimal?> OpenPriceAsync(BranchApiWorld w, Prod p, Guid? branch = null)
    {
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        return await db.SellingPrices.AsNoTracking().Where(s => s.ProductUnitId == p.UnitId && s.EffectiveTo == null && s.BranchId == branch && s.PriceLevel == PriceLevel.Retail).Select(s => (decimal?)s.Price).SingleOrDefaultAsync();
    }

    [Fact]
    public async Task Bulk_PreviewWritesNothing_ThenApplyReportsStaleAndBelowCostRows_StoresItsResult_AndWritesHistoryAndAudit_AC7_AC11_AC12_AC16()
    {
        var w = await GetAsync(postgres);
        var a = await NewProductAsync(w, price: 20m);
        var b = await NewProductAsync(w, price: 20m);
        var c = await NewProductAsync(w, price: 12m);
        foreach (var p in new[] { a, b, c }) await PurchaseOkAsync(w, p, 10m, 10m);

        var (batchId, preview) = await PreviewOkAsync(w, Preview([a, b, c])); // -25%: A and B to 15, C to 9 (below its cost of 10)
        Assert.Equal((3, 3, 1), (preview.GetProperty("counts").GetProperty("total").GetInt32(), preview.GetProperty("counts").GetProperty("changed").GetInt32(), preview.GetProperty("flags").GetProperty("belowCost").GetInt32()));
        Assert.Equal([20m, 20m, 12m], [(await OpenPriceAsync(w, a))!.Value, (await OpenPriceAsync(w, b))!.Value, (await OpenPriceAsync(w, c))!.Value]); // AC-7: no price changed
        var lines = preview.GetProperty("page").GetProperty("items").EnumerateArray().ToList();
        var lineC = lines.Single(l => l.GetProperty("productUnitId").GetGuid() == c.UnitId);
        Assert.Equal((12m, 9m, 10m, true), (lineC.GetProperty("oldPrice").GetDecimal(), lineC.GetProperty("newPrice").GetDecimal(), lineC.GetProperty("costPerUnit").GetDecimal(), lineC.GetProperty("belowCost").GetBoolean()));

        Check(await SetPriceAsync(w, b, 25m), "another user changes B after the preview"); // AC-11
        var applied = await w.Admin.PostAsJsonAsync($"/api/v1/pricing/bulk/{batchId}/apply", new BulkApplyRequest(false), ApiHost.Json);
        Check(applied, "apply");
        var result = await JsonAsync(applied);
        Assert.Equal((1, 1, 0, 1, 0), (result.GetProperty("applied").GetInt32(), result.GetProperty("stale").GetInt32(), result.GetProperty("unchanged").GetInt32(), result.GetProperty("skipped").GetInt32(), result.GetProperty("failed").GetArrayLength()));
        Assert.Equal([15m, 25m, 12m], [(await OpenPriceAsync(w, a))!.Value, (await OpenPriceAsync(w, b))!.Value, (await OpenPriceAsync(w, c))!.Value]);

        // The result is stored: applying again returns it and writes nothing more.
        var again = await JsonAsync(await w.Admin.PostAsJsonAsync($"/api/v1/pricing/bulk/{batchId}/apply", new BulkApplyRequest(false), ApiHost.Json));
        Assert.Equal((1, 1, 1), (again.GetProperty("applied").GetInt32(), again.GetProperty("stale").GetInt32(), again.GetProperty("skipped").GetInt32()));

        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var rows = await db.SellingPrices.AsNoTracking().Where(s => s.ProductUnitId == a.UnitId).OrderBy(s => s.EffectiveFrom).ToListAsync();
        Assert.Equal([20m, 15m], rows.Select(r => r.Price));
        Assert.Equal((PriceChangeSource.Bulk, batchId), (rows[1].ChangeSource, rows[1].PriceChangeBatchId));
        Assert.Equal(rows[1].EffectiveFrom, rows[0].EffectiveTo); // the previous row closed at the instant the new one opened
        Assert.Equal(1, await db.SellingPrices.CountAsync(s => s.ProductUnitId == a.UnitId && s.EffectiveTo == null));
        var audit = (await db.AuditEvents.AsNoTracking().Where(e => e.Action == PriceAuditActions.Changed && e.TargetId == a.Id).ToListAsync())
            .Single(e => Field(e.After, "batchId").ValueKind == JsonValueKind.String && Field(e.After, "batchId").GetGuid() == batchId);
        Assert.Equal(batchId, Field(audit.After, "batchId").GetGuid());
        Assert.Equal("bulk", Field(audit.After, "source").GetString()!.ToLowerInvariant());
        Assert.Equal(15m, Field(audit.After, "price").GetDecimal());
        Assert.Equal(20m, Field(audit.Before, "price").GetDecimal());
        var run = await db.PriceChangeBatches.AsNoTracking().SingleAsync(x => x.Id == batchId);
        Assert.Equal((PriceChangeBatchStatus.Applied, 1, 1, 1), (run.Status, run.AppliedCount, run.StaleCount, run.SkippedCount));

        // The run is listed with its counts, for its creator.
        var listed = await GetOkAsync(w, $"/api/v1/pricing/bulk/{batchId}");
        Assert.Equal("Applied", listed.GetProperty("status").GetString());
        Assert.Contains((await GetOkAsync(w, "/api/v1/pricing/bulk?pageSize=100")).GetProperty("items").EnumerateArray(), r => r.GetProperty("batchId").GetGuid() == batchId);
    }

    [Fact]
    public async Task Bulk_BelowCostRows_AreWrittenOnlyWithTheAcknowledgement_AC16()
    {
        var w = await GetAsync(postgres);
        var c = await NewProductAsync(w, price: 12m);
        await PurchaseOkAsync(w, c, 10m, 10m);

        var (refused, _) = await PreviewOkAsync(w, Preview([c]));
        var noAck = await JsonAsync(await w.Admin.PostAsJsonAsync($"/api/v1/pricing/bulk/{refused}/apply", new BulkApplyRequest(false), ApiHost.Json));
        Assert.Equal((0, 1), (noAck.GetProperty("applied").GetInt32(), noAck.GetProperty("skipped").GetInt32()));
        Assert.Equal(12m, await OpenPriceAsync(w, c));

        var (batchId, _) = await PreviewOkAsync(w, Preview([c]));
        var ack = await JsonAsync(await w.Admin.PostAsJsonAsync($"/api/v1/pricing/bulk/{batchId}/apply", new BulkApplyRequest(true), ApiHost.Json));
        Assert.Equal(1, ack.GetProperty("applied").GetInt32());
        Assert.Equal(9m, await OpenPriceAsync(w, c));
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        Assert.True((await db.PriceChangeBatches.AsNoTracking().SingleAsync(x => x.Id == batchId)).AcknowledgedBelowCost);
    }

    [Fact]
    public async Task Bulk_ARunLeftApplying_IsResumedByTheNextApply_AnExpiredPreviewIsRefused_AndOnlyTheCreatorMayApply()
    {
        var w = await GetAsync(postgres);
        var a = await NewProductAsync(w, price: 20m);
        var b = await NewProductAsync(w, price: 20m);
        foreach (var p in new[] { a, b }) await PurchaseOkAsync(w, p, 10m, 10m);
        var (batchId, _) = await PreviewOkAsync(w, Preview([a, b], percent: -10m));
        var stranger = await w.Host.LimitedClientAsync(w.Admin, "Inventory.Price");

        var other = await stranger.PostAsJsonAsync($"/api/v1/pricing/bulk/{batchId}/apply", new BulkApplyRequest(false), ApiHost.Json);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/pricing/bulk/previews/{batchId}/lines")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Admin.GetAsync($"/api/v1/pricing/bulk/previews/{batchId}/lines?status=Pending&pageSize=1")).StatusCode);

        // A crash after the first product: that line is Applied, the run says Applying, the preview has since expired. The next apply finishes the pending line only.
        Check(await w.Admin.PostAsJsonAsync($"/api/v1/pricing/bulk/{batchId}/apply", new BulkApplyRequest(false), ApiHost.Json), "first apply");
        await CompanyMigrations.ExecuteAsync(w.Host.Database, $"""
            UPDATE "PriceChangeBatches" SET "Status" = 'Applying', "AppliedAt" = NULL, "ExpiresAt" = now() - interval '1 hour' WHERE "Id" = '{batchId}';
            UPDATE "PriceChangeBatchLines" SET "Status" = 'Pending', "SellingPriceId" = NULL WHERE "BatchId" = '{batchId}' AND "ProductUnitId" = '{b.UnitId}';
            DELETE FROM "SellingPrices" WHERE "ProductUnitId" = '{b.UnitId}' AND "PriceChangeBatchId" = '{batchId}';
            UPDATE "SellingPrices" SET "EffectiveTo" = NULL WHERE "ProductUnitId" = '{b.UnitId}' AND "Price" = 20 AND "EffectiveTo" IS NOT NULL;
            """);
        var resumed = await JsonAsync(await w.Admin.PostAsJsonAsync($"/api/v1/pricing/bulk/{batchId}/apply", new BulkApplyRequest(false), ApiHost.Json));
        Assert.Equal(2, resumed.GetProperty("applied").GetInt32());
        Assert.Equal([18m, 18m], [(await OpenPriceAsync(w, a))!.Value, (await OpenPriceAsync(w, b))!.Value]);
        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId))
        {
            Assert.Equal(PriceChangeBatchStatus.Applied, (await db.PriceChangeBatches.AsNoTracking().SingleAsync(x => x.Id == batchId)).Status);
            Assert.Equal(1, await db.SellingPrices.CountAsync(s => s.ProductUnitId == a.UnitId && s.EffectiveTo == null)); // the finished product was not written twice
        }

        var (expired, _) = await PreviewOkAsync(w, Preview([a], percent: -10m));
        await CompanyMigrations.ExecuteAsync(w.Host.Database, $"""UPDATE "PriceChangeBatches" SET "ExpiresAt" = now() - interval '1 minute' WHERE "Id" = '{expired}'""");
        await AssertFieldAsync(await w.Admin.PostAsJsonAsync($"/api/v1/pricing/bulk/{expired}/apply", new BulkApplyRequest(false), ApiHost.Json), "batchId");
        Assert.Equal(18m, await OpenPriceAsync(w, a));
    }

    [Fact]
    public async Task Bulk_PreviewValidation_IsA400OnTheField_AndNothingIsStored()
    {
        var w = await GetAsync(postgres);
        var a = await NewProductAsync(w, price: 20m);
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var runs = await db.PriceChangeBatches.CountAsync();

        await AssertFieldAsync(await w.Admin.PostAsJsonAsync("/api/v1/pricing/bulk/previews", Preview([a], percent: null), ApiHost.Json), "percent");
        await AssertFieldAsync(await w.Admin.PostAsJsonAsync("/api/v1/pricing/bulk/previews", Preview([a], percent: -150m), ApiHost.Json), "percent");
        await AssertFieldAsync(await w.Admin.PostAsJsonAsync("/api/v1/pricing/bulk/previews", Preview([a]) with { Reason = " " }, ApiHost.Json), "reason");
        await AssertFieldAsync(await w.Admin.PostAsJsonAsync("/api/v1/pricing/bulk/previews", Preview([new Prod(Guid.NewGuid(), Guid.NewGuid(), "x", "x")]), ApiHost.Json), "filters");
        Assert.Equal(runs, await db.PriceChangeBatches.CountAsync());
    }

    [Fact]
    public async Task Bulk_MoreThanFiveThousandUnits_IsRefusedOnFilters_AndNothingIsStored_AC17()
    {
        var w = await BranchApiWorld.CreateDedicatedAsync(postgres); // 5,001 extra products would pollute the shared world
        await CompanyMigrations.ExecuteAsync(w.Host.Database, """
            CREATE TEMP TABLE _m AS SELECT g AS n, gen_random_uuid() AS pid FROM generate_series(1, 5001) g;
            CREATE TEMP TABLE _np AS SELECT p.*, m.n AS _n, m.pid AS _pid FROM "Products" p CROSS JOIN _m m WHERE p."Sku" = 'STN-PEN';
            UPDATE _np SET "Id" = _pid, "Sku" = 'BULK-' || _n, "Name" = 'Bulk ' || _n;
            CREATE TEMP TABLE _nu AS SELECT u.*, m.pid AS _pid FROM "ProductUnits" u JOIN "Products" p ON p."Id" = u."ProductId" CROSS JOIN _m m WHERE p."Sku" = 'STN-PEN' AND u."IsBaseUnit";
            ALTER TABLE _np DROP COLUMN _n, DROP COLUMN _pid;
            INSERT INTO "Products" SELECT * FROM _np;
            UPDATE _nu SET "Id" = gen_random_uuid(), "ProductId" = _pid, "Barcode" = NULL;
            ALTER TABLE _nu DROP COLUMN _pid;
            INSERT INTO "ProductUnits" SELECT * FROM _nu;
            """);

        var response = await w.Admin.PostAsJsonAsync("/api/v1/pricing/bulk/previews",
            new BulkPreviewRequest(PriceLevel.Retail, null, PriceChangeMethod.AdjustPercent, 5m, null, null, new BulkFiltersRequest(), "Everything"), ApiHost.Json);

        await AssertFieldAsync(response, "filters");
        Assert.Contains("5000", await response.Content.ReadAsStringAsync());
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        Assert.Equal(0, await db.PriceChangeBatches.CountAsync());
        Assert.Equal(0, await db.PriceChangeBatchLines.CountAsync());
    }

    [Fact]
    public async Task Bulk_ABranchLimitedUser_CannotRunCompanyScope_AndRunsOnlyTheirBranch_AC13_AC14()
    {
        var w = await GetAsync(postgres);
        var (branch, _) = await w.NewBranchAsync();
        var (otherBranch, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w, price: 20m);
        await PurchaseOkAsync(w, p, 10m, 10m);
        var user = await BranchUserAsync(w, [branch], "Inventory.Price", "Inventory.View");

        var company = await user.Client.PostAsJsonAsync("/api/v1/pricing/bulk/previews", Preview([p], PriceChangeMethod.OverCost, 50m), ApiHost.Json);
        Assert.Equal(HttpStatusCode.Forbidden, company.StatusCode);
        var elsewhere = await user.Client.PostAsJsonAsync("/api/v1/pricing/bulk/previews", Preview([p], PriceChangeMethod.OverCost, 50m, otherBranch), ApiHost.Json);
        Assert.True(elsewhere.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest, $"a branch the user cannot use must be refused, was {(int)elsewhere.StatusCode}"); // 400 on branchId by the R3b convention, or 403

        // AC-14: an adjust-by-percent run on a branch with no branch price skips the unit, and creates no row.
        var (skippedRun, skipped) = await PreviewOkAsync(w, Preview([p], PriceChangeMethod.AdjustPercent, -5m, branch), user.Client);
        Assert.Equal(1, skipped.GetProperty("counts").GetProperty("skipped").GetInt32());
        Assert.Equal(0, (await JsonAsync(await user.Client.PostAsJsonAsync($"/api/v1/pricing/bulk/{skippedRun}/apply", new BulkApplyRequest(false), ApiHost.Json))).GetProperty("applied").GetInt32());
        Assert.Null(await OpenPriceAsync(w, p, branch));

        // An over-cost run at their branch creates the BRANCH row only; the company price and the other branch are untouched.
        var (batchId, _) = await PreviewOkAsync(w, Preview([p], PriceChangeMethod.OverCost, 50m, branch), user.Client);
        Assert.Equal(1, (await JsonAsync(await user.Client.PostAsJsonAsync($"/api/v1/pricing/bulk/{batchId}/apply", new BulkApplyRequest(false), ApiHost.Json))).GetProperty("applied").GetInt32());
        Assert.Equal(15m, await OpenPriceAsync(w, p, branch));
        Assert.Equal(20m, await OpenPriceAsync(w, p));
        Assert.Null(await OpenPriceAsync(w, p, otherBranch));
        // The run is visible to them; the admin's company runs are not.
        var visible = (await GetOkAsync(w, "/api/v1/pricing/bulk?pageSize=100", user.Client)).GetProperty("items").EnumerateArray().Select(r => r.GetProperty("branchId").ValueKind).ToList();
        Assert.DoesNotContain(JsonValueKind.Null, visible);
    }

    // ---- price-change report ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PriceChangeReport_ShowsPredecessorClearRowsAndBatchFilter_NewestFirst_AC20_AC21_AC24_AC26()
    {
        var w = await GetAsync(postgres);
        var a = await NewProductAsync(w, price: 20m);
        await PurchaseOkAsync(w, a, 10m, 10m);
        var (batchId, _) = await PreviewOkAsync(w, Preview([a], percent: -10m));
        Check(await w.Admin.PostAsJsonAsync($"/api/v1/pricing/bulk/{batchId}/apply", new BulkApplyRequest(false), ApiHost.Json), "bulk apply"); // 20 -> 18, source Bulk
        Check(await SetPriceAsync(w, a, 22m), "manual change"); // 18 -> 22
        Check(await w.Admin.PutAsJsonAsync($"/api/v1/pricing/{a.UnitId}", new SetPriceRequest(25m, PriceLevel.Wholesale), ApiHost.Json), "wholesale price");
        Check(await w.Admin.DeleteAsync($"/api/v1/pricing/{a.UnitId}?level=Wholesale"), "clear it"); // the company Retail price itself cannot be cleared

        var report = await GetOkAsync(w, $"/api/v1/reports/price-changes?{Range}&productId={a.Id}");

        var rows = report.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(5, rows.Count);
        var times = rows.Select(r => r.GetProperty("changedAt").GetDateTimeOffset()).ToList();
        Assert.Equal(times.OrderByDescending(t => t), times); // newest first
        Assert.True(rows[0].GetProperty("cleared").GetBoolean()); // AC-21: the old price, no new price
        Assert.Equal((25m, JsonValueKind.Null, "Wholesale"), (rows[0].GetProperty("oldPrice").GetDecimal(), rows[0].GetProperty("newPrice").ValueKind, rows[0].GetProperty("level").GetString()));
        Assert.Equal((JsonValueKind.Null, 25m, "Wholesale"), (rows[1].GetProperty("oldPrice").ValueKind, rows[1].GetProperty("newPrice").GetDecimal(), rows[1].GetProperty("level").GetString()));
        Assert.Equal((18m, 22m, "Manual"), (rows[2].GetProperty("oldPrice").GetDecimal(), rows[2].GetProperty("newPrice").GetDecimal(), rows[2].GetProperty("source").GetString()));
        Assert.Equal((20m, 18m, "Bulk", batchId), (rows[3].GetProperty("oldPrice").GetDecimal(), rows[3].GetProperty("newPrice").GetDecimal(), rows[3].GetProperty("source").GetString(), rows[3].GetProperty("batchId").GetGuid()));
        Assert.Equal((JsonValueKind.Null, 20m), (rows[4].GetProperty("oldPrice").ValueKind, rows[4].GetProperty("newPrice").GetDecimal())); // the first price has no predecessor
        Assert.Equal(["company"], rows.Select(r => r.GetProperty("scope").GetString()).Distinct());
        Assert.Equal(w.AdminId, rows[0].GetProperty("userId").GetGuid());

        var byBatch = await GetOkAsync(w, $"/api/v1/reports/price-changes?{Range}&batchId={batchId}");
        Assert.Equal([batchId], byBatch.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("batchId").GetGuid()).Distinct());
        Assert.Equal(1, byBatch.GetProperty("items").GetArrayLength());

        // AC-24: a price written before R3c has no source and shows as "ManualEarlier".
        await CompanyMigrations.ExecuteAsync(w.Host.Database, $"""UPDATE "SellingPrices" SET "ChangeSource" = NULL, "PriceChangeBatchId" = NULL WHERE "ProductUnitId" = '{a.UnitId}' AND "Price" = 20""");
        var earlier = await GetOkAsync(w, $"/api/v1/reports/price-changes?{Range}&productId={a.Id}&level=Retail&priceScope=company");
        Assert.Contains(earlier.GetProperty("items").EnumerateArray(), r => r.GetProperty("source").GetString() == "ManualEarlier" && r.GetProperty("newPrice").GetDecimal() == 20m);
        var manual = await GetOkAsync(w, $"/api/v1/reports/price-changes?{Range}&productId={a.Id}&source=Manual");
        Assert.Equal(4, manual.GetProperty("items").GetArrayLength()); // the earlier row counts as manual, so do the clear and the wholesale price; the Bulk row does not
    }

    [Fact]
    public async Task PriceChangeReport_FiltersByLevelAndBranch_AndABranchScopedReaderSeesOnlyTheirBranches_AC22_AC23()
    {
        var w = await GetAsync(postgres);
        var (b1, _) = await w.NewBranchAsync();
        var (b2, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w, price: 20m);
        Check(await SetPriceAsync(w, p, 21m, b1), "B1 retail");
        Check(await SetPriceAsync(w, p, 22m, b2), "B2 retail");
        Check(await w.Admin.PutAsJsonAsync($"/api/v1/pricing/{p.UnitId}", new SetPriceRequest(30m, PriceLevel.Wholesale, b1), ApiHost.Json), "B1 wholesale");
        var user = await BranchUserAsync(w, [b1], "Inventory.Price", "Inventory.View");

        var wholesaleAtB1 = await JsonAsync(await w.SendAsync(HttpMethod.Get, $"/api/v1/reports/price-changes?{Range}&productId={p.Id}&level=Wholesale&branchId={b1}", null, b1)); // a branch filter is a READ-scope filter: the active branch must be it
        Assert.Equal([30m], wholesaleAtB1.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("newPrice").GetDecimal()));

        var seen = await GetOkAsync(w, $"/api/v1/reports/price-changes?{Range}&productId={p.Id}", user.Client);
        var rows = seen.GetProperty("items").EnumerateArray().ToList();
        // B1's own rows, plus the company row because this member holds company-level Inventory.Price (BR21); never the B2 row.
        Assert.Equal([20m, 21m, 30m], rows.Select(r => r.GetProperty("newPrice").GetDecimal()).OrderBy(x => x));
        Assert.All(rows, r => Assert.True(r.GetProperty("branchId").ValueKind == JsonValueKind.Null || r.GetProperty("branchId").GetGuid() == b1));
        Assert.Equal(HttpStatusCode.Forbidden, (await user.Client.GetAsync($"/api/v1/reports/price-changes?{Range}&branchId={b2}")).StatusCode);
        Assert.Equal(4, (await GetOkAsync(w, $"/api/v1/reports/price-changes?{Range}&productId={p.Id}")).GetProperty("items").GetArrayLength()); // the company reader sees all four rows
    }

    [Fact]
    public async Task PriceChangeReport_TheDateRangeIsRequiredAndAtMost92Days_AC25()
    {
        var w = await GetAsync(postgres);

        await AssertFieldAsync(await w.Admin.GetAsync($"/api/v1/reports/price-changes?dateFrom={Today.AddDays(-92):yyyy-MM-dd}&dateTo={Today:yyyy-MM-dd}"), "dateTo");
        await AssertFieldAsync(await w.Admin.GetAsync("/api/v1/reports/price-changes"), "dateFrom");
        await AssertFieldAsync(await w.Admin.GetAsync($"/api/v1/reports/price-changes?dateFrom={Today:yyyy-MM-dd}&dateTo={Today.AddDays(-1):yyyy-MM-dd}"), "dateTo");
        Assert.Equal(HttpStatusCode.OK, (await w.Admin.GetAsync($"/api/v1/reports/price-changes?dateFrom={Today.AddDays(-91):yyyy-MM-dd}&dateTo={Today:yyyy-MM-dd}")).StatusCode); // exactly 92 days
        var badScope = await w.Admin.GetAsync($"/api/v1/reports/price-changes?{Range}&priceScope=everywhere");
        Assert.Equal(HttpStatusCode.BadRequest, badScope.StatusCode);
        await AssertFieldAsync(await w.Admin.GetAsync($"/api/v1/reports/price-changes?{Range}&source=Import"), "source");
    }

    /// <summary>
    /// Regression guard: the report's row filter (company | branch) is <c>priceScope</c>; <c>scope</c> stays the read-scope parameter. The old <c>scope</c> name collided with the
    /// <c>[CompanyScopeRead]</c> read-scope parameter, which accepts only <c>company</c> or nothing and answers 400 <c>scope_invalid</c>, so the "Branch" scope can never be applied.
    /// </summary>
    [Fact]
    public async Task PriceChangeReport_ScopeFilter_BranchAndCompanyEachReturnOnlyTheirRows_AC22()
    {
        var w = await GetAsync(postgres);
        var (b1, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w, price: 20m);
        Check(await SetPriceAsync(w, p, 21m, b1), "branch retail");

        var company = await w.Admin.GetAsync($"/api/v1/reports/price-changes?{Range}&productId={p.Id}&priceScope=company");
        var branch = await w.Admin.GetAsync($"/api/v1/reports/price-changes?{Range}&productId={p.Id}&priceScope=branch");

        Assert.Equal(HttpStatusCode.OK, company.StatusCode);
        Assert.Equal([20m], (await JsonAsync(company)).GetProperty("items").EnumerateArray().Select(r => r.GetProperty("newPrice").GetDecimal()));
        Assert.True(branch.StatusCode == HttpStatusCode.OK, $"scope=branch must filter to branch rows, was {(int)branch.StatusCode}: {await branch.Content.ReadAsStringAsync()}");
        Assert.Equal([21m], (await JsonAsync(branch)).GetProperty("items").EnumerateArray().Select(r => r.GetProperty("newPrice").GetDecimal()));
    }

    // ---- permissions --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task EveryNewEndpoint_RejectsAnonymousCallers_With401_AC38()
    {
        var w = await GetAsync(postgres);
        var id = Guid.NewGuid();
        using var anonymous = w.Host.NewClient();
        var calls = new (HttpMethod Method, string Route, object? Body)[]
        {
            (HttpMethod.Get, "/api/v1/markup-rules", null),
            (HttpMethod.Post, "/api/v1/markup-rules", new SaveMarkupRuleRequest(id, null, null, 1m)),
            (HttpMethod.Put, $"/api/v1/markup-rules/{id}", new SaveMarkupRuleRequest(id, null, null, 1m)),
            (HttpMethod.Delete, $"/api/v1/markup-rules/{id}", null),
            (HttpMethod.Post, "/api/v1/pricing/bulk/previews", Preview([], percent: 1m)),
            (HttpMethod.Get, $"/api/v1/pricing/bulk/previews/{id}/lines", null),
            (HttpMethod.Post, $"/api/v1/pricing/bulk/{id}/apply", new BulkApplyRequest()),
            (HttpMethod.Get, "/api/v1/pricing/bulk", null),
            (HttpMethod.Get, $"/api/v1/pricing/bulk/{id}", null),
            (HttpMethod.Get, "/api/v1/purchase-charge-types", null),
            (HttpMethod.Post, "/api/v1/purchase-charge-types", new SavePurchaseChargeTypeRequest("X", "X")),
            (HttpMethod.Put, $"/api/v1/purchase-charge-types/{id}", new SavePurchaseChargeTypeRequest("X", "X")),
            (HttpMethod.Post, $"/api/v1/purchases/{id}/cost-adjustments/preview", new CostAdjustmentRequest(Today, "r", [])),
            (HttpMethod.Post, $"/api/v1/purchases/{id}/cost-adjustments", new CostAdjustmentRequest(Today, "r", [])),
            (HttpMethod.Get, $"/api/v1/purchases/{id}/cost-adjustments", null),
            (HttpMethod.Get, "/api/v1/purchase-cost-adjustments", null),
            (HttpMethod.Get, $"/api/v1/purchase-cost-adjustments/{id}", null),
            (HttpMethod.Post, $"/api/v1/purchase-cost-adjustments/{id}/reverse", new ReverseCostAdjustmentRequest("r")),
            (HttpMethod.Get, $"/api/v1/reports/price-changes?{Range}", null),
            (HttpMethod.Get, $"/api/v1/reports/cost-variances?{Range}", null),
        };

        foreach (var (method, route, body) in calls)
        {
            using var request = new HttpRequestMessage(method, route);
            if (body is not null) request.Content = JsonContent.Create(body, options: ApiHost.Json);
            Assert.True(HttpStatusCode.Unauthorized == (await anonymous.SendAsync(request)).StatusCode, $"{method} {route} must be 401 without a token");
        }
    }

    [Fact]
    public async Task EveryNewEndpoint_IsForbiddenWithoutItsPermission_AC38()
    {
        var w = await GetAsync(postgres);
        var id = Guid.NewGuid();
        var viewer = await w.Host.LimitedClientAsync(w.Admin, "Purchase.View");        // can read purchases, nothing else
        var pricer = await w.Host.LimitedClientAsync(w.Admin, "Inventory.Price");      // can price, cannot see purchases or profit
        var calls = new (HttpClient Client, HttpMethod Method, string Route, object? Body)[]
        {
            (viewer, HttpMethod.Get, "/api/v1/markup-rules", null),
            (viewer, HttpMethod.Post, "/api/v1/markup-rules", new SaveMarkupRuleRequest(id, null, null, 1m)),
            (viewer, HttpMethod.Post, "/api/v1/pricing/bulk/previews", Preview([], percent: 1m)),
            (viewer, HttpMethod.Get, "/api/v1/pricing/bulk", null),
            (viewer, HttpMethod.Get, $"/api/v1/reports/price-changes?{Range}", null),
            (viewer, HttpMethod.Post, "/api/v1/purchase-charge-types", new SavePurchaseChargeTypeRequest("X", "X")),
            (viewer, HttpMethod.Post, $"/api/v1/purchases/{id}/cost-adjustments", new CostAdjustmentRequest(Today, "r", [])),
            (viewer, HttpMethod.Post, $"/api/v1/purchases/{id}/cost-adjustments/preview", new CostAdjustmentRequest(Today, "r", [])),
            (viewer, HttpMethod.Post, $"/api/v1/purchase-cost-adjustments/{id}/reverse", new ReverseCostAdjustmentRequest("r")),
            (viewer, HttpMethod.Get, $"/api/v1/reports/cost-variances?{Range}", null),
            (pricer, HttpMethod.Get, "/api/v1/purchase-charge-types", null),
            (pricer, HttpMethod.Get, "/api/v1/purchase-cost-adjustments", null),
            (pricer, HttpMethod.Get, $"/api/v1/purchases/{id}/cost-adjustments", null),
            (pricer, HttpMethod.Get, $"/api/v1/reports/cost-variances?{Range}", null),
        };

        foreach (var (client, method, route, body) in calls)
        {
            using var request = new HttpRequestMessage(method, route);
            if (body is not null) request.Content = JsonContent.Create(body, options: ApiHost.Json);
            var status = (await client.SendAsync(request)).StatusCode;
            Assert.True(status == HttpStatusCode.Forbidden, $"{method} {route} must be 403 without its permission, was {(int)status}");
        }
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/v1/purchase-charge-types")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await pricer.GetAsync("/api/v1/markup-rules")).StatusCode);
    }

    [Fact]
    public async Task LandedCost_PostingNeedsPurchaseEditAtThePurchasesBranch_AndReversingNeedsPurchaseCancel_DQ1()
    {
        var w = await GetAsync(postgres);
        var (branch, _) = await w.NewBranchAsync();
        var (otherBranch, _) = await w.NewBranchAsync();
        var p = await NewProductAsync(w);
        var (atMain, _) = await PurchaseOkAsync(w, p, 10m, 10m);
        var (atBranch, _) = await PurchaseOkAsync(w, p, 10m, 10m, branch);
        var mainAdjustment = (await LateOkAsync(w, atMain, 5m)).GetProperty("id").GetGuid();
        var editor = await BranchUserAsync(w, [branch], "Purchase.View", "Purchase.Edit");
        var canceller = await BranchUserAsync(w, [branch], "Purchase.View", "Purchase.Edit", "Purchase.Cancel");
        var elsewhere = await BranchUserAsync(w, [otherBranch], "Purchase.View", "Purchase.Edit", "Purchase.Cancel");

        // Purchase.Edit at the purchase's own branch only.
        Assert.True((await LateAsync(w, atMain, 5m, client: editor.Client, branch: branch)).StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, "a purchase at a branch the user cannot use is refused (403) or hidden (404)");
        Assert.True((await LateAsync(w, atBranch, 5m, client: elsewhere.Client, branch: otherBranch)).StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);
        Assert.True((await LateAsync(w, atBranch, 5m, client: elsewhere.Client, branch: otherBranch, path: "cost-adjustments/preview")).StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);
        var posted = await LateAsync(w, atBranch, 5m, client: editor.Client, branch: branch);
        Assert.Equal(HttpStatusCode.Created, posted.StatusCode);
        var postedId = (await JsonAsync(posted)).GetProperty("id").GetGuid();

        // Reversal needs Purchase.Cancel, at that branch.
        Assert.Equal(HttpStatusCode.Forbidden, (await ReverseAsync(w, postedId, editor.Client, branch)).StatusCode);
        Assert.True((await ReverseAsync(w, postedId, elsewhere.Client, otherBranch)).StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);
        Assert.True((await ReverseAsync(w, mainAdjustment, canceller.Client, branch)).StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.Created, (await ReverseAsync(w, postedId, canceller.Client, branch)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ReverseAsync(w, mainAdjustment)).StatusCode);

        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        Assert.Equal(2, await db.PurchaseCostAdjustments.CountAsync(a => a.Kind == PurchaseCostAdjustmentKind.Reversal && (a.PurchaseOrderId == atMain || a.PurchaseOrderId == atBranch)));
        Assert.Equal(0, await db.PurchaseCostAdjustments.CountAsync(a => a.PurchaseOrderId == atMain && a.Kind == PurchaseCostAdjustmentKind.Charge && a.CreatedByUserId == editor.Id)); // the 403 wrote nothing
    }
}
