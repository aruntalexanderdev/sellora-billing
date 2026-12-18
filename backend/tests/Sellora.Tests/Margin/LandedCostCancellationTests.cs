using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using static Sellora.Tests.Margin.MarginFixture;

namespace Sellora.Tests.Margin;

/// <summary>
/// R3c gap: a sale that is CANCELLED (not returned) after a landed-cost re-cost. A sales return writes a negative cost variance (DQ4); a cancellation restores the stock at today's batch
/// cost and writes nothing.
/// </summary>
public class LandedCostCancellationTests
{
    [Fact]
    public async Task SaleCancel_OfUnitsSoldBeforeTheReCost_RestoresStockAtTheNewBatchCost()
    {
        var f = await MarginFixture.CreateAsync();
        var p = await f.ProductAsync();
        var purchase = await f.BuyAsync([Line(p, 100, 10m)]);
        var sale = await f.SellAsync(p, 40);
        await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId); // 60 remaining: batch 10.50; 40 sold: variance 20

        await f.Sales.CancelSaleAsync(sale.Id, f.UserId);

        var batch = await f.BatchOfAsync(purchase.Lines.Single());
        var item = await f.Db.StockItems.AsNoTracking().SingleAsync(s => s.ProductId == p.Product.Id);
        Assert.Equal((100m, 10.5m, 100m, 10.5m), (batch.RemainingBaseQty, batch.UnitCost, item.QuantityOnHand, item.AverageCost));
        Assert.Equal(SalesStatus.Cancelled, (await f.Db.SalesInvoices.AsNoTracking().SingleAsync(i => i.Id == sale.Id)).Status);
    }

    /// <summary>
    /// DEFECT (reported to the lead): all 100 units are back in stock at 10.50, so inventory value is 1,050 = the purchase 1,000 + the whole freight 50. The 20 variance written when the
    /// 40 units were still "sold" is still on the books, so the freight share of those 40 units is counted twice (inventory and variance). A cancellation needs the same negative variance a
    /// sales return gets (DQ4: qty x (current - consumed cost) = -20), or the net variance must return to zero.
    /// </summary>
    [Fact]
    public async Task SaleCancel_OfUnitsSoldBeforeTheReCost_DoesNotLeaveTheirVarianceCountedTwice()
    {
        var f = await MarginFixture.CreateAsync();
        var p = await f.ProductAsync();
        var purchase = await f.BuyAsync([Line(p, 100, 10m)]);
        var sale = await f.SellAsync(p, 40);
        await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId);

        await f.Sales.CancelSaleAsync(sale.Id, f.UserId);

        var batch = await f.BatchOfAsync(purchase.Lines.Single());
        var inventoryValue = batch.RemainingBaseQty * batch.UnitCost;
        var netVariance = await f.Db.CostVariances.AsNoTracking().SumAsync(v => v.Amount);
        Assert.Equal(1050m, inventoryValue);
        Assert.Equal(0m, netVariance); // purchase 1,000 + freight 50 = inventory 1,050, so nothing may remain written off
    }

    [Fact]
    public async Task SaleCancel_WithoutAnAdjustment_WritesNoVariance()
    {
        var f = await MarginFixture.CreateAsync();
        var p = await f.ProductAsync();
        await f.BuyAsync([Line(p, 100, 10m)]);
        var sale = await f.SellAsync(p, 40);

        await f.Sales.CancelSaleAsync(sale.Id, f.UserId);

        Assert.Empty(f.Db.CostVariances);
    }
}
