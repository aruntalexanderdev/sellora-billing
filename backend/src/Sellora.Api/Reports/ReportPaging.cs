namespace Sellora.Api.Reports;

/// <summary>Screen mode (one clamped page) or print mode (every row of the filter).</summary>
internal readonly record struct ReportPaging(int Page, int PageSize, bool All = false)
{
    public static readonly ReportPaging EveryRow = new(1, int.MaxValue, true);

    /// <summary>The screen's clamping: page &gt;= 1, page size 1..100.</summary>
    public static ReportPaging Screen(int page, int pageSize) => new(Math.Max(page, 1), Math.Clamp(pageSize, 1, 100));
}
