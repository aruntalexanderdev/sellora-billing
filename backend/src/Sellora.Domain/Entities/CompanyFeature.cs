using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// Per-company switch for an optional feature (GS-D12/GS-D14). No row means disabled. <see cref="FeatureCode"/> comes from
/// <c>CompanyFeatureCatalog</c>. Toggled by a platform administrator and audited in PlatformAuditEvents.
/// </summary>
public class CompanyFeature : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public required string FeatureCode { get; set; }
    public bool IsEnabled { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>The platform administrator who last changed the switch (no FK, like PlatformAuditEvent.ActorUserId).</summary>
    public Guid? UpdatedByUserId { get; set; }
}
