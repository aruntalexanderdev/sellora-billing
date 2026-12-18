using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Purchasing;
using static Sellora.Tests.Margin.MarginFixture;

namespace Sellora.Tests.Margin;

/// <summary>R3c typed bill charges on purchase create (AC-27, AC-28, AC-29, AC-34, AC-35, AC-36, Q16): allocation per line and charge, exact sums, compatibility with a bare billCharges.</summary>
public class PurchaseChargesTests
{
    private static PurchaseChargeInput Charge(Guid type, decimal amount, AllocationBasis basis = AllocationBasis.Value, string? reference = null) => new(type, amount, basis, reference);

    private static async Task<List<PurchaseCharge>> ChargesAsync(MarginFixture f, Guid purchaseId) =>
        await f.Db.PurchaseCharges.AsNoTracking().Include(c => c.Allocations).Where(c => c.PurchaseOrderId == purchaseId).OrderBy(c => c.SortOrder).ToListAsync();

    [Fact]
    public async Task Create_FreightByValue_SplitsOverTheLinesAndIntoTheBatchUnitCost_AC27()
    {
        var f = await MarginFixture.CreateAsync();
        var a = await f.ProductAsync();
        var b = await f.ProductAsync();

        var purchase = await f.BuyAsync([Line(a, 6, 100m), Line(b, 40, 10m)], [Charge(await f.ChargeTypeAsync(), 100m, reference: "FRT-77")]); // gross 600 and 400

        var (la, lb) = (purchase.Lines.Single(l => l.ProductId == a.Product.Id), purchase.Lines.Single(l => l.ProductId == b.Product.Id));
        Assert.Equal((60m, 40m), (la.BillChargeShare, lb.BillChargeShare));
        Assert.Equal((660m / 6, 440m / 40), (la.UnitCost, lb.UnitCost));
        var charge = Assert.Single(await ChargesAsync(f, purchase.Id));
        Assert.Equal(("Freight", 100m, "FRT-77", AllocationBasis.Value, null), (charge.ChargeTypeName, charge.Amount, charge.SupplierBillRef, charge.AllocationBasis, charge.CostAdjustmentId));
        Assert.Equal([60m, 40m], charge.Allocations.OrderByDescending(x => x.Amount).Select(x => x.Amount));
        Assert.Equal(100m, purchase.BillCharges);
    }

    [Fact]
    public async Task Create_ThreeCharges_KeepTheirTypes_BillChargesIsTheirSum_AndAllocationsAddUpExactly_AC28()
    {
        var f = await MarginFixture.CreateAsync();
        var a = await f.ProductAsync();
        var b = await f.ProductAsync();
        var c = await f.ProductAsync();

        var purchase = await f.BuyAsync([Line(a, 3, 33.33m), Line(b, 7, 12.34m), Line(c, 11, 1.01m)],
        [
            Charge(await f.ChargeTypeAsync("Freight"), 100m),
            Charge(await f.ChargeTypeAsync("LoadingUnloading"), 30m, AllocationBasis.Quantity),
            Charge(await f.ChargeTypeAsync("Other"), 20m),
        ]);

        var charges = await ChargesAsync(f, purchase.Id);
        Assert.Equal(["Freight", "Loading / Unloading", "Other"], charges.Select(x => x.ChargeTypeName));
        Assert.Equal(150m, purchase.BillCharges);
        Assert.Equal(150m, charges.Sum(x => x.Amount));
        foreach (var charge in charges) Assert.Equal(charge.Amount, charge.Allocations.Sum(x => x.Amount)); // no rounding gap per charge
        foreach (var line in purchase.Lines) Assert.Equal(line.BillChargeShare, charges.SelectMany(x => x.Allocations).Where(x => x.PurchaseOrderLineId == line.Id).Sum(x => x.Amount)); // nor per line
        Assert.Equal(purchase.Lines.Sum(l => l.TaxableValue), purchase.TaxableTotal);
    }

    [Fact]
    public async Task Create_QuantityBasis_SplitsByBaseQuantity_AC29()
    {
        var f = await MarginFixture.CreateAsync();
        var a = await f.ProductAsync();
        var b = await f.ProductAsync();

        var purchase = await f.BuyAsync([Line(a, 10, 50m), Line(b, 30, 1m)], [Charge(await f.ChargeTypeAsync(), 100m, AllocationBasis.Quantity)]);

        Assert.Equal((25m, 75m), (purchase.Lines.Single(l => l.ProductId == a.Product.Id).BillChargeShare, purchase.Lines.Single(l => l.ProductId == b.Product.Id).BillChargeShare));
    }

    [Fact]
    public async Task Create_OnlyBillCharges_IsStoredAsOneOtherChargeByValue_AndEqualsTheTypedRequest_Q16()
    {
        var f = await MarginFixture.CreateAsync();
        var a = await f.ProductAsync();
        var b = await f.ProductAsync();
        IReadOnlyList<PurchaseLineInput> Lines() => [Line(a, 6, 100m), Line(b, 40, 10m)];

        var bare = await f.BuyAsync(Lines(), billCharges: 100m);
        var typed = await f.BuyAsync(Lines(), [Charge(await f.ChargeTypeAsync("Other"), 100m)]);

        var charge = Assert.Single(await ChargesAsync(f, bare.Id));
        Assert.Equal(("Other", AllocationBasis.Value, 100m), (charge.ChargeTypeName, charge.AllocationBasis, charge.Amount));
        Assert.Equal(typed.Lines.OrderBy(l => l.BaseQty).Select(l => (l.BillChargeShare, l.TaxableValue, l.TaxAmount, l.UnitCost)),
            bare.Lines.OrderBy(l => l.BaseQty).Select(l => (l.BillChargeShare, l.TaxableValue, l.TaxAmount, l.UnitCost)));
        Assert.Equal((typed.GrandTotal, typed.TaxTotal), (bare.GrandTotal, bare.TaxTotal));
    }

    [Fact]
    public async Task Create_BillChargesEqualToTheSum_IsAccepted_AndAnyOtherNonZeroIsRejectedOnBillCharges()
    {
        var f = await MarginFixture.CreateAsync();
        var a = await f.ProductAsync();
        var type = await f.ChargeTypeAsync();

        var ok = await f.BuyAsync([Line(a, 1, 100m)], [Charge(type, 10m), Charge(type, 5m)], billCharges: 15m);
        var ex = await RejectedAsync(() => f.BuyAsync([Line(a, 1, 100m)], [Charge(type, 10m), Charge(type, 5m)], billCharges: 7m));

        Assert.Equal(15m, ok.BillCharges);
        Assert.Contains("billCharges", ex.Errors.Select(e => e.Field));
    }

    [Fact]
    public async Task Create_NegativeCharge_AndUnknownOrInactiveType_AreRejectedOnTheCharge_AndNothingIsCreated_AC36()
    {
        var f = await MarginFixture.CreateAsync();
        var a = await f.ProductAsync();
        var freight = await f.ChargeTypeAsync();
        var packing = await f.Db.PurchaseChargeTypes.SingleAsync(t => t.Code == "Packing");
        packing.IsActive = false;
        await f.Db.SaveChangesAsync();

        var negative = await RejectedAsync(() => f.BuyAsync([Line(a, 1, 100m)], [Charge(freight, 10m), Charge(freight, -1m)]));
        var unknown = await RejectedAsync(() => f.BuyAsync([Line(a, 1, 100m)], [Charge(Guid.NewGuid(), 10m)]));
        var inactive = await RejectedAsync(() => f.BuyAsync([Line(a, 1, 100m)], [Charge(packing.Id, 10m)]));

        Assert.Contains("charges[1].amount", negative.Errors.Select(e => e.Field));
        Assert.Contains("charges[0].chargeTypeId", unknown.Errors.Select(e => e.Field));
        Assert.Contains("charges[0].chargeTypeId", inactive.Errors.Select(e => e.Field));
        Assert.Empty(f.Db.PurchaseOrders);
        Assert.Empty(f.Db.PurchaseCharges);
    }

    [Fact]
    public async Task Create_NegativeBillChargesOnly_IsRejectedOnBillCharges()
    {
        var f = await MarginFixture.CreateAsync();
        var a = await f.ProductAsync();

        var ex = await RejectedAsync(() => f.BuyAsync([Line(a, 1, 100m)], billCharges: -5m));

        Assert.Contains("billCharges", ex.Errors.Select(e => e.Field));
    }

    [Fact]
    public async Task Create_NoCharges_StoresNoChargeRows_AC35()
    {
        var f = await MarginFixture.CreateAsync();
        var a = await f.ProductAsync();

        var purchase = await f.BuyAsync([Line(a, 5, 10m)]);

        Assert.Empty(await ChargesAsync(f, purchase.Id));
        Assert.Equal(0m, purchase.BillCharges);
        Assert.Equal(10m, purchase.Lines.Single().UnitCost);
    }

    [Fact]
    public async Task Create_TypedChargesWithBillDiscount_SpreadTheDiscountAndTheChargesIndependently()
    {
        var f = await MarginFixture.CreateAsync();
        var a = await f.ProductAsync();
        var b = await f.ProductAsync();

        var purchase = await f.BuyAsync([Line(a, 6, 100m), Line(b, 4, 100m)], [Charge(await f.ChargeTypeAsync(), 50m)], billDiscountPercent: 10m); // 1,000 less 100; charge 50

        var la = purchase.Lines.Single(l => l.ProductId == a.Product.Id);
        Assert.Equal((60m, 30m, 570m), (la.BillDiscountShare, la.BillChargeShare, la.TaxableValue)); // 600 - 60 + 30
        Assert.Equal(950m, purchase.TaxableTotal);
    }

    [Fact]
    public async Task Create_ForeignCurrency_ConvertsTheChargeAllocationsWithTheLinesRate_AndTheyStillAddUpExactly_AC34()
    {
        var f = await MarginFixture.CreateAsync();
        var usd = new Currency { Id = Guid.NewGuid(), Code = "USD", Name = "US Dollar", Symbol = "$" };
        var supplier = new Supplier { Id = Guid.NewGuid(), Name = "Global Ingredients Inc.", CurrencyId = usd.Id, StateId = f.Supplier.StateId };
        f.Db.AddRange(usd, supplier, new ExchangeRate { Id = Guid.NewGuid(), CurrencyId = usd.Id, RateToBase = 83.2m, EffectiveDate = new DateOnly(2026, 1, 1), CreatedByUserId = f.UserId });
        await f.Db.SaveChangesAsync();
        var a = await f.ProductAsync();
        var b = await f.ProductAsync();
        var c = await f.ProductAsync();

        var purchase = await f.BuyAsync([Line(a, 3, 10.10m), Line(b, 7, 3.33m), Line(c, 2, 5.55m)],
            [Charge(await f.ChargeTypeAsync("Freight"), 10.01m), Charge(await f.ChargeTypeAsync("Packing"), 3.33m, AllocationBasis.Quantity), Charge(await f.ChargeTypeAsync("Other"), 0.07m)], supplier: supplier);

        var charges = await ChargesAsync(f, purchase.Id);
        Assert.Equal(83.2m, purchase.ExchangeRateToBase);
        Assert.Equal([10.01m, 3.33m, 0.07m], charges.Select(x => x.OriginalAmount!.Value));
        foreach (var charge in charges) Assert.Equal(charge.Amount, charge.Allocations.Sum(x => x.Amount));
        foreach (var line in purchase.Lines) Assert.Equal(line.BillChargeShare, charges.SelectMany(x => x.Allocations).Where(x => x.PurchaseOrderLineId == line.Id).Sum(x => x.Amount));
        Assert.Equal(purchase.BillCharges, charges.Sum(x => x.Amount));
        Assert.Equal(purchase.OriginalBillCharges, charges.Sum(x => x.OriginalAmount!.Value));
    }
}
