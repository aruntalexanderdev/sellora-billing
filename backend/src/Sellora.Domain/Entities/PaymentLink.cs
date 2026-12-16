using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>A gateway payment link for part or all of a sale's due (PG-D7, D23). Several may be open per sale; the service keeps their total within the due.</summary>
public class PaymentLink : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; }

    public Guid SalesInvoiceId { get; set; }
    public Guid ConnectionId { get; set; }
    public PaymentProvider Provider { get; set; }
    public PaymentLinkStatus Status { get; set; } = PaymentLinkStatus.Creating;
    public decimal Amount { get; set; }
    public Guid? CustomerId { get; set; }

    /// <summary>Snapshot of allowed methods, e.g. 'Upi,Card,NetBanking' (PG-D25).</summary>
    public required string AllowedMethods { get; set; }

    public string? ProviderLinkId { get; set; }
    public string? ShortUrl { get; set; }

    /// <summary>Created + 7 days (PG-D23).</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    public Guid? PaidGatewayPaymentId { get; set; }

    public DateTimeOffset? CancelledAt { get; set; }
    public Guid? CancelledByUserId { get; set; }
    public DateTimeOffset? GatewayClosedAt { get; set; }
    public DateTimeOffset? NextCheckAt { get; set; }
    public DateTimeOffset? LastCheckedAt { get; set; }
    public int CheckFailures { get; set; }
    public string? LastCheckError { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid CreatedByUserId { get; set; }
}
