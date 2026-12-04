using QRCoder;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using Sellora.Domain.Payments;
using Sellora.Domain.Printing;

namespace Sellora.Infrastructure.Services.Printing.Pdf;

/// <summary>Renders the print model to a PDF with QuestPDF: thermal roll for T80/T112, paged sheet for A4/A5. Nothing is recomputed; the same <see cref="PrintDocumentDto"/> feeds browser print.</summary>
public sealed class PrintPdfRenderer : IPrintPdfRenderer
{
    public byte[] Render(PrintDocumentDto document, byte[]? logo)
    {
        PdfFonts.EnsureConfigured();
        var qr = document.Upi is { } upi ? Qr(UpiIntentUri.Build(upi.Vpa, upi.PayeeName, upi.Amount, document.Meta.Number)) : null;
        var data = new PdfData(document, Verified(logo), qr);
        var pdf = document.Format switch
        {
            PrintFormat.T80 => new ThermalTemplate(data, 80).Create(),
            PrintFormat.T112 => new ThermalTemplate(data, 112).Create(),
            PrintFormat.A4 or PrintFormat.A5 => new InvoiceA4A5Template(data).Create(),
            _ => throw new InvalidOperationException($"No PDF template for {document.Format}."),
        };
        return pdf.GeneratePdf();
    }

    private static byte[] Qr(string payload)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(8);
    }

    // A logo that cannot be decoded must not fail the document (AC15): PNG/JPEG magic bytes only; QuestPDF decodes the rest.
    private static byte[]? Verified(byte[]? logo) =>
        logo is { Length: > 4 } && ((logo[0] == 0x89 && logo[1] == 0x50) || (logo[0] == 0xFF && logo[1] == 0xD8)) ? logo : null;
}

internal sealed record PdfData(PrintDocumentDto Doc, byte[]? Logo, byte[]? Qr)
{
    /// <summary>Money at the document currency's decimals (PD-D39) with Indian digit grouping (12,34,567.50); independent of the host culture.</summary>
    public string Money(decimal v)
    {
        var decimals = Math.Clamp(Doc.Currency.Decimals, 0, 6);
        var text = Math.Abs(v).ToString("F" + decimals, System.Globalization.CultureInfo.InvariantCulture);
        var dot = text.IndexOf('.');
        var whole = dot < 0 ? text : text[..dot];
        var grouped = whole.Length <= 3 ? whole : IndianGroups(whole[..^3]) + "," + whole[^3..];
        return (v < 0 ? "-" : "") + grouped + (dot < 0 ? "" : text[dot..]);
    }

    /// <summary>"Type: number (dd-MM-yyyy)"; the date part is omitted when null (same as the browser templates).</summary>
    public static string ReferenceLine(PrintReferenceDto r) => $"{r.Type}: {r.Number}{(r.Date is { } date ? $" ({date:dd-MM-yyyy})" : "")}";

    /// <summary>"Exchange rate: 1 USD = 83.10 INR" when the document currency differs from base, else null: at least 2 and at most 6 decimals.</summary>
    public string? ExchangeRateLine()
    {
        var c = Doc.Currency;
        if (string.Equals(c.Code, c.BaseCode, StringComparison.Ordinal)) return null;
        var rate = c.Rate.ToString("0.00####", System.Globalization.CultureInfo.InvariantCulture);
        return $"Exchange rate: 1 {c.Code} = {rate} {c.BaseCode}";
    }

    /// <summary>Paid and Due rows are hidden when both are zero.</summary>
    public bool ShowPaidDue => Doc.Totals.Paid != 0 || Doc.Totals.Due != 0;

    private static string IndianGroups(string digits)
    {
        var parts = new List<string>();
        for (var end = digits.Length; end > 0; end -= 2) parts.Insert(0, digits[Math.Max(0, end - 2)..end]);
        return string.Join(",", parts);
    }

    public string Qty(decimal v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    public string Symbol => string.IsNullOrWhiteSpace(Doc.Currency.Symbol) ? Doc.Currency.Code : Doc.Currency.Symbol;

    public static string AddressText(IEnumerable<string> lines) => string.Join(", ", lines);
}
