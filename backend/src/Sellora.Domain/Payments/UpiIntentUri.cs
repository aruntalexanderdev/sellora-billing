using System.Globalization;

namespace Sellora.Domain.Payments;

/// <summary>Builds the UPI intent link a QR encodes (UPI-D1): <c>upi://pay?pa=..&amp;pn=..&amp;am=..&amp;cu=INR&amp;tr=..&amp;tn=..</c>.
/// Built server-side so web and any future client render the same QR.</summary>
public static class UpiIntentUri
{
    public static string Build(string payeeVpa, string payeeName, decimal amount, string invoiceNo)
    {
        // The '@' of a VPA stays readable (the form UPI apps document); every other value is URL-encoded.
        var pa = Uri.EscapeDataString(payeeVpa).Replace("%40", "@", StringComparison.Ordinal);
        var invoice = Uri.EscapeDataString(invoiceNo);
        return $"upi://pay?pa={pa}&pn={Uri.EscapeDataString(payeeName)}&am={amount.ToString("F2", CultureInfo.InvariantCulture)}&cu=INR&tr={invoice}&tn={invoice}";
    }
}
