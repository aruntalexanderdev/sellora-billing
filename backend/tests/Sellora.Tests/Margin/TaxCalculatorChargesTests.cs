using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Taxes;
using Sellora.Tests.TaxProfiles;
using static Sellora.Tests.TaxProfiles.TaxCalcBuilders;

namespace Sellora.Tests.Margin;

/// <summary>
/// R3c typed charges in the shared tax calculator. The risk named in the design: sales use the same calculator, so with no typed charges (Charges = null) the results must be exactly
/// today's. The regression tests compare the legacy path (BillCharges only) with the typed path of one by-value charge over a matrix of documents, and pin the legacy numbers.
/// </summary>
public class TaxCalculatorChargesTests
{
    private static string Flatten(TaxDocumentResult r) => string.Join("|", new[]
    {
        $"{r.Subtotal}/{r.DiscountTotal}/{r.ChargesTotal}/{r.TaxableTotal}/{r.TaxTotal}/{r.GrandTotal}/{r.BillDiscountAmount}/{r.EffectiveBillDiscountPercent}",
    }.Concat(r.Lines.Select(l =>
        $"{l.Index}:{l.Gross}/{l.LineDiscount}/{l.BillDiscountShare}/{l.BillChargeShare}/{l.OtherCharges}/{l.Taxable}/{l.TaxTotal}/{l.LineTotal}/" +
        string.Join(",", l.Rows.Select(x => $"{x.Code}={x.BaseAmount}:{x.TaxAmount}")))));

    private static TaxCalcDocument Typed(TaxCalcDocument doc, params TaxCalcCharge[] charges) => doc with { Charges = charges };

    public static TheoryData<bool, bool, decimal?, decimal, int> Matrix()
    {
        var data = new TheoryData<bool, bool, decimal?, decimal, int>();
        foreach (var inclusive in new[] { false, true })
            foreach (var withOther in new[] { false, true })
                foreach (var pct in new decimal?[] { null, 10m })
                    foreach (var charges in new[] { 0m, 100m, 33.33m })
                        foreach (var precision in new[] { 2, 3 })
                            data.Add(inclusive, withOther, pct, charges, precision);
        return data;
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Calculate_OneByValueTypedCharge_GivesExactlyTheLegacySingleSpread(bool inclusive, bool withOther, decimal? pct, decimal charges, int precision)
    {
        var rates = Gst(18);
        TaxCalcLine[] lines =
        [
            Line(rates, 99.99m, qty: 7, discount: 10, other: withOther ? 5 : 0, inclusive: inclusive),
            Line(rates, 12.5m, qty: 3, other: withOther ? 2.5m : 0, inclusive: inclusive),
            Line(rates, 250m, qty: 1, discount: 0.25m, inclusive: inclusive),
        ];
        var legacy = Doc(lines, precision, pct: pct, charges: charges);

        var oldPath = Calc(legacy);
        var newPath = Calc(Typed(legacy, new TaxCalcCharge(charges, AllocationBasis.Value)));

        Assert.Null(oldPath.ChargeShares);
        Assert.Equal(Flatten(oldPath), Flatten(newPath));
    }

    [Fact]
    public void Calculate_WithoutTypedCharges_KeepsTodaysNumbers_ExclusiveBillChargesAndDiscount()
    {
        // Pinned numbers of the legacy spread: lines 600 and 400, discount 10% of 1,000 = 100 (60 / 40), charges 100 by value (60 / 40), GST 18%.
        var rates = Gst(18);
        var r = Calc(Doc([Line(rates, 600), Line(rates, 400)], pct: 10m, charges: 100m));

        Assert.Equal((60m, 40m), (r.Lines[0].BillDiscountShare, r.Lines[1].BillDiscountShare));
        Assert.Equal((60m, 40m), (r.Lines[0].BillChargeShare, r.Lines[1].BillChargeShare));
        Assert.Equal((600m, 400m), (r.Lines[0].Taxable, r.Lines[1].Taxable));
        Assert.Equal((1000m, 180m, 1180m), (r.TaxableTotal, r.TaxTotal, r.GrandTotal));
    }

    [Fact]
    public void Calculate_TwoCharges_EachOnItsOwnBasis_LineShareIsTheSum()
    {
        var rates = Gst(18);
        // Lines: gross 600 (qty 1 = 10 base units) and gross 400 (qty 30 base units).
        var doc = Doc([Line(rates, 600, qty: 1, baseQty: 10), Line(rates, 400, qty: 1, baseQty: 30)]);

        var r = Calc(Typed(doc, new TaxCalcCharge(100m, AllocationBasis.Value), new TaxCalcCharge(40m, AllocationBasis.Quantity)));

        Assert.Equal([60m, 40m], r.ChargeShares![0]);
        Assert.Equal([10m, 30m], r.ChargeShares[1]); // 25% / 75% of the quantity-based charge, in base units
        Assert.Equal(70m, r.Lines[0].BillChargeShare);
        Assert.Equal(70m, r.Lines[1].BillChargeShare);
        Assert.Equal(140m, r.ChargesTotal);
        Assert.Equal(670m, r.Lines[0].Taxable);
        Assert.Equal(470m, r.Lines[1].Taxable);
    }

    [Fact]
    public void Calculate_QuantityBasis_UsesBaseQuantityNotTheEnteredUnit()
    {
        var rates = Gst(18);
        // 1 box of 10 pieces and 30 pieces: AC-29, 25% and 75%.
        var r = Calc(Typed(Doc([Line(rates, 50, qty: 1, baseQty: 10), Line(rates, 10, qty: 30, baseQty: 30)]), new TaxCalcCharge(100m, AllocationBasis.Quantity)));

        Assert.Equal([25m, 75m], r.ChargeShares![0]);
    }

    [Fact]
    public void Calculate_EveryWeightZero_SharesEquallyAndTheRemainderGoesToTheLastLine()
    {
        var rates = Gst(18);
        var free = Doc([Line(rates, 0), Line(rates, 0), Line(rates, 0)]);

        var byValue = Calc(Typed(free, new TaxCalcCharge(100m, AllocationBasis.Value)));
        var byQty = Calc(Typed(free with { Lines = free.Lines.Select(l => l with { BaseQty = 0 }).ToList() }, new TaxCalcCharge(100m, AllocationBasis.Quantity)));

        Assert.Equal([33.33m, 33.33m, 33.34m], byValue.ChargeShares![0]);
        Assert.Equal([33.33m, 33.33m, 33.34m], byQty.ChargeShares![0]);
    }

    [Fact]
    public void Calculate_RemainderGoesToTheLargestWeight_AndEverySharesSumsExactlyToItsCharge()
    {
        var rates = Gst(18);
        var doc = Doc([Line(rates, 100), Line(rates, 200), Line(rates, 333.33m)]);

        var r = Calc(Typed(doc, new TaxCalcCharge(100m, AllocationBasis.Value), new TaxCalcCharge(0.07m, AllocationBasis.Quantity), new TaxCalcCharge(10m, AllocationBasis.Value)));

        for (var c = 0; c < 3; c++) Assert.Equal(new[] { 100m, 0.07m, 10m }[c], r.ChargeShares![c].Sum());
        Assert.Equal(r.ChargesTotal, r.Lines.Sum(l => l.BillChargeShare));
        Assert.Equal(r.Lines[2].BillChargeShare, r.ChargeShares![0][2] + r.ChargeShares[1][2] + r.ChargeShares[2][2]);
    }

    [Fact]
    public void Calculate_NegativeCharge_IsRejectedOnTheChargeAmount()
    {
        var doc = Typed(Doc([Line(Gst(18), 100)]), new TaxCalcCharge(10m, AllocationBasis.Value), new TaxCalcCharge(-1m, AllocationBasis.Value));

        Assert.Contains("charges[1].amount", ErrorFields(doc));
    }

    [Fact]
    public void Calculate_BillChargesThatDoNotMatchTheCharges_IsRejectedOnBillCharges_ButZeroOrTheSumIsAccepted()
    {
        var charges = new[] { new TaxCalcCharge(10m, AllocationBasis.Value), new TaxCalcCharge(5m, AllocationBasis.Quantity) };

        Assert.Contains("billCharges", ErrorFields(Doc([Line(Gst(18), 100)], charges: 7m) with { Charges = charges }));
        Assert.Empty(ErrorFields(Doc([Line(Gst(18), 100)], charges: 15m) with { Charges = charges }));
        Assert.Empty(ErrorFields(Doc([Line(Gst(18), 100)], charges: 0m) with { Charges = charges }));
    }

    [Fact]
    public void Calculate_ChargeWithTooManyDecimals_IsRejectedOnTheChargeAmount() =>
        Assert.Contains("charges[0].amount", ErrorFields(Typed(Doc([Line(Gst(18), 100)], precision: 2), new TaxCalcCharge(1.005m, AllocationBasis.Value))));

    [Fact]
    public void Calculate_InclusiveLinesWithTypedCharges_TaxTheChargeShareAtTheLineRate()
    {
        // Inclusive 118 + charge 50: the customer-facing amount stays 118, the 50 is taxable on top at 18% (as the single spread does today).
        var r = Calc(Typed(Doc([Line(Gst(18), 118, inclusive: true)]), new TaxCalcCharge(50m, AllocationBasis.Quantity)));

        Assert.Equal(150m, r.Lines[0].Taxable);
        Assert.Equal(27m, r.Lines[0].TaxTotal);
    }
}
