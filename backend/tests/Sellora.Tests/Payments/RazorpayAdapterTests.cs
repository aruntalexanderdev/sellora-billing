using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Payments;

namespace Sellora.Tests.Payments;

/// <summary>The Razorpay adapter without the network: signature, payload mapping, request shape, retry rules, error mapping, and that no key or secret reaches a message or a log line.</summary>
public class RazorpayAdapterTests
{
    private static readonly GatewayCredentials Creds = new(GatewayWorld.KeyId, GatewayWorld.KeySecret, GatewayWorld.WebhookSecret, GatewayConnectionMode.Live);

    private sealed class StubHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string? Auth, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.Method, request.RequestUri!.PathAndQuery, request.Headers.Authorization?.ToString(), request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));
            return respond(request, Requests.Count);
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { BaseAddress = new Uri(RazorpayGateway.BaseAddress) };
    }

    private sealed class CapturingLogger : ILogger<RazorpayGateway>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + exception);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (RazorpayGateway Gateway, StubHandler Handler, CapturingLogger Log) Make(Func<HttpRequestMessage, int, HttpResponseMessage> respond)
    {
        var handler = new StubHandler(respond);
        var log = new CapturingLogger();
        return (new RazorpayGateway(new Factory(handler), log) { RetryBaseDelay = TimeSpan.Zero }, handler, log);
    }

    // ---------------------------------------------------------------- signature and events

    [Fact]
    public void Signature_IsHmacSha256OfTheRawBody_ComparedInFixedTime()
    {
        var (gateway, _, _) = Make((_, _) => Json(HttpStatusCode.OK, "{}"));
        var body = Encoding.UTF8.GetBytes("{\"event\":\"payment.captured\"}");
        var good = RazorpayPayloads.Sign("secret-123456", Encoding.UTF8.GetString(body));

        Assert.True(gateway.VerifyWebhookSignature("secret-123456", body, good));
        Assert.True(gateway.VerifyWebhookSignature("secret-123456", body, good.ToUpperInvariant()));
        Assert.False(gateway.VerifyWebhookSignature("another-secret", body, good));
        Assert.False(gateway.VerifyWebhookSignature("secret-123456", Encoding.UTF8.GetBytes("{\"event\":\"payment.captured\" }"), good)); // one byte changed
        Assert.False(gateway.VerifyWebhookSignature("secret-123456", body, null));
        Assert.False(gateway.VerifyWebhookSignature("secret-123456", body, ""));
        Assert.False(gateway.VerifyWebhookSignature("", body, good));
    }

    [Fact]
    public void ParseEvent_MapsAQrCredit_ToRupees_WithTheUtr()
    {
        var (gateway, _, _) = Make((_, _) => Json(HttpStatusCode.OK, "{}"));

        var e = gateway.ParseEvent(Encoding.UTF8.GetBytes(RazorpayPayloads.QrCredited("qr_1", "pay_1", 1365.50m)), "evt_1");

        Assert.Equal(GatewayEventKind.QrCredited, e.Kind);
        Assert.Equal("evt_1", e.EventId);
        Assert.Equal("qr_1", e.QrId);
        Assert.Equal("pay_1", e.Payment!.ProviderPaymentId);
        Assert.Equal(1365.50m, e.Payment.Amount);
        Assert.Equal(PaymentMethod.Upi, e.Payment.Method);
        Assert.Equal("412345678901", e.Payment.Utr);
        Assert.Equal(GatewayPaymentStatus.Captured, e.Payment.Status);
    }

    [Fact]
    public void ParseEvent_MapsACardLinkPayment_WithNetworkAndLast4_AndNoUtr()
    {
        var (gateway, _, _) = Make((_, _) => Json(HttpStatusCode.OK, "{}"));

        var e = gateway.ParseEvent(Encoding.UTF8.GetBytes(RazorpayPayloads.LinkPaid("plink_1", "pay_2", 400m)), "evt_2");

        Assert.Equal(GatewayEventKind.LinkPaid, e.Kind);
        Assert.Equal("plink_1", e.LinkId);
        Assert.Equal(PaymentMethod.Card, e.Payment!.Method);
        Assert.Equal(CardNetwork.Visa, e.Payment.CardNetwork);
        Assert.Equal("4242", e.Payment.CardLast4);
        Assert.Null(e.Payment.Utr);
    }

    [Fact]
    public void ParseEvent_MapsNetBankingToBankTransfer_AndUnknownMethodsToNull_PgD36()
    {
        var (gateway, _, _) = Make((_, _) => Json(HttpStatusCode.OK, "{}"));

        Assert.Equal(PaymentMethod.BankTransfer, gateway.ParseEvent(Encoding.UTF8.GetBytes(RazorpayPayloads.LinkPaid("plink_1", "pay_3", 100m, "netbanking")), "e").Payment!.Method);
        Assert.Null(gateway.ParseEvent(Encoding.UTF8.GetBytes(RazorpayPayloads.LinkPaid("plink_1", "pay_4", 100m, "wallet")), "e").Payment!.Method);
    }

    [Fact]
    public void ParseEvent_MapsRefundEvents_AndUnknownEventsToOther()
    {
        var (gateway, _, _) = Make((_, _) => Json(HttpStatusCode.OK, "{}"));

        var refund = gateway.ParseEvent(Encoding.UTF8.GetBytes(RazorpayPayloads.RefundEvent("refund.processed", "rfnd_1", "pay_1", 300m, "processed", "abc")), "e");
        Assert.Equal(GatewayEventKind.RefundUpdated, refund.Kind);
        Assert.Equal(GatewayRefundState.Processed, refund.Refund!.State);
        Assert.Equal(300m, refund.Refund.Amount);
        Assert.Equal("abc", refund.Refund.Receipt);
        Assert.Equal(GatewayRefundState.Failed, gateway.ParseEvent(Encoding.UTF8.GetBytes(RazorpayPayloads.RefundEvent("refund.failed", "rfnd_1", "pay_1", 300m, "failed")), "e").Refund!.State);
        Assert.Equal(GatewayEventKind.Other, gateway.ParseEvent(Encoding.UTF8.GetBytes("{\"event\":\"order.paid\",\"payload\":{}}"), "e").Kind);
    }

    // ---------------------------------------------------------------- requests

    [Fact]
    public async Task CreateQr_SendsBasicAuth_ThePaiseAmount_AndTheReference_WithoutRetrying()
    {
        var (gateway, handler, _) = Make((_, _) => Json(HttpStatusCode.OK, "{\"id\":\"qr_9\",\"image_url\":\"https://x/qr.png\",\"status\":\"active\"}"));

        var qr = await gateway.CreateUpiQrAsync(Creds, new GatewayQrRequest("attemptref", 1365.50m, "Invoice INV-1", DateTimeOffset.UtcNow.AddMinutes(17)), default);

        Assert.Equal("qr_9", qr.ProviderQrId);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/v1/payments/qr_codes", request.Path);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{GatewayWorld.KeyId}:{GatewayWorld.KeySecret}")), request.Auth);
        Assert.Contains("\"payment_amount\":136550", request.Body);
        Assert.Contains("\"fixed_amount\":true", request.Body);
        Assert.Contains("\"sellora_ref\":\"attemptref\"", request.Body);
    }

    [Fact]
    public async Task APost_IsNeverRetried_AGetIsRetriedTwice()
    {
        var (gateway, handler, _) = Make((_, _) => Json(HttpStatusCode.ServiceUnavailable, "{}"));

        var post = await Assert.ThrowsAsync<GatewayException>(() => gateway.CreateUpiQrAsync(Creds, new GatewayQrRequest("r", 10m, "d", DateTimeOffset.UtcNow.AddMinutes(17)), default));
        Assert.Equal(GatewayErrorKind.Unreachable, post.Kind);
        Assert.True(post.OutcomeUnknown);
        Assert.Single(handler.Requests);

        handler.Requests.Clear();
        var get = await Assert.ThrowsAsync<GatewayException>(() => gateway.GetPaymentAsync(Creds, "pay_1", default));
        Assert.Equal(GatewayErrorKind.Unreachable, get.Kind);
        Assert.Equal(3, handler.Requests.Count); // 1 + 2 retries
    }

    [Fact]
    public async Task AGet_ThatRecoversOnTheSecondTry_Succeeds()
    {
        var (gateway, handler, _) = Make((_, n) => n == 1
            ? Json(HttpStatusCode.BadGateway, "{}")
            : Json(HttpStatusCode.OK, "{\"id\":\"pay_1\",\"amount\":50000,\"status\":\"captured\",\"method\":\"upi\",\"created_at\":1798000000,\"acquirer_data\":{\"rrn\":\"123456789012\"}}"));

        var payment = await gateway.GetPaymentAsync(Creds, "pay_1", default);

        Assert.Equal(500m, payment.Amount);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task ErrorAnswers_AreMappedByKind_AndNoKeyOrSecretLeaksIntoTheMessageOrTheLog()
    {
        var (gateway, handler, log) = Make((req, _) => req.RequestUri!.PathAndQuery.Contains("qr_codes")
            ? Json(HttpStatusCode.BadRequest, $"{{\"error\":{{\"code\":\"BAD_REQUEST_ERROR\",\"description\":\"The key {GatewayWorld.KeySecret} with id {GatewayWorld.KeyId} is wrong\"}}}}")
            : Json(HttpStatusCode.Unauthorized, $"{{\"error\":{{\"code\":\"BAD_REQUEST_ERROR\",\"description\":\"Authentication failed for {GatewayWorld.KeySecret}\"}}}}"));

        var rejected = await Assert.ThrowsAsync<GatewayException>(() => gateway.CreateUpiQrAsync(Creds, new GatewayQrRequest("r", 10m, "d", DateTimeOffset.UtcNow.AddMinutes(17)), default));
        var auth = await Assert.ThrowsAsync<GatewayException>(() => gateway.GetPaymentAsync(Creds, "pay_1", default));
        var test = await gateway.TestAsync(Creds, default);

        Assert.Equal(GatewayErrorKind.Rejected, rejected.Kind);
        Assert.Equal("BAD_REQUEST_ERROR", rejected.ProviderCode);
        Assert.Equal(GatewayErrorKind.Auth, auth.Kind);
        Assert.False(test.Ok);
        var everything = string.Join('\n', new[] { rejected.Message, auth.Message, test.Error ?? "" }.Concat(log.Lines));
        Assert.DoesNotContain(GatewayWorld.KeySecret, everything);
        Assert.DoesNotContain(GatewayWorld.KeyId, everything);
        Assert.Equal(1, handler.Requests.Count(r => r.Method == HttpMethod.Post)); // the rejected POST was not repeated
    }

    [Theory]
    [InlineData("10.005")]
    [InlineData("0")]
    [InlineData("-5")]
    public async Task AnAmountWithAThirdDecimalOrNoValue_IsRefusedBeforeTheCall_NeverRounded(string value)
    {
        var (gateway, handler, _) = Make((_, _) => Json(HttpStatusCode.OK, "{}"));

        await Assert.ThrowsAsync<GatewayException>(() => gateway.CreateUpiQrAsync(Creds, new GatewayQrRequest("r", decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture), "d", DateTimeOffset.UtcNow.AddMinutes(17)), default));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Refund_SendsTheReceiptSoALostAnswerCanBeReconciled_AndTheListIsMapped()
    {
        var (gateway, handler, _) = Make((req, _) => req.Method == HttpMethod.Post
            ? Json(HttpStatusCode.OK, "{\"id\":\"rfnd_1\",\"payment_id\":\"pay_1\",\"amount\":30000,\"status\":\"processed\",\"receipt\":\"rcpt1\"}")
            : Json(HttpStatusCode.OK, "{\"items\":[{\"id\":\"rfnd_1\",\"payment_id\":\"pay_1\",\"amount\":30000,\"status\":\"pending\",\"receipt\":\"rcpt1\"}]}"));

        var refund = await gateway.CreateRefundAsync(Creds, "pay_1", new GatewayRefundRequest("rcpt1", 300m, "returned"), default);
        var list = await gateway.ListRefundsAsync(Creds, "pay_1", default);

        Assert.Equal(GatewayRefundState.Processed, refund.State);
        Assert.Contains("\"receipt\":\"rcpt1\"", handler.Requests[0].Body);
        Assert.Contains("\"amount\":30000", handler.Requests[0].Body);
        Assert.Equal("/v1/payments/pay_1/refund", handler.Requests[0].Path);
        Assert.Equal(GatewayRefundState.Pending, Assert.Single(list).State);
    }

    [Fact]
    public async Task CloseQr_OfAnAlreadyClosedQr_IsTheGoalReached_AndALinkIsCreatedWithItsReference()
    {
        var (gateway, handler, _) = Make((req, _) => req.RequestUri!.PathAndQuery.EndsWith("/close")
            ? Json(HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"BAD_REQUEST_ERROR\",\"description\":\"QR Code is already closed\"}}")
            : Json(HttpStatusCode.OK, "{\"id\":\"plink_1\",\"short_url\":\"https://rzp.io/i/abc\",\"status\":\"created\"}"));

        await gateway.CloseQrAsync(Creds, "qr_1", default);
        var link = await gateway.CreateLinkAsync(Creds, new GatewayLinkRequest("linkref", 400m, "Invoice", DateTimeOffset.UtcNow.AddDays(7), "Lakshmi", "9876543210", true, false, true), default);

        Assert.Equal("https://rzp.io/i/abc", link.ShortUrl);
        var body = handler.Requests[1].Body!;
        Assert.Contains("\"reference_id\":\"linkref\"", body);
        Assert.Contains("\"amount\":40000", body);
        Assert.Contains("\"card\":\"0\"", body); // PG-D25: card switched off for this company
    }
}
