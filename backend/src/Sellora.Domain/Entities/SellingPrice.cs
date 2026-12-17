namespace Sellora.Domain.Entities;

/// <summary>
/// A price effective for a date range, never overwritten in place (docx §9.3, §17). Setting a new
/// price closes the currently-open row (EffectiveTo = now) and inserts a new one with EffectiveTo =
/// null. Sales snapshot the price they charged onto the invoice line itself, so this table exists for
/// "what do we currently charge" plus a visible audit trail — not for historical lookups.
/// </summary>
public class SellingPrice
{
    public Guid Id { get; set; }

    public Guid ProductUnitId { get; set; }
    public ProductUnit ProductUnit { get; set; } = null!;

    public decimal Price { get; set; }

    /// <summary>R3b: the level this price is for. Existing rows are Retail.</summary>
    public PriceLevel PriceLevel { get; set; } = PriceLevel.Retail;

    /// <summary>R3b: NULL = the company price; set = a price for that branch only (simple FK to Branches(Id); the service checks the branch's company).</summary>
    public Guid? BranchId { get; set; }

    public DateTimeOffset EffectiveFrom { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EffectiveTo { get; set; }

    public Guid CreatedByUserId { get; set; }
    public User CreatedByUser { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
