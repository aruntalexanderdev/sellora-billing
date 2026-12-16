using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Sales;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Infrastructure.Services.Printing.Builders;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Sales;

/// <summary>R3a (MRP): the per-draw resolver maths, and the sales line build (check, split, price source, audit) on EF InMemory. Locks and the DB checks run in the Postgres integration tests.</summary>
public class MrpTests
{
    private static readonly DateOnly D = new(2026, 12, 10);

    // ---- MrpResolver (pure) ----

    private static ProductUnit Unit(decimal factor, decimal? mrp = null, bool active = true) =>
        new() { Id = Guid.NewGuid(), ConversionFactorToBase = factor, Mrp = mrp, IsActive = active };

    [Fact]
    public void Resolve_BatchEnteredInBox_SoldInPiece_IsThePerPieceShareOfTheBoxMrp()
    {
        var piece = Unit(1m);
        var resolved = MrpResolver.Resolve(piece, [piece], 500m, 10m);

        Assert.Equal(50m, resolved!.Value.Snapshot);
    }

    [Fact]
    public void Resolve_BoxOfTwelveAtHundred_KeepsTheExactFractionAndNeverRoundsUp()
    {
        var piece = Unit(1m);
        var resolved = MrpResolver.Resolve(piece, [piece], 100m, 12m)!.Value;

        Assert.Equal(8.3333m, resolved.Snapshot);          // truncated, never 8.3334
        Assert.Equal(100m, resolved.Exact(12m));            // twelve pieces are exactly the Box MRP
        Assert.Equal(100m, MrpResolver.Resolve(Unit(12m), [Unit(12m)], 100m, 12m)!.Value.Snapshot);
    }

    [Fact]
    public void Resolve_ExplicitLooseMrp_AppliesOnlyWhenTheSoldUnitDiffersFromTheReceivedUnit()
    {
        var piece = Unit(1m, mrp: 45m);

        Assert.Equal(45m, MrpResolver.Resolve(piece, [piece], 500m, 10m)!.Value.Snapshot); // batch received in Box: the loose MRP wins (DQ4)
        Assert.Equal(40m, MrpResolver.Resolve(piece, [piece], 40m, 1m)!.Value.Snapshot);   // batch received in Piece: the batch wins
        Assert.Equal(45m, MrpResolver.Resolve(piece, [piece], null, null)!.Value.Snapshot); // batch without MRP: the unit's own
    }

    [Fact]
    public void Resolve_NoBatchMrp_UsesTheNearestLargerUnitConvertedElseNothing()
    {
        var piece = Unit(1m);
        var box = Unit(10m, mrp: 500m);
        var carton = Unit(100m, mrp: 4000m);

        Assert.Equal(50m, MrpResolver.Resolve(piece, [piece, box, carton], null, null)!.Value.Snapshot); // the Box, not the Carton
        var plainBox = Unit(10m);
        Assert.Null(MrpResolver.Resolve(plainBox, [piece, plainBox], null, null)); // nothing larger to derive from
        Assert.Null(MrpResolver.Resolve(piece, [piece, Unit(10m, mrp: 500m, active: false)], null, null)); // inactive units are ignored
    }

    [Fact]
    public void MrpRules_Validate_RejectsZeroNegativeAndMoreThanFourDecimals()
    {
        Assert.Null(MrpRules.Validate(null, "mrp"));
        Assert.Equal(10.1234m, MrpRules.Validate(10.1234m, "mrp"));
        Assert.Equal("MRP must be greater than zero.", Assert.Throws<DomainValidationException>(() => MrpRules.Validate(0m, "mrp")).Message);
        Assert.Equal("MRP can have at most 4 decimal places.", Assert.Throws<DomainValidationException>(() => MrpRules.Validate(1.00001m, "mrp")).Message);
    }

    [Fact]
    public void YouSaved_UsesMrpMinusTheCheckedPriceWhenThereIsAnMrpElseTheListBasis()
    {
        Assert.Equal(20m, SalesInvoicePrintBuilder.YouSaved(120m, 110m, 115m, 110m, 2m));   // (120 - 110) x 2
        Assert.Equal(0m, SalesInvoicePrintBuilder.YouSaved(100m, 105m, null, 105m, 2m));    // above MRP saves nothing
        Assert.Equal(10m, SalesInvoicePrintBuilder.YouSaved(null, null, 55m, 50m, 2m));     // no MRP: list - price
    }

    // ---- sales line build ----

    private sealed record F(
        SelloraDbContext Db, SalesService Sales, PurchaseService Purchases, PricingService Pricing, StockAdjustmentService Adjustments,
        Customer Customer, Guid UserId, ProductUnit Pc, ProductUnit Box, Product Product, BusinessSettings Settings);

    private static async Task<F> SeedAsync(bool priced = true)
    {
        var db = TestDb.NewInMemory();
        var user = TestUsers.Admin();
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST 0%", RatePercent = 0m };
        var inr = new Currency { Id = Guid.NewGuid(), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        var settings = new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "Sellora Mart", InvoicePrefix = "INV", BaseCurrencyId = inr.Id };
        var supplier = new Supplier { Id = Guid.NewGuid(), Name = "Annapoorna Traders", CurrencyId = inr.Id };
        var customer = new Customer { Id = Guid.NewGuid(), Name = "Walk-in Customer", IsWalkIn = true };
        var (pcUnit, boxUnit) = (TestUnits.Piece(), TestUnits.Box());
        db.AddRange(user.Role, user, tax, inr, settings, supplier, customer, pcUnit, boxUnit);
        await db.SaveChangesAsync();
        await TaxFixtures.UseAsCompanyDefaultAsync(db, tax);
        await TaxFixtures.EnablePurchasesAsync(db);

        var products = new ProductService(db);
        var product = await products.CreateProductAsync(new UpsertProductInput("STN-PEN", "Ball Pen", null, null, pcUnit.Id, 0m,
            [new ProductUnitInputItem(null, pcUnit.Id, null, null, null, null, true, true, false, false, true),
             new ProductUnitInputItem(null, boxUnit.Id, pcUnit.Id, 10m, null, null, true, true, false, false, true)]));
        var rows = await db.ProductUnits.AsNoTracking().Where(u => u.ProductId == product.Id).ToDictionaryAsync(u => u.UnitId);
        var pricing = new PricingService(db);
        if (priced)
        {
            await pricing.SetPriceAsync(rows[pcUnit.Id].Id, 12m, user.Id);
            await pricing.SetPriceAsync(rows[boxUnit.Id].Id, 120m, user.Id);
        }
        return new F(db, new SalesService(db), new PurchaseService(db, new ExchangeRateService(db)), pricing, new StockAdjustmentService(db),
            customer, user.Id, rows[pcUnit.Id], rows[boxUnit.Id], product, settings);
    }

    private static Task<PurchaseOrder> BuyAsync(F f, ProductUnit unit, decimal qty, decimal rate, decimal? mrp) =>
        f.Purchases.CreatePurchaseAsync(new CreatePurchaseInput(f.Db.Suppliers.Single().Id, D, null, null, PaymentMethod.Cash, 0,
            [new PurchaseLineInput(unit.ProductId, unit.Id, qty, rate, 0, 0, null, mrp)]), f.UserId);

    private static SaleLineInput Line(ProductUnit unit, decimal qty, decimal price, decimal discount = 0m, bool overridePrice = false, string? reason = null) =>
        new(unit.ProductId, unit.Id, qty, price, discount, overridePrice, reason);

    private static Task<SalesInvoice> SellAsync(F f, bool canOverride, params SaleLineInput[] lines) =>
        f.Sales.CreateSaleAsync(new CreateSaleInput(f.Customer.Id, D, PaymentMethod.Cash, 0, lines, CanOverridePrice: canOverride), f.UserId);

    private static async Task<DomainValidationException> RejectedAsync(Func<Task> act, string field, string? message = null)
    {
        var ex = await Assert.ThrowsAsync<DomainValidationException>(act);
        Assert.Equal(field, ex.Field);
        if (message is not null) Assert.Equal(message, ex.Message);
        return ex;
    }

    [Fact]
    public async Task CreateSaleAsync_NoMrpAnywhere_BehavesAsBefore()
    {
        var f = await SeedAsync();
        await BuyAsync(f, f.Pc, 10m, 8m, null);

        var sale = await SellAsync(f, false, Line(f.Pc, 2m, 12m));

        var line = sale.Lines.Single();
        Assert.Null(line.Mrp);
        Assert.Null(line.MrpCheckUnitPrice);
        Assert.False(line.AboveMrp);
        Assert.Equal(SalesLinePriceSource.List, line.PriceSource);
        Assert.Equal(12m, line.ListUnitPrice);
        Assert.Empty(await f.Db.AuditEvents.Where(a => a.Action == MrpAuditActions.SalesAboveMrp).ToListAsync());
    }

    [Fact]
    public async Task CreatePurchaseAsync_LineMrp_BecomesTheBatchMrpWithTheLineFactor()
    {
        var f = await SeedAsync();

        var purchase = await BuyAsync(f, f.Box, 2m, 80m, 500m);

        Assert.Equal(500m, purchase.Lines.Single().Mrp);
        var batch = await f.Db.PurchaseBatches.SingleAsync();
        Assert.Equal((500m, 10m), (batch.Mrp, batch.MrpUnitFactor));
        await RejectedAsync(() => BuyAsync(f, f.Box, 1m, 80m, 0m), "lines[0].mrp", "MRP must be greater than zero.");
        await RejectedAsync(() => BuyAsync(f, f.Box, 1m, 80m, 1.00001m), "lines[0].mrp", "MRP can have at most 4 decimal places.");
    }

    [Fact]
    public async Task CreateSaleAsync_BatchReceivedInBox_ChecksAndSnapshotsThePerPieceMrp()
    {
        var f = await SeedAsync();
        await BuyAsync(f, f.Box, 2m, 80m, 500m); // 50 per piece

        var sale = await SellAsync(f, false, Line(f.Pc, 3m, 12m)); // 12 <= 50: fine

        var line = sale.Lines.Single();
        Assert.Equal(50m, line.Mrp);
        Assert.Equal(12m, line.MrpCheckUnitPrice);
        Assert.False(line.AboveMrp);
    }

    [Fact]
    public async Task CreateSaleAsync_AboveMrp_NeedsPermissionThenReason_ThenSavesWithAudit()
    {
        var f = await SeedAsync();
        await BuyAsync(f, f.Pc, 10m, 5m, 10m); // MRP 10 per piece, listed at 12

        await RejectedAsync(() => SellAsync(f, false, Line(f.Pc, 1m, 12m)), "lines[0].unitPrice", "You are not allowed to sell Ball Pen above its MRP (10.00).");
        await RejectedAsync(() => SellAsync(f, true, Line(f.Pc, 1m, 12m)), "lines[0].aboveMrpReason", "Give a reason for selling above the MRP.");
        Assert.Empty(await f.Db.SalesInvoices.ToListAsync());

        var sale = await SellAsync(f, true, Line(f.Pc, 2m, 12m, reason: "old stock, loose sale"));

        var line = sale.Lines.Single();
        Assert.Equal((10m, 12m, true, "old stock, loose sale"), (line.Mrp, line.MrpCheckUnitPrice, line.AboveMrp, line.AboveMrpReason));
        var audit = await f.Db.AuditEvents.SingleAsync(a => a.Action == MrpAuditActions.SalesAboveMrp);
        Assert.Equal((AuditTargets.SalesInvoice, sale.Id, "old stock, loose sale"), (audit.TargetType, audit.TargetId, audit.Reason));
        Assert.Contains("\"mrp\":10", audit.After);
    }

    [Fact]
    public async Task CreateSaleAsync_BlockSetting_RefusesAboveMrpEvenWithPermissionAndReason()
    {
        var f = await SeedAsync();
        await BuyAsync(f, f.Pc, 10m, 5m, 10m);
        (await f.Db.BusinessSettings.SingleAsync()).BlockSalesAboveMrp = true;
        await f.Db.SaveChangesAsync();

        await RejectedAsync(() => SellAsync(f, true, Line(f.Pc, 1m, 12m, reason: "reason")), "lines[0].unitPrice", "Selling Ball Pen above its MRP (10.00) is blocked.");

        Assert.Empty(await f.Db.SalesInvoices.ToListAsync());
    }

    [Fact]
    public async Task CreateSaleAsync_MrpIsComparedAfterLineDiscount()
    {
        var f = await SeedAsync();
        await BuyAsync(f, f.Pc, 10m, 5m, 10m);

        // 2 x 12 = 24 less 4 = 20 for two pieces: 10 each, exactly the MRP, so no override and no reason.
        var sale = await SellAsync(f, true, Line(f.Pc, 2m, 12m, discount: 4m, overridePrice: true));

        Assert.False(sale.Lines.Single().AboveMrp);
        Assert.Equal(10m, sale.Lines.Single().MrpCheckUnitPrice);
    }

    [Fact]
    public async Task CreateSaleAsync_LineDrawingTwoBatchesWithDifferentMrps_IsSplitPerMrp()
    {
        var f = await SeedAsync();
        await BuyAsync(f, f.Pc, 3m, 5m, 100m);
        await BuyAsync(f, f.Pc, 2m, 5m, 110m);

        var sale = await SellAsync(f, true, Line(f.Pc, 5m, 12m, discount: 5m, overridePrice: true));

        Assert.Equal(2, sale.Lines.Count);
        var first = sale.Lines.Single(l => l.Mrp == 100m);
        var second = sale.Lines.Single(l => l.Mrp == 110m);
        Assert.Equal((3m, 3m), (first.Qty, first.BaseQty));
        Assert.Equal((2m, 2m), (second.Qty, second.BaseQty));
        Assert.Equal(5m, first.Discount + second.Discount);   // the discount is shared out and adds back up
        Assert.Equal(3m, first.BatchConsumptions.Sum(c => c.QtyBaseUnits));
        Assert.Equal(2m, second.BatchConsumptions.Sum(c => c.QtyBaseUnits));
        Assert.Equal(0m, (await f.Db.StockItems.AsNoTracking().SingleAsync()).QuantityOnHand); // the plan is applied exactly once
        Assert.Equal(0m, await f.Db.PurchaseBatches.SumAsync(b => b.RemainingBaseQty));
    }

    [Fact]
    public async Task CreateSaleAsync_PartNotWholeInTheSoldUnit_KeepsOneLineAtTheLowestMrp()
    {
        var f = await SeedAsync();
        await BuyAsync(f, f.Pc, 7m, 5m, 8m);  // 80 per Box
        await BuyAsync(f, f.Pc, 3m, 5m, 9m);  // 90 per Box

        // One Box = 7 + 3 pieces: 7/10 Box is not a whole Box, so the line stays whole at the lower Box MRP (DQ2). Listed at 120, above both.
        var sale = await SellAsync(f, true, Line(f.Box, 1m, 120m, reason: "re-sticker pending"));

        var line = sale.Lines.Single();
        Assert.Equal((80m, true, 10m), (line.Mrp, line.AboveMrp, line.BaseQty));
        Assert.Equal(2, line.BatchConsumptions.Count);
    }

    [Fact]
    public async Task CreateSaleAsync_TwoLinesForOneProduct_PlanCumulativelyAcrossBatches()
    {
        var f = await SeedAsync();
        await BuyAsync(f, f.Pc, 3m, 5m, 100m);
        await BuyAsync(f, f.Pc, 3m, 5m, 110m);

        var sale = await SellAsync(f, false, Line(f.Pc, 2m, 12m), Line(f.Pc, 3m, 12m));

        // Line 1 takes 2 of the first batch; line 2 takes the last 1 of it and 2 of the second.
        Assert.Equal(3, sale.Lines.Count);
        Assert.Equal([100m, 100m, 110m], sale.Lines.Select(l => l.Mrp!.Value).ToArray());
        Assert.Equal(1m, (await f.Db.StockItems.AsNoTracking().SingleAsync()).QuantityOnHand);
    }

    [Fact]
    public async Task CreateSaleAsync_NoListPrice_SuggestsTheMrp_AndLoweringItNeedsThePriceOverridePermission()
    {
        var f = await SeedAsync(priced: false);
        await BuyAsync(f, f.Pc, 10m, 5m, 100m);

        var atMrp = await SellAsync(f, false, Line(f.Pc, 1m, 100m));
        Assert.Equal((SalesLinePriceSource.Mrp, (decimal?)null, false), (atMrp.Lines.Single().PriceSource, atMrp.Lines.Single().ListUnitPrice, atMrp.Lines.Single().PriceOverridden));

        await RejectedAsync(() => SellAsync(f, false, Line(f.Pc, 1m, 90m)), "lines[0].unitPrice");                       // not flagged as an override
        await RejectedAsync(() => SellAsync(f, false, Line(f.Pc, 1m, 90m, overridePrice: true)), "lines[0].unitPrice", "You are not allowed to change the price of Ball Pen.");
        var lowered = await SellAsync(f, true, Line(f.Pc, 1m, 90m, overridePrice: true));
        Assert.Equal(SalesLinePriceSource.Mrp, lowered.Lines.Single().PriceSource);
    }

    [Fact]
    public async Task CreateSaleAsync_MrpSourcedSecondLine_ReferencesTheFirstLayerOfItsOwnCumulativePlan()
    {
        var f = await SeedAsync(priced: false);
        await BuyAsync(f, f.Pc, 3m, 5m, 100m);
        await BuyAsync(f, f.Pc, 5m, 5m, 110m);

        // Line 1 takes the whole 100 layer, so line 2's reference is 110: selling it at 110 needs no permission.
        var sale = await SellAsync(f, false, Line(f.Pc, 3m, 100m), Line(f.Pc, 1m, 110m));
        Assert.Equal([100m, 110m], sale.Lines.Select(l => l.Mrp!.Value).OrderBy(m => m).ToArray());
    }

    [Fact]
    public async Task CreateSaleAsync_MrpSourcedSecondLine_BelowItsOwnReferenceNeedsPriceOverride()
    {
        var f = await SeedAsync(priced: false);
        await BuyAsync(f, f.Pc, 3m, 5m, 100m);
        await BuyAsync(f, f.Pc, 5m, 5m, 110m);

        await RejectedAsync(() => SellAsync(f, false, Line(f.Pc, 3m, 100m), Line(f.Pc, 1m, 100m)), "lines[1].unitPrice");
        await RejectedAsync(() => SellAsync(f, false, Line(f.Pc, 3m, 100m), Line(f.Pc, 1m, 100m, overridePrice: true)), "lines[1].unitPrice");

        var sale = await SellAsync(f, true, Line(f.Pc, 3m, 100m), Line(f.Pc, 1m, 100m, overridePrice: true));
        Assert.Contains(sale.Lines, l => l.Qty == 1m && l.UnitPrice == 100m && !l.AboveMrp);
    }

    [Fact]
    public async Task CreateSaleAsync_DiscountThatRoundsUpOnEveryPart_NeverMakesTheLastPartNegative()
    {
        var f = await SeedAsync();
        foreach (var mrp in new[] { 100m, 110m, 120m, 130m }) await BuyAsync(f, f.Pc, 1m, 5m, mrp);

        var sale = await SellAsync(f, true, Line(f.Pc, 4m, 12m, discount: 0.02m, overridePrice: true));

        Assert.Equal(4, sale.Lines.Count);
        Assert.All(sale.Lines, l => Assert.True(l.Discount >= 0m));
        Assert.Equal(0.02m, sale.Lines.Sum(l => l.Discount));
    }

    [Fact]
    public async Task AboveMrpSalesAsync_FlaggedLineWithTruncatedMrp_NeverShowsNegativeExcess()
    {
        var f = await SeedAsync();
        await BuyAsync(f, f.Pc, 10m, 5m, 100m);
        var sale = await SellAsync(f, true, Line(f.Pc, 2m, 12m, overridePrice: true));
        var line = await f.Db.SalesInvoiceLines.SingleAsync();
        line.AboveMrp = true;
        line.MrpCheckUnitPrice = line.Mrp - 0.0001m;   // the stored MRP is truncated, so the compared price can sit just below it
        await f.Db.SaveChangesAsync();

        var page = await new Sellora.Api.Reports.TradeReportQueries(f.Db).AboveMrpSalesAsync(
            new Sellora.Api.Reports.AboveMrpReportFilter(null, null, null, null, null), Sellora.Api.Reports.ReportPaging.Screen(1, 20), default);

        var row = Assert.Single(page.Items);
        Assert.Equal((0m, 0m), (row.ExcessPerUnit, row.ExcessAmount));
    }

    [Fact]
    public async Task CreateSaleAsync_NeitherPriceNorMrp_NeedsAPermittedManualPrice()
    {
        var f = await SeedAsync(priced: false);
        await BuyAsync(f, f.Pc, 10m, 5m, null);

        await RejectedAsync(() => SellAsync(f, false, Line(f.Pc, 1m, 50m, overridePrice: true)), "lines[0].productUnitId", "Piece of Ball Pen has no price. Set a price before selling it.");
        await RejectedAsync(() => SellAsync(f, true, Line(f.Pc, 1m, 50m)), "lines[0].productUnitId");

        var sale = await SellAsync(f, true, Line(f.Pc, 1m, 50m, overridePrice: true));
        Assert.Equal((SalesLinePriceSource.Manual, (decimal?)null, null), (sale.Lines.Single().PriceSource, sale.Lines.Single().ListUnitPrice, sale.Lines.Single().Mrp));
    }

    [Fact]
    public async Task CreateReturnAsync_ReturnLineCarriesTheMrpInItsOwnUnit_WithoutAnyMrpCheck()
    {
        var f = await SeedAsync();
        await BuyAsync(f, f.Pc, 40m, 5m, 80m);
        var sale = await SellAsync(f, false, Line(f.Box, 2m, 120m)); // Box MRP 800
        var line = sale.Lines.Single();
        Assert.Equal(800m, line.Mrp);

        var asPieces = await f.Sales.CreateReturnAsync(new CreateSaleReturnInput(sale.Id, D, "x", [new SaleReturnLineInput(line.Id, f.Pc.Id, 5m)]), f.UserId);
        var asBox = await f.Sales.CreateReturnAsync(new CreateSaleReturnInput(sale.Id, D, "x", [new SaleReturnLineInput(line.Id, null, 1m)]), f.UserId);

        Assert.Equal(80m, asPieces.Lines.Single().Mrp);
        Assert.Equal(800m, asBox.Lines.Single().Mrp);
    }

    // ---- stock adjustments and the batch correction ----

    private static CreateAdjustmentInput Adjust(F f, AdjustmentDirection direction, decimal? mrp, decimal? cost = 5m) =>
        new(f.Product.Id, f.Box.Id, direction == AdjustmentDirection.Increase ? AdjustmentType.OpeningStock : AdjustmentType.Damage, direction, 1m, cost, "t", Mrp: mrp);

    [Fact]
    public async Task CreateAdjustmentAsync_IncreaseStoresTheMrpAsEnteredWithTheUnitFactor_DecreaseRefusesIt()
    {
        var f = await SeedAsync();

        await f.Adjustments.CreateAdjustmentAsync(Adjust(f, AdjustmentDirection.Increase, 500m), f.UserId);
        var batch = await f.Db.PurchaseBatches.SingleAsync();
        Assert.Equal((500m, 10m), (batch.Mrp, batch.MrpUnitFactor));

        await RejectedAsync(() => f.Adjustments.CreateAdjustmentAsync(Adjust(f, AdjustmentDirection.Decrease, 500m, null), f.UserId), "Mrp", "MRP applies only to stock increases.");
    }

    [Fact]
    public async Task CorrectBatchMrpAsync_NeedsAReason_StoresTheGivenUnitsFactor_AndAuditsBeforeAndAfter()
    {
        var f = await SeedAsync();
        await BuyAsync(f, f.Pc, 10m, 5m, 10m);
        var batch = await f.Db.PurchaseBatches.SingleAsync();

        await RejectedAsync(() => f.Adjustments.CorrectBatchMrpAsync(batch.Id, new CorrectBatchMrpInput(f.Box.Id, 150m, " "), f.UserId), "reason");
        await RejectedAsync(() => f.Adjustments.CorrectBatchMrpAsync(batch.Id, new CorrectBatchMrpInput(f.Box.Id, -1m, "typo"), f.UserId), "mrp");

        await f.Adjustments.CorrectBatchMrpAsync(batch.Id, new CorrectBatchMrpInput(f.Box.Id, 150m, "sticker said 150 per box"), f.UserId);

        var saved = await f.Db.PurchaseBatches.AsNoTracking().SingleAsync();
        Assert.Equal((150m, 10m), (saved.Mrp, saved.MrpUnitFactor));
        var audit = await f.Db.AuditEvents.SingleAsync(a => a.Action == MrpAuditActions.BatchMrpCorrected);
        Assert.Equal("sticker said 150 per box", audit.Reason);
        Assert.Contains("\"mrp\":10", audit.Before);
        Assert.Contains("\"mrp\":150", audit.After);
        Assert.Null(await f.Adjustments.CorrectBatchMrpAsync(Guid.NewGuid(), new CorrectBatchMrpInput(f.Box.Id, 1m, "x"), f.UserId));
    }
}
