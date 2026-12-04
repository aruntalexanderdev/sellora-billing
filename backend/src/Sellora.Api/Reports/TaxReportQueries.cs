using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Reports;

/// <summary>One document line as the tax reports see it (TP-5a). Built in SQL: the per-line sums come from correlated sub-selects over the line's tax rows, so each line
/// counts once (taxable value) whatever its number of rows; the reports then GROUP BY in SQL. <see cref="Treatment"/> null marks a legacy line (its one row is the unsplit history row).</summary>
internal sealed class TaxLineFact
{
    public Guid DocId { get; set; }
    public Guid BranchId { get; set; }
    public Guid? StateId { get; set; }
    public PlaceOfSupply? Place { get; set; }
    public TaxTreatment? Treatment { get; set; }

    /// <summary>Σ percent rates of the rate rows: CGST, SGST, UTGST, IGST, VAT, and the one legacy / zero-treatment row (rate 0 for treatments). Cess is reported as an amount.</summary>
    public decimal Rate { get; set; }
    public string? Hsn { get; set; }
    public Guid BaseUnitId { get; set; }
    public decimal BaseQty { get; set; }
    public decimal Taxable { get; set; }
    public decimal Cgst { get; set; }
    public decimal Sgst { get; set; }
    public decimal Utgst { get; set; }
    public decimal Igst { get; set; }
    public decimal Cess { get; set; }

    /// <summary>The line's whole tax (header amount): the unsplit amount of a legacy line.</summary>
    public decimal Tax { get; set; }
}

/// <summary>A GROUP BY result of <see cref="TaxReportQueries.GroupForDocuments"/>.</summary>
internal sealed class TaxDocumentGroup
{
    public Guid BranchId { get; set; }
    public Guid? StateId { get; set; }
    public PlaceOfSupply? Place { get; set; }
    public TaxTreatment? Treatment { get; set; }
    public decimal Rate { get; set; }
    public decimal Taxable { get; set; }
    public decimal Cgst { get; set; }
    public decimal Sgst { get; set; }
    public decimal Utgst { get; set; }
    public decimal Igst { get; set; }
    public decimal Cess { get; set; }
    public decimal Tax { get; set; }
    public int Documents { get; set; }
}

/// <summary>A GROUP BY result of <see cref="TaxReportQueries.GroupForHsn"/>.</summary>
internal sealed class TaxHsnGroup
{
    public string? Hsn { get; set; }
    public Guid BaseUnitId { get; set; }
    public decimal Rate { get; set; }
    public decimal BaseQty { get; set; }
    public decimal Taxable { get; set; }
    public decimal Cgst { get; set; }
    public decimal Sgst { get; set; }
    public decimal Utgst { get; set; }
    public decimal Igst { get; set; }
    public decimal Cess { get; set; }
    public decimal Tax { get; set; }
    public decimal LegacyTax { get; set; }
}

/// <summary>The tax rows of one line, summed (see <see cref="TaxReportQueries.AggregateRows{TRow}"/>).</summary>
internal sealed class LineRowAgg
{
    public Guid LineId { get; set; }
    public TaxTreatment? Treatment { get; set; }
    public decimal Rate { get; set; }
    public decimal Cgst { get; set; }
    public decimal Sgst { get; set; }
    public decimal Utgst { get; set; }
    public decimal Igst { get; set; }
    public decimal Cess { get; set; }
}

/// <summary>
/// The line sources of the tax reports (TP-5a): sales lines and purchase lines by the header date, return lines by the return date, cancelled documents excluded, base-currency
/// amounts (purchase lines and their rows are stored in the base currency). Return lines take place of supply, state, GSTIN branch and HSN from the original line. Query filters
/// (company, branch read scope) stay on; <paramref name="branchIds"/> narrows to the branches of one tax regime (and to the requested branch).
/// Each source aggregates the period's tax rows per line once (a hash aggregate) and left-joins that to the lines: one pass over the rows, not a sub-select per line.
/// </summary>
internal static class TaxReportQueries
{
    /// <summary>The rows of the lines in scope, summed per line. <see cref="LineRowAgg.Treatment"/> is the one treatment all rows of a line share (null = legacy row);
    /// <see cref="LineRowAgg.Rate"/> is the sum of the percent rates of the CGST, SGST, UTGST, IGST and VAT rows and of the one legacy row (treatment rows carry rate 0); cess stays an amount.</summary>
    private static IQueryable<LineRowAgg> AggregateRows<TRow>(IQueryable<TRow> rows, System.Linq.Expressions.Expression<Func<TRow, Guid>> lineId) where TRow : LineTaxBase =>
        rows.GroupBy(lineId).Select(g => new LineRowAgg
        {
            LineId = g.Key,
            Treatment = g.Max(t => t.Treatment),
            Rate = g.Sum(t => t.Method == TaxCalculationMethod.Percent
                && (t.Kind == TaxComponentKind.Cgst || t.Kind == TaxComponentKind.Sgst || t.Kind == TaxComponentKind.Utgst || t.Kind == TaxComponentKind.Igst
                    || t.Kind == TaxComponentKind.Vat || t.TaxComponentId == null) ? (t.RatePercent ?? 0m) : 0m),
            Cgst = g.Sum(t => t.Kind == TaxComponentKind.Cgst && t.TaxComponentId != null ? t.TaxAmount : 0m),
            Sgst = g.Sum(t => t.Kind == TaxComponentKind.Sgst && t.TaxComponentId != null ? t.TaxAmount : 0m),
            Utgst = g.Sum(t => t.Kind == TaxComponentKind.Utgst && t.TaxComponentId != null ? t.TaxAmount : 0m),
            Igst = g.Sum(t => t.Kind == TaxComponentKind.Igst && t.TaxComponentId != null ? t.TaxAmount : 0m),
            Cess = g.Sum(t => t.Kind == TaxComponentKind.Cess && t.TaxComponentId != null ? t.TaxAmount : 0m),
        });

    public static IQueryable<TaxLineFact> SalesLines(SelloraDbContext db, DateOnly dateFrom, DateOnly dateTo, IReadOnlyCollection<Guid> branchIds)
    {
        var rows = AggregateRows(
            db.SalesInvoiceLineTaxes.Where(t => t.Line.SalesInvoice.Status != SalesStatus.Cancelled && t.Line.SalesInvoice.InvoiceDate >= dateFrom && t.Line.SalesInvoice.InvoiceDate <= dateTo
                && branchIds.Contains(t.Line.SalesInvoice.BranchId)),
            t => t.SalesInvoiceLineId);
        return from l in db.SalesInvoiceLines
                .Where(l => l.SalesInvoice.Status != SalesStatus.Cancelled && l.SalesInvoice.InvoiceDate >= dateFrom && l.SalesInvoice.InvoiceDate <= dateTo && branchIds.Contains(l.SalesInvoice.BranchId))
            join a in rows on l.Id equals a.LineId into aggs
            from a in aggs.DefaultIfEmpty()
            select new TaxLineFact
            {
                DocId = l.SalesInvoiceId,
                BranchId = l.SalesInvoice.BranchId,
                StateId = l.SalesInvoice.PlaceOfSupplyStateId,
                Place = l.PlaceOfSupply,
                Treatment = a.Treatment,
                Rate = (decimal?)a.Rate ?? 0m,
                Hsn = l.HsnCode,
                BaseUnitId = l.Product.BaseUnitId,
                BaseQty = l.BaseQty,
                Taxable = l.TaxableValue,
                Cgst = (decimal?)a.Cgst ?? 0m,
                Sgst = (decimal?)a.Sgst ?? 0m,
                Utgst = (decimal?)a.Utgst ?? 0m,
                Igst = (decimal?)a.Igst ?? 0m,
                Cess = (decimal?)a.Cess ?? 0m,
                Tax = l.TaxAmount,
            };
    }

    public static IQueryable<TaxLineFact> SalesReturnLines(SelloraDbContext db, DateOnly dateFrom, DateOnly dateTo, IReadOnlyCollection<Guid> branchIds)
    {
        var rows = AggregateRows(
            db.SalesReturnLineTaxes.Where(t => t.Line.SalesReturn.ReturnDate >= dateFrom && t.Line.SalesReturn.ReturnDate <= dateTo && branchIds.Contains(t.Line.SalesInvoiceLine.SalesInvoice.BranchId)),
            t => t.SalesReturnLineId);
        return from l in db.SalesReturnLines
                .Where(l => l.SalesReturn.ReturnDate >= dateFrom && l.SalesReturn.ReturnDate <= dateTo && branchIds.Contains(l.SalesInvoiceLine.SalesInvoice.BranchId))
            join a in rows on l.Id equals a.LineId into aggs
            from a in aggs.DefaultIfEmpty()
            select new TaxLineFact
            {
                DocId = l.SalesReturnId,
                BranchId = l.SalesInvoiceLine.SalesInvoice.BranchId,
                StateId = l.SalesInvoiceLine.SalesInvoice.PlaceOfSupplyStateId,
                Place = l.PlaceOfSupply ?? l.SalesInvoiceLine.PlaceOfSupply,
                Treatment = a.Treatment,
                Rate = (decimal?)a.Rate ?? 0m,
                Hsn = l.SalesInvoiceLine.HsnCode,
                BaseUnitId = l.Product.BaseUnitId,
                BaseQty = l.BaseQty,
                Taxable = l.TaxableValue,
                Cgst = (decimal?)a.Cgst ?? 0m,
                Sgst = (decimal?)a.Sgst ?? 0m,
                Utgst = (decimal?)a.Utgst ?? 0m,
                Igst = (decimal?)a.Igst ?? 0m,
                Cess = (decimal?)a.Cess ?? 0m,
                Tax = l.TaxAmount,
            };
    }

    public static IQueryable<TaxLineFact> PurchaseLines(SelloraDbContext db, DateOnly dateFrom, DateOnly dateTo, IReadOnlyCollection<Guid> branchIds)
    {
        var rows = AggregateRows(
            db.PurchaseOrderLineTaxes.Where(t => t.Line.PurchaseOrder.Status != PurchaseStatus.Cancelled && t.Line.PurchaseOrder.PurchaseDate >= dateFrom && t.Line.PurchaseOrder.PurchaseDate <= dateTo
                && branchIds.Contains(t.Line.PurchaseOrder.BranchId)),
            t => t.PurchaseOrderLineId);
        return from l in db.PurchaseOrderLines
                .Where(l => l.PurchaseOrder.Status != PurchaseStatus.Cancelled && l.PurchaseOrder.PurchaseDate >= dateFrom && l.PurchaseOrder.PurchaseDate <= dateTo && branchIds.Contains(l.PurchaseOrder.BranchId))
            join a in rows on l.Id equals a.LineId into aggs
            from a in aggs.DefaultIfEmpty()
            select new TaxLineFact
            {
                DocId = l.PurchaseOrderId,
                BranchId = l.PurchaseOrder.BranchId,
                StateId = l.PurchaseOrder.PlaceOfSupplyStateId,
                Place = l.PlaceOfSupply,
                Treatment = a.Treatment,
                Rate = (decimal?)a.Rate ?? 0m,
                Hsn = l.HsnCode,
                BaseUnitId = l.Product.BaseUnitId,
                BaseQty = l.BaseQty,
                Taxable = l.TaxableValue,
                Cgst = (decimal?)a.Cgst ?? 0m,
                Sgst = (decimal?)a.Sgst ?? 0m,
                Utgst = (decimal?)a.Utgst ?? 0m,
                Igst = (decimal?)a.Igst ?? 0m,
                Cess = (decimal?)a.Cess ?? 0m,
                Tax = l.TaxAmount,
            };
    }

    public static IQueryable<TaxLineFact> PurchaseReturnLines(SelloraDbContext db, DateOnly dateFrom, DateOnly dateTo, IReadOnlyCollection<Guid> branchIds)
    {
        var rows = AggregateRows(
            db.PurchaseReturnLineTaxes.Where(t => t.Line.PurchaseReturn.ReturnDate >= dateFrom && t.Line.PurchaseReturn.ReturnDate <= dateTo && branchIds.Contains(t.Line.PurchaseOrderLine.PurchaseOrder.BranchId)),
            t => t.PurchaseReturnLineId);
        return from l in db.PurchaseReturnLines
                .Where(l => l.PurchaseReturn.ReturnDate >= dateFrom && l.PurchaseReturn.ReturnDate <= dateTo && branchIds.Contains(l.PurchaseOrderLine.PurchaseOrder.BranchId))
            join a in rows on l.Id equals a.LineId into aggs
            from a in aggs.DefaultIfEmpty()
            select new TaxLineFact
            {
                DocId = l.PurchaseReturnId,
                BranchId = l.PurchaseOrderLine.PurchaseOrder.BranchId,
                StateId = l.PurchaseOrderLine.PurchaseOrder.PlaceOfSupplyStateId,
                Place = l.PlaceOfSupply ?? l.PurchaseOrderLine.PlaceOfSupply,
                Treatment = a.Treatment,
                Rate = (decimal?)a.Rate ?? 0m,
                Hsn = l.PurchaseOrderLine.HsnCode,
                BaseUnitId = l.Product.BaseUnitId,
                BaseQty = l.BaseQty,
                Taxable = l.TaxableValue,
                Cgst = (decimal?)a.Cgst ?? 0m,
                Sgst = (decimal?)a.Sgst ?? 0m,
                Utgst = (decimal?)a.Utgst ?? 0m,
                Igst = (decimal?)a.Igst ?? 0m,
                Cess = (decimal?)a.Cess ?? 0m,
                Tax = l.TaxAmount,
            };
    }

    /// <summary>GROUP BY branch x state x supply type x treatment x rate: the shape of the GST and VAT summaries. One SQL statement.</summary>
    public static Task<List<TaxDocumentGroup>> GroupForDocuments(IQueryable<TaxLineFact> facts, CancellationToken ct) =>
        facts.GroupBy(f => new { f.BranchId, f.StateId, f.Place, f.Treatment, f.Rate })
            .Select(g => new TaxDocumentGroup
            {
                BranchId = g.Key.BranchId, StateId = g.Key.StateId, Place = g.Key.Place, Treatment = g.Key.Treatment, Rate = g.Key.Rate,
                Taxable = g.Sum(f => f.Taxable), Cgst = g.Sum(f => f.Cgst), Sgst = g.Sum(f => f.Sgst), Utgst = g.Sum(f => f.Utgst), Igst = g.Sum(f => f.Igst),
                Cess = g.Sum(f => f.Cess), Tax = g.Sum(f => f.Tax),
                Documents = g.Select(f => f.DocId).Distinct().Count(),
            })
            .ToListAsync(ct);

    /// <summary>GROUP BY HSN x base unit x rate: the shape of the HSN summary. One SQL statement.</summary>
    public static Task<List<TaxHsnGroup>> GroupForHsn(IQueryable<TaxLineFact> facts, CancellationToken ct) =>
        facts.GroupBy(f => new { f.Hsn, f.BaseUnitId, f.Rate })
            .Select(g => new TaxHsnGroup
            {
                Hsn = g.Key.Hsn, BaseUnitId = g.Key.BaseUnitId, Rate = g.Key.Rate,
                BaseQty = g.Sum(f => f.BaseQty), Taxable = g.Sum(f => f.Taxable), Cgst = g.Sum(f => f.Cgst), Sgst = g.Sum(f => f.Sgst), Utgst = g.Sum(f => f.Utgst),
                Igst = g.Sum(f => f.Igst), Cess = g.Sum(f => f.Cess), Tax = g.Sum(f => f.Tax),
                LegacyTax = g.Sum(f => f.Treatment == null ? f.Tax : 0m),
            })
            .ToListAsync(ct);

    /// <summary>Distinct documents per branch from the headers (sales invoices or purchases by date, returns by return date; cancelled excluded).</summary>
    public static async Task<Dictionary<Guid, int>> DocumentCountsAsync(SelloraDbContext db, TaxDocumentKind kind, DateOnly dateFrom, DateOnly dateTo, IReadOnlyCollection<Guid> branchIds, CancellationToken ct)
    {
        var rows = kind switch
        {
            TaxDocumentKind.Sale => await db.SalesInvoices.Where(d => d.Status != SalesStatus.Cancelled && d.InvoiceDate >= dateFrom && d.InvoiceDate <= dateTo && branchIds.Contains(d.BranchId))
                .GroupBy(d => d.BranchId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct),
            TaxDocumentKind.SaleReturn => await db.SalesReturns.Where(d => d.ReturnDate >= dateFrom && d.ReturnDate <= dateTo && branchIds.Contains(d.SalesInvoice.BranchId))
                .GroupBy(d => d.SalesInvoice.BranchId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct),
            TaxDocumentKind.Purchase => await db.PurchaseOrders.Where(d => d.Status != PurchaseStatus.Cancelled && d.PurchaseDate >= dateFrom && d.PurchaseDate <= dateTo && branchIds.Contains(d.BranchId))
                .GroupBy(d => d.BranchId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct),
            _ => await db.PurchaseReturns.Where(d => d.ReturnDate >= dateFrom && d.ReturnDate <= dateTo && branchIds.Contains(d.PurchaseOrder.BranchId))
                .GroupBy(d => d.PurchaseOrder.BranchId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct),
        };
        return rows.ToDictionary(r => r.Key, r => r.N);
    }

    // ------------------------------------------------------------------ GST summary (PD-D49: shared by the screen and the print endpoint)

    public const int MaxDays = 366;

    private static readonly TaxReportLimitationDto NoPartyGstin = new("NoPartyGstin",
        "Customers carry no GSTIN yet, so every outward supply is shown as B2C (GSTR-1 B2CS). B2B invoices cannot be separated.");
    private static readonly TaxReportLimitationDto InputTaxAsInvoiced = new("InputTaxAsInvoiced",
        "Input tax is shown as invoiced on purchases, not as eligible ITC. Apply the eligibility and reversal rules when filing GSTR-3B.");

    /// <summary>Field errors of a missing or invalid period (the same messages for the screen and the print endpoint); empty = valid.</summary>
    public static IReadOnlyList<(string Field, string Message)> PeriodErrors(DateOnly? dateFrom, DateOnly? dateTo)
    {
        var errors = new List<(string, string)>();
        if (dateFrom is null) errors.Add(("dateFrom", "Choose the start date of the period."));
        if (dateTo is null) errors.Add(("dateTo", "Choose the end date of the period."));
        if (dateFrom is { } f && dateTo is { } t)
        {
            if (t < f) errors.Add(("dateTo", "The end date cannot be before the start date."));
            else if (t.DayNumber - f.DayNumber + 1 > MaxDays) errors.Add(("dateTo", $"The period cannot be longer than {MaxDays} days."));
        }
        return errors;
    }

    /// <summary>The GST summary (GSTR-1 / GSTR-3B shaped). Rows are grouped in SQL, merged per GSTIN and ordered in C#.</summary>
    public static async Task<GstSummaryDto> GstSummaryAsync(SelloraDbContext db, DateOnly from, DateOnly to, Guid? branchId, CancellationToken ct)
    {
        var context = await LoadContextAsync(db, wantGst: true, branchId, ct);
        var ids = context.BranchIds;
        var sections = new (GstReportSection Section, TaxDocumentKind Kind, IQueryable<TaxLineFact> Facts)[]
        {
            (GstReportSection.Outward, TaxDocumentKind.Sale, SalesLines(db, from, to, ids)),
            (GstReportSection.OutwardReturn, TaxDocumentKind.SaleReturn, SalesReturnLines(db, from, to, ids)),
            (GstReportSection.Inward, TaxDocumentKind.Purchase, PurchaseLines(db, from, to, ids)),
            (GstReportSection.InwardReturn, TaxDocumentKind.PurchaseReturn, PurchaseReturnLines(db, from, to, ids)),
        };

        var groups = new Dictionary<GstReportSection, List<TaxDocumentGroup>>();
        var documents = new Dictionary<GstReportSection, Dictionary<Guid, int>>();
        foreach (var (section, kind, facts) in sections)
        {
            groups[section] = ids.Count == 0 ? [] : await GroupForDocuments(facts, ct);
            documents[section] = ids.Count == 0 ? [] : await DocumentCountsAsync(db, kind, from, to, ids, ct);
        }

        var stateIds = groups.Values.SelectMany(g => g).Where(g => g.StateId != null).Select(g => g.StateId!.Value).Distinct().ToList();
        var states = await LoadStatesAsync(db, stateIds, ct);

        // Merge the branches that share a GSTIN: a row is section x GSTIN x state x supply type x treatment x rate.
        var rows = new List<GstSummaryRowDto>();
        foreach (var (section, list) in groups)
        {
            rows.AddRange(list
                .GroupBy(g => (Gstin: context.GstinOf(g.BranchId), g.StateId, g.Place, g.Treatment, g.Rate))
                .Select(m =>
                {
                    var legacy = m.Key.Treatment is null;
                    var state = m.Key.StateId is { } sid && states.TryGetValue(sid, out var s) ? s : (Name: (string?)null, Code: (string?)null);
                    return new GstSummaryRowDto(
                        section, m.Key.Gstin, m.Key.StateId, state.Name, state.Code, m.Key.Place, m.Key.Treatment, m.Key.Rate, legacy,
                        m.Sum(g => g.Taxable),
                        legacy ? 0m : m.Sum(g => g.Cgst), legacy ? 0m : m.Sum(g => g.Sgst + g.Utgst), legacy ? 0m : m.Sum(g => g.Igst), legacy ? 0m : m.Sum(g => g.Cess),
                        legacy ? m.Sum(g => g.Tax) : 0m,
                        m.Sum(g => g.Documents)); // distinct per branch, branches never share documents
                }));
        }
        rows = rows.OrderBy(r => r.Section).ThenBy(r => r.Gstin, StringComparer.Ordinal).ThenBy(r => r.PlaceOfSupplyStateName, StringComparer.Ordinal)
            .ThenBy(r => r.SupplyType).ThenBy(r => r.IsLegacy).ThenBy(r => r.Treatment).ThenBy(r => r.RatePercent).ToList();

        var blocks = rows.Select(r => r.Gstin).Concat(documents.Values.SelectMany(d => d.Keys).Select(context.GstinOf)).Distinct().OrderBy(g => g, StringComparer.Ordinal)
            .Select(gstin =>
            {
                TaxReportAmountsDto Sum(GstReportSection s) => Amounts(rows.Where(r => r.Section == s && r.Gstin == gstin));
                var sectionTotals = Enum.GetValues<GstReportSection>().Select(s => new GstSectionTotalDto(
                    s, Sum(s), documents[s].Where(d => context.GstinOf(d.Key) == gstin).Sum(d => d.Value))).ToList();
                return new GstGstinBlockDto(gstin, sectionTotals,
                    Subtract(Sum(GstReportSection.Outward), Sum(GstReportSection.OutwardReturn)),
                    Subtract(Sum(GstReportSection.Inward), Sum(GstReportSection.InwardReturn)));
            }).ToList();

        return new GstSummaryDto(from, to, branchId, context.CurrencyCode, rows, blocks, [NoPartyGstin, InputTaxAsInvoiced]);
    }

    private static TaxReportAmountsDto Amounts(IEnumerable<GstSummaryRowDto> rows)
    {
        var list = rows.ToList();
        decimal cgst = list.Sum(r => r.Cgst), sgst = list.Sum(r => r.SgstUtgst), igst = list.Sum(r => r.Igst), cess = list.Sum(r => r.Cess), legacy = list.Sum(r => r.LegacyTax);
        return new TaxReportAmountsDto(list.Sum(r => r.TaxableValue), cgst, sgst, igst, cess, legacy, cgst + sgst + igst + cess + legacy);
    }

    private static TaxReportAmountsDto Subtract(TaxReportAmountsDto a, TaxReportAmountsDto b) => new(
        a.TaxableValue - b.TaxableValue, a.Cgst - b.Cgst, a.SgstUtgst - b.SgstUtgst, a.Igst - b.Igst, a.Cess - b.Cess, a.LegacyTax - b.LegacyTax, a.TotalTax - b.TotalTax);

    // ------------------------------------------------------------------ HSN summary and VAT summary (moved from TaxReportsController, PD-D49)

    public static readonly TaxReportLimitationDto NoPartyTaxRegistration = new("NoPartyTaxRegistration",
        "Customers and suppliers carry no tax registration number yet, so supplies cannot be split into B2B and B2C.");
    private static readonly TaxReportLimitationDto HsnNotRecorded = new("HsnNotRecorded",
        "Some lines predate HSN snapshots (or the product had none) and are listed under \"HSN not recorded\".");

    /// <summary>The HSN summary (GSTR-1 table 12): net of returns, merged per HSN x base unit x rate. The period must already be validated.</summary>
    public static async Task<HsnSummaryDto> HsnSummaryAsync(SelloraDbContext db, DateOnly from, DateOnly to, HsnDirection direction, Guid? branchId, CancellationToken ct)
    {
        var context = await LoadContextAsync(db, wantGst: true, branchId, ct);
        var ids = context.BranchIds;
        var sales = direction == HsnDirection.Sales;
        var lines = ids.Count == 0 ? [] : await GroupForHsn(sales ? SalesLines(db, from, to, ids) : PurchaseLines(db, from, to, ids), ct);
        var returns = ids.Count == 0 ? [] : await GroupForHsn(sales ? SalesReturnLines(db, from, to, ids) : PurchaseReturnLines(db, from, to, ids), ct);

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
        return new HsnSummaryDto(from, to, branchId, direction, context.CurrencyCode, rows, totals, limitations);
    }

    /// <summary>The VAT summary. The period must already be validated.</summary>
    public static async Task<VatSummaryDto> VatSummaryAsync(SelloraDbContext db, DateOnly from, DateOnly to, Guid? branchId, CancellationToken ct)
    {
        var context = await LoadContextAsync(db, wantGst: false, branchId, ct);
        var ids = context.BranchIds;
        var sections = new (VatReportSection Section, TaxDocumentKind Kind, IQueryable<TaxLineFact> Facts)[]
        {
            (VatReportSection.Output, TaxDocumentKind.Sale, SalesLines(db, from, to, ids)),
            (VatReportSection.OutputReturn, TaxDocumentKind.SaleReturn, SalesReturnLines(db, from, to, ids)),
            (VatReportSection.Input, TaxDocumentKind.Purchase, PurchaseLines(db, from, to, ids)),
            (VatReportSection.InputReturn, TaxDocumentKind.PurchaseReturn, PurchaseReturnLines(db, from, to, ids)),
        };

        var groups = new Dictionary<VatReportSection, List<TaxDocumentGroup>>();
        var documents = new Dictionary<VatReportSection, int>();
        foreach (var (section, kind, facts) in sections)
        {
            groups[section] = ids.Count == 0 ? [] : await GroupForDocuments(facts, ct);
            documents[section] = ids.Count == 0 ? 0 : (await DocumentCountsAsync(db, kind, from, to, ids, ct)).Values.Sum();
        }

        var regionIds = ids.Select(context.RegionOf).Where(r => r != null).Select(r => r!.Value).Distinct().ToList();
        var states = await LoadStatesAsync(db, regionIds, ct);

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

        return new VatSummaryDto(from, to, branchId, context.CurrencyCode, rows, totals,
            Net(VatReportSection.Output, VatReportSection.OutputReturn), Net(VatReportSection.Input, VatReportSection.InputReturn), [NoPartyTaxRegistration]);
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

    public static async Task<Dictionary<Guid, (string? Name, string? Code)>> LoadStatesAsync(SelloraDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        return (await db.States.AsNoTracking().Where(s => ids.Contains(s.Id)).Select(s => new { s.Id, s.Name, s.GstStateCode }).ToListAsync(ct))
            .ToDictionary(s => s.Id, s => (Name: (string?)s.Name, Code: s.GstStateCode));
    }

    /// <summary>The company's branches of one tax regime (a GST country, or any other for VAT; the branch's country, else the company's), with their GSTIN or tax registration and state.</summary>
    public static async Task<ReportContext> LoadContextAsync(SelloraDbContext db, bool wantGst, Guid? branchId, CancellationToken ct)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        var settings = await db.BusinessSettings.AsNoTracking().Where(s => s.CompanyId == companyId)
            .Select(s => new { s.Gstin, s.StateId, s.CountryId, Currency = s.BaseCurrency.Code }).SingleAsync(ct);
        var branches = await db.Branches.AsNoTracking().Where(b => b.CompanyId == companyId).Select(b => new { b.Id, b.Gstin, b.StateId, b.CountryId }).ToListAsync(ct);

        var countryIds = branches.Select(b => b.CountryId).Append(settings.CountryId).Where(c => c != null).Select(c => c!.Value).Distinct().ToList();
        var codes = await db.Countries.AsNoTracking().Where(c => countryIds.Contains(c.Id)).Select(c => new { c.Id, c.Code }).ToDictionaryAsync(c => c.Id, c => c.Code, ct);
        bool IsGst(Guid? countryId) => countryId is not { } id || !codes.TryGetValue(id, out var code) || string.Equals(code, "IN", StringComparison.OrdinalIgnoreCase); // no country: the legacy GST default

        var info = branches
            .Where(b => IsGst(b.CountryId ?? settings.CountryId) == wantGst && (branchId is null || b.Id == branchId))
            .ToDictionary(b => b.Id, b => new BranchInfo(b.Gstin ?? settings.Gstin, b.StateId ?? settings.StateId));
        return new ReportContext(settings.Currency, info);
    }

    public sealed record BranchInfo(string? Registration, Guid? RegionId);

    public sealed class ReportContext(string currencyCode, Dictionary<Guid, BranchInfo> branches)
    {
        public string CurrencyCode { get; } = currencyCode;
        public IReadOnlyList<Guid> BranchIds { get; } = branches.Keys.ToList();
        public string? GstinOf(Guid branchId) => branches.TryGetValue(branchId, out var b) ? b.Registration : null;
        public Guid? RegionOf(Guid branchId) => branches.TryGetValue(branchId, out var b) ? b.RegionId : null;
    }
}

internal enum TaxDocumentKind
{
    Sale,
    SaleReturn,
    Purchase,
    PurchaseReturn,
}
