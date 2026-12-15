namespace Sellora.Infrastructure.Payments;

/// <summary>Configuration section <c>PaymentGateway</c>. No gateway secrets here: merchant keys live encrypted in the database per company.</summary>
public sealed class PaymentGatewayOptions
{
    public const string SectionName = "PaymentGateway";

    /// <summary>Public HTTPS base URL the gateway can reach (webhook URL = base + /api/payments/webhooks/{provider}/{connectionId}). Without it Enable is refused.</summary>
    public string? PublicWebhookBaseUrl { get; set; }

    /// <summary>Kill switch: false refuses new QRs and links (availability fails closed). Webhooks, status checks and refund status keep working (PG-D16).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>False stops the background job (status checks, expiry, refund reconcile, webhook re-processing, purge).</summary>
    public bool JobEnabled { get; set; } = true;

    public string? WebhookUrl(string provider, Guid connectionId)
    {
        if (string.IsNullOrWhiteSpace(PublicWebhookBaseUrl)) return null;
        return $"{PublicWebhookBaseUrl.Trim().TrimEnd('/')}/api/payments/webhooks/{provider.ToLowerInvariant()}/{connectionId}";
    }

    /// <summary>The base URL is usable: absolute HTTPS.</summary>
    public bool IsWebhookBaseConfigured =>
        Uri.TryCreate(PublicWebhookBaseUrl?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
}
