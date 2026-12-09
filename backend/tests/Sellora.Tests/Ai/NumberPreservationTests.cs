using Sellora.Infrastructure.Ai;

namespace Sellora.Tests.Ai;

public class NumberPreservationTests
{
    [Theory]
    [InlineData("pay 500 now", "Please pay 500 now")]
    [InlineData("", "")]
    [InlineData("no digits here", "none here either")]
    [InlineData("qty 12 and 7", "7 and 12 qty")]            // order does not matter (multiset)
    [InlineData("12.50", "12.50")]
    public void Matches_SameNumbers_IsTrue(string input, string output) => Assert.True(NumberPreservation.Matches(input, output));

    [Theory]
    [InlineData("pay 500", "pay 5000")]
    [InlineData("pay 500", "pay 50")]
    [InlineData("pay 500", "pay five hundred")]
    [InlineData("pay 500", "pay")]
    [InlineData("pay", "pay 500")]
    [InlineData("12.50", "12.5")]
    [InlineData("12.50", "1250")]
    public void Matches_DifferentNumbers_IsFalse(string input, string output) => Assert.False(NumberPreservation.Matches(input, output));

    [Fact]
    public void Matches_MultisetDifference_DuplicateCountMatters()
    {
        Assert.False(NumberPreservation.Matches("5 and 5", "5"));
        Assert.False(NumberPreservation.Matches("5", "5 and 5"));
        Assert.False(NumberPreservation.Matches("5 and 5 and 7", "5 and 7 and 7"));   // same set and same total count, different multiset
        Assert.True(NumberPreservation.Matches("5 and 5 and 7", "7, 5, 5"));
    }

    [Theory]
    [InlineData("൧൨൩", "123")]                // Malayalam digits 1 2 3
    [InlineData("വില ൫൦൦ രൂപ", "price 500 rupees")]
    [InlineData("٣٤", "34")]                   // Arabic-Indic
    [InlineData("۷۸", "78")]                   // Extended Arabic-Indic
    [InlineData("１２", "12")]                  // fullwidth
    public void Matches_NonAsciiDigits_AreTreatedAsTheirAsciiValue(string input, string output) => Assert.True(NumberPreservation.Matches(input, output));

    [Fact]
    public void Matches_MalayalamDigitsChangedInOutput_IsFalse() => Assert.False(NumberPreservation.Matches("വില ൫൦൦ രൂപ", "price 5000 rupees"));

    [Theory]
    [InlineData("1,00,000", "100000")]         // Indian grouping
    [InlineData("1,00,000", "100,000")]        // Indian vs Western grouping of the same amount
    [InlineData("12,34,567", "1,234,567")]
    [InlineData("1,23,45,678.50", "12,345,678.50")]
    [InlineData("1,000", "1000")]
    [InlineData("10,000", "10000")]
    public void Matches_ThousandsSeparators_AreNormalised(string input, string output) => Assert.True(NumberPreservation.Matches(input, output));

    [Theory]
    [InlineData("1,00,000", "10,000")]
    [InlineData("1,00,000", "1,000,000")]
    public void Matches_DifferentAmountsWithSeparators_IsFalse(string input, string output) => Assert.False(NumberPreservation.Matches(input, output));

    [Fact]
    public void Tokens_IndianGrouping_IsOneToken()
    {
        var tokens = NumberPreservation.Tokens("Total 1,00,000 paid");

        Assert.Equal(new Dictionary<string, int> { ["100000"] = 1 }, tokens);
    }

    [Fact]
    public void Tokens_ListOfSmallNumbersWithCommas_AreNotMergedIntoOneAmount()
    {
        // "1,5" is not a thousands group (needs 2-3 digits per group), so it stays one token as written; the point is that the output must match it.
        Assert.True(NumberPreservation.Matches("sizes 1,5 and 2,5", "sizes 1,5 and 2,5"));
        Assert.False(NumberPreservation.Matches("sizes 1,5 and 2,5", "sizes 15 and 25"));
    }

    [Theory]
    [InlineData("Invoice INV-2026-000123 dated 09/12/2026", "Invoice INV-2026-000123, dated 09/12/2026")]
    [InlineData("PO-0042 on 2026-12-09", "Purchase order PO-0042 on 2026-12-09")]
    [InlineData("GRN 17/12/2026", "GRN 17/12/2026")]
    public void Matches_DatesAndDocumentNumbers_Preserved(string input, string output) => Assert.True(NumberPreservation.Matches(input, output));

    [Fact]
    public void Matches_ChangedDocumentNumber_IsFalse() => Assert.False(NumberPreservation.Matches("Invoice INV-2026-000123", "Invoice INV-2026-000124"));

    [Fact]
    public void Matches_DocumentNumberLeadingZerosDropped_IsFalse() => Assert.False(NumberPreservation.Matches("PO-0042", "PO-42"));

    [Fact]
    public void Matches_ChangedDate_IsFalse() => Assert.False(NumberPreservation.Matches("dated 09/12/2026", "dated 09/12/2025"));

    [Fact]
    public void ToAsciiDigits_MixedText_OnlyDigitsAreMapped() => Assert.Equal("a1b2c3 ക", NumberPreservation.ToAsciiDigits("a൧b٢c３ ക"));

    [Fact]
    public void Matches_EmptyAndWhitespace_MatchEachOther() => Assert.True(NumberPreservation.Matches("   ", ""));

    // Documented current behaviour: "10,20" is read as one grouped number (1020, Indian grouping), "10, 20" as the two numbers 10 and 20, so a model
    // that adds or drops the space after a comma produces a FALSE warning. That is acceptable (warning only, never auto-corrected); it must never throw.
    [Theory]
    [InlineData("10,20", "10, 20")]
    [InlineData("10, 20", "10,20")]
    public void Matches_CommaSeparatedNumbersWithAndWithoutSpace_DoesNotThrow_AndFalselyWarns(string input, string output)
    {
        Assert.Null(Record.Exception(() => NumberPreservation.Matches(input, output)));
        Assert.False(NumberPreservation.Matches(input, output));
    }

    [Fact]
    public void Matches_CommaSeparatedNumbersWithTheSameSpacing_IsTrue()
    {
        Assert.True(NumberPreservation.Matches("10,20", "10,20"));
        Assert.True(NumberPreservation.Matches("10, 20", "10, 20"));
    }
}
