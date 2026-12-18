using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Domain.Pricing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// R3c bulk price runs (BR11-BR18). Preview evaluates the filter, stores the run and one line per unit (nothing is priced), refusing a run of more than
/// <see cref="MaxUnits"/> units. Apply walks the products in id order and lets <see cref="IPricingService.ApplyBulkAsync"/> write each one in its own transaction, so a failure
/// rolls back that product only and a repeated or resumed apply only touches what is still pending. One notification goes out per run (DQ6).
/// </summary>
public class BulkPriceService(
    SelloraDbContext db, IPricingService pricing, IEffectivePermissionService? permissions = null, ITaxResolver? taxResolver = null,
    INotificationPublisher? notifications = null) : IBulkPriceService
{
    /// <summary>Q9: units per run.</summary>
    public const int MaxUnits = 5000;
    public const int MaxProductIds = 500;
    public static readonly TimeSpan PreviewLifetime = TimeSpan.FromMinutes(30);

    private const string PricePermission = "Inventory.Price";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ITaxResolver resolver = taxResolver ?? new TaxResolver(db);

    public async Task<PriceChangeBatch> PreviewAsync(BulkPreviewInput input, Guid userId, CancellationToken ct = default)
    {
        Validate(input, out var reason);
        await EnsureScopeAsync(input.BranchId, ct);

        var filters = input.Filters;
        var query = db.ProductUnits.AsNoTracking().Where(u => u.IsActive && u.IsSellable && u.Product.IsActive);
        if (filters.CategoryId is { } category) query = query.Where(u => u.Product.CategoryId == category);
        if (filters.SubcategoryId is { } sub) query = query.Where(u => u.Product.SubcategoryId == sub);
        if (filters.Uncategorised) query = query.Where(u => u.Product.CategoryId == null);
        if (filters.ProductIds is { Count: > 0 } wanted)
        {
            var ids = wanted.Distinct().ToList();
            query = query.Where(u => ids.Contains(u.ProductId));
        }
        if (!string.IsNullOrWhiteSpace(filters.Search))
        {
            var s = filters.Search.Trim().ToLower();
            query = query.Where(u => u.Product.Name.ToLower().Contains(s) || u.Product.Sku.ToLower().Contains(s));
        }
        if (filters.SupplierId is { } supplier)
        {
            var supplied = await ProductsOfLatestSupplierAsync(supplier, ct);
            query = query.Where(u => supplied.Contains(u.ProductId));
        }

        // Q9: refused before anything is stored.
        var count = await query.CountAsync(ct);
        if (count == 0) throw new DomainValidationException("filters", "No active, sellable products match this filter.");
        if (count > MaxUnits)
        {
            throw new DomainValidationException("filters", $"This run covers {count} units; the limit is {MaxUnits}. Narrow the filter (for example one category) and run it in parts.");
        }

        var units = await query.Include(u => u.Product).OrderBy(u => u.ProductId).ThenBy(u => u.SortOrder).ThenBy(u => u.Id).ToListAsync(ct);
        var productIds = units.Select(u => u.ProductId).Distinct().ToList();
        var unitIds = units.Select(u => u.Id).ToList();
        var context = await MarginPricingContext.LoadAsync(db, resolver, productIds, ct);
        var current = (await db.SellingPrices.AsNoTracking()
                .Where(p => unitIds.Contains(p.ProductUnitId) && p.EffectiveTo == null && p.PriceLevel == input.Level && p.BranchId == input.BranchId)
                .Select(p => new { p.ProductUnitId, p.Price }).ToListAsync(ct))
            .ToDictionary(p => p.ProductUnitId, p => p.Price);
        var rules = input.Method == PriceChangeMethod.MarkupRule ? await db.MarkupRules.AsNoTracking().Where(r => r.IsActive).ToListAsync(ct) : [];

        var now = DateTimeOffset.UtcNow;
        var batch = new PriceChangeBatch
        {
            Id = Guid.NewGuid(),
            Status = PriceChangeBatchStatus.Previewed,
            Method = input.Method,
            Percent = input.Method == PriceChangeMethod.MarkupRule ? null : input.Percent,
            RoundingMode = input.Method == PriceChangeMethod.MarkupRule ? null : input.RoundingMode ?? MarkupRoundingMode.None,
            RoundingDirection = input.Method == PriceChangeMethod.MarkupRule ? null : input.RoundingDirection ?? Domain.Entities.RoundingDirection.Nearest,
            PriceLevel = input.Level,
            BranchId = input.BranchId,
            FiltersJson = JsonSerializer.Serialize(filters, Json),
            Reason = reason,
            CreatedByUserId = userId,
            CreatedAt = now,
            ExpiresAt = now + PreviewLifetime,
        };

        foreach (var unit in units)
        {
            var product = unit.Product;
            decimal? percent = input.Percent;
            var rounding = input.RoundingMode ?? MarkupRoundingMode.None;
            var direction = input.RoundingDirection ?? Domain.Entities.RoundingDirection.Nearest;
            var line = new PriceChangeBatchLine { Id = Guid.NewGuid(), BatchId = batch.Id, ProductId = unit.ProductId, ProductUnitId = unit.Id };
            current.TryGetValue(unit.Id, out var old);
            line.OldPrice = current.ContainsKey(unit.Id) ? old : null;

            if (input.Method == PriceChangeMethod.MarkupRule)
            {
                var rule = MarkupCalculator.PickRule(rules, product.CategoryId, product.SubcategoryId, input.Level);
                if (rule is null)
                {
                    Skip(line, PriceSkipReasons.NoRule);
                    batch.Lines.Add(line);
                    continue;
                }
                percent = rule.MarkupPercent;
                rounding = rule.RoundingMode;
                direction = rule.RoundingDirection;
            }

            var result = MarkupCalculator.Compute(context.Input(product, unit, input.Method, percent, rounding, direction, line.OldPrice));
            line.CostPerUnit = result.CostPerUnit is { } cost ? StockCost.PerBaseUnit(cost) : null;
            line.Mrp = result.Mrp is { } mrp ? Math.Round(mrp, 4, MidpointRounding.AwayFromZero) : null;
            if (result.Price is not { } price)
            {
                Skip(line, result.SkipReason!);
            }
            else
            {
                line.NewPrice = price;
                line.MarginPercent = result.MarginPercent;
                line.CappedAtMrp = result.CappedAtMrp;
                line.BelowCost = result.BelowCost;
                line.Status = price == line.OldPrice ? PriceChangeLineStatus.Unchanged : PriceChangeLineStatus.Pending;
            }
            batch.Lines.Add(line);
        }

        batch.TotalCount = batch.Lines.Count;
        batch.ChangedCount = batch.Lines.Count(l => l.Status == PriceChangeLineStatus.Pending);
        batch.UnchangedCount = batch.Lines.Count(l => l.Status == PriceChangeLineStatus.Unchanged);
        batch.SkippedCount = batch.Lines.Count(l => l.Status == PriceChangeLineStatus.Skipped);
        db.PriceChangeBatches.Add(batch);
        await db.SaveChangesAsync(ct);
        return batch;
    }

    public async Task<BulkApplyResult?> ApplyAsync(Guid batchId, bool acknowledgeBelowCost, Guid userId, CancellationToken ct = default)
    {
        var batch = await db.PriceChangeBatches.SingleOrDefaultAsync(b => b.Id == batchId && b.CreatedByUserId == userId, ct);
        if (batch is null) return null;
        if (batch.Status == PriceChangeBatchStatus.Applied) return await StoredResultAsync(batchId, ct);

        // A run that has not started expires after its preview lifetime; one that has started can always be resumed.
        if (batch.Status == PriceChangeBatchStatus.Expired || (batch.Status == PriceChangeBatchStatus.Previewed && batch.ExpiresAt < DateTimeOffset.UtcNow))
        {
            if (batch.Status != PriceChangeBatchStatus.Expired)
            {
                batch.Status = PriceChangeBatchStatus.Expired;
                await db.SaveChangesAsync(ct);
            }
            throw new DomainValidationException("batchId", "This preview has expired. Preview the run again.");
        }

        await EnsureScopeAsync(batch.BranchId, ct);
        var acknowledged = acknowledgeBelowCost || batch.AcknowledgedBelowCost;
        batch.Status = PriceChangeBatchStatus.Applying;
        batch.AcknowledgedBelowCost = acknowledged;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear(); // each product below is written and read fresh under its own lock

        var productIds = await db.PriceChangeBatchLines.AsNoTracking()
            .Where(l => l.BatchId == batchId && l.Status == PriceChangeLineStatus.Pending).Select(l => l.ProductId).Distinct().OrderBy(id => id).ToListAsync(ct);
        foreach (var productId in productIds)
        {
            await pricing.ApplyBulkAsync(batchId, productId, acknowledged, userId, ct);
        }
        db.ChangeTracker.Clear();

        return await FinishAsync(batchId, userId, ct);
    }

    // The run is finished when no line is pending: totals are recounted from the lines, one audit event and one notification are written (DQ6), and a second finisher sees it done.
    private async Task<BulkApplyResult> FinishAsync(Guid batchId, Guid userId, CancellationToken ct)
    {
        await using var tx = await StockLocks.BeginAsync(db, ct);
        var batch = await LockBatchAsync(batchId, ct);
        if (batch.Status == PriceChangeBatchStatus.Applied)
        {
            if (tx is not null) await tx.CommitAsync(ct);
            return await StoredResultAsync(batchId, ct);
        }

        var counts = await db.PriceChangeBatchLines.Where(l => l.BatchId == batchId).GroupBy(l => l.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        int Count(PriceChangeLineStatus s) => counts.Where(c => c.Status == s).Select(c => c.Count).FirstOrDefault();
        batch.AppliedCount = Count(PriceChangeLineStatus.Applied);
        batch.StaleCount = Count(PriceChangeLineStatus.Stale);
        batch.FailedCount = Count(PriceChangeLineStatus.Failed);
        batch.SkippedCount = Count(PriceChangeLineStatus.Skipped);
        batch.UnchangedCount = Count(PriceChangeLineStatus.Unchanged);
        batch.ChangedCount = Count(PriceChangeLineStatus.Pending) + batch.AppliedCount + batch.StaleCount + batch.FailedCount;

        if (Count(PriceChangeLineStatus.Pending) == 0)
        {
            batch.Status = PriceChangeBatchStatus.Applied;
            batch.AppliedAt = DateTimeOffset.UtcNow;
            AuditLog.Append(db, userId, null, MarginAuditActions.PriceChangeBatchApplied, MarginAuditTargets.PriceChangeBatch, batch.Id, batch.Reason, null, new
            {
                method = batch.Method.ToString(), level = batch.PriceLevel.ToString(), branchId = batch.BranchId, applied = batch.AppliedCount, stale = batch.StaleCount,
                skipped = batch.SkippedCount, unchanged = batch.UnchangedCount, failed = batch.FailedCount, acknowledgedBelowCost = batch.AcknowledgedBelowCost,
            });
            if (batch.AppliedCount > 0)
            {
                await MasterNotifications.PublishAsync(notifications, NotificationTypes.PriceBulkChanged, MasterNotifications.Price, NotificationDocumentTypes.Product, null, null,
                    new { batchId = batch.Id, count = batch.AppliedCount, stale = batch.StaleCount, failed = batch.FailedCount, level = batch.PriceLevel.ToString(), branchId = batch.BranchId, method = batch.Method.ToString(), reason = batch.Reason }, ct);
            }
        }
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await StoredResultAsync(batchId, ct);
    }

    private async Task<PriceChangeBatch> LockBatchAsync(Guid batchId, CancellationToken ct) =>
        db.Database.IsRelational()
            ? await db.PriceChangeBatches
                .FromSqlInterpolated($"SELECT * FROM \"PriceChangeBatches\" WHERE \"CompanyId\" = {db.CompanyContext.RequireCompanyId()} AND \"Id\" = {batchId} FOR UPDATE")
                .SingleAsync(ct)
            : await db.PriceChangeBatches.SingleAsync(b => b.Id == batchId, ct);

    private async Task<BulkApplyResult> StoredResultAsync(Guid batchId, CancellationToken ct)
    {
        var batch = await db.PriceChangeBatches.AsNoTracking().SingleAsync(b => b.Id == batchId, ct);
        var failed = await db.PriceChangeBatchLines.AsNoTracking().Where(l => l.BatchId == batchId && l.Status == PriceChangeLineStatus.Failed)
            .OrderBy(l => l.ProductUnitId).Select(l => new BulkFailure(l.ProductUnitId, l.Reason ?? PriceSkipReasons.Failed)).ToListAsync(ct);
        return new BulkApplyResult(batch.AppliedCount, batch.StaleCount, batch.UnchangedCount, batch.SkippedCount, failed);
    }

    // BR17: a company price needs company-level Inventory.Price and an all-branch member (R3b-DQ1); a branch price needs it at that branch.
    private async Task EnsureScopeAsync(Guid? branchId, CancellationToken ct)
    {
        if (branchId is { } id) await BranchRules.EnsureCanUseAsync(db, id, requireActive: true, "branchId", ct);
        var set = permissions is null ? EffectivePermissionSet.None : await permissions.GetCurrentAsync(ct);
        var allowed = branchId is { } b ? set.HasAtBranch(PricePermission, b) : set.HasCompanyLevel(PricePermission) && db.BranchContext.AllowedBranchIds is null;
        if (!allowed)
        {
            throw new PriceAccessForbiddenException(branchId is null
                ? "You need company-wide price access to change company prices."
                : "You are not allowed to change prices for this branch.");
        }
    }

    private static void Validate(BulkPreviewInput input, out string reason)
    {
        if (!Enum.IsDefined(input.Level)) throw new DomainValidationException("level", "Select a valid price level.");
        if (!Enum.IsDefined(input.Method)) throw new DomainValidationException("method", "Select a valid method.");
        var text = input.Reason?.Trim();
        if (string.IsNullOrEmpty(text)) throw new DomainValidationException("reason", "A reason is required.");
        if (text.Length > 300) throw new DomainValidationException("reason", "The reason must be at most 300 characters.");
        reason = text;

        if (input.Method != PriceChangeMethod.MarkupRule)
        {
            if (input.Percent is not { } percent) throw new DomainValidationException("percent", "Enter a percent.");
            if (Math.Round(percent, 4, MidpointRounding.AwayFromZero) != percent) throw new DomainValidationException("percent", "The percent can have at most 4 decimal places.");
            var (min, max) = input.Method switch
            {
                PriceChangeMethod.OverCost => (0m, 1000m),
                PriceChangeMethod.BelowMrp => (0m, 99.9999m),
                _ => (-99.9999m, 1000m),
            };
            if (percent < min || percent > max) throw new DomainValidationException("percent", $"The percent must be between {min:0.####} and {max:0.####}.");
        }
        if (input.RoundingMode is { } mode && !Enum.IsDefined(mode)) throw new DomainValidationException("roundingMode", "Select a valid rounding rule.");
        if (input.RoundingDirection is { } direction && !Enum.IsDefined(direction)) throw new DomainValidationException("roundingDirection", "Select a valid rounding direction.");

        var filters = input.Filters ?? throw new DomainValidationException("filters", "Choose which products to price.");
        if (filters.ProductIds is { Count: > MaxProductIds }) throw new DomainValidationException("filters", $"Select at most {MaxProductIds} products.");
        if (filters.Uncategorised && (filters.CategoryId is not null || filters.SubcategoryId is not null)) throw new DomainValidationException("filters", "Uncategorised cannot be combined with a category.");
        if (filters.SubcategoryId is not null && filters.CategoryId is null) throw new DomainValidationException("filters", "Choose the category of the subcategory.");
        if (input.Method == PriceChangeMethod.MarkupRule && filters.Uncategorised) throw new DomainValidationException("filters", "Markup rules need a category; use a percent method for uncategorised products.");
    }

    private static void Skip(PriceChangeBatchLine line, string reason)
    {
        line.Status = PriceChangeLineStatus.Skipped;
        line.Reason = reason;
    }

    // Q10: a supplier filter selects the products whose latest batch came from that supplier.
    private async Task<List<Guid>> ProductsOfLatestSupplierAsync(Guid supplierId, CancellationToken ct)
    {
        var candidates = await db.PurchaseBatches.IgnoreQueryFilters([BranchQueryFilter.Name]).AsNoTracking()
            .Where(b => b.PurchaseOrderLine != null && b.PurchaseOrderLine.PurchaseOrder.SupplierId == supplierId && b.PurchaseOrderLine.PurchaseOrder.Status != PurchaseStatus.Cancelled)
            .Select(b => b.ProductId).Distinct().ToListAsync(ct);
        var latest = await db.PurchaseBatches.IgnoreQueryFilters([BranchQueryFilter.Name]).AsNoTracking()
            .Where(b => candidates.Contains(b.ProductId) && b.PurchaseOrderLine != null && b.PurchaseOrderLine.PurchaseOrder.Status != PurchaseStatus.Cancelled)
            .Select(b => new { b.ProductId, b.CreatedAt, b.BatchSequence, SupplierId = b.PurchaseOrderLine!.PurchaseOrder.SupplierId })
            .ToListAsync(ct);
        return latest.GroupBy(b => b.ProductId)
            .Where(g => g.OrderByDescending(b => b.CreatedAt).ThenByDescending(b => b.BatchSequence).First().SupplierId == supplierId)
            .Select(g => g.Key).ToList();
    }
}
