using Sellora.Domain.Entities;

namespace Sellora.Domain.Payments;

// Payment gateway (docs/features/payment-gateway.md). Provider-neutral models: an adapter maps its own JSON to these and nothing else leaves it.

public enum GatewayErrorKind { Unreachable, Timeout, Auth, Rejected }

/// <summary>A failed gateway call. The message is sanitised (never carries a key or secret) and is safe to show.</summary>
public sealed class GatewayException(GatewayErrorKind kind, string? providerCode, string message) : Exception(message)
{
    public GatewayErrorKind Kind { get; } = kind;
    public string? ProviderCode { get; } = providerCode;

    /// <summary>The request may have reached the gateway (no answer): the outcome is unknown and must be reconciled, not assumed.</summary>
    public bool OutcomeUnknown => Kind is GatewayErrorKind.Unreachable or GatewayErrorKind.Timeout;
}

/// <summary>An answer with an explicit HTTP status and machine code (409 open_items, 409 gateway_attempt, 502 gateway_error ...). Mapped centrally by the API.</summary>
public sealed class GatewayProblemException(int status, string code, string message, IReadOnlyDictionary<string, object?>? extensions = null) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public IReadOnlyDictionary<string, object?> Extensions { get; } = extensions ?? new Dictionary<string, object?>();

    public static GatewayProblemException Unavailable(string? detail = null) =>
        new(400, GatewayCodes.Unavailable, detail ?? "The payment gateway is not available for this company.");
}

public static class GatewayCodes
{
    public const string Unavailable = "gateway_unavailable";
    public const string GatewayError = "gateway_error";
    public const string GatewayAttempt = "gateway_attempt";
    public const string OpenItems = "open_items";
    public const string Provider = "razorpay";
}

/// <summary>Decrypted merchant credentials, held only for the duration of one call. Never logged, never returned.</summary>
public sealed record GatewayCredentials(string KeyId, string KeySecret, string? WebhookSecret, GatewayConnectionMode Mode)
{
    public override string ToString() => "GatewayCredentials { ... }";
}

public sealed record GatewayLimits(decimal MinAmount, decimal MaxAmount);

public sealed record GatewayTestResult(bool Ok, int LatencyMs, string? Error);

public sealed record GatewayQrRequest(string Reference, decimal Amount, string Description, DateTimeOffset CloseBy);

public sealed record GatewayQr(string ProviderQrId, string? ImageUrl, string? Payload);

public sealed record GatewayQrState(string ProviderQrId, bool IsClosed, IReadOnlyList<GatewayPaymentInfo> Payments);

public sealed record GatewayLinkRequest(
    string Reference, decimal Amount, string Description, DateTimeOffset ExpiresAt, string? CustomerName, string? CustomerPhone,
    bool AllowUpi, bool AllowCard, bool AllowNetBanking);

public sealed record GatewayLink(string ProviderLinkId, string ShortUrl);

public enum GatewayLinkStatus { Open, Paid, Cancelled, Expired }

public sealed record GatewayLinkState(string ProviderLinkId, GatewayLinkStatus Status, IReadOnlyList<GatewayPaymentInfo> Payments);

public enum GatewayPaymentStatus { Pending, Captured, Failed, Refunded }

/// <summary>One payment as the gateway reports it. <see cref="Amount"/> is in rupees (adapters convert from paise exactly).
/// <see cref="Method"/> null = a method Sellora has no name for (the service maps it, PG-D36).</summary>
public sealed record GatewayPaymentInfo(
    string ProviderPaymentId, GatewayPaymentStatus Status, decimal Amount, PaymentMethod? Method, string? Utr, CardNetwork? CardNetwork,
    string? CardLast4, DateTimeOffset PaidAt, string? Reference = null);

public enum GatewayRefundState { Pending, Processed, Failed }

public sealed record GatewayRefundRequest(string Receipt, decimal Amount, string Reason);

public sealed record GatewayRefundResult(string ProviderRefundId, string ProviderPaymentId, decimal Amount, GatewayRefundState State, string? Receipt = null, string? FailureCode = null);

public enum GatewayEventKind { PaymentCaptured, QrCredited, LinkPaid, LinkEnded, QrClosed, PaymentFailed, RefundUpdated, Other }

/// <summary>A webhook delivery after signature verification, in provider-neutral form.</summary>
public sealed record GatewayEvent(
    string EventId, string Type, GatewayEventKind Kind, string? EntityId, GatewayPaymentInfo? Payment, string? QrId, string? LinkId, GatewayRefundResult? Refund);

// ---------------------------------------------------------------- service inputs / outputs

public sealed record SaveGatewayConnectionInput(
    PaymentProvider Provider, GatewayConnectionMode Mode, string? KeyId, string? KeySecret, string? WebhookSecret, Guid? SettlementAccountId,
    int QrValidityMinutes, bool UseForPosUpi, bool UseForPaymentLinks, bool UseForCards, uint? Version);

/// <summary>What the settings screen shows. Carries only the last-4 hints, never key material.</summary>
public sealed record GatewayConnectionView(
    Guid Id, PaymentProvider Provider, GatewayConnectionMode Mode, GatewayConnectionStatus Status,
    string? KeyIdHint, string? KeySecretHint, string? WebhookSecretHint, bool HasKeys, string? WebhookUrl, bool WebhookUrlConfigured,
    Guid? SettlementAccountId, int QrValidityMinutes, bool UseForPosUpi, bool UseForPaymentLinks, bool UseForCards,
    DateTimeOffset? LastTestedAt, string? LastTestResult, int? LastTestLatencyMs, string? LastTestError,
    DateTimeOffset? LastWebhookAt, DateTimeOffset? LastWebhookFailedAt, string? LastWebhookError,
    int OpenItems, IReadOnlyList<PaymentProvider> OfferedProviders, uint Version);

public sealed record GatewayTestOutcome(bool Ok, int LatencyMs, string? Error);

public sealed record GatewayTestQrView(string? QrPayload, string? QrImageUrl, string Status, string Label);

public sealed record GatewayOpenItemCounts(int Attempts, int Links, int Refunds)
{
    public int Total => Attempts + Links + Refunds;
}

public sealed record GatewayAvailability(
    bool Available, PaymentProvider? Provider, bool UpiAtPos, bool PaymentLinks, bool Cards, int QrValidityMinutes, decimal MinAmount, decimal MaxAmount,
    string? UnavailableReason);

public sealed record CreateGatewayQrInput(decimal? ExpectedDue, string? IdempotencyKey);

public sealed record CreatePaymentLinkInput(decimal Amount, decimal? ExpectedDue, string? IdempotencyKey);

public sealed record ApplyExcessInput(Guid SalesInvoiceId, decimal Amount, string? Reason, string? IdempotencyKey);

public sealed record RequestGatewayRefundInput(
    Guid GatewayPaymentId, decimal Amount, GatewayRefundPurpose Purpose, Guid? SalesReturnId, string Reason, decimal? ExpectedRefundable, string? IdempotencyKey);

public sealed record RecordManualRefundInput(Guid AccountId, PaymentMethod PaymentMethod, string Note);

/// <summary>Where a confirmed gateway payment came from: exactly one of the two ids.</summary>
public sealed record GatewayPaymentSource(Guid? AttemptId, Guid? LinkId);

public enum ApplyOutcomeKind { Applied, Duplicate, Matched, Excess, Ignored }

public sealed record ApplyOutcome(ApplyOutcomeKind Kind, Guid? GatewayPaymentId, decimal Applied, decimal Excess);

public enum WebhookResultKind { Applied, Duplicate, Matched, Unmatched, Ignored, TestIgnored }

public sealed record WebhookResult(WebhookResultKind Kind)
{
    public string Status => Kind.ToString().ToLowerInvariant();
}

/// <summary>Signature failed. 400 to the caller; audited without the body.</summary>
public sealed class WebhookSignatureException() : Exception("The webhook signature is not valid.");

/// <summary>Unknown connection or provider (404, structured log only).</summary>
public sealed class WebhookTargetNotFoundException() : Exception("Unknown webhook target.");

public sealed record PlatformGatewayCatalogRow(PaymentProvider Provider, string Label, bool IsOffered, bool IsPlanned);

public sealed record PlatformGatewayCompanyRow(
    Guid CompanyId, string Name, bool FeatureEnabled, PaymentProvider? Provider, GatewayConnectionMode? Mode, GatewayConnectionStatus? Status,
    DateTimeOffset? LastWebhookAt, bool LastWebhookFailed, int PaymentsThisMonth, int OpenItems);
