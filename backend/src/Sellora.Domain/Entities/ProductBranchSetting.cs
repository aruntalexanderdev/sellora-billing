using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// R3b: per-branch settings of a product. Today only the reorder level; branch selling prices live in
/// <see cref="SellingPrice"/> because they need effective-dated history. One row per (company, product, branch).
/// </summary>
public class ProductBranchSetting : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }

    public Guid ProductId { get; set; }
    public Product Product { get; set; } = null!;

    /// <summary>Same-company composite FK (CompanyId, BranchId) -> Branches.</summary>
    public Guid BranchId { get; set; }

    /// <summary>NULL = inherit <c>Product.ReorderLevel</c>; 0 = no alert at this branch; never negative. numeric(18,3), the same as <c>Product.ReorderLevel</c>.</summary>
    public decimal? ReorderLevel { get; set; }

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? UpdatedByUserId { get; set; }
}
