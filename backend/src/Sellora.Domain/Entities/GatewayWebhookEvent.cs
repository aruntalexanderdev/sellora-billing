using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>A signature-valid webhook event, stored once per (connection, provider event id) as the idempotency key (PG-D13). Raw body is purged after 90 days (PG-D28).</summary>
public class GatewayWebhookEvent : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; }

    public Guid ConnectionId { get; set; }
    public PaymentProvider Provider { get; set; }
    public required string ProviderEventId { get; set; }
    public required string EventType { get; set; }
    public string? ProviderEntityId { get; set; }

    /// <summary>Lower-case hex SHA-256 of the raw body (64 chars).</summary>
    public required string PayloadSha256 { get; set; }
    public string? PayloadRaw { get; set; }
    public DateTimeOffset? PayloadPurgedAt { get; set; }

    public GatewayWebhookOutcome Outcome { get; set; } = GatewayWebhookOutcome.Received;
    public Guid? GatewayPaymentId { get; set; }
    public Guid? GatewayRefundId { get; set; }

    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAt { get; set; }
    public int Attempts { get; set; }
    public string? Error { get; set; }
}
