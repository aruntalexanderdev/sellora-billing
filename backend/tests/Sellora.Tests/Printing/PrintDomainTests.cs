using Sellora.Domain.Printing;

namespace Sellora.Tests.Printing;

public class PrintDomainTests
{
    private static readonly CurrencyWords Inr = CurrencyWords.For("INR");

    [Fact]
    public void AmountInWords_IndianGrouping_LakhAndCrore()
    {
        // AC10
        Assert.Equal("Rupees One Crore Twenty-Three Lakh Forty-Five Thousand Six Hundred Seventy-Eight and Fifty Paise Only", AmountInWords.Convert(12345678.50m, Inr));
    }

    [Theory]
    [InlineData(0, "Rupees Zero Only")]
    [InlineData(1, "Rupees One Only")]
    [InlineData(100000, "Rupees One Lakh Only")]
    [InlineData(1000, "Rupees One Thousand Only")]
    [InlineData(110, "Rupees One Hundred Ten Only")]
    [InlineData(0.5, "Fifty Paise Only")]
    [InlineData(1365, "Rupees One Thousand Three Hundred Sixty-Five Only")]
    [InlineData(1000000000, "Rupees One Hundred Crore Only")]
    [InlineData(-5, "Minus Rupees Five Only")]
    public void AmountInWords_Cases(double amount, string expected) =>
        Assert.Equal(expected, AmountInWords.Convert((decimal)amount, Inr));

    [Fact]
    public void AmountInWords_FollowsTheDocumentCurrency() =>
        Assert.Equal("Dollars Twelve and Five Cents Only", AmountInWords.Convert(12.05m, CurrencyWords.For("usd")));

    [Theory]
    [InlineData("27ABCDE1234F1Z5", true)]
    [InlineData("29AAACS1234A1Z9", true)]
    [InlineData("27abcde1234f1z5", false)] // callers normalise first
    [InlineData("27ABCDE1234F1Z", false)]
    [InlineData("00ABCDE1234F1Z5", false)]
    [InlineData("27ABCDE1234F1X5", false)]
    [InlineData("27ABCDE12345F1Z5", false)]
    public void Gstin_Format(string value, bool valid) => Assert.Equal(valid, GstinFormat.IsValid(value));

    [Fact]
    public void Gstin_NormalizeAndValidate_TrimsUppercasesAndBlankIsNull()
    {
        Assert.Equal("27ABCDE1234F1Z5", GstinFormat.NormalizeAndValidate("  27abcde1234f1z5 "));
        Assert.Null(GstinFormat.NormalizeAndValidate("   "));
        var ex = Assert.Throws<Sellora.Domain.Abstractions.DomainValidationException>(() => GstinFormat.NormalizeAndValidate("123"));
        Assert.Equal("Gstin", ex.Field);
    }

    [Fact]
    public void Formats_SalesInvoiceAllowsThermalAndSheets_DefaultIsFirst()
    {
        Assert.Equal([PrintFormat.T80, PrintFormat.T112, PrintFormat.A4, PrintFormat.A5], PrintFormats.Allowed(PrintDocumentType.SalesInvoice));
        Assert.Equal(PrintFormat.T80, PrintFormats.SystemDefault(PrintDocumentType.SalesInvoice));
        Assert.False(PrintFormats.IsAllowed(PrintDocumentType.Purchase, PrintFormat.T80)); // PD-D9
        Assert.True(PrintFormats.TryParseSlug("sales-invoice", out var type));
        Assert.Equal(PrintDocumentType.SalesInvoice, type);
        Assert.False(PrintFormats.TryParseSlug("nope", out _));
    }

    [Fact]
    public void Defaults_CopyLabelsOnForInvoicesAndChallans()
    {
        Assert.True(PrintDefaults.CopyLabelsEnabled(PrintDocumentType.SalesInvoice));
        Assert.True(PrintDefaults.CopyLabelsEnabled(PrintDocumentType.Shipment));
        Assert.False(PrintDefaults.CopyLabelsEnabled(PrintDocumentType.Purchase));
    }
}
