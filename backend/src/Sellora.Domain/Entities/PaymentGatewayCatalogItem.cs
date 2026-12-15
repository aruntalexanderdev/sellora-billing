namespace Sellora.Domain.Entities;

/// <summary>Platform-level list of gateway providers offered to companies. Not company-owned (no query filter). PK = <see cref="Provider"/>.</summary>
public class PaymentGatewayCatalogItem
{
    public PaymentProvider Provider { get; set; }

    /// <summary>Only providers with a registered adapter can be switched on (service rule).</summary>
    public bool IsOffered { get; set; }

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Snapshot, no FK.</summary>
    public Guid? UpdatedByUserId { get; set; }
}
