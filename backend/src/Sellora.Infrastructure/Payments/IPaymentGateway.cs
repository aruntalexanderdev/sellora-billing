using Microsoft.Extensions.DependencyInjection;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;

namespace Sellora.Infrastructure.Payments;

/// <summary>
/// One adapter per gateway provider. All provider JSON, URLs and field names stay inside the adapter; everything that crosses this interface
/// is a provider-neutral model from <c>Sellora.Domain.Payments</c>. Amounts are rupees (adapters convert to the provider's unit exactly).
/// Failures are <see cref="GatewayException"/> with a sanitised message. POSTs are never retried automatically; GETs are.
/// </summary>
public interface IPaymentGateway
{
    PaymentProvider Provider { get; }

    /// <summary>Minimum and maximum amount of one payment (PG-D29).</summary>
    GatewayLimits GetLimits();

    /// <summary>The key id prefix that matches <paramref name="mode"/>, or null when the provider has none.</summary>
    string? KeyIdPrefix(GatewayConnectionMode mode);

    Task<GatewayTestResult> TestAsync(GatewayCredentials credentials, CancellationToken ct);

    Task<GatewayQr> CreateUpiQrAsync(GatewayCredentials credentials, GatewayQrRequest request, CancellationToken ct);

    /// <summary>The QR's state and the payments it received.</summary>
    Task<GatewayQrState> GetQrAsync(GatewayCredentials credentials, string providerQrId, CancellationToken ct);

    Task CloseQrAsync(GatewayCredentials credentials, string providerQrId, CancellationToken ct);

    /// <summary>Creates a link with <c>reference_id</c> = <see cref="GatewayLinkRequest.Reference"/>.</summary>
    Task<GatewayLink> CreateLinkAsync(GatewayCredentials credentials, GatewayLinkRequest request, CancellationToken ct);

    Task<GatewayLinkState> GetLinkAsync(GatewayCredentials credentials, string providerLinkId, CancellationToken ct);

    /// <summary>Looks a link up by the reference sent at creation (reconciles a create that timed out). Null when none exists.</summary>
    Task<GatewayLink?> FindLinkByReferenceAsync(GatewayCredentials credentials, string reference, CancellationToken ct);

    Task CancelLinkAsync(GatewayCredentials credentials, string providerLinkId, CancellationToken ct);

    Task<GatewayPaymentInfo> GetPaymentAsync(GatewayCredentials credentials, string providerPaymentId, CancellationToken ct);

    Task<GatewayRefundResult> CreateRefundAsync(GatewayCredentials credentials, string providerPaymentId, GatewayRefundRequest request, CancellationToken ct);

    /// <summary>The refunds of a payment (reconciles a refund whose answer was lost, and refreshes a Pending one).</summary>
    Task<IReadOnlyList<GatewayRefundResult>> ListRefundsAsync(GatewayCredentials credentials, string providerPaymentId, CancellationToken ct);

    /// <summary>Fixed-time check of the delivery signature over the raw body.</summary>
    bool VerifyWebhookSignature(string webhookSecret, ReadOnlySpan<byte> rawBody, string? signature);

    /// <summary>Maps a verified delivery. <paramref name="eventId"/> is the provider's delivery id header.</summary>
    GatewayEvent ParseEvent(ReadOnlySpan<byte> rawBody, string? eventId);
}

/// <summary>Resolves the adapter of a provider. Only providers with a registered adapter can be switched on (the others are "planned").</summary>
public sealed class PaymentGatewayRegistry(IServiceProvider services)
{
    /// <summary>Providers with a registered adapter. The others are "planned": listed in the catalogue, never selectable.</summary>
    public static readonly IReadOnlyList<PaymentProvider> ImplementedProviders = [PaymentProvider.Razorpay];

    public bool IsImplemented(PaymentProvider provider) => ImplementedProviders.Contains(provider);

    public IPaymentGateway Get(PaymentProvider provider) =>
        IsImplemented(provider)
            ? services.GetRequiredKeyedService<IPaymentGateway>(provider)
            : throw new Sellora.Domain.Abstractions.DomainValidationException("Provider", $"{provider} is not available yet.");
}
