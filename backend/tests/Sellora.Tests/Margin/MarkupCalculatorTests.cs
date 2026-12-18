using Sellora.Domain.Entities;
using Sellora.Infrastructure.Services;

namespace Sellora.Tests.Margin;

/// <summary>R3c pure price arithmetic: markup on cost, tax-inclusive conversion, the four rounding rules in both directions, the MRP cap, skips, below-cost, margin, rule precedence.</summary>
public class MarkupCalculatorTests
{
    private static PriceInput Cost(decimal costPerBase, decimal percent, decimal factor = 1m, bool inclusive = false, decimal tax = 0m,
        MarkupRoundingMode rounding = MarkupRoundingMode.None, RoundingDirection direction = RoundingDirection.Nearest, decimal? mrp = null) =>
        new(PriceChangeMethod.OverCost, percent, rounding, direction, costPerBase, factor, null, mrp, inclusive, tax);

    // ---- AC-5, AC-18

    [Fact]
    public void Compute_CostTimesFactorTimesMarkup_ThenRounded_AC5()
    {
        Assert.Equal(100m, MarkupCalculator.Compute(Cost(80m, 25m, rounding: MarkupRoundingMode.Nearest1)).Price);
        Assert.Equal(1000m, MarkupCalculator.Compute(Cost(80m, 25m, factor: 10m, rounding: MarkupRoundingMode.Nearest1)).Price);
    }

    [Fact]
    public void Compute_TaxInclusiveProduct_AddsTheTaxToTheMarkedUpCost_AC18()
    {
        Assert.Equal(141.60m, MarkupCalculator.Compute(Cost(100m, 20m, inclusive: true, tax: 18m)).Price);
        Assert.Equal(120m, MarkupCalculator.Compute(Cost(100m, 20m, inclusive: false, tax: 18m)).Price);
    }

    [Fact]
    public void Compute_ZeroMarkup_PriceEqualsCost()
    {
        var r = MarkupCalculator.Compute(Cost(80m, 0m));

        Assert.Equal(80m, r.Price);
        Assert.Equal(0m, r.MarginPercent);
        Assert.False(r.BelowCost);
    }

    [Fact]
    public void Compute_MarginIsOnTheTaxExclusivePrice()
    {
        var r = MarkupCalculator.Compute(Cost(100m, 25m, inclusive: true, tax: 18m)); // 125 x 1.18 = 147.50 incl, 125 excl

        Assert.Equal(147.50m, r.Price);
        Assert.Equal(20.00m, r.MarginPercent); // (125 - 100) / 125
        Assert.Equal(100m, r.CostPerUnit);
    }

    // ---- rounding (BR9, E18)

    [Theory]
    [InlineData(12.344, RoundingDirection.Nearest, 12.34)]
    [InlineData(12.345, RoundingDirection.Nearest, 12.35)]
    [InlineData(12.341, RoundingDirection.Up, 12.35)]
    [InlineData(12.34, RoundingDirection.Up, 12.34)]
    public void Round_None_IsTwoDecimals(double value, RoundingDirection direction, double expected) =>
        Assert.Equal((decimal)expected, MarkupCalculator.Round((decimal)value, MarkupRoundingMode.None, direction));

    [Theory]
    [InlineData(12.32, RoundingDirection.Nearest, 12.30)]
    [InlineData(12.33, RoundingDirection.Nearest, 12.35)]
    [InlineData(12.325, RoundingDirection.Nearest, 12.35)] // a tie goes up
    [InlineData(12.31, RoundingDirection.Up, 12.35)]
    [InlineData(12.35, RoundingDirection.Up, 12.35)]
    public void Round_Nearest005_IsFiveHundredths(double value, RoundingDirection direction, double expected) =>
        Assert.Equal((decimal)expected, MarkupCalculator.Round((decimal)value, MarkupRoundingMode.Nearest005, direction));

    [Theory]
    [InlineData(12.49, RoundingDirection.Nearest, 12)]
    [InlineData(12.5, RoundingDirection.Nearest, 13)]
    [InlineData(12.01, RoundingDirection.Up, 13)]
    [InlineData(12.0, RoundingDirection.Up, 12)]
    public void Round_Nearest1_IsWholeNumbers(double value, RoundingDirection direction, double expected) =>
        Assert.Equal((decimal)expected, MarkupCalculator.Round((decimal)value, MarkupRoundingMode.Nearest1, direction));

    [Theory]
    [InlineData(43, RoundingDirection.Nearest, 39)]
    [InlineData(44, RoundingDirection.Nearest, 49)] // 44 is 5 from 39 and 5 from 49: ties up
    [InlineData(46, RoundingDirection.Nearest, 49)]
    [InlineData(40, RoundingDirection.Up, 49)]
    [InlineData(49, RoundingDirection.Up, 49)]
    [InlineData(49, RoundingDirection.Nearest, 49)]
    [InlineData(50.01, RoundingDirection.Up, 59)]
    [InlineData(99.4, RoundingDirection.Nearest, 99)]
    public void Round_EndIn9_PicksFromNineNineteenTwentyNine(double value, RoundingDirection direction, double expected) =>
        Assert.Equal((decimal)expected, MarkupCalculator.Round((decimal)value, MarkupRoundingMode.EndIn9, direction));

    [Theory]
    [InlineData(3, RoundingDirection.Nearest)]
    [InlineData(3, RoundingDirection.Up)]
    [InlineData(8.99, RoundingDirection.Up)]
    [InlineData(9, RoundingDirection.Nearest)]
    public void Round_EndIn9_UnderTen_IsNine_E18(double value, RoundingDirection direction) =>
        Assert.Equal(9m, MarkupCalculator.Round((decimal)value, MarkupRoundingMode.EndIn9, direction));

    [Theory]
    [InlineData(9.5, RoundingDirection.Nearest, 9)]  // closer to 9 than to 19
    [InlineData(9.5, RoundingDirection.Up, 19)]      // the direction decides
    [InlineData(15, RoundingDirection.Nearest, 19)]
    public void Round_EndIn9_JustOverNine_FollowsTheDirection_E18(double value, RoundingDirection direction, double expected) =>
        Assert.Equal((decimal)expected, MarkupCalculator.Round((decimal)value, MarkupRoundingMode.EndIn9, direction));

    // ---- MRP cap (BR12)

    [Fact]
    public void Compute_PriceAboveTheMrp_IsCappedAtTheMrpAndFlagged()
    {
        var r = MarkupCalculator.Compute(Cost(80m, 50m, mrp: 100m)); // 120 > 100

        Assert.Equal(100m, r.Price);
        Assert.True(r.CappedAtMrp);
    }

    [Fact]
    public void Compute_ExclusiveProduct_ComparesTheTaxInclusivePriceWithTheMrp_AndWritesTheExclusiveCap()
    {
        var r = MarkupCalculator.Compute(Cost(100m, 20m, inclusive: false, tax: 18m, mrp: 118m)); // 120 excl = 141.60 incl > 118

        Assert.Equal(100m, r.Price);
        Assert.True(r.CappedAtMrp);
    }

    [Fact]
    public void Compute_CapIsTruncatedSoThePriceNeverExceedsAFractionalMrp()
    {
        var r = MarkupCalculator.Compute(Cost(100m, 50m, mrp: 99.999m));

        Assert.Equal(99.99m, r.Price);
    }

    [Fact]
    public void Compute_PriceBelowTheMrp_IsNotCapped()
    {
        var r = MarkupCalculator.Compute(Cost(80m, 10m, mrp: 100m));

        Assert.Equal(88m, r.Price);
        Assert.False(r.CappedAtMrp);
    }

    [Fact]
    public void Compute_RoundingHappensBeforeTheCap()
    {
        // 88 rounds up to 89 (end in 9), which is under the MRP of 100: not capped. With an MRP of 85 the rounded 89 is cut to 85.
        Assert.Equal(89m, MarkupCalculator.Compute(Cost(80m, 10m, rounding: MarkupRoundingMode.EndIn9, direction: RoundingDirection.Up, mrp: 100m)).Price);
        var capped = MarkupCalculator.Compute(Cost(80m, 10m, rounding: MarkupRoundingMode.EndIn9, direction: RoundingDirection.Up, mrp: 85m));
        Assert.Equal(85m, capped.Price);
        Assert.True(capped.CappedAtMrp);
    }

    // ---- skips (BR13) and below cost (E6)

    [Fact]
    public void Compute_NoCost_IsSkipped() =>
        Assert.Equal(PriceSkipReasons.NoCost, MarkupCalculator.Compute(new PriceInput(PriceChangeMethod.OverCost, 10m, MarkupRoundingMode.None, RoundingDirection.Nearest, null, 1m, null, null, false, 0m)).SkipReason);

    [Fact]
    public void Compute_ZeroCost_IsSkipped() =>
        Assert.Equal(PriceSkipReasons.NoCost, MarkupCalculator.Compute(Cost(0m, 10m)).SkipReason);

    [Fact]
    public void Compute_BelowMrpWithoutAnMrp_IsSkipped()
    {
        var r = MarkupCalculator.Compute(new PriceInput(PriceChangeMethod.BelowMrp, 10m, MarkupRoundingMode.None, RoundingDirection.Nearest, 50m, 1m, null, null, false, 0m));

        Assert.Equal(PriceSkipReasons.NoMrp, r.SkipReason);
        Assert.Null(r.Price);
    }

    [Fact]
    public void Compute_AdjustPercentWithoutACurrentPrice_IsSkipped()
    {
        var r = MarkupCalculator.Compute(new PriceInput(PriceChangeMethod.AdjustPercent, -5m, MarkupRoundingMode.None, RoundingDirection.Nearest, 50m, 1m, null, null, false, 0m));

        Assert.Equal(PriceSkipReasons.NoCurrentPrice, r.SkipReason);
    }

    [Fact]
    public void Compute_ResultOfZeroOrLess_IsSkipped_AC15()
    {
        var r = MarkupCalculator.Compute(new PriceInput(PriceChangeMethod.AdjustPercent, -100m, MarkupRoundingMode.None, RoundingDirection.Nearest, 50m, 1m, 40m, null, false, 0m));

        Assert.Equal(PriceSkipReasons.NonPositive, r.SkipReason);
    }

    [Fact]
    public void Compute_BelowMrp_TakesThePercentOffTheMrp_ForTheInclusiveAndTheExclusiveProduct()
    {
        PriceInput Input(bool inclusive) => new(PriceChangeMethod.BelowMrp, 10m, MarkupRoundingMode.None, RoundingDirection.Nearest, 50m, 1m, null, 118m, inclusive, 18m);

        Assert.Equal(106.20m, MarkupCalculator.Compute(Input(true)).Price);   // 118 x 0.9
        Assert.Equal(90m, MarkupCalculator.Compute(Input(false)).Price);      // 106.20 / 1.18
    }

    [Fact]
    public void Compute_AdjustPercent_IsOnTheCurrentPrice()
    {
        var r = MarkupCalculator.Compute(new PriceInput(PriceChangeMethod.AdjustPercent, -5m, MarkupRoundingMode.Nearest1, RoundingDirection.Nearest, 50m, 1m, 120m, null, false, 0m));

        Assert.Equal(114m, r.Price);
    }

    [Fact]
    public void Compute_PriceUnderTheLandedCost_IsFlaggedBelowCost_AC16()
    {
        var r = MarkupCalculator.Compute(new PriceInput(PriceChangeMethod.BelowMrp, 50m, MarkupRoundingMode.None, RoundingDirection.Nearest, 60m, 1m, null, 100m, false, 0m));

        Assert.Equal(50m, r.Price);
        Assert.True(r.BelowCost);
        Assert.True(r.MarginPercent < 0);
    }

    // ---- rule precedence (BR6, AC-2)

    private static MarkupRule Rule(Guid category, Guid? sub, PriceLevel? level, decimal percent, bool active = true) =>
        new() { Id = Guid.NewGuid(), CategoryId = category, SubcategoryId = sub, PriceLevel = level, MarkupPercent = percent, IsActive = active };

    [Fact]
    public void PickRule_TheMoreSpecificRuleWins()
    {
        var category = Guid.NewGuid();
        var rice = Guid.NewGuid();
        var categoryRule = Rule(category, null, null, 10m);
        var categoryRetail = Rule(category, null, PriceLevel.Retail, 11m);
        var riceRule = Rule(category, rice, null, 12m);
        var riceRetail = Rule(category, rice, PriceLevel.Retail, 13m);
        MarkupRule[] rules = [categoryRule, categoryRetail, riceRule, riceRetail];

        Assert.Same(riceRetail, MarkupCalculator.PickRule(rules, category, rice, PriceLevel.Retail));      // sub + level
        Assert.Same(riceRule, MarkupCalculator.PickRule(rules, category, rice, PriceLevel.Wholesale));     // sub, any level
        Assert.Same(categoryRetail, MarkupCalculator.PickRule(rules, category, null, PriceLevel.Retail));  // category + level
        Assert.Same(categoryRule, MarkupCalculator.PickRule(rules, category, null, PriceLevel.Wholesale)); // category, any level
    }

    [Fact]
    public void PickRule_ASubcategoryWithoutARule_FallsBackToTheCategoryRule_AndASubcategoryRuleDoesNotLeakToSiblings()
    {
        var category = Guid.NewGuid();
        var rice = Guid.NewGuid();
        var pulses = Guid.NewGuid();
        var categoryRule = Rule(category, null, null, 10m);
        var riceRule = Rule(category, rice, null, 12m);

        Assert.Same(categoryRule, MarkupCalculator.PickRule([categoryRule, riceRule], category, pulses, PriceLevel.Retail));
        Assert.Null(MarkupCalculator.PickRule([riceRule], category, pulses, PriceLevel.Retail));
    }

    [Fact]
    public void PickRule_IgnoresInactiveRules_AndAProductWithoutACategory()
    {
        var category = Guid.NewGuid();
        var inactive = Rule(category, null, null, 10m, active: false);

        Assert.Null(MarkupCalculator.PickRule([inactive], category, null, PriceLevel.Retail));
        Assert.Null(MarkupCalculator.PickRule([Rule(category, null, null, 10m)], null, null, PriceLevel.Retail));
    }
}
