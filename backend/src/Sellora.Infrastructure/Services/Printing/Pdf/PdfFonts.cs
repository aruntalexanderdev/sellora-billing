using System.Reflection;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Sellora.Infrastructure.Services.Printing.Pdf;

/// <summary>
/// One-time QuestPDF setup (PD-D2, PD-D18): Community licence, environment fonts off (so output does not depend on the host), and the bundled
/// Noto Sans + Noto Sans Malayalam (SIL OFL) registered from embedded resources. If a font resource is missing the setup keeps going and QuestPDF
/// falls back to its own default font (Latin only: Malayalam glyphs would then not render).
/// </summary>
public static class PdfFonts
{
    public const string Latin = "Noto Sans";
    public const string Malayalam = "Noto Sans Malayalam";

    private static readonly string[] Files = ["NotoSans-Regular.ttf", "NotoSans-Bold.ttf", "NotoSansMalayalam-Regular.ttf", "NotoSansMalayalam-Bold.ttf"];
    private static readonly object Gate = new();
    private static bool configured;

    /// <summary>True when every bundled font was found and registered.</summary>
    public static bool FontsRegistered { get; private set; }

    public static void EnsureConfigured()
    {
        if (configured) return;
        lock (Gate)
        {
            if (configured) return;
            QuestPDF.Settings.License = LicenseType.Community;
            QuestPDF.Settings.UseSystemFonts = false;

            var assembly = typeof(PdfFonts).Assembly;
            var registered = 0;
            foreach (var file in Files)
            {
                using var stream = assembly.GetManifestResourceStream("Fonts." + file);
                if (stream is null) continue; // TODO: font file not bundled; the PDF uses QuestPDF's default font (no Malayalam). See Printing/Pdf/Fonts/FONTS-LICENSE.txt for the source.
                FontManager.RegisterFontFromStream(stream);
                registered++;
            }
            FontsRegistered = registered == Files.Length;
            configured = true;
        }
    }
}

internal static class PdfStyles
{
    /// <summary>Noto Sans with Malayalam fallback; when the bundled fonts are missing the QuestPDF default is kept.</summary>
    public static QuestPDF.Infrastructure.TextStyle Base(QuestPDF.Infrastructure.TextStyle style, float size)
    {
        PdfFonts.EnsureConfigured();
        style = style.FontSize(size);
        return PdfFonts.FontsRegistered ? style.FontFamily(PdfFonts.Latin, PdfFonts.Malayalam) : style;
    }
}
