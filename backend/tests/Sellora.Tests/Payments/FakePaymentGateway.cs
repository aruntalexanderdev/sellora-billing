using Microsoft.Extensions.Logging.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Payments;

namespace Sellora.Tests.Payments;

/// <summary>In-memory gateway for the service tests: no HTTP. Signature check and event parsing delegate to the real Razorpay adapter, so webhook fixtures are real Razorpay payloads.</summary>
public sealed class FakePaymentGateway : IPaymentGateway
{
    public sealed class FakeQr { public bool Closed; public decimal Amount; public List<GatewayPaymentInfo> Payments { get; } = []; }

    public sealed class FakeLink { public GatewayLinkStatus Status = GatewayLinkStatus.Open; public decimal Amount; public string Reference = ""; public List<GatewayPaymentInfo> Payments { get; } = []; }

    private sealed class NoHttp : IHttpClientFactory { public HttpClient CreateClient(string name) => throw new InvalidOperationException("The fake gateway makes no HTTP calls."); }

    private readonly RazorpayGateway real = new(new NoHttp(), NullLogger<RazorpayGateway>.Instance);
    private int sequence;

    public PaymentProvider Provider => PaymentProvider.Razorpay;

    public List<string> Calls { get; } = [];
    public Dictionary<string, FakeQr> Qrs { get; } = [];
    public Dictionary<string, FakeLink> Links { get; } = [];
    public Dictionary<string, List<GatewayRefundResult>> Refunds { get; } = [];
    public Dictionary<string, GatewayPaymentInfo> Payments { get; } = [];

    /// <summary>When set, every call (except signature / parse) throws this kind of failure.</summary>
    public GatewayErrorKind? Failure { get; set; }
    public GatewayErrorKind? CloseFailure { get; set; }
    public GatewayErrorKind? RefundFailure { get; set; }
    public GatewayErrorKind? ListRefundsFailure { get; set; }
    /// <summary>The refund is stored at the gateway but the answer is lost (timeout).</summary>
    public bool RefundAnswerLost { get; set; }
    public GatewayRefundState RefundState { get; set; } = GatewayRefundState.Processed;
    public bool TestOk { get; set; } = true;

    public int CallCount(string name) => Calls.Count(c => c == name);

    private void Check(string name, GatewayErrorKind? specific = null)
    {
        Calls.Add(name);
        var failure = specific ?? Failure;
        if (failure is { } kind) throw new GatewayException(kind, "fake", "The fake gateway failed.");
    }

    public GatewayLimits GetLimits() => real.GetLimits();

    public string? KeyIdPrefix(GatewayConnectionMode mode) => real.KeyIdPrefix(mode);

    public Task<GatewayTestResult> TestAsync(GatewayCredentials credentials, CancellationToken ct)
    {
        Calls.Add("Test");
        return Task.FromResult(new GatewayTestResult(TestOk, 12, TestOk ? null : "The gateway rejected the key id or key secret."));
    }

    public Task<GatewayQr> CreateUpiQrAsync(GatewayCredentials credentials, GatewayQrRequest request, CancellationToken ct)
    {
        Check("CreateQr");
        var id = $"qr_{++sequence:D4}";
        Qrs[id] = new FakeQr { Amount = request.Amount };
        return Task.FromResult(new GatewayQr(id, $"https://qr.example/{id}.png", null));
    }

    public Task<GatewayQrState> GetQrAsync(GatewayCredentials credentials, string providerQrId, CancellationToken ct)
    {
        Check("GetQr");
        var qr = Qrs[providerQrId];
        return Task.FromResult(new GatewayQrState(providerQrId, qr.Closed, qr.Payments.ToList()));
    }

    public Task CloseQrAsync(GatewayCredentials credentials, string providerQrId, CancellationToken ct)
    {
        Check("CloseQr", CloseFailure);
        Qrs[providerQrId].Closed = true;
        return Task.CompletedTask;
    }

    public Task<GatewayLink> CreateLinkAsync(GatewayCredentials credentials, GatewayLinkRequest request, CancellationToken ct)
    {
        Check("CreateLink");
        var id = $"plink_{++sequence:D4}";
        Links[id] = new FakeLink { Amount = request.Amount, Reference = request.Reference };
        return Task.FromResult(new GatewayLink(id, $"https://rzp.io/i/{id}"));
    }

    public Task<GatewayLinkState> GetLinkAsync(GatewayCredentials credentials, string providerLinkId, CancellationToken ct)
    {
        Check("GetLink");
        var link = Links[providerLinkId];
        return Task.FromResult(new GatewayLinkState(providerLinkId, link.Status, link.Payments.ToList()));
    }

    public Task<GatewayLink?> FindLinkByReferenceAsync(GatewayCredentials credentials, string reference, CancellationToken ct)
    {
        Check("FindLink");
        var found = Links.FirstOrDefault(l => l.Value.Reference == reference);
        return Task.FromResult<GatewayLink?>(found.Key is null ? null : new GatewayLink(found.Key, $"https://rzp.io/i/{found.Key}"));
    }

    public Task CancelLinkAsync(GatewayCredentials credentials, string providerLinkId, CancellationToken ct)
    {
        Check("CancelLink", CloseFailure);
        Links[providerLinkId].Status = GatewayLinkStatus.Cancelled;
        return Task.CompletedTask;
    }

    public Task<GatewayPaymentInfo> GetPaymentAsync(GatewayCredentials credentials, string providerPaymentId, CancellationToken ct)
    {
        Check("GetPayment");
        return Task.FromResult(Payments[providerPaymentId]);
    }

    public Task<GatewayRefundResult> CreateRefundAsync(GatewayCredentials credentials, string providerPaymentId, GatewayRefundRequest request, CancellationToken ct)
    {
        Calls.Add("CreateRefund");
        if (RefundFailure is { } kind) throw new GatewayException(kind, "BAD_REQUEST_ERROR", "The refund amount is more than the payment's refundable amount.");
        var result = new GatewayRefundResult($"rfnd_{++sequence:D4}", providerPaymentId, request.Amount, RefundState, request.Receipt);
        if (!Refunds.TryGetValue(providerPaymentId, out var list)) Refunds[providerPaymentId] = list = [];
        list.Add(result);
        if (RefundAnswerLost) throw new GatewayException(GatewayErrorKind.Timeout, null, "The payment gateway did not answer in time.");
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<GatewayRefundResult>> ListRefundsAsync(GatewayCredentials credentials, string providerPaymentId, CancellationToken ct)
    {
        Calls.Add("ListRefunds");
        if (ListRefundsFailure is { } kind) throw new GatewayException(kind, null, "The fake gateway failed.");
        return Task.FromResult<IReadOnlyList<GatewayRefundResult>>(Refunds.GetValueOrDefault(providerPaymentId)?.ToList() ?? []);
    }

    public bool VerifyWebhookSignature(string webhookSecret, ReadOnlySpan<byte> rawBody, string? signature) => real.VerifyWebhookSignature(webhookSecret, rawBody, signature);

    public GatewayEvent ParseEvent(ReadOnlySpan<byte> rawBody, string? eventId) => real.ParseEvent(rawBody, eventId);

    // ---------------------------------------------------------------- test helpers

    /// <summary>The customer pays the QR: the payment is recorded at the "gateway" and returned.</summary>
    public GatewayPaymentInfo PayQr(string qrId, decimal amount, string? utr = "412345678901", string? paymentId = null, DateTimeOffset? at = null, PaymentMethod method = PaymentMethod.Upi)
    {
        var payment = new GatewayPaymentInfo(paymentId ?? $"pay_{++sequence:D4}", GatewayPaymentStatus.Captured, amount, method, utr, null, null, at ?? DateTimeOffset.UtcNow);
        Qrs[qrId].Payments.Add(payment);
        Payments[payment.ProviderPaymentId] = payment;
        return payment;
    }

    public GatewayPaymentInfo PayLink(string linkId, decimal amount, PaymentMethod method = PaymentMethod.Card, string? utr = null)
    {
        var payment = new GatewayPaymentInfo($"pay_{++sequence:D4}", GatewayPaymentStatus.Captured, amount, method, utr, method == PaymentMethod.Card ? CardNetwork.Visa : null,
            method == PaymentMethod.Card ? "4242" : null, DateTimeOffset.UtcNow);
        var link = Links[linkId];
        link.Payments.Add(payment);
        link.Status = GatewayLinkStatus.Paid;
        Payments[payment.ProviderPaymentId] = payment;
        return payment;
    }
}
