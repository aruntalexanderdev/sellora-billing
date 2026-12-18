using Sellora.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Entities;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Reports;

internal sealed record StockMovementReportFilter(string? Search, StockMovementType? Type, DateOnly? DateFrom, DateOnly? DateTo, Guid? StockLocationId);
internal sealed record StockReportFilter(string? Search, string? Category, Guid? CategoryId, Guid? SubcategoryId, StockStatus? Status, Guid? StockLocationId, Guid? UnitId = null);

/// <summary>Current-stock report query (PD-D49), shared by the screen endpoint, the report print endpoint and the stock overview. The caller loads
/// <see cref="StockVisibility.LoadForBalancesAsync"/> and has already denied an invisible location.</summary>
internal sealed class StockReportQueries(SelloraDbContext db)
{
    /// <summary>R1 (D2): one row per product and scope group (see <see cref="StockVisibility.Groups"/>), the groups' queries combined with
    /// UNION ALL so filtering, counting and paging stay in SQL. Outside the Company view there is one ungrouped group: one row per product, as before.</summary>
    private IQueryable<StockProductRow> Query(StockReportFilter f, List<StockScopeGroup> groups)
    {
        IQueryable<StockProductRow>? query = null;
        for (var i = 0; i < groups.Count; i++)
        {
            var one = GroupQuery(groups[i], i);
            query = query is null ? one : query.Concat(one);
        }
        query ??= GroupQuery(new StockScopeGroup(null, null, null, StockScopeGroupKind.Ungrouped, []), 0);

        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim().ToLower();
            query = query.Where(p => p.Name.ToLower().Contains(s) || p.Sku.ToLower().Contains(s));
        }
        if (!string.IsNullOrWhiteSpace(f.Category)) query = query.Where(p => p.Category == f.Category); // legacy name filter (FI-D17)
        if (f.CategoryId is not null) query = query.Where(p => p.CategoryId == f.CategoryId);
        if (f.SubcategoryId is not null) query = query.Where(p => p.SubcategoryId == f.SubcategoryId);
        if (f.UnitId is not null) query = query.Where(p => p.UnitId == f.UnitId);
        if (f.Status is not null)
        {
            query = f.Status switch
            {
                StockStatus.OutOfStock => query.Where(p => p.QuantityOnHand <= 0),
                StockStatus.Low => query.Where(p => p.QuantityOnHand > 0 && p.QuantityOnHand < p.ReorderLevel),
                _ => query.Where(p => p.QuantityOnHand > 0 && p.QuantityOnHand >= p.ReorderLevel),
            };
        }
        return query;
    }

    private IQueryable<StockProductRow> GroupQuery(StockScopeGroup group, int order)
    {
        var scope = group.LocationIds;
        Guid? branchId = group.BranchId;
        string? branchCode = group.BranchCode;
        string? branchName = group.BranchName;
        string? kind = group.Kind == StockScopeGroupKind.Ungrouped ? null : group.Kind.ToString();
        // R3b: the reorder level a row is compared with is COALESCE(that branch's setting, the product level). Branch group: its branch; ungrouped (the active-branch view or one
        // explicit location): the active branch; "Company locations" and "All branches" rows keep the product level (R3b-DQ4). 0 = no alert.
        Guid? levelBranch = group.Kind switch
        {
            StockScopeGroupKind.Branch => group.BranchId,
            StockScopeGroupKind.Ungrouped => db.BranchContext.ActiveBranchId,
            _ => null,
        };
        var products = db.Products.Where(p => p.IsActive);
        // A branch (or company-locations) row only where the product has stock records at those locations: otherwise a chain with many
        // branches lists every product once per branch. The "All branches" row (all-branch members) and the default view list every product.
        if (group.Kind is StockScopeGroupKind.Branch or StockScopeGroupKind.Company)
            products = products.Where(p => db.StockItems.Any(s => s.ProductId == p.Id && scope.Contains(s.StockLocationId)));
        return products
            .Select(p => new StockProductRow
            {
                Id = p.Id,
                Sku = p.Sku,
                Name = p.Name,
                Category = p.Category,
                CategoryId = p.CategoryId,
                SubcategoryId = p.SubcategoryId,
                SubcategoryName = db.ProductSubcategories.Where(s => s.Id == p.SubcategoryId).Select(s => s.Name).FirstOrDefault(),
                ReorderLevel = levelBranch == null
                    ? p.ReorderLevel
                    : db.ProductBranchSettings.Where(b => b.ProductId == p.Id && b.BranchId == levelBranch).Select(b => b.ReorderLevel).FirstOrDefault() ?? p.ReorderLevel,
                BaseUnitLabel = p.BaseUnit.ShortCode,
                BaseDecimalPlaces = (int)p.BaseUnit.DecimalPlaces,
                QuantityOnHand = db.StockItems.Where(s => s.ProductId == p.Id && scope.Contains(s.StockLocationId)).Sum(s => s.QuantityOnHand),
                StockValue = db.StockItems.Where(s => s.ProductId == p.Id && scope.Contains(s.StockLocationId)).Sum(s => s.QuantityOnHand * s.AverageCost),
                MaxAverageCost = db.StockItems.Where(s => s.ProductId == p.Id && scope.Contains(s.StockLocationId)).Max(s => (decimal?)s.AverageCost) ?? 0m,
                UnitId = p.BaseUnitId,
                GroupOrder = order,
                BranchId = branchId,
                BranchCode = branchCode,
                BranchName = branchName,
                ScopeGroup = kind,
            });
    }

    /// <summary>The rows of one page (or all, for print) with their group's per-location balances.</summary>
    private async Task<(int Total, List<StockProductRow> Rows, Dictionary<(Guid, int), List<StockLocationBalanceDto>?> Balances)> PageAsync(
        StockVisibility visibility, StockReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var groups = visibility.Groups(db, await BranchLabels.LoadAsync(db, ct), f.StockLocationId);
        var query = Query(f, groups);

        var total = await query.CountAsync(ct);
        IQueryable<StockProductRow> ordered = query.OrderBy(p => p.Name).ThenBy(p => p.Id).ThenBy(p => p.GroupOrder);
        if (!paging.All) ordered = ordered.Skip((paging.Page - 1) * paging.PageSize).Take(paging.PageSize);
        var rows = await ordered.ToListAsync(ct);

        var all = await visibility.BalancesAsync(db, rows.Select(r => r.Id).Distinct().ToList(), visibility.Scope(f.StockLocationId), ct);
        var balances = rows.ToDictionary(r => (r.Id, r.GroupOrder), r =>
        {
            var inGroup = groups[r.GroupOrder].LocationIds;
            return all.GetValueOrDefault(r.Id)?.Where(b => inGroup.Contains(b.LocationId)).ToList();
        });
        return (total, rows, balances);
    }

    public async Task<int> CountAsync(StockVisibility visibility, StockReportFilter f, CancellationToken ct) =>
        await Query(f, visibility.Groups(db, await BranchLabels.LoadAsync(db, ct), f.StockLocationId)).CountAsync(ct);

    /// <summary>Stock overview (Inventory) rows: the same query as the report, without selling prices.</summary>
    public async Task<PagedResult<StockOverviewItemDto>> OverviewAsync(StockVisibility visibility, StockReportFilter f, int page, int pageSize, CancellationToken ct)
    {
        var (total, rows, balances) = await PageAsync(visibility, f, ReportPaging.Screen(page, pageSize), ct);
        var breakdowns = await BreakdownUnits.LoadAsync(db, rows.Select(r => r.Id).Distinct().ToList(), ct);
        var items = rows.Select(p => new StockOverviewItemDto(
            p.Id, p.Sku, p.Name, p.Category, p.BaseUnitLabel,
            p.QuantityOnHand, StockVisibility.WeightedAverage(p.QuantityOnHand, p.StockValue, p.MaxAverageCost), p.StockValue,
            StockStatusCalculator.Calculate(p.QuantityOnHand, p.ReorderLevel),
            balances[(p.Id, p.GroupOrder)],
            p.BaseDecimalPlaces, breakdowns.GetValueOrDefault(p.Id) ?? [],
            p.CategoryId, p.SubcategoryName,
            p.BranchId, p.BranchCode, p.BranchName, p.ScopeGroup)).ToList();
        return new PagedResult<StockOverviewItemDto>(items, total, page, pageSize);
    }

    public async Task<PagedResult<CurrentStockReportRowDto>> CurrentStockAsync(StockVisibility visibility, StockReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        // Phase 8: quantity summed per product over the group's visible (or requested) locations; value only is aggregated across products.
        var (total, rows, balanceByRow) = await PageAsync(visibility, f, paging, ct);

        var productIds = rows.Select(p => p.Id).Distinct().ToList();
        var pricedUnits = await db.ProductUnits
            .Where(u => productIds.Contains(u.ProductId) && u.IsActive && u.IsSellable)
            .Select(u => new
            {
                u.ProductId,
                u.IsBaseUnit,
                u.ConversionFactorToBase,
                // R3b: the company Retail price (the reference list price); levels and branch prices do not change a stock valuation at selling rate.
                Price = db.SellingPrices.Where(sp => sp.ProductUnitId == u.Id && sp.EffectiveTo == null && sp.BranchId == null && sp.PriceLevel == PriceLevel.Retail).Select(sp => (decimal?)sp.Price).FirstOrDefault(),
            })
            .Where(u => u.Price != null && u.ConversionFactorToBase > 0)
            .ToListAsync(ct);

        // Per-base-unit selling rate: the base unit's own price when it is priced, otherwise the finest-grained
        // (smallest factor) priced active unit's price divided by its factor. Inactive and non-sellable units are ignored,
        // matching the pricing grid's SuggestedPrice anchor.
        var bestPriceByProduct = pricedUnits
            .GroupBy(u => u.ProductId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var best = g.OrderByDescending(u => u.IsBaseUnit).ThenBy(u => u.ConversionFactorToBase).First();
                    return (decimal?)(best.Price!.Value / best.ConversionFactorToBase);
                });

        var breakdowns = await BreakdownUnits.LoadAsync(db, productIds, ct);
        var items = rows.Select(p =>
        {
            var pricePerBaseUnit = bestPriceByProduct.GetValueOrDefault(p.Id);
            return new CurrentStockReportRowDto(
                p.Id, p.Sku, p.Name, p.Category, p.BaseUnitLabel,
                p.QuantityOnHand, StockVisibility.WeightedAverage(p.QuantityOnHand, p.StockValue, p.MaxAverageCost), p.StockValue,
                pricePerBaseUnit, pricePerBaseUnit is null ? null : p.QuantityOnHand * pricePerBaseUnit,
                StockStatusCalculator.Calculate(p.QuantityOnHand, p.ReorderLevel),
                balanceByRow[(p.Id, p.GroupOrder)],
                p.BaseDecimalPlaces, breakdowns.GetValueOrDefault(p.Id) ?? [],
                p.CategoryId, p.SubcategoryName,
                p.BranchId, p.BranchCode, p.BranchName, p.ScopeGroup);
        }).ToList();

        return paging.All ? new PagedResult<CurrentStockReportRowDto>(items, total, 1, total) : new PagedResult<CurrentStockReportRowDto>(items, total, paging.Page, paging.PageSize);
    }

    // ------------------------------------------------------------------ stock movement
    // Issue #80: the date bounds are local business days of the working branch (else the company), converted to UTC instants.

    private async Task<IQueryable<StockMovement>> MovementQueryAsync(StockVisibility visibility, StockMovementReportFilter f, CancellationToken ct)
    {
        var (from, to) = await new BusinessClock(db).DayRangeAsync(f.DateFrom, f.DateTo, db.BranchContext.IsCompanyScope ? null : db.BranchContext.ActiveBranchId, ct);
        var scope = visibility.Scope(f.StockLocationId);
        var query = db.StockMovements.Include(m => m.Product).ThenInclude(p => p.BaseUnit).Include(m => m.User)
            .Where(m => scope.Contains(m.StockLocationId));

        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim().ToLower();
            query = query.Where(m => m.Product.Name.ToLower().Contains(s) || m.Product.Sku.ToLower().Contains(s) || m.ReferenceNo.ToLower().Contains(s));
        }
        if (f.Type is not null) query = query.Where(m => m.Type == f.Type);
        if (from is { } start) query = query.Where(m => m.OccurredAt >= start);
        if (to is { } end) query = query.Where(m => m.OccurredAt < end);
        return query;
    }

    public async Task<int> CountMovementsAsync(StockVisibility visibility, StockMovementReportFilter f, CancellationToken ct) => await (await MovementQueryAsync(visibility, f, ct)).CountAsync(ct);

    public async Task<PagedResult<StockMovementReportRowDto>> StockMovementAsync(StockVisibility visibility, StockMovementReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var query = await MovementQueryAsync(visibility, f, ct);
        var total = await query.CountAsync(ct);
        IQueryable<StockMovement> ordered = query.OrderByDescending(m => m.OccurredAt);
        if (!paging.All) ordered = ordered.Skip((paging.Page - 1) * paging.PageSize).Take(paging.PageSize);
        var items = await ordered
            .Select(m => new StockMovementReportRowDto(
                m.Id, m.OccurredAt, m.Product.Name, m.Product.Sku, m.Product.BaseUnit.ShortCode,
                m.Type, m.QuantityBaseUnits, m.ReferenceType, m.ReferenceNo, $"{m.User.FirstName} {m.User.LastName}",
                m.ReasonCode, m.EnteredQuantity, m.EnteredProductUnitId, m.EnteredUnitCode, m.ConversionFactorSnapshot,
                m.EnteredProductUnit != null ? m.EnteredProductUnit.Unit.DecimalPlaces : (int?)null,
                m.Product.BaseUnit.DecimalPlaces,
                m.StockLocationId, null, null, m.ReferenceId))
            .ToListAsync(ct);
        var labels = await BranchLabels.LoadAsync(db, ct);
        items = items.Select(r =>
        {
            var owner = visibility.OwnerBranchId(r.StockLocationId!.Value);
            return r with
            {
                StockLocationCode = visibility.Code(r.StockLocationId!.Value), StockLocationName = visibility.Name(r.StockLocationId!.Value),
                BranchId = owner, BranchCode = labels.Code(owner), BranchName = labels.Name(owner),
            };
        }).ToList();

        return paging.All ? new PagedResult<StockMovementReportRowDto>(items, total, 1, total) : new PagedResult<StockMovementReportRowDto>(items, total, paging.Page, paging.PageSize);
    }
}

/// <summary>The per-product projection of the current-stock query (a named type: the anonymous type of the original cannot cross a method boundary).</summary>
internal sealed class StockProductRow
{
    public Guid Id { get; set; }
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Category { get; set; }
    public Guid? CategoryId { get; set; }
    public Guid? SubcategoryId { get; set; }
    public string? SubcategoryName { get; set; }
    public decimal ReorderLevel { get; set; }
    public string BaseUnitLabel { get; set; } = "";
    public int BaseDecimalPlaces { get; set; }
    public decimal QuantityOnHand { get; set; }
    public decimal StockValue { get; set; }
    public decimal MaxAverageCost { get; set; }
    public Guid UnitId { get; set; }
    public int GroupOrder { get; set; }
    public Guid? BranchId { get; set; }
    public string? BranchCode { get; set; }
    public string? BranchName { get; set; }
    public string? ScopeGroup { get; set; }
}
