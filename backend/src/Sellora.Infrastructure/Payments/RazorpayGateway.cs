using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;

namespace Sellora.Infrastructure.Payments;

/// <summary>
/// Razorpay adapter (PG-D2). Raw named <see cref="HttpClient"/> + System.Text.Json, HTTP basic auth per call, 10 s timeout, GETs retried twice
/// with jitter, POSTs never retried (FI-D10: no SDK, no Polly). Every Razorpay field name lives in this file. Keys are never logged and are
/// scrubbed from any message that leaves the adapter.
/// </summary>
public sealed class RazorpayGateway(IHttpClientFactory httpClients, ILogger<RazorpayGateway> logger) : IPaymentGateway
{
    public const string HttpClientName = "razorpay";
    public const string BaseAddress = "https://api.razorpay.com";
    public const string SignatureHeader = "X-Razorpay-Signature";
    public const string EventIdHeader = "x-razorpay-event-id";
    public const string ReferenceNote = "sellora_ref";
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private const int GetRetries = 2;

    /// <summary>Base of the retry back-off (tests set it to zero).</summary>
    public TimeSpan RetryBaseDelay { get; init; } = TimeSpan.FromMilliseconds(300);

    public PaymentProvider Provider => PaymentProvider.Razorpay;

    // Razorpay minimum is Rs 1. The upper limit is the UPI per-transaction ceiling of a standard merchant account (to confirm in the sandbox spike).
    public GatewayLimits GetLimits() => new(1.00m, 100000.00m);

    public string? KeyIdPrefix(GatewayConnectionMode mode) => mode == GatewayConnectionMode.Live ? "rzp_live_" : "rzp_test_";

    // ---------------------------------------------------------------- test

    public async Task<GatewayTestResult> TestAsync(GatewayCredentials credentials, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            await SendAsync(credentials, HttpMethod.Get, "/v1/payments?count=1", null, ct);
            return new GatewayTestResult(true, (int)watch.ElapsedMilliseconds, null);
        }
        catch (GatewayException ex)
        {
            return new GatewayTestResult(false, (int)watch.ElapsedMilliseconds, ex.Message);
        }
    }

    // ---------------------------------------------------------------- UPI QR

    public async Task<GatewayQr> CreateUpiQrAsync(GatewayCredentials credentials, GatewayQrRequest request, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>
        {
            ["type"] = "upi_qr",
            ["name"] = Truncate(request.Description, 80),
            ["usage"] = "single_use",
            ["fixed_amount"] = true,
            ["payment_amount"] = ToPaise(request.Amount),
            ["description"] = Truncate(request.Description, 255),
            ["close_by"] = request.CloseBy.ToUnixTimeSeconds(),
            ["notes"] = new Dictionary<string, string> { [ReferenceNote] = request.Reference },
        };
        var json = await SendAsync(credentials, HttpMethod.Post, "/v1/payments/qr_codes", body, ct);
        var id = Str(json, "id") ?? throw Malformed("QR code");
        // Razorpay returns an image URL, not a UPI intent string (to confirm in the sandbox: an intent payload would be preferred for local rendering).
        return new GatewayQr(id, Str(json, "image_url"), null);
    }

    public async Task<GatewayQrState> GetQrAsync(GatewayCredentials credentials, string providerQrId, CancellationToken ct)
    {
        var qr = await SendAsync(credentials, HttpMethod.Get, $"/v1/payments/qr_codes/{Uri.EscapeDataString(providerQrId)}", null, ct);
        var payments = await SendAsync(credentials, HttpMethod.Get, $"/v1/payments/qr_codes/{Uri.EscapeDataString(providerQrId)}/payments?count=100", null, ct);
        var list = new List<GatewayPaymentInfo>();
        if (payments.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray()) list.Add(MapPayment(item));
        }
        return new GatewayQrState(providerQrId, string.Equals(Str(qr, "status"), "closed", StringComparison.OrdinalIgnoreCase), list);
    }

    public async Task CloseQrAsync(GatewayCredentials credentials, string providerQrId, CancellationToken ct)
    {
        try
        {
            await SendAsync(credentials, HttpMethod.Post, $"/v1/payments/qr_codes/{Uri.EscapeDataString(providerQrId)}/close", null, ct);
        }
        catch (GatewayException ex) when (ex.Kind == GatewayErrorKind.Rejected && IsAlreadyClosed(ex))
        {
            // Closing a closed QR is the goal reached.
        }
    }

    // ---------------------------------------------------------------- payment links

    public async Task<GatewayLink> CreateLinkAsync(GatewayCredentials credentials, GatewayLinkRequest request, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>
        {
            ["amount"] = ToPaise(request.Amount),
            ["currency"] = "INR",
            ["accept_partial"] = false,
            ["reference_id"] = request.Reference,
            ["description"] = Truncate(request.Description, 2048),
            ["expire_by"] = request.ExpiresAt.ToUnixTimeSeconds(),
            ["notify"] = new Dictionary<string, bool> { ["sms"] = false, ["email"] = false },
            ["reminder_enable"] = false,
            ["notes"] = new Dictionary<string, string> { [ReferenceNote] = request.Reference },
        };
        var customer = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(request.CustomerName)) customer["name"] = Truncate(request.CustomerName, 50);
        if (request.CustomerPhone is { } phone && IsPhone(phone)) customer["contact"] = phone;
        if (customer.Count > 0) body["customer"] = customer;
        if (!(request.AllowUpi && request.AllowCard && request.AllowNetBanking))
        {
            // PG-D25: pass the allowed methods where the API supports it (to confirm in the sandbox: options.checkout.method on payment links).
            body["options"] = new Dictionary<string, object?>
            {
                ["checkout"] = new Dictionary<string, object?>
                {
                    ["method"] = new Dictionary<string, string>
                    {
                        ["upi"] = request.AllowUpi ? "1" : "0",
                        ["card"] = request.AllowCard ? "1" : "0",
                        ["netbanking"] = request.AllowNetBanking ? "1" : "0",
                        ["wallet"] = "0",
                    },
                },
            };
        }
        var json = await SendAsync(credentials, HttpMethod.Post, "/v1/payment_links", body, ct);
        return new GatewayLink(Str(json, "id") ?? throw Malformed("payment link"), Str(json, "short_url") ?? throw Malformed("payment link"));
    }

    public async Task<GatewayLinkState> GetLinkAsync(GatewayCredentials credentials, string providerLinkId, CancellationToken ct)
    {
        var json = await SendAsync(credentials, HttpMethod.Get, $"/v1/payment_links/{Uri.EscapeDataString(providerLinkId)}", null, ct);
        var status = (Str(json, "status") ?? "").ToLowerInvariant() switch
        {
            "paid" => GatewayLinkStatus.Paid,
            "cancelled" => GatewayLinkStatus.Cancelled,
            "expired" => GatewayLinkStatus.Expired,
            _ => GatewayLinkStatus.Open,
        };
        var payments = new List<GatewayPaymentInfo>();
        if (json.TryGetProperty("payments", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in list.EnumerateArray())
            {
                if (!string.Equals(Str(entry, "status"), "captured", StringComparison.OrdinalIgnoreCase)) continue;
                if (Str(entry, "payment_id") is { } paymentId) payments.Add(await GetPaymentAsync(credentials, paymentId, ct));
            }
        }
        return new GatewayLinkState(providerLinkId, status, payments);
    }

    public async Task<GatewayLink?> FindLinkByReferenceAsync(GatewayCredentials credentials, string reference, CancellationToken ct)
    {
        var json = await SendAsync(credentials, HttpMethod.Get, $"/v1/payment_links?reference_id={Uri.EscapeDataString(reference)}", null, ct);
        if (!json.TryGetProperty("payment_links", out var links) || links.ValueKind != JsonValueKind.Array) return null;
        foreach (var link in links.EnumerateArray())
        {
            if (Str(link, "id") is { } id && Str(link, "short_url") is { } url) return new GatewayLink(id, url);
        }
        return null;
    }

    public async Task CancelLinkAsync(GatewayCredentials credentials, string providerLinkId, CancellationToken ct)
    {
        try
        {
            await SendAsync(credentials, HttpMethod.Post, $"/v1/payment_links/{Uri.EscapeDataString(providerLinkId)}/cancel", null, ct);
        }
        catch (GatewayException ex) when (ex.Kind == GatewayErrorKind.Rejected && IsAlreadyClosed(ex))
        {
            // Already cancelled, expired or paid at the gateway: nothing left to close.
        }
    }

    // ---------------------------------------------------------------- payments and refunds

    public async Task<GatewayPaymentInfo> GetPaymentAsync(GatewayCredentials credentials, string providerPaymentId, CancellationToken ct) =>
        MapPayment(await SendAsync(credentials, HttpMethod.Get, $"/v1/payments/{Uri.EscapeDataString(providerPaymentId)}", null, ct));

    public async Task<GatewayRefundResult> CreateRefundAsync(GatewayCredentials credentials, string providerPaymentId, GatewayRefundRequest request, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>
        {
            ["amount"] = ToPaise(request.Amount),
            ["speed"] = "normal",
            ["receipt"] = request.Receipt,
            ["notes"] = new Dictionary<string, string> { [ReferenceNote] = request.Receipt, ["reason"] = Truncate(request.Reason, 200) },
        };
        var json = await SendAsync(credentials, HttpMethod.Post, $"/v1/payments/{Uri.EscapeDataString(providerPaymentId)}/refund", body, ct);
        return MapRefund(json, providerPaymentId);
    }

    public async Task<IReadOnlyList<GatewayRefundResult>> ListRefundsAsync(GatewayCredentials credentials, string providerPaymentId, CancellationToken ct)
    {
        var json = await SendAsync(credentials, HttpMethod.Get, $"/v1/payments/{Uri.EscapeDataString(providerPaymentId)}/refunds?count=100", null, ct);
        var result = new List<GatewayRefundResult>();
        if (json.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray()) result.Add(MapRefund(item, providerPaymentId));
        }
        return result;
    }

    // ---------------------------------------------------------------- webhooks

    public bool VerifyWebhookSignature(string webhookSecret, ReadOnlySpan<byte> rawBody, string? signature)
    {
        if (string.IsNullOrWhiteSpace(webhookSecret) || string.IsNullOrWhiteSpace(signature)) return false;
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(webhookSecret), rawBody));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature.Trim().ToLowerInvariant()));
    }

    public GatewayEvent ParseEvent(ReadOnlySpan<byte> rawBody, string? eventId)
    {
        using var doc = JsonDocument.Parse(rawBody.ToArray());
        var root = doc.RootElement;
        var type = Str(root, "event") ?? "unknown";
        var payload = root.TryGetProperty("payload", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;

        GatewayPaymentInfo? payment = null;
        if (Entity(payload, "payment") is { } paymentEntity) payment = MapPayment(paymentEntity);
        var qrId = Entity(payload, "qr_code") is { } qr ? Str(qr, "id") : null;
        var linkId = Entity(payload, "payment_link") is { } link ? Str(link, "id") : null;
        GatewayRefundResult? refund = null;
        if (Entity(payload, "refund") is { } refundEntity) refund = MapRefund(refundEntity, Str(refundEntity, "payment_id") ?? "");

        var kind = type switch
        {
            "qr_code.credited" => GatewayEventKind.QrCredited,
            "payment_link.paid" => GatewayEventKind.LinkPaid,
            "payment_link.cancelled" or "payment_link.expired" => GatewayEventKind.LinkEnded,
            "qr_code.closed" => GatewayEventKind.QrClosed,
            "payment.captured" => GatewayEventKind.PaymentCaptured,
            "payment.failed" => GatewayEventKind.PaymentFailed,
            "refund.created" or "refund.processed" or "refund.failed" or "refund.speed_changed" => GatewayEventKind.RefundUpdated,
            _ => GatewayEventKind.Other,
        };
        var entityId = kind switch
        {
            GatewayEventKind.QrCredited or GatewayEventKind.QrClosed => qrId ?? payment?.ProviderPaymentId,
            GatewayEventKind.LinkPaid or GatewayEventKind.LinkEnded => linkId ?? payment?.ProviderPaymentId,
            GatewayEventKind.RefundUpdated => refund?.ProviderRefundId,
            _ => payment?.ProviderPaymentId,
        };
        return new GatewayEvent(eventId ?? "", type, kind, entityId, payment, qrId, linkId, refund);
    }

    // ---------------------------------------------------------------- mapping

    private static GatewayPaymentInfo MapPayment(JsonElement e)
    {
        var id = Str(e, "id") ?? throw Malformed("payment");
        var status = (Str(e, "status") ?? "").ToLowerInvariant() switch
        {
            "captured" => GatewayPaymentStatus.Captured,
            "failed" => GatewayPaymentStatus.Failed,
            "refunded" => GatewayPaymentStatus.Refunded,
            _ => GatewayPaymentStatus.Pending, // created, authorized
        };
        var methodName = (Str(e, "method") ?? "").ToLowerInvariant();
        PaymentMethod? method = methodName switch
        {
            "upi" => PaymentMethod.Upi,
            "card" => PaymentMethod.Card,
            "netbanking" or "bank_transfer" => PaymentMethod.BankTransfer, // PG-D36
            _ => null,
        };

        string? utr = null;
        if (e.TryGetProperty("acquirer_data", out var acquirer) && acquirer.ValueKind == JsonValueKind.Object)
        {
            utr = method switch
            {
                PaymentMethod.Upi => Str(acquirer, "rrn") ?? Str(acquirer, "upi_transaction_id"),
                PaymentMethod.BankTransfer => Str(acquirer, "bank_transaction_id") ?? Str(acquirer, "rrn"),
                _ => null,
            };
        }

        CardNetwork? network = null;
        string? last4 = null;
        if (method == PaymentMethod.Card && e.TryGetProperty("card", out var card) && card.ValueKind == JsonValueKind.Object)
        {
            network = Str(card, "network")?.ToLowerInvariant() switch
            {
                "visa" => CardNetwork.Visa,
                "mastercard" => CardNetwork.Mastercard,
                "rupay" => CardNetwork.RuPay,
                "american express" or "amex" => CardNetwork.Amex,
                "diners club" or "diners" => CardNetwork.Diners,
                null or "" => null,
                _ => CardNetwork.Other,
            };
            last4 = Str(card, "last4");
        }

        var paidAt = e.TryGetProperty("created_at", out var created) && created.ValueKind == JsonValueKind.Number && created.TryGetInt64(out var unix)
            ? DateTimeOffset.FromUnixTimeSeconds(unix)
            : DateTimeOffset.UtcNow;
        string? reference = null;
        if (e.TryGetProperty("notes", out var notes) && notes.ValueKind == JsonValueKind.Object) reference = Str(notes, ReferenceNote);

        var paise = e.TryGetProperty("amount", out var amount) && amount.ValueKind == JsonValueKind.Number ? amount.GetInt64() : throw Malformed("payment");
        return new GatewayPaymentInfo(id, status, FromPaise(paise), method, utr?.Trim(), network, last4, paidAt, reference);
    }

    private static GatewayRefundResult MapRefund(JsonElement e, string fallbackPaymentId)
    {
        var state = (Str(e, "status") ?? "").ToLowerInvariant() switch
        {
            "processed" => GatewayRefundState.Processed,
            "failed" => GatewayRefundState.Failed,
            _ => GatewayRefundState.Pending,
        };
        var paise = e.TryGetProperty("amount", out var amount) && amount.ValueKind == JsonValueKind.Number ? amount.GetInt64() : throw Malformed("refund");
        return new GatewayRefundResult(
            Str(e, "id") ?? throw Malformed("refund"), Str(e, "payment_id") ?? fallbackPaymentId, FromPaise(paise), state, Str(e, "receipt"),
            state == GatewayRefundState.Failed ? "refund_failed" : null);
    }

    // ---------------------------------------------------------------- http

    private async Task<JsonElement> SendAsync(GatewayCredentials credentials, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var attempts = method == HttpMethod.Get ? 1 + GetRetries : 1; // POSTs are never retried: the outcome of a timed-out POST is reconciled by the caller
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await SendOnceAsync(credentials, method, path, body, ct);
            }
            catch (GatewayException ex) when (attempt < attempts && ex.Kind is GatewayErrorKind.Unreachable or GatewayErrorKind.Timeout && !ct.IsCancellationRequested)
            {
                var delay = RetryBaseDelay * attempt + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 250) * (RetryBaseDelay == TimeSpan.Zero ? 0 : 1));
                if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
            }
        }
    }

    private async Task<JsonElement> SendOnceAsync(GatewayCredentials credentials, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credentials.KeyId}:{credentials.KeySecret}")));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
            var text = await response.Content.ReadAsStringAsync(timeout.Token);
            if (response.IsSuccessStatusCode)
            {
                try
                {
                    using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
                    return doc.RootElement.Clone();
                }
                catch (JsonException)
                {
                    throw new GatewayException(GatewayErrorKind.Unreachable, null, "The payment gateway sent an unreadable answer.");
                }
            }
            throw MapError(credentials, response.StatusCode, text);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new GatewayException(GatewayErrorKind.Timeout, null, "The payment gateway did not answer in time.");
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("Razorpay request {Method} {Path} failed to connect: {Reason}", method, PathOnly(path), ex.HttpRequestError);
            throw new GatewayException(GatewayErrorKind.Unreachable, null, "The payment gateway could not be reached.");
        }
    }

    private GatewayException MapError(GatewayCredentials credentials, HttpStatusCode status, string text)
    {
        string? code = null, description = null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                code = Str(error, "code");
                description = Str(error, "description");
            }
        }
        catch (JsonException)
        {
            // not JSON (proxy page, gateway outage): fall through to the generic text
        }
        var message = Scrub(credentials, Truncate(description ?? $"The payment gateway answered {(int)status}.", 200));
        var kind = (int)status switch
        {
            401 or 403 => GatewayErrorKind.Auth,
            429 or >= 500 => GatewayErrorKind.Unreachable,
            _ => GatewayErrorKind.Rejected,
        };
        if (kind == GatewayErrorKind.Auth) message = "The gateway rejected the key id or key secret.";
        logger.LogWarning("Razorpay answered {Status} ({Code})", (int)status, code);
        return new GatewayException(kind, code, message);
    }

    // ---------------------------------------------------------------- helpers

    private static bool IsAlreadyClosed(GatewayException ex) =>
        ex.Message.Contains("already", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("closed", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("cancelled", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("expired", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("paid", StringComparison.OrdinalIgnoreCase);

    private static string Scrub(GatewayCredentials c, string text)
    {
        foreach (var secret in new[] { c.KeyId, c.KeySecret, c.WebhookSecret })
        {
            if (!string.IsNullOrEmpty(secret)) text = text.Replace(secret, "***", StringComparison.Ordinal);
        }
        return text;
    }

    private static string PathOnly(string path) => path.Split('?')[0];

    private static bool IsPhone(string phone) => phone.Length is >= 10 and <= 15 && phone.All(c => char.IsDigit(c) || c == '+');

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static GatewayException Malformed(string what) =>
        new(GatewayErrorKind.Unreachable, null, $"The payment gateway sent an incomplete {what}.");

    /// <summary>Rupees to paise, exactly: a value with a third decimal is refused, never rounded.</summary>
    internal static long ToPaise(decimal rupees)
    {
        var paise = rupees * 100m;
        if (paise != decimal.Truncate(paise) || paise <= 0)
        {
            throw new GatewayException(GatewayErrorKind.Rejected, null, "The amount must be positive with at most 2 decimal places.");
        }
        return (long)paise;
    }

    internal static decimal FromPaise(long paise) => paise / 100m;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static JsonElement? Entity(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var holder) && holder.ValueKind == JsonValueKind.Object
        && holder.TryGetProperty("entity", out var entity) && entity.ValueKind == JsonValueKind.Object
            ? entity
            : null;
}
