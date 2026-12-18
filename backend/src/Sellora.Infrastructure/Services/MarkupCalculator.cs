using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Services;

/// <summary>Why a unit gets no price in a rule or bulk computation (the stored <see cref="PriceChangeBatchLine.Reason"/> codes).</summary>
public static class PriceSkipReasons
{
    public const string NoCost = "no_cost";
    public const string NoMrp = "no_mrp";
    public const string NoCurrentPrice = "no_current_price";
    public const string NonPositive = "non_positive";
    public const string NoRule = "no_rule";
    public const string UnitInactive = "unit_inactive";
    public const string MrpChanged = "mrp_changed";
    public const string BelowCostNotAcknowledged = "below_cost_not_ack";
    public const string Failed = "failed";
}

/// <summary>Inputs of one unit's price computation. Costs are per base unit and tax-exclusive; <see cref="Factor"/> is the unit's conversion factor to base.
/// <see cref="MrpExact"/> is the tax-inclusive MRP of one unit (null = none). <see cref="TaxPercent"/> is the sales tax rate used to move between inclusive and exclusive prices.</summary>
public sealed record PriceInput(
    PriceChangeMethod Method, decimal? Percent, MarkupRoundingMode Rounding, RoundingDirection Direction,
    decimal? CostPerBase, decimal Factor, decimal? CurrentPrice, decimal? MrpExact, bool PriceIncludesTax, decimal TaxPercent);

/// <summary>The result: <see cref="Price"/> null = skipped with <see cref="SkipReason"/> (a <see cref="PriceSkipReasons"/> code). Cost, MRP and margin are filled whenever known.</summary>
public sealed record PriceResult(
    decimal? Price, string? SkipReason, decimal? CostPerUnit, decimal? Mrp, bool CappedAtMrp, bool BelowCost, decimal? MarginPercent);

/// <summary>
/// R3c: the pure price arithmetic of markup rules and bulk updates (BR7-BR13, Algorithms "Price"). No EF, no I/O.
/// Order: base price by method, tax-inclusive conversion, rounding, MRP cap, then the skip / below-cost / margin findings.
/// </summary>
public static class MarkupCalculator
{
    private const decimal Nine = 9m;
    private const decimal EndIn9Step = 10m;

    public static PriceResult Compute(PriceInput i)
    {
        var costPerUnit = i.CostPerBase is > 0 ? i.CostPerBase.Value * i.Factor : (decimal?)null;
        var taxFactor = 1m + i.TaxPercent / 100m;
        var percent = i.Percent ?? 0m;
        decimal raw;

        switch (i.Method)
        {
            case PriceChangeMethod.OverCost:
            case PriceChangeMethod.MarkupRule:
                if (costPerUnit is not { } cost) return Skip(PriceSkipReasons.NoCost, null, i);
                raw = cost * (1m + percent / 100m);
                if (i.PriceIncludesTax) raw *= taxFactor;
                break;
            case PriceChangeMethod.BelowMrp:
                if (i.MrpExact is not > 0) return Skip(PriceSkipReasons.NoMrp, costPerUnit, i);
                raw = i.MrpExact.Value * (1m - percent / 100m);
                if (!i.PriceIncludesTax) raw /= taxFactor;
                break;
            case PriceChangeMethod.AdjustPercent:
                if (i.CurrentPrice is not { } current) return Skip(PriceSkipReasons.NoCurrentPrice, costPerUnit, i);
                raw = current * (1m + percent / 100m);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(i), "Unknown method.");
        }

        if (raw <= 0) return Skip(PriceSkipReasons.NonPositive, costPerUnit, i);
        var price = Round(raw, i.Rounding, i.Direction);
        if (price <= 0) return Skip(PriceSkipReasons.NonPositive, costPerUnit, i);

        // BR12 / Q13: never above the MRP; an exclusive price is compared with its tax-inclusive value.
        var capped = false;
        if (i.MrpExact is { } mrp and > 0)
        {
            var inclusive = i.PriceIncludesTax ? price : price * taxFactor;
            if (inclusive > mrp)
            {
                capped = true;
                price = Math.Floor((i.PriceIncludesTax ? mrp : mrp / taxFactor) * 100m) / 100m;
                if (price <= 0) return Skip(PriceSkipReasons.NonPositive, costPerUnit, i);
            }
        }

        var exclusive = i.PriceIncludesTax ? price / taxFactor : price;
        var below = costPerUnit is { } c && exclusive < c;
        decimal? margin = costPerUnit is { } cu && exclusive > 0 ? Math.Round((exclusive - cu) / exclusive * 100m, 2, MidpointRounding.AwayFromZero) : null;
        return new PriceResult(price, null, costPerUnit, i.MrpExact, capped, below, margin);
    }

    private static PriceResult Skip(string reason, decimal? costPerUnit, PriceInput i) => new(null, reason, costPerUnit, i.MrpExact, false, false, null);

    /// <summary>BR9. None = 2 decimals, Nearest005 = steps of 0.05, Nearest1 = whole numbers, EndIn9 = 9, 19, 29... (never below 9).
    /// Up = the smallest candidate at or above the value; Nearest = the closer candidate, ties up (E18).</summary>
    public static decimal Round(decimal value, MarkupRoundingMode mode, RoundingDirection direction)
    {
        switch (mode)
        {
            case MarkupRoundingMode.None: return ToStep(value, 0.01m, direction);
            case MarkupRoundingMode.Nearest005: return ToStep(value, 0.05m, direction);
            case MarkupRoundingMode.Nearest1: return ToStep(value, 1m, direction);
            case MarkupRoundingMode.EndIn9:
                if (value <= Nine) return Nine;
                var lower = Math.Floor((value - Nine) / EndIn9Step) * EndIn9Step + Nine;
                if (lower == value) return lower;
                var upper = lower + EndIn9Step;
                if (direction == RoundingDirection.Up) return upper;
                return value - lower < upper - value ? lower : upper;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    private static decimal ToStep(decimal value, decimal step, RoundingDirection direction)
    {
        var units = value / step;
        var whole = direction == RoundingDirection.Up ? Math.Ceiling(units) : Math.Round(units, 0, MidpointRounding.AwayFromZero);
        return whole * step;
    }

    /// <summary>BR6: the most specific active rule wins: (subcategory + level), (subcategory), (category + level), (category). A rule with a subcategory only applies to that subcategory.</summary>
    public static MarkupRule? PickRule(IEnumerable<MarkupRule> rules, Guid? categoryId, Guid? subcategoryId, PriceLevel level)
    {
        if (categoryId is not { } category) return null;
        var applicable = rules.Where(r => r.IsActive && r.CategoryId == category && (r.PriceLevel is null || r.PriceLevel == level)
            && (r.SubcategoryId is null || r.SubcategoryId == subcategoryId)).ToList();
        return applicable
            .OrderByDescending(r => r.SubcategoryId is not null)
            .ThenByDescending(r => r.PriceLevel is not null)
            .FirstOrDefault();
    }
}
