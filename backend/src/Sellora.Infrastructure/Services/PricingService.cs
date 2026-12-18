using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

public class PricingService(SelloraDbContext db, INotificationPublisher? notifications = null, IEffectivePermissionService? permissions = null) : IPricingService
{
    private const string PricePermission = "Inventory.Price";

    public Task<SellingPrice> SetPriceAsync(Guid productUnitId, decimal price, Guid userId, CancellationToken ct = default) =>
        SetCoreAsync(productUnitId, price, PriceLevel.Retail, null, userId, checkPermission: false, ct);

    public Task<SellingPrice> SetPriceAsync(Guid productUnitId, decimal price, PriceLevel level, Guid? branchId, Guid userId, CancellationToken ct = default) =>
        SetCoreAsync(productUnitId, price, level, branchId, userId, checkPermission: true, ct);

    private async Task<SellingPrice> SetCoreAsync(Guid productUnitId, decimal price, PriceLevel level, Guid? branchId, Guid userId, bool checkPermission, CancellationToken ct)
    {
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
            CreatedByUserId = userId,
        };

        db.SellingPrices.Add(next);
        AuditLog.Append(db, userId, null, PriceAuditActions.Changed, AuditTargets.Product, productId, null,
            current is null ? null : new { productUnitId, level = level.ToString(), branchId, price = current.Price },
            new { productUnitId, level = level.ToString(), branchId, price });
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
        AuditLog.Append(db, userId, null, PriceAuditActions.Cleared, AuditTargets.Product, productId, null,
            new { productUnitId, level = level.ToString(), branchId, price = current.Price }, null);
        if (notifications is not null)
        {
            await PublishAsync(productId, unit, level, branchId, current.Price, null, ct);
        }
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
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
