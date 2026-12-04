using System.Text;

namespace Sellora.Domain.Printing;

/// <summary>Major and minor currency names used in the amount in words (BR9).</summary>
public sealed record CurrencyWords(string Major, string Minor)
{
    private static readonly Dictionary<string, CurrencyWords> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["INR"] = new("Rupees", "Paise"),
        ["USD"] = new("Dollars", "Cents"),
        ["EUR"] = new("Euros", "Cents"),
        ["GBP"] = new("Pounds", "Pence"),
        ["AED"] = new("Dirhams", "Fils"),
        ["SAR"] = new("Riyals", "Halalas"),
        ["QAR"] = new("Riyals", "Dirhams"),
        ["SGD"] = new("Dollars", "Cents"),
        ["AUD"] = new("Dollars", "Cents"),
        ["CAD"] = new("Dollars", "Cents"),
        ["LKR"] = new("Rupees", "Cents"),
        ["NPR"] = new("Rupees", "Paisa"),
        ["PKR"] = new("Rupees", "Paisa"),
    };

    /// <summary>Known names for the ISO code; otherwise the code itself with a neutral minor name.</summary>
    public static CurrencyWords For(string? code) =>
        code is not null && Known.TryGetValue(code.Trim(), out var w) ? w : new CurrencyWords(code?.Trim().ToUpperInvariant() ?? "", "Subunits");
}

/// <summary>Indian lakh/crore wording of a money amount, e.g. "Rupees One Crore Twenty-Three Lakh Forty-Five Thousand Six Hundred Seventy-Eight and Fifty Paise Only".</summary>
public static class AmountInWords
{
    private static readonly string[] Ones =
    [
        "Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Eleven", "Twelve", "Thirteen", "Fourteen",
        "Fifteen", "Sixteen", "Seventeen", "Eighteen", "Nineteen",
    ];

    private static readonly string[] Tens = ["", "", "Twenty", "Thirty", "Forty", "Fifty", "Sixty", "Seventy", "Eighty", "Ninety"];

    /// <summary>The amount is taken at 2 decimal places (away from zero). A negative amount is prefixed "Minus".</summary>
    public static string Convert(decimal amount, CurrencyWords currency)
    {
        var negative = amount < 0;
        var rounded = Math.Round(Math.Abs(amount), 2, MidpointRounding.AwayFromZero);
        var major = (long)decimal.Truncate(rounded);
        var minor = (int)((rounded - major) * 100m);

        var sb = new StringBuilder();
        if (negative && rounded > 0) sb.Append("Minus ");
        if (major == 0 && minor > 0)
        {
            sb.Append(Words(minor)).Append(' ').Append(currency.Minor).Append(" Only");
            return sb.ToString();
        }
        sb.Append(currency.Major).Append(' ').Append(Words(major));
        if (minor > 0) sb.Append(" and ").Append(Words(minor)).Append(' ').Append(currency.Minor);
        sb.Append(" Only");
        return sb.ToString();
    }

    /// <summary>Whole number in Indian grouping: crore, lakh, thousand, hundred. Above 99 crore the crore part is spelled out recursively.</summary>
    public static string Words(long n)
    {
        if (n == 0) return Ones[0];
        var parts = new List<string>();
        var crore = n / 10_000_000;
        n %= 10_000_000;
        if (crore > 0) parts.Add(Words(crore) + " Crore");
        var lakh = n / 100_000;
        n %= 100_000;
        if (lakh > 0) parts.Add(Below100(lakh) + " Lakh");
        var thousand = n / 1_000;
        n %= 1_000;
        if (thousand > 0) parts.Add(Below100(thousand) + " Thousand");
        if (n > 0) parts.Add(Below1000(n));
        return string.Join(' ', parts);
    }

    private static string Below100(long n) =>
        n < 20 ? Ones[n] : n % 10 == 0 ? Tens[n / 10] : Tens[n / 10] + "-" + Ones[n % 10];

    private static string Below1000(long n)
    {
        var hundreds = n / 100;
        var rest = n % 100;
        if (hundreds == 0) return Below100(rest);
        return rest == 0 ? Ones[hundreds] + " Hundred" : Ones[hundreds] + " Hundred " + Below100(rest);
    }
}
