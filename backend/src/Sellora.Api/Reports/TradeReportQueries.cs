using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Reports;

internal sealed record SalesReportFilter(string? Search, PaymentMethod? PaymentMethod, DateOnly? DateFrom, DateOnly? DateTo, Guid? BranchId);
internal sealed record ProfitReportFilter(DateOnly? DateFrom, DateOnly? DateTo, Guid? BranchId);

/// <summary>Sales and profit report queries (PD-D49), shared by the screen endpoints and the report print endpoints. Branch authorisation is the caller's job.</summary>
internal sealed class TradeReportQueries(SelloraDbContext db)
{
    private IQueryable<SalesInvoice> SalesQuery(SalesReportFilter f)
    {
        var query = db.SalesInvoices.Include(i => i.Customer).AsQueryable();
        if (f.BranchId is not null) query = query.Where(i => i.BranchId == f.BranchId);

        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim().ToLower();
            query = query.Where(i => i.InvoiceNo.ToLower().Contains(s) || i.Customer.Name.ToLower().Contains(s)
                || i.Lines.Any(l => l.Product.Name.ToLower().Contains(s) || l.Product.Sku.ToLower().Contains(s)));
        }
        if (f.PaymentMethod is not null) query = query.Where(i => i.PaymentMethod == f.PaymentMethod);
        if (f.DateFrom is not null) query = query.Where(i => i.InvoiceDate >= f.DateFrom);
        if (f.DateTo is not null) query = query.Where(i => i.InvoiceDate <= f.DateTo);
        return query;
    }

    public Task<int> CountSalesAsync(SalesReportFilter f, CancellationToken ct) => SalesQuery(f).CountAsync(ct);

    public async Task<PagedResult<SalesReportRowDto>> SalesAsync(SalesReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var query = SalesQuery(f);
        var total = await query.CountAsync(ct);
        IQueryable<SalesInvoice> ordered = query.OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.InvoiceNo);
        if (!paging.All) ordered = ordered.Skip((paging.Page - 1) * paging.PageSize).Take(paging.PageSize);
        var items = await ordered
            .Select(i => new SalesReportRowDto(
                i.Id, i.InvoiceNo, i.InvoiceDate, i.Customer.Name,
                i.Subtotal, i.TaxTotal, i.DiscountTotal, i.GrandTotal, i.PaidAmount, i.DueAmount, i.Status, i.BranchId, null, null,
                i.TaxableTotal ?? i.Subtotal - i.DiscountTotal)) // NULL on history (TP-4)
            .ToListAsync(ct);

        // Tax by component kind: one grouped query for the page. A row with no component (legacy) counts as Other; zero rows (non-taxable) add nothing.
        var pageIds = items.Select(i => i.Id).ToList();
        var byKind = (await db.SalesInvoiceLineTaxes.Where(t => pageIds.Contains(t.Line.SalesInvoiceId) && t.TaxAmount != 0m)
                .GroupBy(t => new { t.Line.SalesInvoiceId, Kind = t.TaxComponentId == null ? TaxComponentKind.Other : t.Kind })
                .Select(g => new { g.Key.SalesInvoiceId, g.Key.Kind, Amount = g.Sum(t => t.TaxAmount) })
                .ToListAsync(ct))
            .GroupBy(x => x.SalesInvoiceId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<SalesReportTaxDto>)g.OrderBy(x => x.Kind).Select(x => new SalesReportTaxDto(x.Kind, x.Amount)).ToList());

        var labels = await BranchLabels.LoadAsync(db, ct);
        items = items.Select(i => i with
        {
            BranchCode = labels.Code(i.BranchId), BranchName = labels.Name(i.BranchId),
            TaxByKind = byKind.GetValueOrDefault(i.Id) ?? [],
        }).ToList();

        return paging.All ? new PagedResult<SalesReportRowDto>(items, total, 1, total) : new PagedResult<SalesReportRowDto>(items, total, paging.Page, paging.PageSize);
    }

    public async Task<ProfitSummaryDto> ProfitAsync(ProfitReportFilter f, CancellationToken ct)
    {
        var query = db.SalesInvoices.Where(i => i.Status == SalesStatus.Completed).AsQueryable();
        if (f.BranchId is not null) query = query.Where(i => i.BranchId == f.BranchId);
        if (f.DateFrom is not null) query = query.Where(i => i.InvoiceDate >= f.DateFrom);
        if (f.DateTo is not null) query = query.Where(i => i.InvoiceDate <= f.DateTo);

        var invoiceCount = await query.CountAsync(ct);
        var lineTotals = await query.SelectMany(i => i.Lines)
            .Select(l => new { l.TaxableValue, l.CostOfGoodsSold })
            .ToListAsync(ct);

        // Returned goods come off both sides: their pre-tax value leaves revenue and their cost leaves COGS.
        var returned = await db.SalesReturnLines.Where(l => query.Any(i => i.Id == l.SalesReturn.SalesInvoiceId))
            .Select(l => new { l.TaxableValue, l.CostRestored }).ToListAsync(ct);

        var salesRevenue = lineTotals.Sum(l => l.TaxableValue) - returned.Sum(l => l.TaxableValue);
        var cogs = lineTotals.Sum(l => l.CostOfGoodsSold) - returned.Sum(l => l.CostRestored);
        var grossProfit = salesRevenue - cogs;
        var grossMarginPercent = salesRevenue > 0 ? Math.Round(grossProfit / salesRevenue * 100, 2) : (decimal?)null;

        return new ProfitSummaryDto(f.DateFrom, f.DateTo, invoiceCount, salesRevenue, cogs, grossProfit, grossMarginPercent, f.BranchId);
    }
}
