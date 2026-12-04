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
[CompanyScopeRead]
public class TaxReportsController(SelloraDbContext db) : ControllerBase
{
    private static readonly TaxReportLimitationDto NoPartyTaxRegistration = new("NoPartyTaxRegistration",
        "Customers and suppliers carry no tax registration number yet, so supplies cannot be split into B2B and B2C.");
    private static readonly TaxReportLimitationDto HsnNotRecorded = new("HsnNotRecorded",
        "Some lines predate HSN snapshots (or the product had none) and are listed under \"HSN not recorded\".");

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
        var (from, to) = (dateFrom!.Value, dateTo!.Value);

        var context = await TaxReportQueries.LoadContextAsync(db, wantGst: true, branchId, ct);
        var ids = context.BranchIds;
        var sales = direction == HsnDirection.Sales;
        var lines = ids.Count == 0 ? [] : await TaxReportQueries.GroupForHsn(
            sales ? TaxReportQueries.SalesLines(db, from, to, ids) : TaxReportQueries.PurchaseLines(db, from, to, ids), ct);
        var returns = ids.Count == 0 ? [] : await TaxReportQueries.GroupForHsn(
            sales ? TaxReportQueries.SalesReturnLines(db, from, to, ids) : TaxReportQueries.PurchaseReturnLines(db, from, to, ids), ct);

        // Net of returns, merged per HSN x base unit x rate. Quantities add up only inside one such group: the same HSN and the same base unit (F5).
        var net = new Dictionary<(string? Hsn, Guid Unit, decimal Rate), TaxHsnGroup>();
        void Add(TaxHsnGroup g, int sign)
        {
            var key = (g.Hsn, g.BaseUnitId, g.Rate);
            if (!net.TryGetValue(key, out var n)) net[key] = n = new TaxHsnGroup { Hsn = g.Hsn, BaseUnitId = g.BaseUnitId, Rate = g.Rate };
            n.BaseQty += sign * g.BaseQty;
            n.Taxable += sign * g.Taxable;
            n.Cgst += sign * g.Cgst;
            n.Sgst += sign * (g.Sgst + g.Utgst);
            n.Igst += sign * g.Igst;
            n.Cess += sign * g.Cess;
            n.Tax += sign * g.Tax;
            n.LegacyTax += sign * g.LegacyTax;
        }
        foreach (var g in lines) Add(g, 1);
        foreach (var g in returns) Add(g, -1);

        var unitIds = net.Keys.Select(k => k.Unit).Distinct().ToList();
        var units = await db.Units.AsNoTracking().Where(u => unitIds.Contains(u.Id)).Select(u => new { u.Id, u.ShortCode, u.Uqc, u.DecimalPlaces }).ToDictionaryAsync(u => u.Id, ct);

        var rows = net.Values
            .Select(n =>
            {
                var unit = units[n.BaseUnitId];
                return new HsnSummaryRowDto(
                    n.Hsn, n.BaseUnitId, unit.ShortCode, string.IsNullOrEmpty(unit.Uqc) ? unit.ShortCode : unit.Uqc, unit.DecimalPlaces, n.Rate, n.BaseQty,
                    n.Taxable, n.Cgst, n.Sgst, n.Igst, n.Cess, n.LegacyTax, n.Taxable + n.Tax);
            })
            .OrderBy(r => r.HsnCode is null).ThenBy(r => r.HsnCode, StringComparer.Ordinal).ThenBy(r => r.UnitCode, StringComparer.Ordinal).ThenBy(r => r.RatePercent)
            .ToList();

        var limitations = rows.Any(r => r.HsnCode is null) ? new List<TaxReportLimitationDto> { HsnNotRecorded } : [];
        var totals = new HsnTotalsDto(rows.Sum(r => r.TaxableValue), rows.Sum(r => r.TotalValue - r.TaxableValue), rows.Sum(r => r.TotalValue));
        return Ok(new HsnSummaryDto(from, to, branchId, direction, context.CurrencyCode, rows, totals, limitations));
    }

    [HttpGet("vat-summary")]
    public async Task<ActionResult<VatSummaryDto>> VatSummary(
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, [FromQuery] Guid? branchId, CancellationToken ct)
    {
        if (ValidatePeriod(dateFrom, dateTo) is { } invalid) return invalid;
        if (await this.DenyUnlessAllowedAsync(db, branchId, ct) is { } denied) return denied;
        var (from, to) = (dateFrom!.Value, dateTo!.Value);

        var context = await TaxReportQueries.LoadContextAsync(db, wantGst: false, branchId, ct);
        var ids = context.BranchIds;
        var sections = new (VatReportSection Section, TaxDocumentKind Kind, IQueryable<TaxLineFact> Facts)[]
        {
            (VatReportSection.Output, TaxDocumentKind.Sale, TaxReportQueries.SalesLines(db, from, to, ids)),
            (VatReportSection.OutputReturn, TaxDocumentKind.SaleReturn, TaxReportQueries.SalesReturnLines(db, from, to, ids)),
            (VatReportSection.Input, TaxDocumentKind.Purchase, TaxReportQueries.PurchaseLines(db, from, to, ids)),
            (VatReportSection.InputReturn, TaxDocumentKind.PurchaseReturn, TaxReportQueries.PurchaseReturnLines(db, from, to, ids)),
        };

        var groups = new Dictionary<VatReportSection, List<TaxDocumentGroup>>();
        var documents = new Dictionary<VatReportSection, int>();
        foreach (var (section, kind, facts) in sections)
        {
            groups[section] = ids.Count == 0 ? [] : await TaxReportQueries.GroupForDocuments(facts, ct);
            documents[section] = ids.Count == 0 ? 0 : (await TaxReportQueries.DocumentCountsAsync(db, kind, from, to, ids, ct)).Values.Sum();
        }

        var regionIds = ids.Select(context.RegionOf).Where(r => r != null).Select(r => r!.Value).Distinct().ToList();
        var states = await TaxReportQueries.LoadStatesAsync(db, regionIds, ct);

        var rows = new List<VatSummaryRowDto>();
        foreach (var (section, list) in groups)
        {
            rows.AddRange(list
                .GroupBy(g => (Category: VatCategoryOf(g.Treatment), Region: context.RegionOf(g.BranchId), g.Rate))
                .Select(m => new VatSummaryRowDto(
                    section, m.Key.Category, m.Key.Region, m.Key.Region is { } r && states.TryGetValue(r, out var s) ? s.Name : null, m.Key.Rate,
                    m.Sum(g => g.Taxable), m.Sum(g => g.Tax), m.Sum(g => g.Documents))));
        }
        rows = rows.OrderBy(r => r.Section).ThenBy(r => r.Category).ThenBy(r => r.RegionName, StringComparer.Ordinal).ThenBy(r => r.RatePercent).ToList();

        VatSectionTotalDto Total(VatReportSection s) => new(s, rows.Where(r => r.Section == s).Sum(r => r.TaxableValue), rows.Where(r => r.Section == s).Sum(r => r.VatAmount), documents[s]);
        var totals = Enum.GetValues<VatReportSection>().Select(Total).ToList();
        VatNetDto Net(VatReportSection plus, VatReportSection minus) => new(
            totals.Single(t => t.Section == plus).TaxableValue - totals.Single(t => t.Section == minus).TaxableValue,
            totals.Single(t => t.Section == plus).VatAmount - totals.Single(t => t.Section == minus).VatAmount);

        return Ok(new VatSummaryDto(from, to, branchId, context.CurrencyCode, rows, totals,
            Net(VatReportSection.Output, VatReportSection.OutputReturn), Net(VatReportSection.Input, VatReportSection.InputReturn), [NoPartyTaxRegistration]));
    }

    // ------------------------------------------------------------------ helpers

    private ActionResult? ValidatePeriod(DateOnly? dateFrom, DateOnly? dateTo)
    {
        foreach (var (field, message) in TaxReportQueries.PeriodErrors(dateFrom, dateTo)) ModelState.AddModelError(field, message);
        return ModelState.IsValid ? null : ValidationProblem(ModelState);
    }

    /// <summary>VAT bucket of a treatment: nil-rated counts as exempt, non-taxable as out of scope, history (no treatment) as legacy.</summary>
    private static VatCategory VatCategoryOf(TaxTreatment? treatment) => treatment switch
    {
        null => VatCategory.Legacy,
        TaxTreatment.Taxable => VatCategory.StandardRated,
        TaxTreatment.ZeroRated => VatCategory.ZeroRated,
        TaxTreatment.Exempt or TaxTreatment.NilRated => VatCategory.Exempt,
        _ => VatCategory.OutOfScope,
    };
}
