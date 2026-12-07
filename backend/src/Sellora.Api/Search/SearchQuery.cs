using System.Globalization;
using System.Text;

namespace Sellora.Api.Search;

/// <summary>
/// A normalised global-search term: NFC, control characters and whitespace runs collapsed to one space, trimmed, capped at
/// <see cref="MaxLength"/>. The term is only ever used as a LIKE pattern through <see cref="EscapeLike"/> (<c>\</c>, <c>%</c>, <c>_</c> match
/// literally) with <see cref="EscapeChar"/> as the ESCAPE character (GS contract, AC20). Never logged (OQ8).
/// </summary>
public sealed class SearchQuery
{
    public const int MaxLength = 100;
    public const string EscapeChar = "\\";

    private SearchQuery(string text) => Text = text;

    public string Text { get; }

    public int Length => Text.Length;

    /// <summary><see cref="Text"/> with LIKE wildcards escaped.</summary>
    public string Escaped => EscapeLike(Text);

    /// <summary>The term in the distinct upper/lower/as-typed spellings: document numbers and SKUs are matched exactly through the unique (CompanyId, number) B-tree instead of a trigram ILIKE.</summary>
    public string[] ExactForms => [.. new[] { Text, Text.ToUpperInvariant(), Text.ToLowerInvariant() }.Distinct(StringComparer.Ordinal)];

    public string ExactPattern => Escaped;
    public string PrefixPattern => Escaped + "%";
    public string ContainsPattern => "%" + Escaped + "%";

    /// <summary>Trim, NFC, collapse whitespace, cap at <see cref="MaxLength"/>. Returns an empty string for null / blank input.</summary>
    public static string Normalize(string? raw)
    {
        var full = NormalizeUncapped(raw);
        return full.Length <= MaxLength ? full : full[..MaxLength].TrimEnd();
    }

    /// <summary>False with an <paramref name="error"/> message when the term is empty or longer than <see cref="MaxLength"/> after normalisation.</summary>
    public static bool TryCreate(string? raw, out SearchQuery? query, out string? error)
    {
        var full = NormalizeUncapped(raw);
        query = null;
        if (full.Length == 0) { error = "Enter a search term."; return false; }
        if (full.Length > MaxLength) { error = $"The search term must be at most {MaxLength} characters."; return false; }
        query = new SearchQuery(full);
        error = null;
        return true;
    }

    public static SearchQuery Create(string raw) =>
        TryCreate(raw, out var q, out var error) ? q! : throw new ArgumentException(error, nameof(raw));

    /// <summary>Escapes <c>\</c>, <c>%</c> and <c>_</c> with a backslash so the value matches literally under ESCAPE '\'.</summary>
    public static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private static string NormalizeUncapped(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string composed;
        try { composed = raw.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { composed = raw; } // invalid surrogates: keep as typed, the control/whitespace pass below still applies
        var sb = new StringBuilder(composed.Length);
        var pendingSpace = false;
        foreach (var ch in composed)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }
            if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    public override string ToString() => $"SearchQuery(length {Text.Length})"; // never the term
}
