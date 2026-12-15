using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Sellora.Tests.Payments;

/// <summary>Razorpay webhook bodies as the gateway sends them (the shapes the adapter maps), and their signature.</summary>
public static class RazorpayPayloads
{
    private static string Payment(string id, long paise, string method, string? utr, string? note = null, string? cardLast4 = null)
    {
        var notes = note is null ? "[]" : "{\"sellora_ref\":\"" + note + "\"}";
        var card = cardLast4 is null ? "" : "\"card\":{\"network\":\"Visa\",\"last4\":\"" + cardLast4 + "\"},";
        var acquirer = utr is null ? "{}" : "{\"rrn\":\"" + utr + "\"}";
        return "{\"id\":\"" + id + "\",\"entity\":\"payment\",\"amount\":" + paise + ",\"currency\":\"INR\",\"status\":\"captured\",\"method\":\"" + method
            + "\",\"captured\":true,\"notes\":" + notes + "," + card + "\"acquirer_data\":" + acquirer + ",\"created_at\":1798000000}";
    }

    private static string Event(string name, string payload) => "{\"entity\":\"event\",\"event\":\"" + name + "\",\"payload\":" + payload + "}";

    public static string QrCredited(string qrId, string paymentId, decimal rupees, string? utr = "412345678901") =>
        Event("qr_code.credited", "{\"qr_code\":{\"entity\":{\"id\":\"" + qrId + "\",\"status\":\"active\"}},\"payment\":{\"entity\":" + Payment(paymentId, Paise(rupees), "upi", utr) + "}}");

    public static string LinkPaid(string linkId, string paymentId, decimal rupees, string method = "card", string? last4 = "4242") =>
        Event("payment_link.paid", "{\"payment_link\":{\"entity\":{\"id\":\"" + linkId + "\",\"status\":\"paid\"}},\"payment\":{\"entity\":"
            + Payment(paymentId, Paise(rupees), method, null, null, method == "card" ? last4 : null) + "}}");

    public static string PaymentCaptured(string paymentId, decimal rupees, string reference) =>
        Event("payment.captured", "{\"payment\":{\"entity\":" + Payment(paymentId, Paise(rupees), "upi", "412345678901", reference) + "}}");

    public static string RefundEvent(string eventName, string refundId, string paymentId, decimal rupees, string status, string? receipt = null) =>
        Event(eventName, "{\"refund\":{\"entity\":{\"id\":\"" + refundId + "\",\"payment_id\":\"" + paymentId + "\",\"amount\":" + Paise(rupees) + ",\"status\":\"" + status
            + "\",\"receipt\":" + (receipt is null ? "null" : "\"" + receipt + "\"") + "}}}");

    public static long Paise(decimal rupees) => (long)(rupees * 100m);

    public static string Sign(string secret, string body) => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)));

    public static string Money(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);
}
