using Sellora.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Entities;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Reports;

internal sealed record StockMovementReportFilter(string? Search, StockMovementType? Type, DateOnly? DateFrom, DateOnly? DateTo, Guid? StockLocationId);
internal sealed record StockReportFilter(string? Search, string? Category, Guid? CategoryId, Guid? SubcategoryId, StockStatus? Status, Guid? StockLocationId);

/// <summary>Current-stock report query (PD-D49), shared by the screen endpoint and the report print endpoint. The caller loads <see cref="StockVisibility"/> and has already denied an invisible location.</summary>
internal sealed class StockReportQueries(SelloraDbContext db)
{
    private IQueryable<StockProductRow> Query(StockReportFilter f, List<Guid> scope)
    {
        var query = db.Products.Where(p => p.IsActive)
            .Select(p => new StockProductRow
            {
                Id = p.Id,
                Sku = p.Sku,
                Name = p.Name,
                Category = p.Category,
                CategoryId = p.CategoryId,
                SubcategoryId = p.SubcategoryId,
                SubcategoryName = db.ProductSubcategories.Where(s => s.Id == p.SubcategoryId).Select(s => s.Name).FirstOrDefault(),
                ReorderLevel = p.ReorderLevel,
                BaseUnitLabel = p.BaseUnit.ShortCode,
                BaseDecimalPlaces = (int)p.BaseUnit.DecimalPlaces,
                QuantityOnHand = db.StockItems.Where(s => s.ProductId == p.Id && scope.Contains(s.StockLocationId)).Sum(s => s.QuantityOnHand),
                StockValue = db.StockItems.Where(s => s.ProductId == p.Id && scope.Contains(s.StockLocationId)).Sum(s => s.QuantityOnHand * s.AverageCost),
                MaxAverageCost = db.StockItems.Where(s => s.ProductId == p.Id && scope.Contains(s.StockLocationId)).Max(s => (decimal?)s.AverageCost) ?? 0m,
            });

        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim().ToLower();
            query = query.Where(p => p.Name.ToLower().Contains(s) || p.Sku.ToLower().Contains(s));
        }
        if (!string.IsNullOrWhiteSpace(f.Category)) query = query.Where(p => p.Category == f.Category); // legacy name filter (FI-D17)
        if (f.CategoryId is not null) query = query.Where(p => p.CategoryId == f.CategoryId);
        if (f.SubcategoryId is not null) query = query.Where(p => p.SubcategoryId == f.SubcategoryId);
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

    public Task<int> CountAsync(StockVisibility visibility, StockReportFilter f, CancellationToken ct) =>
        Query(f, visibility.Scope(f.StockLocationId)).CountAsync(ct);

    public async Task<PagedResult<CurrentStockReportRowDto>> CurrentStockAsync(StockVisibility visibility, StockReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        // Phase 8: quantity summed per product over the visible (or requested) locations; value only is aggregated across products.
        var scope = visibility.Scope(f.StockLocationId);
        var query = Query(f, scope);

        var total = await query.CountAsync(ct);
        IQueryable<StockProductRow> ordered = query.OrderBy(p => p.Name);
        if (!paging.All) ordered = ordered.Skip((paging.Page - 1) * paging.PageSize).Take(paging.PageSize);
        var rows = await ordered.ToListAsync(ct);

        var productIds = rows.Select(p => p.Id).ToList();
        var pricedUnits = await db.ProductUnits
            .Where(u => productIds.Contains(u.ProductId) && u.IsActive && u.IsSellable)
            .Select(u => new
            {
                u.ProductId,
                u.IsBaseUnit,
                u.ConversionFactorToBase,
                Price = db.SellingPrices.Where(sp => sp.ProductUnitId == u.Id && sp.EffectiveTo == null).Select(sp => (decimal?)sp.Price).FirstOrDefault(),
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

        var balances = await visibility.BalancesAsync(db, productIds, scope, ct);
        var breakdowns = await BreakdownUnits.LoadAsync(db, productIds, ct);
        var items = rows.Select(p =>
        {
            var pricePerBaseUnit = bestPriceByProduct.GetValueOrDefault(p.Id);
            return new CurrentStockReportRowDto(
                p.Id, p.Sku, p.Name, p.Category, p.BaseUnitLabel,
                p.QuantityOnHand, StockVisibility.WeightedAverage(p.QuantityOnHand, p.StockValue, p.MaxAverageCost), p.StockValue,
                pricePerBaseUnit, pricePerBaseUnit is null ? null : p.QuantityOnHand * pricePerBaseUnit,
                StockStatusCalculator.Calculate(p.QuantityOnHand, p.ReorderLevel),
                balances.GetValueOrDefault(p.Id),
                p.BaseDecimalPlaces, breakdowns.GetValueOrDefault(p.Id) ?? [],
                p.CategoryId, p.SubcategoryName);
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
        items = items.Select(r => r with { StockLocationCode = visibility.Code(r.StockLocationId!.Value), StockLocationName = visibility.Name(r.StockLocationId!.Value) }).ToList();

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
}
