using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Api.Reports;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

/// <summary>
/// TP-5a tax reports (docs/features/tax-profiles.md, "TP-5 design"): the GST summary (GSTR-1 / GSTR-3B shaped), the HSN summary (GSTR-1 table 12) and the VAT summary.
/// Read-only. Documents are taken by their header date (returns by return date), cancelled ones are left out, amounts are in the base currency, and each line's taxable value is
/// counted once. Branches of a GST country feed the GST and HSN reports, branches of any other country the VAT report. Everything is grouped in SQL.
/// </summary>
[ApiController]
[Route("api/v1/reports/tax")]
[Authorize(Policy = "Reports.Tax")]
// R1b (owner decision B1, 2026-12-15): the Company view of the tax reports is only for users who work in every branch; a member
// limited to some branches reads one branch at a time (a GSTIN block would otherwise add up two branches of one state).
[CompanyScopeRead(RequireAllBranches = true)]
public class TaxReportsController(SelloraDbContext db) : ControllerBase
{
    [HttpGet("gst-summary")]
    public async Task<ActionResult<GstSummaryDto>> GstSummary(
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, [FromQuery] Guid? branchId, CancellationToken ct)
    {
        if (ValidatePeriod(dateFrom, dateTo) is { } invalid) return invalid;
        if (await this.DenyUnlessAllowedAsync(db, branchId, ct) is { } denied) return denied;
        return Ok(await TaxReportQueries.GstSummaryAsync(db, dateFrom!.Value, dateTo!.Value, branchId, ct));
    }

    [HttpGet("hsn-summary")]
    public async Task<ActionResult<HsnSummaryDto>> HsnSummary(
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, [FromQuery] HsnDirection direction = HsnDirection.Sales, [FromQuery] Guid? branchId = null, CancellationToken ct = default)
    {
        if (ValidatePeriod(dateFrom, dateTo) is { } invalid) return invalid;
        if (await this.DenyUnlessAllowedAsync(db, branchId, ct) is { } denied) return denied;
        return Ok(await TaxReportQueries.HsnSummaryAsync(db, dateFrom!.Value, dateTo!.Value, direction, branchId, ct));
    }

    [HttpGet("vat-summary")]
    public async Task<ActionResult<VatSummaryDto>> VatSummary(
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, [FromQuery] Guid? branchId, CancellationToken ct)
    {
        if (ValidatePeriod(dateFrom, dateTo) is { } invalid) return invalid;
        if (await this.DenyUnlessAllowedAsync(db, branchId, ct) is { } denied) return denied;
        return Ok(await TaxReportQueries.VatSummaryAsync(db, dateFrom!.Value, dateTo!.Value, branchId, ct));
    }

    // ------------------------------------------------------------------ helpers

    private ActionResult? ValidatePeriod(DateOnly? dateFrom, DateOnly? dateTo)
    {
        foreach (var (field, message) in TaxReportQueries.PeriodErrors(dateFrom, dateTo)) ModelState.AddModelError(field, message);
        return ModelState.IsValid ? null : ValidationProblem(ModelState);
    }
}
