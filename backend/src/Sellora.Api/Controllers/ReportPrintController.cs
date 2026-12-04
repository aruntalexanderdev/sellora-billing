using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sellora.Api.Authorization;
using Sellora.Api.Reports;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services.Printing;
using Sellora.Infrastructure.Services.Printing.Builders;

namespace Sellora.Api.Controllers;

/// <summary>
/// Report print and PDF (PD-D48). One literal action per report key; each carries the SAME policy and query parameters as its screen action plus <c>[CompanyScopeRead]</c>, and runs the same branch
/// / stock-visibility checks, so 403s and <c>?scope=company</c> behave identically. Every row of the filter is printed (totals over the whole filter); above <c>Printing:ReportMaxRows</c> the answer is
/// 400 <c>report_too_large</c>. Nothing is written to <c>PrintLogs</c> (PD-D53): one structured audit log line per print instead.
/// </summary>
[ApiController]
[Route("api/v1/reports/print")]
[CompanyScopeRead]
public class ReportPrintController(
    SelloraDbContext db, IEffectivePermissionService effectivePermissions, IPrintSettingsResolver resolver, IReportPdfRenderer renderer,
    IOptions<PrintingOptions> options, ILogger<ReportPrintController> logger, TimeProvider? clock = null) : ControllerBase
{
    public const string TooLargeCode = "report_too_large";

    private ReportPrintRunner Runner => new(db, resolver, options, clock ?? TimeProvider.System);

    // ------------------------------------------------------------------ sales (screen: ReportsController.Sales)

    [HttpGet("sales")]
    [Authorize(Policy = "Reports.Sales")]
    public Task<IActionResult> Sales([FromQuery] string? search, [FromQuery] PaymentMethod? paymentMethod, [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        [FromQuery] Guid? branchId, [FromQuery] string? orientation, CancellationToken ct = default) =>
        SalesCore(search, paymentMethod, dateFrom, dateTo, branchId, orientation, pdf: false, ct);

    [HttpGet("sales/pdf")]
    [Authorize(Policy = "Reports.Sales")]
    public Task<IActionResult> SalesPdf([FromQuery] string? search, [FromQuery] PaymentMethod? paymentMethod, [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        [FromQuery] Guid? branchId, [FromQuery] string? orientation, CancellationToken ct = default) =>
        SalesCore(search, paymentMethod, dateFrom, dateTo, branchId, orientation, pdf: true, ct);

    private async Task<IActionResult> SalesCore(string? search, PaymentMethod? paymentMethod, DateOnly? dateFrom, DateOnly? dateTo, Guid? branchId, string? orientation, bool pdf, CancellationToken ct)
    {
        if (await this.DenyUnlessAllowedAsync(db, branchId, ct) is { } denied) return denied;
        var filter = new SalesReportFilter(search, paymentMethod, dateFrom, dateTo, branchId);
        return await OutputAsync("sales", orientation, pdf, ct, (o, userId) => Runner.SalesAsync(filter, o, userId, ct));
    }

    // ------------------------------------------------------------------ current stock (screen: ReportsController.CurrentStock)

    [HttpGet("current-stock")]
    [Authorize(Policy = "Reports.Stock")]
    public Task<IActionResult> CurrentStock([FromQuery] string? search, [FromQuery] string? category, [FromQuery] StockStatus? status, [FromQuery] Guid? stockLocationId,
        [FromQuery] Guid? categoryId, [FromQuery] Guid? subcategoryId, [FromQuery] string? orientation, CancellationToken ct = default) =>
        CurrentStockCore(search, category, status, stockLocationId, categoryId, subcategoryId, orientation, pdf: false, ct);

    [HttpGet("current-stock/pdf")]
    [Authorize(Policy = "Reports.Stock")]
    public Task<IActionResult> CurrentStockPdf([FromQuery] string? search, [FromQuery] string? category, [FromQuery] StockStatus? status, [FromQuery] Guid? stockLocationId,
        [FromQuery] Guid? categoryId, [FromQuery] Guid? subcategoryId, [FromQuery] string? orientation, CancellationToken ct = default) =>
        CurrentStockCore(search, category, status, stockLocationId, categoryId, subcategoryId, orientation, pdf: true, ct);

    private async Task<IActionResult> CurrentStockCore(string? search, string? category, StockStatus? status, Guid? stockLocationId, Guid? categoryId, Guid? subcategoryId, string? orientation, bool pdf, CancellationToken ct)
    {
        var visibility = await StockVisibility.LoadAsync(db, effectivePermissions, "Reports.Stock", ct);
        if (visibility.DenyUnlessVisible(this, stockLocationId) is { } denied) return denied;
        var filter = new StockReportFilter(search, category, categoryId, subcategoryId, status, stockLocationId);
        return await OutputAsync("current-stock", orientation, pdf, ct, (o, userId) => Runner.CurrentStockAsync(visibility, filter, o, userId, ct));
    }

    // ------------------------------------------------------------------ profit (screen: ReportsController.ProfitSummary)

    [HttpGet("profit")]
    [Authorize(Policy = "Reports.Profit")]
    public Task<IActionResult> Profit([FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, [FromQuery] Guid? branchId, [FromQuery] string? orientation, CancellationToken ct = default) =>
        ProfitCore(dateFrom, dateTo, branchId, orientation, pdf: false, ct);

    [HttpGet("profit/pdf")]
    [Authorize(Policy = "Reports.Profit")]
    public Task<IActionResult> ProfitPdf([FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, [FromQuery] Guid? branchId, [FromQuery] string? orientation, CancellationToken ct = default) =>
        ProfitCore(dateFrom, dateTo, branchId, orientation, pdf: true, ct);

    private async Task<IActionResult> ProfitCore(DateOnly? dateFrom, DateOnly? dateTo, Guid? branchId, string? orientation, bool pdf, CancellationToken ct)
    {
        if (await this.DenyUnlessAllowedAsync(db, branchId, ct) is { } denied) return denied;
        var filter = new ProfitReportFilter(dateFrom, dateTo, branchId);
        return await OutputAsync("profit", orientation, pdf, ct, (o, userId) => Runner.ProfitAsync(filter, o, userId, ct));
    }

    // ------------------------------------------------------------------ gst summary (screen: TaxReportsController.GstSummary)

    [HttpGet("gst-summary")]
    [Authorize(Policy = "Reports.Tax")]
    public Task<IActionResult> GstSummary([FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, [FromQuery] Guid? branchId, [FromQuery] string? orientation, CancellationToken ct = default) =>
        GstSummaryCore(dateFrom, dateTo, branchId, orientation, pdf: false, ct);

    [HttpGet("gst-summary/pdf")]
    [Authorize(Policy = "Reports.Tax")]
    public Task<IActionResult> GstSummaryPdf([FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, [FromQuery] Guid? branchId, [FromQuery] string? orientation, CancellationToken ct = default) =>
        GstSummaryCore(dateFrom, dateTo, branchId, orientation, pdf: true, ct);

    private async Task<IActionResult> GstSummaryCore(DateOnly? dateFrom, DateOnly? dateTo, Guid? branchId, string? orientation, bool pdf, CancellationToken ct)
    {
        foreach (var (field, message) in TaxReportQueries.PeriodErrors(dateFrom, dateTo)) ModelState.AddModelError(field, message);
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (await this.DenyUnlessAllowedAsync(db, branchId, ct) is { } denied) return denied;
        return await OutputAsync("gst-summary", orientation, pdf, ct, (o, userId) => Runner.GstSummaryAsync(dateFrom!.Value, dateTo!.Value, branchId, o, userId, ct));
    }

    // ------------------------------------------------------------------ customer outstanding (screen: AccountsReportsController.CustomerOutstanding)

    [HttpGet("customer-outstanding")]
    [Authorize(Policy = "Reports.Accounts")]
    public Task<IActionResult> CustomerOutstanding([FromQuery] string? search, [FromQuery] bool onlyOutstanding, [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        [FromQuery] string? orientation, CancellationToken ct = default) =>
        CustomerOutstandingCore(search, onlyOutstanding, dateFrom, dateTo, orientation, pdf: false, ct);

    [HttpGet("customer-outstanding/pdf")]
    [Authorize(Policy = "Reports.Accounts")]
    public Task<IActionResult> CustomerOutstandingPdf([FromQuery] string? search, [FromQuery] bool onlyOutstanding, [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        [FromQuery] string? orientation, CancellationToken ct = default) =>
        CustomerOutstandingCore(search, onlyOutstanding, dateFrom, dateTo, orientation, pdf: true, ct);

    private Task<IActionResult> CustomerOutstandingCore(string? search, bool onlyOutstanding, DateOnly? dateFrom, DateOnly? dateTo, string? orientation, bool pdf, CancellationToken ct)
    {
        var filter = new OutstandingReportFilter(search, onlyOutstanding, dateFrom, dateTo);
        return OutputAsync("customer-outstanding", orientation, pdf, ct, (o, userId) => Runner.CustomerOutstandingAsync(filter, o, userId, ct));
    }

    // ------------------------------------------------------------------ shared

    /// <summary>Default orientation per report (design table): landscape unless listed.</summary>
    private static PrintFormat DefaultOrientation(string key) => key == "profit" ? PrintFormat.A4Portrait : PrintFormat.A4Landscape;

    /// <summary>Free-text filter values (search) reach the audit log: strip control characters (no forged log lines) and cap the length.</summary>
    private static string LogSafe(string value)
    {
        var clean = new string(value.Where(ch => !char.IsControl(ch)).ToArray());
        return clean.Length <= 100 ? clean : clean[..100] + "…";
    }

    private static PrintFormat ParseOrientation(string key, string? value) => string.IsNullOrWhiteSpace(value)
        ? DefaultOrientation(key)
        : value is nameof(PrintFormat.A4Portrait) ? PrintFormat.A4Portrait
        : value is nameof(PrintFormat.A4Landscape) ? PrintFormat.A4Landscape
        : throw new DomainValidationException("orientation", "Orientation must be A4Portrait or A4Landscape.");

    private async Task<IActionResult> OutputAsync(string key, string? orientationText, bool asPdf, CancellationToken ct, Func<PrintFormat, Guid, Task<ReportPrintDto>> build)
    {
        var orientation = ParseOrientation(key, orientationText);
        var userId = CurrentUserId();
        ReportPrintDto report;
        try
        {
            report = await build(orientation, userId);
        }
        catch (ReportTooLargeException tooLarge)
        {
            logger.LogWarning("Report print {ReportKey} refused for user {UserId}: {RowCount} rows exceed the limit of {MaxRows}", key, userId, tooLarge.RowCount, tooLarge.MaxRows);
            return Problem(
                statusCode: StatusCodes.Status400BadRequest, title: $"Too many rows to print ({tooLarge.RowCount}, max {tooLarge.MaxRows}). Narrow the filters.",
                type: TooLargeCode,
                extensions: new Dictionary<string, object?> { ["code"] = TooLargeCode, ["rowCount"] = tooLarge.RowCount, ["maxRows"] = tooLarge.MaxRows });
        }

        // The audit line (PD-D53): who printed which report with which filters, how many rows, in which output. No PrintLogs row.
        logger.LogInformation("Report print {ReportKey} by user {UserId}: filters [{Filters}], {RowCount} rows, output {Output}",
            key, userId, string.Join("; ", report.Filters.Select(f => $"{f.Label}={LogSafe(f.Value)}")), report.RowCount, asPdf ? "pdf" : "browser");
        if (!asPdf) return Ok(report);

        byte[]? logo = report.Header.Seller.LogoId is { } logoId
            ? await db.PrintLogos.AsNoTracking().Where(l => l.Id == logoId).Select(l => l.Content).FirstOrDefaultAsync(ct)
            : null;
        var bytes = await PdfRenderGate.RunAsync(() => renderer.Render(report, logo), ct);
        return File(bytes, "application/pdf", $"{key}-{PrintBuilderCommon.IstDate(report.GeneratedAt):yyyyMMdd}.pdf");
    }

    private Guid CurrentUserId() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id) ? id : Guid.Empty;
}
