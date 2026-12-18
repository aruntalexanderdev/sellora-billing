using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

public class PricingService(SelloraDbContext db, INotificationPublisher? notifications = null, IEffectivePermissionService? permissions = null, ITaxResolver? taxResolver = null) : IPricingService
{
    private const string PricePermission = "Inventory.Price";
    private readonly ITaxResolver resolver = taxResolver ?? new TaxResolver(db);

    public Task<SellingPrice> SetPriceAsync(Guid productUnitId, decimal price, Guid userId, CancellationToken ct = default) =>
        SetCoreAsync(productUnitId, price, PriceLevel.Retail, null, PriceChangeSource.Manual, userId, checkPermission: false, ct);

    public Task<SellingPrice> SetPriceAsync(Guid productUnitId, decimal price, PriceLevel level, Guid? branchId, Guid userId, CancellationToken ct = default) =>
        SetCoreAsync(productUnitId, price, level, branchId, PriceChangeSource.Manual, userId, checkPermission: true, ct);

    public Task<SellingPrice> SetPriceAsync(Guid productUnitId, decimal price, PriceLevel level, Guid? branchId, PriceChangeSource source, Guid userId, CancellationToken ct = default) =>
        SetCoreAsync(productUnitId, price, level, branchId, source, userId, checkPermission: true, ct);

    private async Task<SellingPrice> SetCoreAsync(Guid productUnitId, decimal price, PriceLevel level, Guid? branchId, PriceChangeSource source, Guid userId, bool checkPermission, CancellationToken ct)
    {
        // DQ8: a client may label a single change Manual or Rule; Bulk is only written by a bulk run.
        if (source == PriceChangeSource.Bulk || !Enum.IsDefined(source)) throw new DomainValidationException("source", "A single price change is Manual or Rule.");
        if (price < 0)
        {
            throw new DomainValidationException("Price", "Price cannot be negative.");
        }
        EnsureLevel(level);

        await using var tx = await StockLocks.BeginAsync(db, ct);

        var (unit, productId) = await LockUnitAsync(productUnitId, ct);
        if (!unit.IsActive)
        {
            throw new DomainValidationException("ProductUnitId", $"{unit.Label ?? unit.Unit.Name} is no longer active and cannot be priced.");
        }
        await EnsureScopeAsync(branchId, checkPermission, ct);

        var now = DateTimeOffset.UtcNow;
        var current = await OpenRowAsync(productUnitId, level, branchId, ct);
        if (current is not null)
        {
            current.EffectiveTo = now;
            // The partial unique indexes allow one open row per key and EF does not order the UPDATE before the INSERT: persist the close first.
            await db.SaveChangesAsync(ct);
        }

        var next = new SellingPrice
        {
            Id = Guid.NewGuid(),
            ProductUnitId = unit.Id,
            Price = price,
            PriceLevel = level,
            BranchId = branchId,
            EffectiveFrom = now,
            EffectiveTo = null,
            ChangeSource = source,
            CreatedByUserId = userId,
        };

        db.SellingPrices.Add(next);
        AuditLog.Append(db, userId, null, PriceAuditActions.Changed, AuditTargets.Product, productId, null,
            current is null ? null : new { productUnitId, level = level.ToString(), branchId, price = current.Price },
            new { productUnitId, level = level.ToString(), branchId, price, source = source.ToString(), batchId = (Guid?)null });
        if (notifications is not null && current?.Price != price)
        {
            await PublishAsync(productId, unit, level, branchId, current?.Price, price, ct);
        }
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);

        return next;
    }

    public async Task ClearPriceAsync(Guid productUnitId, PriceLevel level, Guid? branchId, Guid userId, CancellationToken ct = default)
    {
        EnsureLevel(level);
        // DQ5: the company Retail price is the root of the fallback chain and cannot be removed.
        if (branchId is null && level == PriceLevel.Retail)
        {
            throw new DomainValidationException("level", "The company Retail price cannot be removed.");
        }

        await using var tx = await StockLocks.BeginAsync(db, ct);

        var (unit, productId) = await LockUnitAsync(productUnitId, ct);
        await EnsureScopeAsync(branchId, checkPermission: true, ct);

        var current = await OpenRowAsync(productUnitId, level, branchId, ct);
        if (current is null)
        {
            return; // idempotent: nothing open
        }

        current.EffectiveTo = DateTimeOffset.UtcNow;
        current.ClosedByUserId = userId; // R3c: the price history report tells a clear from a replacement by this
        AuditLog.Append(db, userId, null, PriceAuditActions.Cleared, AuditTargets.Product, productId, null,
            new { productUnitId, level = level.ToString(), branchId, price = current.Price }, null);
        if (notifications is not null)
        {
            await PublishAsync(productId, unit, level, branchId, current.Price, null, ct);
        }
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }

    // ------------------------------------------------------------------ R3c bulk apply

    public async Task<BulkProductResult> ApplyBulkAsync(Guid batchId, Guid productId, bool acknowledgeBelowCost, Guid userId, CancellationToken ct = default)
    {
        try
        {
            return await ApplyProductAsync(batchId, productId, acknowledgeBelowCost, userId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The product's transaction has rolled back (nothing half-written); record the failure on its pending lines.
            db.ChangeTracker.Clear();
            var message = ex is DomainValidationException or PriceAccessForbiddenException ? ex.Message : "The price could not be written. Try again.";
            await using var tx = await StockLocks.BeginAsync(db, ct);
            var pending = await db.PriceChangeBatchLines.Where(l => l.BatchId == batchId && l.ProductId == productId && l.Status == PriceChangeLineStatus.Pending).ToListAsync(ct);
            foreach (var line in pending)
            {
                line.Status = PriceChangeLineStatus.Failed;
                line.Reason = PriceSkipReasons.Failed;
            }
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
            return new BulkProductResult(0, 0, 0, pending.Select(l => new BulkFailure(l.ProductUnitId, message)).ToList());
        }
    }

    private async Task<BulkProductResult> ApplyProductAsync(Guid batchId, Guid productId, bool acknowledgeBelowCost, Guid userId, CancellationToken ct)
    {
        await using var tx = await StockLocks.BeginAsync(db, ct);
        await StockLocks.LockProductForUpdateAsync(db, productId, ct);

        // Read under the product lock: a line applied by a concurrent or earlier call is no longer pending, so applying twice is a no-op.
        var batch = await db.PriceChangeBatches.AsNoTracking().SingleAsync(b => b.Id == batchId, ct);
        var lines = await db.PriceChangeBatchLines
            .Where(l => l.BatchId == batchId && l.ProductId == productId && l.Status == PriceChangeLineStatus.Pending)
            .OrderBy(l => l.ProductUnitId).ToListAsync(ct);
        if (lines.Count == 0) return new BulkProductResult(0, 0, 0, []);

        var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
        var units = await db.ProductUnits.Include(u => u.Unit).Where(u => u.ProductId == productId).ToDictionaryAsync(u => u.Id, ct);
        var context = await MarginPricingContext.LoadAsync(db, resolver, [productId], ct, includeCost: false); // apply only needs MRP and tax (the below-cost flag was fixed at preview), not the cost history
        int applied = 0, stale = 0, skipped = 0;

        foreach (var line in lines)
        {
            var unit = units[line.ProductUnitId];
            if (!unit.IsActive || !product.IsActive)
            {
                line.Status = PriceChangeLineStatus.Skipped;
                line.Reason = PriceSkipReasons.UnitInactive;
                skipped++;
                continue;
            }

            var current = await OpenRowAsync(unit.Id, batch.PriceLevel, batch.BranchId, ct);
            if (current?.Price != line.OldPrice)
            {
                line.Status = PriceChangeLineStatus.Stale;
                stale++;
                continue;
            }

            // BR12: re-check the MRP cap (it may have dropped since the preview) and the below-cost acknowledgement.
            var newPrice = line.NewPrice!.Value;
            if (context.Mrp(unit) is { } mrp)
            {
                var inclusive = context.IncludesTax(product) ? newPrice : newPrice * (1m + context.TaxPercent(productId) / 100m);
                if (inclusive > mrp)
                {
                    line.Status = PriceChangeLineStatus.Skipped;
                    line.Reason = PriceSkipReasons.MrpChanged;
                    skipped++;
                    continue;
                }
            }
            if (line.BelowCost && !acknowledgeBelowCost)
            {
                line.Status = PriceChangeLineStatus.Skipped;
                line.Reason = PriceSkipReasons.BelowCostNotAcknowledged;
                skipped++;
                continue;
            }

            var now = DateTimeOffset.UtcNow;
            if (current is not null)
            {
                current.EffectiveTo = now;
                // One open row per key: persist the close before the insert (see SetCoreAsync).
                await db.SaveChangesAsync(ct);
            }
            var next = new SellingPrice
            {
                Id = Guid.NewGuid(),
                ProductUnitId = unit.Id,
                Price = newPrice,
                PriceLevel = batch.PriceLevel,
                BranchId = batch.BranchId,
                EffectiveFrom = now,
                ChangeSource = PriceChangeSource.Bulk,
                PriceChangeBatchId = batch.Id,
                CreatedByUserId = userId,
            };
            db.SellingPrices.Add(next);
            AuditLog.Append(db, userId, null, PriceAuditActions.Changed, AuditTargets.Product, productId, batch.Reason,
                current is null ? null : new { productUnitId = unit.Id, level = batch.PriceLevel.ToString(), branchId = batch.BranchId, price = current.Price },
                new { productUnitId = unit.Id, level = batch.PriceLevel.ToString(), branchId = batch.BranchId, price = newPrice, source = PriceChangeSource.Bulk.ToString(), batchId = batch.Id });
            line.Status = PriceChangeLineStatus.Applied;
            line.SellingPriceId = next.Id;
            applied++;
        }

        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return new BulkProductResult(applied, stale, skipped, []);
    }

    private static void EnsureLevel(PriceLevel level)
    {
        if (!Enum.IsDefined(level)) throw new DomainValidationException("level", "Select a valid price level.");
    }

    // Serialises with product-unit edits (which could deactivate or restructure this unit), with sales (KEY SHARE) and with a concurrent price change for the same
    // product, which would otherwise leave two open prices for one key.
    private async Task<(ProductUnit Unit, Guid ProductId)> LockUnitAsync(Guid productUnitId, CancellationToken ct)
    {
        var productId = await db.ProductUnits
            .Where(u => u.Id == productUnitId)
            .Select(u => (Guid?)u.ProductId)
            .SingleOrDefaultAsync(ct)
            ?? throw new DomainValidationException("ProductUnitId", "Select a valid product unit.");

        await StockLocks.LockProductForUpdateAsync(db, productId, ct);

        var unit = await db.ProductUnits
            .Include(u => u.Unit)
            .SingleOrDefaultAsync(u => u.Id == productUnitId, ct)
            ?? throw new DomainValidationException("ProductUnitId", "Select a valid product unit.");
        return (unit, productId);
    }

    // R3b-OQ5 / DQ1 / DQ3: a branch price needs an active, accessible branch of this company and Inventory.Price at that branch; a company price needs company-level
    // Inventory.Price. Fails closed without a permission service.
    private async Task EnsureScopeAsync(Guid? branchId, bool checkPermission, CancellationToken ct)
    {
        if (branchId is { } id)
        {
            await BranchRules.EnsureCanUseAsync(db, id, requireActive: true, BranchRules.Field, ct);
        }
        if (!checkPermission) return;

        var set = permissions is null ? EffectivePermissionSet.None : await permissions.GetCurrentAsync(ct);
        var allowed = branchId is { } b ? set.HasAtBranch(PricePermission, b) : set.HasCompanyLevel(PricePermission) && db.BranchContext.AllowedBranchIds is null; // DQ1: company prices need an all-branch member
        if (!allowed)
        {
            throw new PriceAccessForbiddenException(branchId is null
                ? "You need company-wide price access to change company prices."
                : "You are not allowed to change prices for this branch.");
        }
    }

    private async Task<SellingPrice?> OpenRowAsync(Guid productUnitId, PriceLevel level, Guid? branchId, CancellationToken ct) =>
        await db.SellingPrices
            .Where(p => p.ProductUnitId == productUnitId && p.EffectiveTo == null && p.PriceLevel == level && p.BranchId == branchId)
            .SingleOrDefaultAsync(ct);

    private async Task PublishAsync(Guid productId, ProductUnit unit, PriceLevel level, Guid? branchId, decimal? oldPrice, decimal? newPrice, CancellationToken ct)
    {
        // BR14 / AC10: old -> new. Company-wide notification; Sales.View or Inventory.Price holders, any holder (NT-D37, NT-D47). R3b: the payload says which level and branch.
        var product = await db.Products.AsNoTracking().Where(p => p.Id == productId).Select(p => new { p.Name, p.Sku }).SingleAsync(ct);
        await MasterNotifications.PublishAsync(notifications, NotificationTypes.PriceChanged, MasterNotifications.Price, NotificationDocumentTypes.Product, productId, product.Name,
            new
            {
                productId, productName = product.Name, sku = product.Sku, productUnitId = unit.Id, unitLabel = unit.Label ?? unit.Unit.Name,
                field = "sellingPrice", old = oldPrice, @new = newPrice, level = level.ToString(), branchId,
            }, ct);
    }
}
