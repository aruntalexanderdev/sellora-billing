using System.Text.RegularExpressions;
using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Printing;

/// <summary>GSTIN shape check (PD-D28): 2-digit state code, 10-character PAN, entity number, "Z", check character. The checksum is not verified.</summary>
public static partial class GstinFormat
{
    [GeneratedRegex("^(0[1-9]|[1-3][0-9]|9[79])[A-Z]{5}[0-9]{4}[A-Z][1-9A-Z]Z[0-9A-Z]$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    /// <summary>Trimmed and upper-cased; blank becomes null.</summary>
    public static string? Normalize(string? value)
    {
        var t = value?.Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(t) ? null : t;
    }

    public static bool IsValid(string? normalized) => normalized is not null && Pattern().IsMatch(normalized);

    /// <summary>Normalises <paramref name="value"/> and throws a field error when it is present but malformed.</summary>
    public static string? NormalizeAndValidate(string? value, string field = "Gstin")
    {
        var n = Normalize(value);
        if (n is not null && !IsValid(n))
        {
            throw new DomainValidationException(field, "Enter a valid 15-character GSTIN (for example 27ABCDE1234F1Z5).");
        }
        return n;
    }
}
