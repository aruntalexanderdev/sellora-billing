using Sellora.Domain.Entities;
using Sellora.Domain.Payments;

namespace Sellora.Domain.Abstractions;

/// <summary>Settings of the company's gateway connection (docs/features/payment-gateway.md). Secrets go in, only last-4 hints come out.</summary>
public interface IPaymentGatewayConnectionService
{
    /// <summary>The company's connection, or null when none was saved yet.</summary>
    Task<GatewayConnectionView?> GetAsync(CancellationToken ct = default);

    /// <summary>Creates or updates the connection; a blank secret keeps the stored one. Throws <see cref="DomainValidationException"/>
    /// (Provider, Mode, KeyId, KeySecret, SettlementAccountId, QrValidityMinutes) or <see cref="GatewayProblemException"/> 409 <c>open_items</c> (PG-D30).</summary>
    Task<GatewayConnectionView> SaveAsync(SaveGatewayConnectionInput input, Guid userId, string? correlationId, CancellationToken ct = default);

    /// <summary>Calls the gateway with the stored keys and records result, time and latency.</summary>
    Task<GatewayTestOutcome> TestAsync(Guid userId, string? correlationId, CancellationToken ct = default);

    Task<GatewayConnectionView> EnableAsync(Guid userId, string? correlationId, CancellationToken ct = default);

    Task<GatewayConnectionView> DisableAsync(Guid userId, string? correlationId, CancellationToken ct = default);

    /// <summary>Test mode only (PG-D20): a labelled QR for setup. Never reaches the books.</summary>
    Task<GatewayTestQrView> CreateTestQrAsync(Guid userId, CancellationToken ct = default);

    Task<GatewayTestQrView> GetTestQrAsync(CancellationToken ct = default);
}

/// <summary>Gateway QRs, payment links and the single confirmation path for gateway money.</summary>
public interface IPaymentGatewayService
{
    /// <summary>Whether and how the gateway can be used right now. Fails closed.</summary>
    Task<GatewayAvailability> GetAvailabilityAsync(CancellationToken ct = default);

    /// <summary>Shows a gateway QR for the full due. Null when the sale does not exist. 400 (Status, Amount, ExpectedDue) or <see cref="GatewayProblemException"/> 502 <c>gateway_error</c>.</summary>
    Task<UpiPaymentAttempt?> CreateQrAsync(Guid salesInvoiceId, CreateGatewayQrInput input, Guid userId, CancellationToken ct = default);

    /// <summary>Checks a Pending gateway attempt now (poll, or final check at expiry). Returns true when its state changed.</summary>
    Task<bool> CheckAttemptAsync(Guid attemptId, CancellationToken ct = default);

    /// <summary>Closes a Cancelled/Expired attempt's QR at the gateway (best effort; the job retries).</summary>
    Task CloseAtGatewayAsync(Guid attemptId, CancellationToken ct = default);

    Task<PaymentLink?> CreateLinkAsync(Guid salesInvoiceId, CreatePaymentLinkInput input, Guid userId, CancellationToken ct = default);

    Task<PaymentLink?> CancelLinkAsync(Guid salesInvoiceId, Guid linkId, Guid userId, CancellationToken ct = default);

    /// <summary>Checks an open link now. Returns true when its state changed.</summary>
    Task<bool> CheckLinkAsync(Guid linkId, CancellationToken ct = default);

    /// <summary>Closes a Cancelled/Expired link at the gateway.</summary>
    Task CloseLinkAtGatewayAsync(Guid linkId, CancellationToken ct = default);

    /// <summary>The only way gateway money enters the books (webhook, poll, final check). Idempotent per provider payment id.</summary>
    Task<ApplyOutcome> ApplyGatewayPaymentAsync(Guid connectionId, GatewayPaymentSource source, GatewayPaymentInfo payment, GatewayCapturedVia via, CancellationToken ct = default);

    /// <summary>Applies an excess gateway payment to a due invoice of the same customer (PG-D14, PG-D31). Null when the invoice does not exist.</summary>
    Task<SalesInvoice?> ApplyExcessAsync(Guid gatewayPaymentId, ApplyExcessInput input, Guid userId, CancellationToken ct = default);
}

/// <summary>Refunds of gateway payments (PG-D6, PG-D17, PG-D33, PG-D34).</summary>
public interface IGatewayRefundService
{
    /// <summary>Reserve, call the gateway, book. Null when the sale does not exist. A refund the gateway rejects is returned with status Failed and leaves the books unchanged.</summary>
    Task<GatewayRefund?> RequestAsync(Guid salesInvoiceId, RequestGatewayRefundInput input, Guid userId, CancellationToken ct = default);

    Task<GatewayRefund?> RetryAsync(Guid salesInvoiceId, Guid refundId, Guid userId, CancellationToken ct = default);

    /// <summary>"Refunded outside Sellora": books the refund from a Failed one with an explicit note.</summary>
    Task<SalesInvoice?> RecordManualAsync(Guid salesInvoiceId, Guid refundId, RecordManualRefundInput input, Guid userId, CancellationToken ct = default);

    /// <summary>Job: finds the outcome of a Requested / Pending refund. Returns true when its state changed.</summary>
    Task<bool> ReconcileAsync(Guid refundId, CancellationToken ct = default);

    /// <summary>Webhook: a refund status update from the gateway. Returns the refund when one matched.</summary>
    Task<GatewayRefund?> ApplyProviderRefundAsync(Guid connectionId, GatewayRefundResult update, CancellationToken ct = default);
}

public interface IGatewayWebhookService
{
    /// <summary>Verifies and stores a delivery, then processes it. Throws <see cref="WebhookTargetNotFoundException"/> (404),
    /// <see cref="WebhookSignatureException"/> (400, audited). Any other exception = 500 so the gateway redelivers.</summary>
    Task<WebhookResult> HandleAsync(string provider, Guid connectionId, byte[] rawBody, string? signature, string? eventId, CancellationToken ct = default);

    /// <summary>Job: re-processes a stored event still in Received / Failed.</summary>
    Task<bool> ReprocessAsync(Guid webhookEventId, CancellationToken ct = default);
}

public interface IPaymentGatewayPlatformService
{
    Task<IReadOnlyList<PlatformGatewayCatalogRow>> ListCatalogAsync(CancellationToken ct = default);

    /// <summary>400 <c>Provider</c> for a planned/unknown provider, <c>Reason</c> when blank.</summary>
    Task SetOfferedAsync(PaymentProvider provider, bool isOffered, string reason, Guid actorUserId, string? correlationId, CancellationToken ct = default);

    Task<IReadOnlyList<PlatformGatewayCompanyRow>> ListCompaniesAsync(string? search, CancellationToken ct = default);
}
