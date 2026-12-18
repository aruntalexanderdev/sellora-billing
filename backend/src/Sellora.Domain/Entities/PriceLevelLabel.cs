using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>R3b: the display name of a <see cref="PriceLevel"/> for one company (table <c>PriceLevels</c>, key (CompanyId, Code)).
/// Seeded with three rows per company; nothing references it, the CHECK constraints fix the set of codes.</summary>
public class PriceLevelLabel : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public PriceLevel Code { get; set; }
    public required string Name { get; set; }
    public short SortOrder { get; set; }
}
