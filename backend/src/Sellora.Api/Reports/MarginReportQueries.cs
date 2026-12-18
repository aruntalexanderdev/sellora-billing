using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Api.Reports;

internal sealed record PriceChangeReportFilter(
    DateOnly DateFrom, DateOnly DateTo, Guid? ProductId, Guid? CategoryId, Guid? SubcategoryId, PriceLevel? Level, Guid? BranchId, string? Scope, Guid? UserId, string? Source, Guid? BatchId);

internal sealed record CostVarianceReportFilter(DateOnly? DateFrom, DateOnly? DateTo, Guid? BranchId, Guid? ProductId, CostVarianceSourceType? SourceType);

/// <summary>
/// R3c reports. The price-change history reads the effective-dated <c>SellingPrices</c> rows (a change closes the old row and opens the new one at the same instant, so the row whose
/// EffectiveTo equals this row's EffectiveFrom is the old price; a clear is a row closed with ClosedByUserId and no successor). Branch authorisation of the <c>branchId</c> filter is the caller's job.
/// </summary>
internal sealed class MarginReportQueries(SelloraDbContext db)
{
    /// <summary>DQ7: the longest date range of the price-change report.</summary>
    public const int MaxPriceChangeDays = 92;

    // A class with initialisers (not a positional record): the two row kinds are combined with a SQL UNION, which needs member-initialisation projections.
    private sealed class Row
    {
        public DateTimeOffset At { get; init; }
        public Guid UserId { get; init; }
        public Guid ProductId { get; init; }
        public string Sku { get; init; } = "";
        public string Name { get; init; } = "";
        public Guid ProductUnitId { get; init; }
        public string UnitLabel { get; init; } = "";
        public PriceLevel Level { get; init; }
        public Guid? BranchId { get; init; }
        public decimal? OldPrice { get; init; }
        public decimal? NewPrice { get; init; }
        public bool Cleared { get; init; }
        public PriceChangeSource? Source { get; init; }
        public Guid? BatchId { get; init; }
    }

    public static void ValidateRange(DateOnly? from, DateOnly? to)
    {
        if (from is null) throw new DomainValidationException("dateFrom", "Enter the start date.");
        if (to is null) throw new DomainValidationException("dateTo", "Enter the end date.");
        if (to < from) throw new DomainValidationException("dateTo", "The end date cannot be before the start date.");
        if (to.Value.DayNumber - from.Value.DayNumber + 1 > MaxPriceChangeDays)
        {
            throw new DomainValidationException("dateTo", $"The date range can be at most {MaxPriceChangeDays} days.");
        }
    }

    public async Task<PagedResult<PriceChangeRowDto>> PriceChangesAsync(
        PriceChangeReportFilter f, bool companyVisible, IReadOnlyList<Guid>? visibleBranches, int page, int pageSize, CancellationToken ct)
    {
        var (from, to) = await new BusinessClock(db).DayRangeAsync(f.DateFrom, f.DateTo, db.BranchContext.IsCompanyScope ? null : db.BranchContext.ActiveBranchId, ct);

        var prices = db.SellingPrices.AsNoTracking().AsQueryable();
        if (f.ProductId is { } product) prices = prices.Where(p => p.ProductUnit.ProductId == product);
        if (f.CategoryId is { } category) prices = prices.Where(p => p.ProductUnit.Product.CategoryId == category);
        if (f.SubcategoryId is { } sub) prices = prices.Where(p => p.ProductUnit.Product.SubcategoryId == sub);
        if (f.Level is { } level) prices = prices.Where(p => p.PriceLevel == level);
        if (f.BranchId is { } branch) prices = prices.Where(p => p.BranchId == branch);
        if (f.Scope == "company") prices = prices.Where(p => p.BranchId == null);
        else if (f.Scope == "branch") prices = prices.Where(p => p.BranchId != null);
        if (f.BatchId is { } batch) prices = prices.Where(p => p.PriceChangeBatchId == batch);
        // Q11 / BR21: company rows need company-level price access; branch rows only the branches the caller may price.
        if (!companyVisible) prices = prices.Where(p => p.BranchId != null);
        if (visibleBranches is not null) prices = prices.Where(p => p.BranchId == null || visibleBranches.Contains(p.BranchId.Value));

        // A replacement: one row per opened price, with the closed row it replaced (same key, closed at this row's opening instant) as the old price.
        var changes = prices.Where(p => p.EffectiveFrom >= from && p.EffectiveFrom < to);
        // A pre-R3c row has no source: it is Manual for filtering and "ManualEarlier" on screen.
        if (f.Source is "Bulk" or "Rule")
        {
            var wanted = Enum.Parse<PriceChangeSource>(f.Source);
            changes = changes.Where(p => p.ChangeSource == wanted);
        }
        else if (f.Source == "Manual") changes = changes.Where(p => p.ChangeSource == null || p.ChangeSource == PriceChangeSource.Manual);
        if (f.UserId is { } user) changes = changes.Where(p => p.CreatedByUserId == user);

        var changeRows = changes.Select(p => new Row
        {
            At = p.EffectiveFrom, UserId = p.CreatedByUserId, ProductId = p.ProductUnit.ProductId, Sku = p.ProductUnit.Product.Sku, Name = p.ProductUnit.Product.Name,
            ProductUnitId = p.ProductUnitId, UnitLabel = p.ProductUnit.Label ?? p.ProductUnit.Unit.Name, Level = p.PriceLevel, BranchId = p.BranchId,
            OldPrice = db.SellingPrices.Where(q => q.ProductUnitId == p.ProductUnitId && q.PriceLevel == p.PriceLevel && q.BranchId == p.BranchId && q.EffectiveTo == p.EffectiveFrom)
                .Select(q => (decimal?)q.Price).FirstOrDefault(),
            NewPrice = p.Price, Cleared = false, Source = p.ChangeSource, BatchId = p.PriceChangeBatchId,
        });

        // A clear: closed by a user and not by a replacement (a bulk run or a clear never has a batch on the closing side).
        var clears = prices.Where(p => p.ClosedByUserId != null && p.EffectiveTo >= from && p.EffectiveTo < to && f.BatchId == null);
        if (f.Source is "Bulk" or "Rule") clears = clears.Where(_ => false);
        if (f.UserId is { } clearUser) clears = clears.Where(p => p.ClosedByUserId == clearUser);
        var clearRows = clears.Select(p => new Row
        {
            At = p.EffectiveTo!.Value, UserId = p.ClosedByUserId!.Value, ProductId = p.ProductUnit.ProductId, Sku = p.ProductUnit.Product.Sku, Name = p.ProductUnit.Product.Name,
            ProductUnitId = p.ProductUnitId, UnitLabel = p.ProductUnit.Label ?? p.ProductUnit.Unit.Name, Level = p.PriceLevel, BranchId = p.BranchId,
            OldPrice = p.Price, NewPrice = null, Cleared = true, Source = null, BatchId = null,
        });

        var all = changeRows.Concat(clearRows);
        var total = await all.CountAsync(ct);
        var rows = await all.OrderByDescending(r => r.At).ThenBy(r => r.Name).ThenBy(r => r.ProductUnitId).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);

        var userIds = rows.Select(r => r.UserId).Distinct().ToList();
        var users = (await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.FirstName, u.LastName }).ToListAsync(ct))
            .ToDictionary(u => u.Id, u => $"{u.FirstName} {u.LastName}");
        var batchIds = rows.Where(r => r.BatchId != null).Select(r => r.BatchId!.Value).Distinct().ToList();
        var reasons = await db.PriceChangeBatches.AsNoTracking().Where(b => batchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Reason, ct);
        var labels = await BranchLabels.LoadAsync(db, ct);

        var items = rows.Select(r => new PriceChangeRowDto(
            r.At, r.UserId, users.GetValueOrDefault(r.UserId) ?? "", r.ProductId, r.Sku, r.Name, r.ProductUnitId, r.UnitLabel, r.Level, r.BranchId is null ? "company" : "branch",
            r.BranchId, labels.Name(r.BranchId), r.OldPrice, r.NewPrice,
            r.OldPrice is > 0 && r.NewPrice is { } n ? Math.Round((n - r.OldPrice.Value) / r.OldPrice.Value * 100m, 2, MidpointRounding.AwayFromZero) : null,
            r.Cleared, r.Cleared ? "Manual" : r.Source?.ToString() ?? "ManualEarlier", r.BatchId, r.BatchId is { } b ? reasons.GetValueOrDefault(b) : null)).ToList();
        return new PagedResult<PriceChangeRowDto>(items, total, page, pageSize);
    }

    public async Task<CostVarianceReportDto> CostVariancesAsync(CostVarianceReportFilter f, int page, int pageSize, CancellationToken ct)
    {
        var query = await VarianceQueryAsync(f.DateFrom, f.DateTo, f.BranchId, ct);
        if (f.ProductId is { } product) query = query.Where(v => v.ProductId == product);
        if (f.SourceType is { } type) query = query.Where(v => v.SourceType == type);

        var total = await query.CountAsync(ct);
        var sum = await query.SumAsync(v => (decimal?)v.Amount, ct) ?? 0m;
        var rows = await query.OrderByDescending(v => v.OccurredAt).ThenByDescending(v => v.SourceNo).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);

        var productIds = rows.Select(r => r.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var userIds = rows.Select(r => r.UserId).Distinct().ToList();
        var users = (await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.FirstName, u.LastName }).ToListAsync(ct))
            .ToDictionary(u => u.Id, u => $"{u.FirstName} {u.LastName}");
        var labels = await BranchLabels.LoadAsync(db, ct);
        var items = rows.Select(v => new CostVarianceRowDto(
            v.Id, v.OccurredAt, v.SourceType, v.SourceId, v.SourceNo, v.ProductId, products.GetValueOrDefault(v.ProductId) ?? "", v.PurchaseBatchId, v.BaseQty, v.Amount,
            v.BranchId, labels.Code(v.BranchId), labels.Name(v.BranchId), users.GetValueOrDefault(v.UserId) ?? "")).ToList();
        return new CostVarianceReportDto(new PagedResult<CostVarianceRowDto>(items, total, page, pageSize), sum);
    }

    /// <summary>The cost variances in the caller's read scope (CostVariances has no Branch query filter of its own), within the optional date range.</summary>
    public async Task<IQueryable<CostVariance>> VarianceQueryAsync(DateOnly? from, DateOnly? to, Guid? branchId, CancellationToken ct)
    {
        var (start, end) = await new BusinessClock(db).DayRangeAsync(from, to, db.BranchContext.IsCompanyScope ? null : db.BranchContext.ActiveBranchId, ct);
        var query = db.CostVariances.AsNoTracking().AsQueryable();
        if (db.BranchContext.ReadBranchIds is { } read)
        {
            var ids = read.ToList();
            query = query.Where(v => ids.Contains(v.BranchId));
        }
        if (branchId is { } b) query = query.Where(v => v.BranchId == b);
        if (start is { } s) query = query.Where(v => v.OccurredAt >= s);
        if (end is { } e) query = query.Where(v => v.OccurredAt < e);
        return query;
    }
}
