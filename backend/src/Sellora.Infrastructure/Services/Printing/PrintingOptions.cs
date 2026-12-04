namespace Sellora.Infrastructure.Services.Printing;

/// <summary>Configuration section <c>Printing</c>.</summary>
public sealed class PrintingOptions
{
    public const string SectionName = "Printing";
    public const int DefaultReportMaxRows = 5000;

    /// <summary>PD-D51: a report print with more rows than this is refused (400 <c>report_too_large</c>), never truncated.</summary>
    public int ReportMaxRows { get; set; } = DefaultReportMaxRows;
}
