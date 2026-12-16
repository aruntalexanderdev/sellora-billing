using System.ComponentModel.DataAnnotations;
using Sellora.Domain.Entities;

namespace Sellora.Api.Contracts;

// Payment gateway (docs/features/payment-gateway.md, API contract). Nothing here ever carries a key or secret value: only last-4 hints.

// ---- Platform console

public record PlatformGatewayDto(PaymentProvider Provider, string Label, bool IsOffered, bool IsPlanned);

public record SetGatewayOfferedRequest(bool IsOffered, [MaxLength(500)] string? Reason);

public record PlatformGatewayCompanyDto(
    Guid CompanyId, string Name, bool FeatureEnabled, PaymentProvider? Provider, GatewayConnectionMode? Mode, GatewayConnectionStatus? Status,
    DateTimeOffset? LastWebhookAt, bool LastWebhookFailed, int PaymentsThisMonth, int OpenItems);

// ---- Settings (Payments.GatewayManage)

public record GatewayConnectionDto(
    Guid Id, PaymentProvider Provider, GatewayConnectionMode Mode, GatewayConnectionStatus Status,
    string? KeyIdHint, string? KeySecretHint, string? WebhookSecretHint, bool HasKeys, string? WebhookUrl, bool WebhookUrlConfigured,
    Guid? SettlementAccountId, int QrValidityMinutes, bool UseForPosUpi, bool UseForPaymentLinks, bool UseForCards,
    DateTimeOffset? LastTestedAt, string? LastTestResult, int? LastTestLatencyMs, string? LastTestError,
    DateTimeOffset? LastWebhookAt, DateTimeOffset? LastWebhookFailedAt, string? LastWebhookError,
    int OpenItems, IReadOnlyList<PaymentProvider> OfferedProviders, uint Version);

/// <summary>A blank (or missing) KeyId / KeySecret / WebhookSecret keeps the stored value.</summary>
public record SaveGatewayConnectionRequest(
    PaymentProvider Provider, GatewayConnectionMode Mode,
    [MaxLength(200)] string? KeyId, [MaxLength(200)] string? KeySecret, [MaxLength(200)] string? WebhookSecret,
    Guid? SettlementAccountId, int QrValidityMinutes = 15, bool UseForPosUpi = false, bool UseForPaymentLinks = true, bool UseForCards = true,
    uint? Version = null);

public record GatewayTestResultDto(bool Ok, int LatencyMs, string? Error);

public record GatewayTestQrDto(string? QrPayload, string? QrImageUrl, string Status, string Label);

// ---- Availability (any signed-in user; fails closed)

public record GatewayAvailabilityDto(
    bool Available, PaymentProvider? Provider, bool UpiAtPos, bool PaymentLinks, bool Cards, int QrValidityMinutes, decimal MinAmount, decimal MaxAmount,
    string? UnavailableReason);

// ---- Sales

public record CreateGatewayQrRequest([Range(0, 999999999)] decimal? ExpectedDue = null);

public record CreatePaymentLinkRequest(decimal Amount, [Range(0, 999999999)] decimal? ExpectedDue = null);

public record PaymentLinkDto(
    Guid Id, PaymentLinkStatus Status, decimal Amount, string? ShortUrl, DateTimeOffset ExpiresAt, string AllowedMethods, DateTimeOffset CreatedAt, string CreatedByName);

public record GatewayPaymentDto(
    Guid Id, string ProviderPaymentId, PaymentMethod Method, decimal Amount, decimal Applied, decimal Excess, decimal Refunded, decimal Refundable,
    string? Utr, GatewayReviewStatus ReviewStatus, bool Matched, DateTimeOffset PaidAt);

public record GatewayExcessRowDto(
    Guid Id, Guid SalesInvoiceId, string InvoiceNo, Guid CustomerId, string CustomerName, decimal Excess, DateTimeOffset PaidAt, GatewayReviewStatus ReviewStatus);

public record ApplyGatewayExcessRequest([Required] Guid? SalesInvoiceId, decimal Amount, [MaxLength(200)] string? Reason);

public record CreateGatewayRefundRequest(
    [Required] Guid? GatewayPaymentId, decimal Amount, GatewayRefundPurpose Purpose, Guid? SalesReturnId, [Required, MaxLength(500)] string? Reason,
    [Range(0, 999999999)] decimal? ExpectedRefundable = null);

public record GatewayRefundDto(
    Guid Id, Guid GatewayPaymentId, Guid SalesInvoiceId, GatewayRefundPurpose Purpose, decimal Amount, GatewayRefundStatus Status,
    string? FailureMessage, string? ManualNote, Guid? RefundSalesPaymentId, Guid? SalesReturnId, string Reason, DateTimeOffset RequestedAt, DateTimeOffset? ProcessedAt);

public record RecordManualGatewayRefundRequest([Required] Guid? AccountId, PaymentMethod PaymentMethod, [Required, MaxLength(500)] string? Note);
