using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>R3c: how a computed price is rounded. Stored as its name with a CHECK.</summary>
public enum MarkupRoundingMode
{
    /// <summary>Two decimals, no further rounding.</summary>
    None,
    /// <summary>To the nearest 0.05.</summary>
    Nearest005,
    /// <summary>To a whole number.</summary>
    Nearest1,
    /// <summary>To a price ending in 9 (9, 19, 29, ...).</summary>
    EndIn9,
}

/// <summary>R3c: which way a price is rounded.</summary>
public enum RoundingDirection
{
    Nearest,
    /// <summary>The smallest candidate at or above the price.</summary>
    Up,
}

/// <summary>R3c: the cost a markup is applied to (R3c-Q1, DQ5). One value today.</summary>
public enum MarkupCostBasis
{
    /// <summary>The newest batch's landed cost per base unit, tax-exclusive.</summary>
    LatestLandedCost,
}

/// <summary>
/// R3c: a markup rule of a company for a category, optionally narrowed to a subcategory and a price level. Rules only suggest prices;
/// they are applied through the bulk tool or a manual price (R3c-Q4). Company level only: no branch column.
/// At most one active rule per (CompanyId, CategoryId, SubcategoryId, PriceLevel), NULLs compared as equal (<c>UX_MarkupRules_ActiveKey</c>).
/// </summary>
public class MarkupRule : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }

    /// <summary>Same-company composite FK (CompanyId, CategoryId) -> ProductCategories.</summary>
    public Guid CategoryId { get; set; }

    /// <summary>NULL = the whole category. Composite FK (CompanyId, CategoryId, SubcategoryId) -> ProductSubcategories, so it belongs to the category.</summary>
    public Guid? SubcategoryId { get; set; }

    /// <summary>NULL = all price levels.</summary>
    public PriceLevel? PriceLevel { get; set; }

    /// <summary>Percent over cost, numeric(9,4), 0 to 1000 (CHECK).</summary>
    public decimal MarkupPercent { get; set; }

    public MarkupCostBasis CostBasis { get; set; } = MarkupCostBasis.LatestLandedCost;
    public MarkupRoundingMode RoundingMode { get; set; } = MarkupRoundingMode.None;
    public RoundingDirection RoundingDirection { get; set; } = RoundingDirection.Nearest;

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid UpdatedByUserId { get; set; }
}
