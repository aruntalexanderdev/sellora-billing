using Sellora.Infrastructure.Services.Printing.Pdf;

namespace Sellora.Tests.Printing;

public class PdfFontsTests
{
    [Fact]
    public void AllBundledFonts_AreEmbeddedAndRegistered()
    {
        PdfFonts.EnsureConfigured();

        Assert.True(PdfFonts.FontsRegistered, "Noto Sans / Noto Sans Malayalam must be embedded in Sellora.Infrastructure (PD-D18).");
    }

    [Fact]
    public void FontLicence_CarriesTheFullOflText()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "licenses", "FONTS-LICENSE.txt");

        Assert.True(File.Exists(path), $"OFL licence must be copied to the build output: {path}");
        var text = File.ReadAllText(path);
        Assert.Contains("SIL OPEN FONT LICENSE Version 1.1", text);
        Assert.Contains("TERMINATION", text);
    }
}
