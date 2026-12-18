using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Pricing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// R3c markup rules (BR5-BR8, API contract). Company level only (no branch column); writing needs company-level Inventory.Price and membership of every branch (R3b-DQ1).
/// One active rule per (category, subcategory, level) key, backed by a NULLS NOT DISTINCT unique index: a concurrent duplicate surfaces as 23505 and is reported on <c>categoryId</c>.
/// </summary>
public class MarkupRuleService(SelloraDbContext db, IEffectivePermissionService? permissions = null) : IMarkupRuleService
{
    private const decimal MaxMarkup = 1000m;

    public async Task<MarkupRule> CreateAsync(MarkupRuleInput input, Guid userId, CancellationToken ct = default)
    {
        await EnsureAllowedAsync(ct);
        Validate(input);
        await EnsureKeyAsync(input, ct);
        await EnsureNoActiveDuplicateAsync(input.CategoryId, input.SubcategoryId, input.PriceLevel, except: null, ct);

        var now = DateTimeOffset.UtcNow;
        var rule = new MarkupRule
        {
            Id = Guid.NewGuid(),
            CategoryId = input.CategoryId,
            SubcategoryId = input.SubcategoryId,
            PriceLevel = input.PriceLevel,
            MarkupPercent = input.MarkupPercent,
            RoundingMode = input.RoundingMode,
            RoundingDirection = input.RoundingDirection,
            CreatedAt = now, CreatedByUserId = userId, UpdatedAt = now, UpdatedByUserId = userId,
        };
        db.MarkupRules.Add(rule);
        AuditLog.Append(db, userId, null, MarginAuditActions.MarkupRuleCreated, MarginAuditTargets.MarkupRule, rule.Id, null, null, Snapshot(rule));
        await SaveAsync(ct);
        return rule;
    }

    public async Task<MarkupRule?> UpdateAsync(Guid id, MarkupRuleInput input, Guid userId, CancellationToken ct = default)
    {
        await EnsureAllowedAsync(ct);
        var rule = await db.MarkupRules.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null) return null;

        Validate(input);
        if (input.CategoryId != rule.CategoryId || input.SubcategoryId != rule.SubcategoryId || input.PriceLevel != rule.PriceLevel)
        {
            throw new DomainValidationException("categoryId", "The category, subcategory and price level of a rule cannot change. Deactivate it and add a new one.");
        }

        var before = Snapshot(rule);
        rule.MarkupPercent = input.MarkupPercent;
        rule.RoundingMode = input.RoundingMode;
        rule.RoundingDirection = input.RoundingDirection;
        rule.UpdatedAt = DateTimeOffset.UtcNow;
        rule.UpdatedByUserId = userId;
        AuditLog.Append(db, userId, null, MarginAuditActions.MarkupRuleUpdated, MarginAuditTargets.MarkupRule, rule.Id, null, before, Snapshot(rule));
        await SaveAsync(ct);
        return rule;
    }

    public async Task<bool> DeactivateAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        await EnsureAllowedAsync(ct);
        var rule = await db.MarkupRules.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null) return false;
        if (!rule.IsActive) return true; // idempotent

        var before = Snapshot(rule);
        rule.IsActive = false;
        rule.UpdatedAt = DateTimeOffset.UtcNow;
        rule.UpdatedByUserId = userId;
        AuditLog.Append(db, userId, null, MarginAuditActions.MarkupRuleDeactivated, MarginAuditTargets.MarkupRule, rule.Id, null, before, Snapshot(rule));
        await db.SaveChangesAsync(ct);
        return true;
    }

    // DQ1: company-level Inventory.Price and an all-branch member. Fails closed without a permission service.
    private async Task EnsureAllowedAsync(CancellationToken ct)
    {
        var set = permissions is null ? EffectivePermissionSet.None : await permissions.GetCurrentAsync(ct);
        if (!set.HasCompanyLevel("Inventory.Price") || db.BranchContext.AllowedBranchIds is not null)
        {
            throw new PriceAccessForbiddenException("You need company-wide price access to change markup rules.");
        }
    }

    private static void Validate(MarkupRuleInput input)
    {
        if (input.MarkupPercent < 0) throw new DomainValidationException("markupPercent", "Markup cannot be negative.");
        if (input.MarkupPercent > MaxMarkup) throw new DomainValidationException("markupPercent", $"Markup cannot be more than {MaxMarkup:0}%.");
        if (Math.Round(input.MarkupPercent, 4, MidpointRounding.AwayFromZero) != input.MarkupPercent)
        {
            throw new DomainValidationException("markupPercent", "Markup can have at most 4 decimal places.");
        }
        if (input.PriceLevel is { } level && !Enum.IsDefined(level)) throw new DomainValidationException("priceLevel", "Select a valid price level.");
        if (!Enum.IsDefined(input.RoundingMode)) throw new DomainValidationException("roundingMode", "Select a valid rounding rule.");
        if (!Enum.IsDefined(input.RoundingDirection)) throw new DomainValidationException("roundingDirection", "Select a valid rounding direction.");
    }

    // The category exists in the company, and a subcategory belongs to it.
    private async Task EnsureKeyAsync(MarkupRuleInput input, CancellationToken ct)
    {
        if (!await db.ProductCategories.AnyAsync(c => c.Id == input.CategoryId, ct))
        {
            throw new DomainValidationException("categoryId", "Select a valid category.");
        }
        if (input.SubcategoryId is { } sub && !await db.ProductSubcategories.AnyAsync(s => s.Id == sub && s.CategoryId == input.CategoryId, ct))
        {
            throw new DomainValidationException("subcategoryId", "This subcategory is not in the selected category.");
        }
    }

    private async Task EnsureNoActiveDuplicateAsync(Guid categoryId, Guid? subcategoryId, PriceLevel? level, Guid? except, CancellationToken ct)
    {
        if (await db.MarkupRules.AnyAsync(r => r.IsActive && r.CategoryId == categoryId && r.SubcategoryId == subcategoryId && r.PriceLevel == level && r.Id != except, ct))
        {
            throw new DomainValidationException("categoryId", "An active rule already exists for this category, subcategory and price level.");
        }
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new DomainValidationException("categoryId", "An active rule already exists for this category, subcategory and price level.");
        }
    }

    private static object Snapshot(MarkupRule r) => new
    {
        categoryId = r.CategoryId, subcategoryId = r.SubcategoryId, priceLevel = r.PriceLevel?.ToString(), markupPercent = r.MarkupPercent,
        roundingMode = r.RoundingMode.ToString(), roundingDirection = r.RoundingDirection.ToString(), isActive = r.IsActive,
    };
}
