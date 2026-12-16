using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// A company's merchant-account connection to a payment gateway (PG-D1, D9, D15: one per company). Secrets are stored
/// Data-Protection encrypted and never returned; only a last-4 hint is readable. A Test-mode connection can never be Enabled (PG-D20, DB CHECK).
/// </summary>
public class PaymentGatewayConnection : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; }

    public PaymentProvider Provider { get; set; }
    public GatewayConnectionMode Mode { get; set; } = GatewayConnectionMode.Test;
    public GatewayConnectionStatus Status { get; set; } = GatewayConnectionStatus.Draft;

    public string? KeyIdProtected { get; set; }
    public string? KeySecretProtected { get; set; }
    public string? WebhookSecretProtected { get; set; }
    public string? KeyIdHint { get; set; }
    public string? KeySecretHint { get; set; }
    public string? WebhookSecretHint { get; set; }

    public Guid? SettlementAccountId { get; set; }

    public int QrValidityMinutes { get; set; } = 15;
    public bool UseForPosUpi { get; set; }
    public bool UseForPaymentLinks { get; set; } = true;
    public bool UseForCards { get; set; } = true;

    public DateTimeOffset? LastTestedAt { get; set; }
    public string? LastTestResult { get; set; }
    public int? LastTestLatencyMs { get; set; }
    public string? LastTestError { get; set; }

    /// <summary>Settings test QR only (PG-D20); never in the books.</summary>
    public string? TestQrProviderId { get; set; }
    public string? TestQrStatus { get; set; }
    public DateTimeOffset? TestQrCreatedAt { get; set; }

    public DateTimeOffset? LastWebhookAt { get; set; }
    public DateTimeOffset? LastWebhookFailedAt { get; set; }
    public string? LastWebhookError { get; set; }

    public DateTimeOffset? EnabledAt { get; set; }
    public Guid? EnabledByUserId { get; set; }
    public DateTimeOffset? DisabledAt { get; set; }
    public Guid? DisabledByUserId { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid CreatedByUserId { get; set; }

    /// <summary>PostgreSQL xmin concurrency token.</summary>
    public uint Version { get; set; }
}
