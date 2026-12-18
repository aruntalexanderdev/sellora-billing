using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Sales;
using Sellora.Tests.TestData;
using static Sellora.Tests.Margin.MarginFixture;

namespace Sellora.Tests.Margin;

/// <summary>
/// R3c late landed cost (AC-30..AC-33, AC-37, Q8, Q12, DQ2-DQ4): allocation, re-costing of the remaining stock only, the variance for sold units, StockPosting.Revalue on the average cost,
/// reversal, cancel blocked while an adjustment is open, return and sales-return variances, idempotency and validation. EF InMemory (no locks: the lock order is in the Postgres tests).
/// </summary>
public class LandedCostTests
{
    private static async Task<(PurchaseOrder Purchase, (Product Product, ProductUnit Unit) P)> Buy100Async(MarginFixture f, decimal rate = 10m)
    {
        var p = await f.ProductAsync();
        var purchase = await f.BuyAsync([Line(p, 100, rate)]);
        return (purchase, p);
    }

    private static Task<StockItem> StockAsync(MarginFixture f, Product product) => f.Db.StockItems.AsNoTracking().SingleAsync(s => s.ProductId == product.Id);

    [Fact]
    public async Task Create_PartlySold_RecostsOnlyTheRemainingStock_AndTheSoldShareIsAVariance_AC30()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, p) = await Buy100Async(f);
        var sale = await f.SellAsync(p, 40);
        var cogsBefore = sale.Lines.Single().CostOfGoodsSold;

        var adjustment = (await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId))!;

        var batch = await f.BatchOfAsync(purchase.Lines.Single());
        Assert.Equal(10.5m, batch.UnitCost); // + 50 / 100 per base unit
        Assert.Equal((50m, 30m, 20m), (adjustment.TotalAmount, adjustment.CapitalisedAmount, adjustment.VarianceAmount)); // 60 remaining x 0.5 capitalised; 40 sold x 0.5 variance
        Assert.Equal(10.5m, (await StockAsync(f, p.Product)).AverageCost);
        Assert.Equal(60m, (await StockAsync(f, p.Product)).QuantityOnHand); // value moves, quantity does not
        Assert.Equal(cogsBefore, (await f.Db.SalesInvoiceLines.AsNoTracking().SingleAsync(l => l.SalesInvoiceId == sale.Id)).CostOfGoodsSold); // AC-37: sold COGS unchanged
        var variance = await f.Db.CostVariances.AsNoTracking().SingleAsync();
        Assert.Equal((CostVarianceSourceType.LandedCost, 20m, 40m, adjustment.AdjustmentNo, adjustment.Id), (variance.SourceType, variance.Amount, variance.BaseQty, variance.SourceNo, variance.SourceId));
        Assert.Equal(await f.Db.StockMovements.CountAsync(m => m.ReferenceId == adjustment.Id), 0); // DQ3: no stock movement
    }

    [Fact]
    public async Task Create_WritesOneLinePerBatchLocation_AndARemainderRow_WithTheStoredIncrement()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, p) = await Buy100Async(f);
        await f.SellAsync(p, 40);

        var adjustment = (await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId))!;

        var lines = await f.Db.PurchaseCostAdjustmentLines.AsNoTracking().Where(l => l.AdjustmentId == adjustment.Id).ToListAsync();
        var held = Assert.Single(lines, l => l.StockLocationId != null);
        var remainder = Assert.Single(lines, l => l.StockLocationId == null);
        Assert.Equal((60m, 10m, 10.5m, 30m), (held.BaseQty, held.UnitCostBefore, held.UnitCostAfter, held.ValueChange));
        Assert.Equal((40m, 50m, 20m), (remainder.BaseQty, remainder.AllocatedAmount, remainder.ValueChange));
        Assert.Equal("LCA-0001", adjustment.AdjustmentNo);
        var charge = await f.Db.PurchaseCharges.AsNoTracking().Include(c => c.Allocations).SingleAsync(c => c.CostAdjustmentId == adjustment.Id);
        Assert.Equal((50m, "Freight", 50m), (charge.Amount, charge.ChargeTypeName, charge.Allocations.Sum(a => a.Amount)));
        Assert.Contains(f.Db.AuditEvents, e => e.Action == MarginAuditActions.CostAdjustmentPosted && e.TargetId == adjustment.Id);
    }

    [Fact]
    public async Task Create_NothingRemaining_TheWholeAmountIsAVariance_AndNoUnitCostChanges_AC31()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, p) = await Buy100Async(f);
        await f.SellAsync(p, 100);

        var adjustment = (await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId))!;

        Assert.Equal((50m, 0m, 50m), (adjustment.TotalAmount, adjustment.CapitalisedAmount, adjustment.VarianceAmount));
        Assert.Equal(10m, (await f.BatchOfAsync(purchase.Lines.Single())).UnitCost);
        Assert.Equal(50m, (await f.Db.CostVariances.AsNoTracking().SingleAsync()).Amount);
    }

    [Fact]
    public async Task Create_AllStockRemaining_IsFullyCapitalised_AndNoVarianceRowIsWritten()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, p) = await Buy100Async(f);

        var adjustment = (await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId))!;

        Assert.Equal((50m, 50m, 0m), (adjustment.TotalAmount, adjustment.CapitalisedAmount, adjustment.VarianceAmount));
        Assert.Equal(10.5m, (await StockAsync(f, p.Product)).AverageCost);
        Assert.Empty(f.Db.CostVariances);
    }

    [Fact]
    public async Task Create_ChargeIsSpreadByValueOrByQuantity_OverTheLines()
    {
        var f = await MarginFixture.CreateAsync();
        var a = await f.ProductAsync();
        var b = await f.ProductAsync();
        var purchase = await f.BuyAsync([Line(a, 6, 100m), Line(b, 40, 10m)]); // 600 and 400; 6 and 40 units

        var byValue = (await f.Adjustments.PreviewAsync(purchase.Id, await f.ChargeAsync(100m), default))!;
        var byQty = (await f.Adjustments.PreviewAsync(purchase.Id, await f.ChargeAsync(46m, AllocationBasis.Quantity), default))!;

        Assert.Equal([60m, 40m], byValue.Lines.OrderByDescending(l => l.Allocated).Select(l => l.Allocated));
        Assert.Equal((10m, 1m), (byValue.Lines.Single(l => l.ProductId == a.Product.Id).Increment, byValue.Lines.Single(l => l.ProductId == b.Product.Id).Increment));
        Assert.Equal((6m, 40m), (byQty.Lines.Single(l => l.ProductId == a.Product.Id).Allocated, byQty.Lines.Single(l => l.ProductId == b.Product.Id).Allocated)); // 1 per unit
    }

    [Fact]
    public async Task Create_ValueBasisIgnoresTheChargesTheLinesAlreadyCarry()
    {
        var f = await MarginFixture.CreateAsync();
        var a = await f.ProductAsync();
        var b = await f.ProductAsync();
        // Gross 500 and 500; an at-receipt freight of 100 sits on A only by quantity (A 10 units, B 90 units would differ): the late charge splits by what the goods cost.
        var purchase = await f.BuyAsync([Line(a, 5, 100m), Line(b, 50, 10m)], [new PurchaseChargeInput(await f.ChargeTypeAsync(), 100m, AllocationBasis.Quantity)]);

        var preview = (await f.Adjustments.PreviewAsync(purchase.Id, await f.ChargeAsync(100m), default))!;

        Assert.Equal([50m, 50m], preview.Lines.Select(l => l.Allocated));
    }

    [Fact]
    public async Task Preview_WritesNothing_AndReportsAllocatedCapitalisedAndVariance()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, p) = await Buy100Async(f);
        await f.SellAsync(p, 40);

        var preview = (await f.Adjustments.PreviewAsync(purchase.Id, new CostAdjustmentInput(null, null, [new CostAdjustmentChargeInput(await f.ChargeTypeAsync(), 50m)]), default))!;

        var line = Assert.Single(preview.Lines);
        Assert.Equal((50m, 100m, 60m, 0.5m, 30m, 20m), (line.Allocated, line.PurchasedBaseQty, line.RemainingBaseQty, line.Increment, line.Capitalised, line.Variance));
        Assert.Equal((50m, 30m, 20m), (preview.Total, preview.Capitalised, preview.Variance));
        Assert.Empty(f.Db.PurchaseCostAdjustments);
        Assert.Empty(f.Db.CostVariances);
        Assert.Equal(10m, (await f.BatchOfAsync(purchase.Lines.Single())).UnitCost);
        Assert.Empty(f.Db.PurchaseCharges);
    }

    [Fact]
    public async Task Reverse_TakesTheIncrementOffTheRemainingStock_AndTheVarianceIsTheBalancingFigure()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, p) = await Buy100Async(f);
        await f.SellAsync(p, 40);
        var adjustment = (await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId))!;
        await f.SellAsync(p, 10); // remaining is now 50

        var reversal = (await f.Adjustments.ReverseAsync(adjustment.Id, "Booked twice", f.UserId))!;

        Assert.Equal((PurchaseCostAdjustmentKind.Reversal, adjustment.Id), (reversal.Kind, reversal.ReversesAdjustmentId));
        Assert.Equal((-50m, -25m, -25m), (reversal.TotalAmount, reversal.CapitalisedAmount, reversal.VarianceAmount)); // 50 x 0.5 comes off stock; the rest of 50 is variance
        Assert.Equal(10m, (await f.BatchOfAsync(purchase.Lines.Single())).UnitCost);
        Assert.Equal(10m, (await StockAsync(f, p.Product)).AverageCost);
        Assert.NotNull((await f.Db.PurchaseCostAdjustments.AsNoTracking().SingleAsync(a => a.Id == adjustment.Id)).ReversedAt);
        Assert.Contains(f.Db.CostVariances, v => v.SourceType == CostVarianceSourceType.LandedCostReversal && v.Amount == -25m);
        var charges = await f.Db.PurchaseCharges.AsNoTracking().Include(c => c.Allocations).Where(c => c.CostAdjustmentId == reversal.Id).ToListAsync();
        Assert.Equal(-50m, Assert.Single(charges).Amount);
        Assert.Equal(-50m, charges[0].Allocations.Sum(a => a.Amount));
        Assert.Contains(f.Db.AuditEvents, e => e.Action == MarginAuditActions.CostAdjustmentReversed);
    }

    [Fact]
    public async Task Reverse_WhenTheBatchCostIsBelowTheStoredIncrement_IsRejectedInsteadOfClamped()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, _) = await Buy100Async(f);
        var adjustment = (await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId))!; // increment 0.5 on the batch
        var batch = await f.Db.PurchaseBatches.SingleAsync(b => b.PurchaseOrderLineId == purchase.Lines.Single().Id);
        batch.UnitCost = 0.2m;
        await f.Db.SaveChangesAsync();

        var ex = await RejectedAsync(() => f.Adjustments.ReverseAsync(adjustment.Id, "Booked twice", f.UserId));

        Assert.Equal("adjustmentId", ex.Field);
        Assert.Equal(0, await f.Db.PurchaseCostAdjustments.CountAsync(a => a.Kind == PurchaseCostAdjustmentKind.Reversal));
        Assert.Equal(0.2m, (await f.BatchOfAsync(purchase.Lines.Single())).UnitCost);
    }

    [Fact]
    public async Task Reverse_ASecondTime_IsRejected()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, _) = await Buy100Async(f);
        var adjustment = (await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId))!;
        await f.Adjustments.ReverseAsync(adjustment.Id, "Booked twice", f.UserId);

        var ex = await RejectedAsync(() => f.Adjustments.ReverseAsync(adjustment.Id, "again", f.UserId));

        Assert.Equal("adjustmentId", ex.Field);
        Assert.Equal(1, await f.Db.PurchaseCostAdjustments.CountAsync(a => a.Kind == PurchaseCostAdjustmentKind.Reversal));
    }

    [Fact]
    public async Task Reverse_AReversalDocument_AndAMissingReason_AreRejected_AndUnknownIsNull()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, _) = await Buy100Async(f);
        var adjustment = (await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId))!;
        var reversal = (await f.Adjustments.ReverseAsync(adjustment.Id, "x", f.UserId))!;

        Assert.Equal("adjustmentId", (await RejectedAsync(() => f.Adjustments.ReverseAsync(reversal.Id, "y", f.UserId))).Field);
        Assert.Equal("reason", (await RejectedAsync(() => f.Adjustments.ReverseAsync(adjustment.Id, " ", f.UserId))).Field);
        Assert.Null(await f.Adjustments.ReverseAsync(Guid.NewGuid(), "x", f.UserId));
    }

    [Fact]
    public async Task Cancel_WhileAnAdjustmentIsNotReversed_IsRefused_AndWorksAfterTheReversal_AC32()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, p) = await Buy100Async(f);
        var adjustment = (await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId))!;

        var ex = await RejectedAsync(() => f.Purchases.CancelPurchaseAsync(purchase.Id, f.UserId));
        Assert.Equal("Status", ex.Field);
        Assert.Equal($"Cannot cancel — reverse landed-cost adjustment {adjustment.AdjustmentNo} first.", ex.Message);

        await f.Adjustments.ReverseAsync(adjustment.Id, "Wrong bill", f.UserId);
        await f.Purchases.CancelPurchaseAsync(purchase.Id, f.UserId);

        Assert.Equal(PurchaseStatus.Cancelled, (await f.Db.PurchaseOrders.AsNoTracking().SingleAsync(x => x.Id == purchase.Id)).Status);
        Assert.Equal(0m, (await StockAsync(f, p.Product)).QuantityOnHand);
    }

    [Fact]
    public async Task Create_OnACancelledPurchase_IsRefused()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, _) = await Buy100Async(f);
        await f.Purchases.CancelPurchaseAsync(purchase.Id, f.UserId);

        var ex = await RejectedAsync(async () => await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId));

        Assert.Equal("Status", ex.Field);
    }

    [Fact]
    public async Task Create_InvalidRequests_AreRejectedOnTheFieldAndWriteNothing()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, _) = await Buy100Async(f);
        var freight = await f.ChargeTypeAsync();
        CostAdjustmentInput With(DateOnly? date = null, string? reason = "Late bill", params CostAdjustmentChargeInput[] charges) => new(date ?? D, reason, charges);

        var fields = new[]
        {
            (await RejectedAsync(() => f.Adjustments.CreateAsync(purchase.Id, With(charges: []), f.UserId))).Errors[0].Field,
            (await RejectedAsync(() => f.Adjustments.CreateAsync(purchase.Id, With(charges: new CostAdjustmentChargeInput(freight, 0m)), f.UserId))).Errors[0].Field,
            (await RejectedAsync(() => f.Adjustments.CreateAsync(purchase.Id, With(charges: new CostAdjustmentChargeInput(freight, -5m)), f.UserId))).Errors[0].Field,
            (await RejectedAsync(() => f.Adjustments.CreateAsync(purchase.Id, With(charges: new CostAdjustmentChargeInput(Guid.NewGuid(), 5m)), f.UserId))).Errors[0].Field,
            (await RejectedAsync(() => f.Adjustments.CreateAsync(purchase.Id, With(reason: " ", charges: new CostAdjustmentChargeInput(freight, 5m)), f.UserId))).Errors[0].Field,
            (await RejectedAsync(() => f.Adjustments.CreateAsync(purchase.Id, With(date: D.AddDays(-1), charges: new CostAdjustmentChargeInput(freight, 5m)), f.UserId))).Errors[0].Field,
            (await RejectedAsync(() => f.Adjustments.CreateAsync(purchase.Id, With(date: D.AddYears(5), charges: new CostAdjustmentChargeInput(freight, 5m)), f.UserId))).Errors[0].Field,
        };

        Assert.Equal(["charges", "charges[0].amount", "charges[0].amount", "charges[0].chargeTypeId", "reason", "adjustmentDate", "adjustmentDate"], fields);
        Assert.Empty(f.Db.PurchaseCostAdjustments);
        Assert.Null(await f.Adjustments.CreateAsync(Guid.NewGuid(), await f.ChargeAsync(5m), f.UserId));
    }

    [Fact]
    public async Task Create_WithTheSameIdempotencyKey_ReturnsTheFirstDocument_AndPostsOnce()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, _) = await Buy100Async(f);

        var first = (await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m, key: "k-1"), f.UserId))!;
        var second = (await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m, key: "k-1"), f.UserId))!;

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, await f.Db.PurchaseCostAdjustments.CountAsync());
        Assert.Equal(10.5m, (await f.BatchOfAsync(purchase.Lines.Single())).UnitCost);
    }

    [Fact]
    public async Task PurchaseReturn_AfterAnAdjustment_CreditsTheOriginalValue_AndWritesTheLandedShareToCostVariance_Q12()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, p) = await Buy100Async(f);
        await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(100m), f.UserId); // + 1.00 per unit: batch cost 11

        var ret = await f.Purchases.CreateReturnAsync(new CreatePurchaseReturnInput(purchase.Id, D, null, [new PurchaseReturnLineInput(purchase.Lines.Single().Id, null, 10m)]), f.UserId);

        var line = ret.Lines.Single();
        Assert.Equal(110m, line.CostRemoved); // stock leaves at today's batch cost
        Assert.Equal(100m, line.TaxableValue); // the supplier credits the original 10 x 10
        var variance = await f.Db.CostVariances.AsNoTracking().SingleAsync(v => v.SourceType == CostVarianceSourceType.PurchaseReturn);
        Assert.Equal((10m, 10m, ret.ReturnNo), (variance.Amount, variance.BaseQty, variance.SourceNo));
        Assert.Equal(90m, (await StockAsync(f, p.Product)).QuantityOnHand);
    }

    [Fact]
    public async Task PurchaseReturn_WithoutAnAdjustment_WritesNoVariance()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, _) = await Buy100Async(f);

        await f.Purchases.CreateReturnAsync(new CreatePurchaseReturnInput(purchase.Id, D, null, [new PurchaseReturnLineInput(purchase.Lines.Single().Id, null, 10m)]), f.UserId);

        Assert.Empty(f.Db.CostVariances);
    }

    [Fact]
    public async Task SalesReturn_OfUnitsSoldBeforeTheReCost_WritesANegativeVariance_DQ4()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, p) = await Buy100Async(f);
        var sale = await f.SellAsync(p, 10); // consumed at 10.00
        await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(100m), f.UserId); // 90 remaining: batch cost 10 + 100/100 = 11

        var ret = await f.Sales.CreateReturnAsync(new CreateSaleReturnInput(sale.Id, D, null, [new SaleReturnLineInput(sale.Lines.Single().Id, null, 5m)]), f.UserId);

        var variance = await f.Db.CostVariances.AsNoTracking().SingleAsync(v => v.SourceType == CostVarianceSourceType.SalesReturn);
        Assert.Equal((-5m, 5m, ret.ReturnNo), (variance.Amount, variance.BaseQty, variance.SourceNo)); // 5 x (11 - 10), negative so the value is not counted twice
        Assert.Equal(50m, ret.Lines.Single().CostRestored); // the invoice's own cost is what comes back to COGS
    }

    [Fact]
    public async Task SalesReturn_WithoutAnAdjustment_WritesNoVariance()
    {
        var f = await MarginFixture.CreateAsync();
        var (_, p) = await Buy100Async(f);
        var sale = await f.SellAsync(p, 10);

        await f.Sales.CreateReturnAsync(new CreateSaleReturnInput(sale.Id, D, null, [new SaleReturnLineInput(sale.Lines.Single().Id, null, 5m)]), f.UserId);

        Assert.Empty(f.Db.CostVariances);
    }

    [Fact]
    public async Task Create_ASaleAfterTheAdjustment_ConsumesTheNewBatchCost_AC37()
    {
        var f = await MarginFixture.CreateAsync();
        var (purchase, p) = await Buy100Async(f);
        await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(100m), f.UserId);

        var sale = await f.SellAsync(p, 10);

        Assert.Equal(110m, sale.Lines.Single().CostOfGoodsSold);
    }

    [Fact]
    public async Task Create_BatchBalanceAtALocationWithoutAStockItem_IsRefusedNotGuessed()
    {
        // Postgres-only races (a transfer landing at an unlocked location: "Stock moved while saving; try again.") are in the integration tests.
        var f = await MarginFixture.CreateAsync();
        var (purchase, p) = await Buy100Async(f);
        var batch = await f.BatchOfAsync(purchase.Lines.Single());
        var branch2 = BranchBuilder.Extra("B2");
        var other = BranchBuilder.Store(branch2);
        f.Db.Branches.Add(branch2);
        f.Db.StockLocations.Add(other);
        f.Db.BatchLocationBalances.Add(new BatchLocationBalance { PurchaseBatchId = batch.Id, StockLocationId = other.Id, ProductId = p.Product.Id, RemainingBaseQty = 1m });
        await f.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId));
        Assert.Empty(f.Db.PurchaseCostAdjustments);
    }
}
