using System.Text;
using System.Text.RegularExpressions;

namespace Sellora.Infrastructure.Ai;

/// <summary>
/// Checks that the digits of an AI suggestion match the input. Malayalam and Arabic-Indic digits are mapped to ASCII, number tokens are extracted,
/// Indian (1,00,000) and Western (100,000) grouping is normalised, and the two token multisets are compared. A mismatch only yields a warning: the
/// text is never auto-corrected.
/// </summary>
public static partial class NumberPreservation
{
    [GeneratedRegex(@"\d+(?:[.,]\d+)*")]
    private static partial Regex NumberToken();

    [GeneratedRegex(@"^\d{1,3}(?:,\d{2,3})+(?:\.\d+)?$")]
    private static partial Regex Grouped();

    public static bool Matches(string input, string output)
    {
        var a = Tokens(input);
        var b = Tokens(output);
        if (a.Count != b.Count) return false;
        foreach (var (token, count) in a)
            if (!b.TryGetValue(token, out var other) || other != count) return false;
        return true;
    }

    public static Dictionary<string, int> Tokens(string text)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Match m in NumberToken().Matches(ToAsciiDigits(text)))
        {
            var token = m.Value;
            if (Grouped().IsMatch(token)) token = token.Replace(",", "", StringComparison.Ordinal);
            map[token] = map.GetValueOrDefault(token) + 1;
        }
        return map;
    }

    public static string ToAsciiDigits(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch is >= '൦' and <= '൯') sb.Append((char)('0' + (ch - '൦')));        // Malayalam
            else if (ch is >= '٠' and <= '٩') sb.Append((char)('0' + (ch - '٠')));   // Arabic-Indic
            else if (ch is >= '۰' and <= '۹') sb.Append((char)('0' + (ch - '۰')));   // Extended Arabic-Indic
            else if (ch is >= '０' and <= '９') sb.Append((char)('0' + (ch - '０')));   // fullwidth
            else sb.Append(ch);
        }
        return sb.ToString();
    }
}
