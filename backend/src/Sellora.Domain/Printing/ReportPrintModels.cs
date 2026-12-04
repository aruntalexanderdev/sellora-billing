namespace Sellora.Domain.Printing;

/// <summary>
/// The report print model (PD-D50), serialised camelCase and consumed by both the browser print page and <see cref="IReportPdfRenderer"/>.
/// Cells are a string, a number or null. Quantity cells carry their own decimal places (column <c>Decimals</c> or the row's override) and never
/// appear in <c>Totals</c> or group subtotals (BR12).
/// </summary>
public sealed record ReportPrintDto(
    string ReportKey, string Title, PrintFormat Orientation, ReportPrintHeader Header,
    IReadOnlyList<ReportPrintFilter> Filters, ReportPrintPeriod Period, string GeneratedBy, DateTimeOffset GeneratedAt, string GeneratedAtText,
    ReportPrintCurrency Currency, IReadOnlyList<ReportPrintSummary> Summary, IReadOnlyList<ReportPrintTable> Tables, IReadOnlyList<string> Notes, int RowCount);

public sealed record ReportPrintHeader(PrintSellerDto Seller, string? ScopeLabel);
public sealed record ReportPrintFilter(string Label, string Value);
/// <summary>yyyy-MM-dd or null.</summary>
public sealed record ReportPrintPeriod(string? From, string? To);
public sealed record ReportPrintCurrency(string Code, string Symbol, int Decimals);
/// <summary>A headline figure, already formatted. <paramref name="Kind"/>: money, int or text.</summary>
public sealed record ReportPrintSummary(string Label, string Value, string Kind);
public sealed record ReportPrintColumn(string Key, string Label, string Align, string Kind, int? WidthHint, int? Decimals);
public sealed record ReportPrintRow(IReadOnlyDictionary<string, object?> Cells, string? Group, IReadOnlyDictionary<string, int>? DecimalsOverride);
public sealed record ReportPrintGroup(string Key, string Label, IReadOnlyDictionary<string, decimal> Subtotals);
public sealed record ReportPrintTable(
    string? Title, IReadOnlyList<ReportPrintColumn> Columns, IReadOnlyList<ReportPrintRow> Rows, IReadOnlyList<ReportPrintGroup> Groups, IReadOnlyDictionary<string, decimal>? Totals);

public static class ReportColumnKinds
{
    public const string Money = "money", Qty = "qty", Text = "text", Date = "date", DateTime = "datetime", Int = "int", Percent = "percent";
    public const string Left = "left", Right = "right", Center = "center";
}

/// <summary>Renders a report print model to PDF bytes (implemented in Infrastructure with QuestPDF).</summary>
public interface IReportPdfRenderer
{
    byte[] Render(ReportPrintDto report, byte[]? logo);
}
