using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// R3b: the one place that decides which open <see cref="SellingPrice"/> a unit is sold at. For a unit, level L and branch B the first open row wins in this order
/// (R3b-OQ2, level first): (B, L), (company, L), (B, Retail), (company, Retail). Nothing found = no list price: the R3a MRP / manual path applies. Used by the POS catalog,
/// the sale line build and the pricing grid, so the three can never disagree.
/// </summary>
public static class PriceResolver
{
    /// <summary>One open price row (EffectiveTo NULL). <see cref="BranchId"/> NULL = the company price.</summary>
    public readonly record struct OpenPrice(Guid ProductUnitId, PriceLevel Level, Guid? BranchId, decimal Price);

    /// <summary>A resolved list price: the level whose row supplied it (after fallback) and whether that row is the branch's or the company's.</summary>
    public readonly record struct Resolved(decimal Price, PriceLevel LevelUsed, PriceScope Scope);

    /// <summary>The first match of the resolution order among <paramref name="openRows"/> (rows of one unit; rows of other branches are ignored).</summary>
    public static Resolved? Resolve(IEnumerable<OpenPrice> openRows, PriceLevel level, Guid? branchId)
    {
        var rows = openRows as IReadOnlyCollection<OpenPrice> ?? openRows.ToList();

        OpenPrice? Find(PriceLevel wanted, Guid? branch) =>
            rows.Where(r => r.Level == wanted && r.BranchId == branch).Select(r => (OpenPrice?)r).FirstOrDefault();

        if (branchId is { } b && Find(level, b) is { } branchLevel) return new Resolved(branchLevel.Price, level, PriceScope.Branch);
        if (Find(level, null) is { } companyLevel) return new Resolved(companyLevel.Price, level, PriceScope.Company);
        if (level != PriceLevel.Retail)
        {
            if (branchId is { } rb && Find(PriceLevel.Retail, rb) is { } branchRetail) return new Resolved(branchRetail.Price, PriceLevel.Retail, PriceScope.Branch);
            if (Find(PriceLevel.Retail, null) is { } companyRetail) return new Resolved(companyRetail.Price, PriceLevel.Retail, PriceScope.Company);
        }
        return null;
    }

    /// <summary>The open rows of the units that apply at <paramref name="branchId"/>: every company row, and that branch's rows. Grouped by unit. A caller that holds the
    /// product lock (sale: KEY SHARE) sees a stable set.</summary>
    public static async Task<Dictionary<Guid, List<OpenPrice>>> LoadOpenAsync(SelloraDbContext db, IReadOnlyCollection<Guid> productUnitIds, Guid? branchId, CancellationToken ct)
    {
        var rows = await db.SellingPrices.AsNoTracking()
            .Where(p => productUnitIds.Contains(p.ProductUnitId) && p.EffectiveTo == null && (p.BranchId == null || p.BranchId == branchId))
            .Select(p => new OpenPrice(p.ProductUnitId, p.PriceLevel, p.BranchId, p.Price))
            .ToListAsync(ct);
        return rows.GroupBy(r => r.ProductUnitId).ToDictionary(g => g.Key, g => g.ToList());
    }
}
