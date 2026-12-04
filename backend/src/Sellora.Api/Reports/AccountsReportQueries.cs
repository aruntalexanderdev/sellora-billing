using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Api.Reports;

internal sealed record OutstandingReportFilter(string? Search, bool OnlyOutstanding, DateOnly? DateFrom, DateOnly? DateTo);

/// <summary>Customer outstanding report query (PD-D49), shared by the screen endpoint and the report print endpoint.</summary>
internal sealed class AccountsReportQueries(SelloraDbContext db)
{
    public async Task<OutstandingReportDto> CustomerOutstandingAsync(OutstandingReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var docs = db.SalesInvoices.AsQueryable();
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim().ToLower();
            docs = docs.Where(i => i.Customer.Name.ToLower().Contains(s));
        }
        if (f.DateFrom is not null) docs = docs.Where(i => i.InvoiceDate >= f.DateFrom);
        if (f.DateTo is not null) docs = docs.Where(i => i.InvoiceDate <= f.DateTo);

        var rows = await docs
            .GroupBy(i => new { i.CustomerId, i.Customer.Name })
            .Select(g => new
            {
                g.Key.CustomerId,
                g.Key.Name,
                Count = g.Count(i => i.Status == SalesStatus.Completed),
                Total = g.Where(i => i.Status == SalesStatus.Completed).Sum(i => i.GrandTotal),
                Returned = g.Where(i => i.Status == SalesStatus.Completed).Sum(i => i.ReturnedAmount),
                Paid = g.Where(i => i.Status == SalesStatus.Completed).Sum(i => i.PaidAmount),
                Outstanding = g.Where(i => i.Status == SalesStatus.Completed).Sum(i =>
                    i.GrandTotal - i.ReturnedAmount - i.PaidAmount < 0m ? 0m : i.GrandTotal - i.ReturnedAmount - i.PaidAmount),
                Credit = g.Sum(i => i.Status == SalesStatus.Cancelled ? i.PaidAmount
                    : i.PaidAmount - (i.GrandTotal - i.ReturnedAmount) > 0m ? i.PaidAmount - (i.GrandTotal - i.ReturnedAmount) : 0m),
                Unpaid = g.Count(i => i.Status == SalesStatus.Completed && i.PaidAmount <= 0 && i.GrandTotal - i.ReturnedAmount > 0),
                Partial = g.Count(i => i.Status == SalesStatus.Completed && i.PaidAmount > 0 && i.PaidAmount < i.GrandTotal - i.ReturnedAmount),
            })
            .ToListAsync(ct);

        var c = await db.GetBaseCurrencyAsync(ct);
        return ToOutstandingReport(
            rows.Select(r => new OutstandingRowDto(r.CustomerId, r.Name, r.Count, r.Total, r.Returned, r.Total - r.Returned, r.Paid,
                r.Outstanding, r.Credit, r.Unpaid, r.Partial, r.Count - r.Unpaid - r.Partial)).ToList(),
            f.OnlyOutstanding, paging, new BaseCurrencyDto(c.Code, c.Symbol, c.DecimalPrecision));
    }

    // Parties are grouped in the database and paged here: the totals must cover every party, not just the page.
    public static OutstandingReportDto ToOutstandingReport(List<OutstandingRowDto> all, bool onlyOutstanding, ReportPaging paging, BaseCurrencyDto baseCurrency)
    {
        var shown = all.Where(r => r.DocumentCount > 0 || r.CreditBalance > 0);
        if (onlyOutstanding) shown = shown.Where(r => r.Outstanding > 0);
        var ordered = shown.OrderByDescending(r => r.Outstanding).ThenBy(r => r.PartyName).ToList();

        var items = paging.All ? ordered : ordered.Skip((paging.Page - 1) * paging.PageSize).Take(paging.PageSize).ToList();
        return new OutstandingReportDto(
            items, ordered.Count, paging.All ? 1 : paging.Page, paging.All ? ordered.Count : paging.PageSize,
            ordered.Sum(r => r.Net), ordered.Sum(r => r.Paid), ordered.Sum(r => r.Outstanding), ordered.Sum(r => r.CreditBalance), baseCurrency);
    }
}
