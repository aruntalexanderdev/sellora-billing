using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// R3c: the data a price computation needs for a set of products (cost basis, MRP fallback, tax rates, price basis), loaded in a few batched queries, and the glue to
/// <see cref="MarkupCalculator"/>. Shared by the pricing grid (rule suggestion), the bulk preview and the bulk apply recheck, so the three cannot disagree.
/// </summary>
public sealed class MarginPricingContext
{
    private readonly Dictionary<Guid, decimal> costPerBase;
    private readonly Dictionary<Guid, List<(decimal Mrp, decimal Factor)>> stockMrps;
    private readonly Dictionary<Guid, List<ProductUnit>> unitsByProduct;
    private readonly Dictionary<Guid, decimal> taxPercents;
    private readonly BusinessSettings settings;

    private MarginPricingContext(Dictionary<Guid, decimal> cost, Dictionary<Guid, List<(decimal, decimal)>> mrps, Dictionary<Guid, List<ProductUnit>> units,
        Dictionary<Guid, decimal> tax, BusinessSettings settings)
    {
        costPerBase = cost;
        stockMrps = mrps;
        unitsByProduct = units;
        taxPercents = tax;
        this.settings = settings;
    }

    public static async Task<MarginPricingContext> LoadAsync(SelloraDbContext db, ITaxResolver taxResolver, IReadOnlyCollection<Guid> productIds, CancellationToken ct, bool includeCost = true)
    {
        var settings = await db.BusinessSettings.AsNoTracking().FirstAsync(ct);
        var ids = productIds.ToList();

        var units = (await db.ProductUnits.AsNoTracking().Where(u => ids.Contains(u.ProductId) && u.IsActive).ToListAsync(ct))
            .GroupBy(u => u.ProductId).ToDictionary(g => g.Key, g => g.ToList());

        // DQ5: the company-wide newest batch with a cost above 0, skipping batches of cancelled purchases (all branches, so branch runs see the same cost).
        var cost = new Dictionary<Guid, decimal>();
        if (includeCost)
        {
            var batches = await db.PurchaseBatches.IgnoreQueryFilters([BranchQueryFilter.Name]).AsNoTracking()
                .Where(b => ids.Contains(b.ProductId) && b.UnitCost > 0
                    && (b.PurchaseOrderLineId == null || b.PurchaseOrderLine!.PurchaseOrder.Status != PurchaseStatus.Cancelled))
                .Select(b => new { b.ProductId, b.UnitCost, b.CreatedAt, b.BatchSequence })
                .ToListAsync(ct);
            cost = batches.GroupBy(b => b.ProductId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(b => b.CreatedAt).ThenByDescending(b => b.BatchSequence).First().UnitCost);
        }

        // Q13: the MRPs of batches that still hold stock, for a unit with no master MRP.
        var stock = await db.PurchaseBatches.IgnoreQueryFilters([BranchQueryFilter.Name]).AsNoTracking()
            .Where(b => ids.Contains(b.ProductId) && b.RemainingBaseQty > 0 && b.Mrp != null && b.MrpUnitFactor != null)
            .Select(b => new { b.ProductId, Mrp = b.Mrp!.Value, Factor = b.MrpUnitFactor!.Value })
            .ToListAsync(ct);
        var mrps = stock.GroupBy(b => b.ProductId).ToDictionary(g => g.Key, g => g.Select(b => (b.Mrp, b.Factor)).ToList());

        var tax = settings.CountryId is { } country
            ? (await taxResolver.ResolveCurrentSalesPercentsAsync(country, await TaxDates.TodayAsync(db, country, null, ct), ids, ct)).ToDictionary(kv => kv.Key, kv => kv.Value)
            : new Dictionary<Guid, decimal>();
        return new MarginPricingContext(cost, mrps, units, tax, settings);
    }

    public decimal? CostPerBase(Guid productId) => costPerBase.TryGetValue(productId, out var c) ? c : null;

    public bool IncludesTax(Product product) => SalesTaxRules.PriceIncludesTax(product, settings);

    public decimal TaxPercent(Guid productId) => taxPercents.GetValueOrDefault(productId, 0m);

    /// <summary>The tax-inclusive MRP of one sold unit: the unit's master MRP (own, else derived from a larger unit), else the lowest MRP among batches with stock (Q13).</summary>
    public decimal? Mrp(ProductUnit unit)
    {
        var all = unitsByProduct.GetValueOrDefault(unit.ProductId) ?? [];
        if (MrpResolver.Resolve(unit, all, null, null) is { } master && master.Snapshot > 0) return master.Exact(1m);

        decimal? lowest = null;
        foreach (var (mrp, factor) in stockMrps.GetValueOrDefault(unit.ProductId) ?? [])
        {
            var value = MrpResolver.Resolve(unit, all, mrp, factor);
            if (value is not { } v || v.Snapshot <= 0) continue;
            var exact = v.Exact(1m);
            if (lowest is null || exact < lowest) lowest = exact;
        }
        return lowest;
    }

    public PriceInput Input(Product product, ProductUnit unit, PriceChangeMethod method, decimal? percent, MarkupRoundingMode rounding, RoundingDirection direction, decimal? currentPrice) =>
        new(method, percent, rounding, direction, CostPerBase(product.Id), unit.ConversionFactorToBase, currentPrice, Mrp(unit), IncludesTax(product), TaxPercent(product.Id));
}
