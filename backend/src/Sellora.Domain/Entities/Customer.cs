using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// A sales customer, including the seeded "Walk-in Customer" row used for anonymous POS sales
/// (docx §11.1). <see cref="IsWalkIn"/> customers cannot be deactivated — POS always needs one.
/// </summary>
public class Customer : ICompanyOwned
{
    public Guid CompanyId { get; set; }

    public Guid Id { get; set; }
    public required string Name { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public bool IsWalkIn { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Optional country (BR8). StateId, when set, must belong to it (composite FK).</summary>
    public Guid? CountryId { get; set; }
    public Guid? StateId { get; set; }

    /// <summary>PD-D28: buyer GSTIN (15 characters) for B2B tax invoices. Format validation is the service's job.</summary>
    public string? Gstin { get; set; }

    /// <summary>R3b: the level this customer is billed at by default. The walk-in customer is always Retail (CHECK).</summary>
    public PriceLevel DefaultPriceLevel { get; set; } = PriceLevel.Retail;
}
