using System.Globalization;

namespace Sellora.Domain.Printing;

/// <summary>
/// Cell formatting of report prints; the same rules as the browser (<c>report-print.format.ts</c>): money at the currency decimals with en-IN grouping and no symbol,
/// quantity at the column / row decimals (never rounded further when none is given), percent 2 dp, dates dd-MM-yyyy. Independent of the host culture.
/// </summary>
public static class ReportFormat
{
    /// <summary>12,34,567.50: Indian digit grouping at a fixed number of decimals (half away from zero).</summary>
    public static string Grouped(decimal value, int decimals)
    {
        decimals = Math.Clamp(decimals, 0, 6);
        var rounded = Math.Round(Math.Abs(value), decimals, MidpointRounding.AwayFromZero);
        var text = rounded.ToString("F" + decimals, CultureInfo.InvariantCulture);
        var dot = text.IndexOf('.');
        var whole = dot < 0 ? text : text[..dot];
        var grouped = whole.Length <= 3 ? whole : IndianGroups(whole[..^3]) + "," + whole[^3..];
        return (value < 0 && rounded != 0m ? "-" : "") + grouped + (dot < 0 ? "" : text[dot..]);
    }

    public static string Money(decimal value, int currencyDecimals) => Grouped(value, currencyDecimals);

    /// <summary>Quantity at <paramref name="decimals"/> (row override, else column); null = the value as sent.</summary>
    public static string Qty(decimal value, int? decimals) => decimals is { } d ? Grouped(value, d) : value.ToString("G29", CultureInfo.InvariantCulture);

    public static string Percent(decimal value) => Grouped(value, 2) + "%";
    public static string Int(decimal value) => Grouped(value, 0);

    /// <summary>yyyy-MM-dd[...] to dd-MM-yyyy; other text is returned unchanged.</summary>
    public static string Date(string iso) =>
        iso.Length >= 10 && iso[4] == '-' && iso[7] == '-' ? $"{iso[8..10]}-{iso[5..7]}-{iso[..4]}" : iso;

    /// <summary>yyyy-MM-ddTHH:mm... to dd-MM-yyyy HH:mm (the text is not time-zone shifted).</summary>
    public static string DateTime(string iso) =>
        iso.Length >= 16 && iso[4] == '-' && iso[7] == '-' && (iso[10] == 'T' || iso[10] == ' ') ? $"{Date(iso)} {iso[11..16]}" : Date(iso);

    /// <summary>One cell of a table as printed text; null = empty.</summary>
    public static string Cell(object? value, ReportPrintColumn column, ReportPrintCurrency currency, ReportPrintRow? row = null)
    {
        if (value is null) return "";
        if (value is string s && column.Kind is not (ReportColumnKinds.Text or ReportColumnKinds.Date or ReportColumnKinds.DateTime)) return Number(s, out var parsed) ? Numeric(parsed, column, currency, row) : s;
        return value switch
        {
            string text when column.Kind == ReportColumnKinds.Date => Date(text),
            string text when column.Kind == ReportColumnKinds.DateTime => DateTime(text),
            string text => text,
            decimal d => Numeric(d, column, currency, row),
            int i => Numeric(i, column, currency, row),
            long l => Numeric(l, column, currency, row),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
        };
    }

    /// <summary>A subtotal or total figure formatted like its column.</summary>
    public static string Total(decimal value, ReportPrintColumn column, ReportPrintCurrency currency) => Numeric(value, column, currency, null);

    private static string Numeric(decimal n, ReportPrintColumn column, ReportPrintCurrency currency, ReportPrintRow? row) => column.Kind switch
    {
        ReportColumnKinds.Money => Money(n, currency.Decimals),
        ReportColumnKinds.Qty => Qty(n, row?.DecimalsOverride is { } o && o.TryGetValue(column.Key, out var d) ? d : column.Decimals),
        ReportColumnKinds.Percent => Percent(n),
        ReportColumnKinds.Int => Int(n),
        _ => n.ToString("G29", CultureInfo.InvariantCulture),
    };

    private static bool Number(string s, out decimal value) => decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static string IndianGroups(string digits)
    {
        var parts = new List<string>();
        for (var end = digits.Length; end > 0; end -= 2) parts.Insert(0, digits[Math.Max(0, end - 2)..end]);
        return string.Join(",", parts);
    }
}
