using QuestPDF.Fluent;
using Sellora.Domain.Printing;

namespace Sellora.Infrastructure.Services.Printing.Pdf;

/// <summary>Renders a <see cref="ReportPrintDto"/> to PDF (A4 portrait or landscape). Nothing is recomputed: the browser print page shows the same model.</summary>
public sealed class ReportPdfRenderer : IReportPdfRenderer
{
    public byte[] Render(ReportPrintDto report, byte[]? logo)
    {
        PdfFonts.EnsureConfigured();
        return new ReportTemplate(report, Verified(logo)).Create().GeneratePdf();
    }

    // A logo that cannot be decoded must not fail the report: PNG/JPEG magic bytes only.
    private static byte[]? Verified(byte[]? logo) =>
        logo is { Length: > 4 } && ((logo[0] == 0x89 && logo[1] == 0x50) || (logo[0] == 0xFF && logo[1] == 0xD8)) ? logo : null;
}
