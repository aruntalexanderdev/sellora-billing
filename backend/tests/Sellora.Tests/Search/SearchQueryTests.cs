using System.Text;
using Sellora.Api.Search;

namespace Sellora.Tests.Search;

/// <summary>Global search term normalisation and LIKE escaping (GS contract "Normalisation", AC20, BR16 edge cases).</summary>
public class SearchQueryTests
{
    [Theory]
    [InlineData("  INV-001  ", "INV-001")]
    [InlineData("rice   basmati\t\n25", "rice basmati 25")]
    [InlineData("a\u0000b", "a b")]
    [InlineData("\u00A0 x \u2003 y ", "x y")]
    public void Normalize_TrimsAndCollapsesWhitespaceAndControls(string raw, string expected) =>
        Assert.Equal(expected, SearchQuery.Normalize(raw));

    [Fact]
    public void Normalize_ComposesToNfc()
    {
        var decomposed = "Cafe\u0301"; // e + combining acute
        var result = SearchQuery.Normalize(decomposed);

        Assert.Equal("Caf\u00E9", result);
        Assert.True(result.IsNormalized(NormalizationForm.FormC));
    }

    [Fact]
    public void Normalize_CapsAtOneHundred_ButTryCreateRejectsLongerTerms()
    {
        var long101 = new string('a', 101);

        Assert.Equal(100, SearchQuery.Normalize(long101).Length);
        Assert.False(SearchQuery.TryCreate(long101, out var none, out var error));
        Assert.Null(none);
        Assert.Contains("100", error);
        Assert.True(SearchQuery.TryCreate(new string('a', 100), out var ok, out _));
        Assert.Equal(100, ok!.Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t ")]
    public void TryCreate_RejectsEmptyInput(string? raw)
    {
        Assert.False(SearchQuery.TryCreate(raw, out var query, out var error));
        Assert.Null(query);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData("100%", "100\\%")]
    [InlineData("a_b", "a\\_b")]
    [InlineData("c:\\x", "c:\\\\x")]
    [InlineData("%_\\", "\\%\\_\\\\")]
    [InlineData("plain", "plain")]
    public void EscapeLike_MakesWildcardsLiteral(string raw, string escaped) => Assert.Equal(escaped, SearchQuery.EscapeLike(raw));

    [Fact]
    public void Patterns_AreBuiltFromTheEscapedText()
    {
        var q = SearchQuery.Create("50%_off");

        Assert.Equal("50\\%\\_off", q.ExactPattern);
        Assert.Equal("50\\%\\_off%", q.PrefixPattern);
        Assert.Equal("%50\\%\\_off%", q.ContainsPattern);
        Assert.Equal("\\", SearchQuery.EscapeChar);
    }

    [Fact]
    public void WildcardOnlyTerms_AreKeptAsLiteralText()
    {
        Assert.True(SearchQuery.TryCreate("%%", out var q, out _));
        Assert.Equal("\\%\\%", q!.ExactPattern);
    }

    [Fact]
    public void ToString_NeverContainsTheTerm() => Assert.DoesNotContain("secret", SearchQuery.Create("secret").ToString());

    [Fact]
    public void Malayalam_IsKeptAndComposed()
    {
        const string name = "അരി"; // Malayalam "rice"
        Assert.Equal(name, SearchQuery.Normalize("  " + name + " "));
    }
}
