using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// An MRP as an exact fraction, so a per-piece value of a Box-of-12 MRP (100 / 12) is never rounded before it is compared with a price.
/// <see cref="Numerator"/> / <see cref="Denominator"/> is the MRP of the sold unit. Multiplying first (<see cref="Exact"/>) keeps
/// 12 pieces of a 100-per-Box batch at exactly 100.
/// </summary>
public readonly record struct MrpValue(decimal Numerator, decimal Denominator)
{
    /// <summary>The MRP of one sold unit, truncated to 4 decimals (the column scale); a snapshot never rounds up.</summary>
    public decimal Snapshot => MrpRules.Truncate4(Numerator / Denominator);

    /// <summary>The exact MRP of <paramref name="qty"/> sold units, before rounding.</summary>
    public decimal Exact(decimal qty) => Numerator * qty / Denominator;

    /// <summary>Equal fractions give equal keys (decimal division is correctly rounded), used to group draws.</summary>
    public decimal Key => Numerator / Denominator;
}

/// <summary>R3a MRP rules shared by purchases, adjustments, products and sales.</summary>
public static class MrpRules
{
    /// <summary>Truncates (toward zero) to 4 decimals.</summary>
    public static decimal Truncate4(decimal value) => Math.Truncate(value * 10000m) / 10000m;

    /// <summary>An entered MRP: null stays null; otherwise it must be &gt; 0 with at most 4 decimals (E11).</summary>
    public static decimal? Validate(decimal? mrp, string field)
    {
        if (mrp is not { } value) return null;
        if (value <= 0) throw new DomainValidationException(field, "MRP must be greater than zero.");
        if (Math.Round(value, 4, MidpointRounding.AwayFromZero) != value) throw new DomainValidationException(field, "MRP can have at most 4 decimal places.");
        return value;
    }

    /// <summary>The factor stored beside a batch MRP is numeric(18,6); a finer factor cannot be stored exactly.</summary>
    public static decimal EnsureFactorStorable(decimal factor, string field)
    {
        if (Math.Round(factor, 6, MidpointRounding.AwayFromZero) != factor)
        {
            throw new DomainValidationException(field, "An MRP cannot be recorded for a unit whose conversion factor has more than 6 decimal places.");
        }
        return factor;
    }

    /// <summary>Compares factors as the database stores them on a batch (6 dp).</summary>
    public static bool SameFactor(decimal a, decimal b) => Math.Round(a, 6, MidpointRounding.AwayFromZero) == Math.Round(b, 6, MidpointRounding.AwayFromZero);
}

/// <summary>
/// The MRP that applies to one FIFO draw sold in a given unit (R3a rules 4a-4d, DQ4). Pure: callers pass the product's units, so no query runs here.
/// </summary>
public static class MrpResolver
{
    /// <param name="sold">The unit being sold (factor f).</param>
    /// <param name="productUnits">All units of the product (for rule c).</param>
    /// <param name="batchMrp">The batch MRP as entered, or null.</param>
    /// <param name="batchMrpUnitFactor">The factor of the unit the batch MRP was entered in.</param>
    public static MrpValue? Resolve(ProductUnit sold, IEnumerable<ProductUnit> productUnits, decimal? batchMrp, decimal? batchMrpUnitFactor)
    {
        var f = sold.ConversionFactorToBase;

        // (a) an explicit MRP on the sold unit applies when the batch has none, or the unit differs from the one the batch was received in (DQ4)
        if (sold.Mrp is { } own && (batchMrp is null || batchMrpUnitFactor is null || !MrpRules.SameFactor(f, batchMrpUnitFactor.Value)))
        {
            return new MrpValue(own, 1m);
        }

        // (b) the batch MRP converted to the sold unit
        if (batchMrp is { } entered && batchMrpUnitFactor is { } entryFactor && entryFactor > 0)
        {
            return new MrpValue(entered * f, entryFactor);
        }

        // (c) the nearest larger active unit that has an MRP, converted
        var larger = productUnits
            .Where(u => u.IsActive && u.Mrp is not null && u.ConversionFactorToBase > f)
            .OrderBy(u => u.ConversionFactorToBase)
            .FirstOrDefault();
        if (larger is { Mrp: { } pack })
        {
            return new MrpValue(pack * f, larger.ConversionFactorToBase);
        }

        // (d) none
        return null;
    }
}
