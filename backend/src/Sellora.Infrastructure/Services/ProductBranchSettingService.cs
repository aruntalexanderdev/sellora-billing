using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>R3b: per-branch product settings (today the reorder level). One row per (company, product, branch); NULL inherits <c>Product.ReorderLevel</c>, 0 means no alert.</summary>
public class ProductBranchSettingService(SelloraDbContext db, IEffectivePermissionService? permissions = null) : IProductBranchSettingService
{
    private const decimal MaxLevel = 999_999_999_999_999m; // numeric(18,3)

    public async Task<ProductBranchSetting?> SetReorderLevelAsync(Guid productId, Guid branchId, decimal? reorderLevel, Guid userId, CancellationToken ct = default)
    {
        if (reorderLevel is { } level)
        {
            if (level < 0) throw new DomainValidationException("reorderLevel", "Reorder level cannot be negative.");
            if (Math.Round(level, 3, MidpointRounding.AwayFromZero) != level) throw new DomainValidationException("reorderLevel", "Reorder level can have at most 3 decimal places.");
            if (level > MaxLevel) throw new DomainValidationException("reorderLevel", "Reorder level is too large.");
        }

        await using var tx = await StockLocks.BeginAsync(db, ct);

        await BranchRules.EnsureCanUseAsync(db, branchId, requireActive: true, BranchRules.Field, ct);
        var set = permissions is null ? EffectivePermissionSet.None : await permissions.GetCurrentAsync(ct);
        if (!set.HasAtBranch("Inventory.Edit", branchId))
        {
            throw new ProductBranchSettingForbiddenException("You are not allowed to change settings for this branch.");
        }

        if (!await db.Products.AnyAsync(p => p.Id == productId, ct)) return null;
        // FOR UPDATE: serialises with product edits and with a concurrent first write for the same product (no duplicate-key 500 on the unique (product, branch) index).
        await StockLocks.LockProductForUpdateAsync(db, productId, ct);

        var companyId = db.CompanyContext.RequireCompanyId();
        var row = await db.ProductBranchSettings.SingleOrDefaultAsync(s => s.ProductId == productId && s.BranchId == branchId, ct);
        var before = row?.ReorderLevel;
        if (row is null)
        {
            row = new ProductBranchSetting { Id = Guid.NewGuid(), CompanyId = companyId, ProductId = productId, BranchId = branchId };
            db.ProductBranchSettings.Add(row);
        }
        row.ReorderLevel = reorderLevel;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        row.UpdatedByUserId = userId;

        if (before != reorderLevel)
        {
            AuditLog.Append(db, userId, null, PriceAuditActions.BranchSettingChanged, AuditTargets.Product, productId, null,
                new { branchId, reorderLevel = before }, new { branchId, reorderLevel });
        }
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return row;
    }
}
