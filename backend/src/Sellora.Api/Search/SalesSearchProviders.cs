using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Api.Search;

/// <summary>Sales invoices by invoice number (BR14). Branch scope comes from the automatic branch filter. The customer name (snapshot) is shown only with Customers.View (GS-D11); no contact data. Amounts are in the company base currency.</summary>
public sealed class InvoiceSearchProvider(SelloraDbContext db) : ISearchProvider
{
    public string Type => SearchTypes.Invoices;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["Sales.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.BranchScoped;

    public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct)
    {
        var forms = query.ExactForms;
        string? currency = null;
        return SearchTiers.CollectAsync(query, 1, async (pattern, exclude, take, token) =>
        {
            // Tier 1 is an equality on the unique (CompanyId, InvoiceNo) B-tree; prefix / contains use the trigram index.
            var invoices = db.SalesInvoices.AsNoTracking().Where(i => !exclude.Contains(i.Id));
            invoices = pattern == query.ExactPattern
                ? invoices.Where(i => forms.Contains(i.InvoiceNo))
                : invoices.Where(i => EF.Functions.ILike(i.InvoiceNo, pattern, SearchQuery.EscapeChar));
            var rows = await invoices
                .OrderByDescending(i => i.InvoiceDate).ThenBy(i => i.Id)
                .Take(take)
                .Select(i => new { i.Id, i.InvoiceNo, i.InvoiceDate, i.GrandTotal, i.Status, i.CustomerName })
                .ToListAsync(token);
            if (rows.Count == 0) return [];
            currency ??= (await db.GetBaseCurrencyAsync(token)).Code;
            return rows.Select(r => new SearchItemDto(r.Id, r.InvoiceNo,
                scope.CanSeeCustomerNames ? r.CustomerName : "Customer", r.Status.ToString(), r.InvoiceDate, r.GrandTotal, currency)).ToList();
        }, ct);
    }
}

/// <summary>
/// Sales returns by return number or the original invoice number (BR14). Two separate queries (return-number match, original-invoice match) so each can use
/// its own index (an OR across the join defeats the trigram index); merged, de-duplicated, same ordering and limit.
/// </summary>
public sealed class SalesReturnSearchProvider(SelloraDbContext db) : ISearchProvider
{
    public string Type => SearchTypes.SalesReturns;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["Sales.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.BranchScoped;

    public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct)
    {
        var forms = query.ExactForms;
        string? currency = null;
        return SearchTiers.CollectAsync(query, 1, async (pattern, exclude, take, token) =>
        {
            var exact = pattern == query.ExactPattern;

            var byReturnNo = db.SalesReturns.AsNoTracking().Where(r => !exclude.Contains(r.Id));
            byReturnNo = exact
                ? byReturnNo.Where(r => forms.Contains(r.ReturnNo))
                : byReturnNo.Where(r => EF.Functions.ILike(r.ReturnNo, pattern, SearchQuery.EscapeChar));
            var first = await byReturnNo.OrderByDescending(r => r.ReturnDate).ThenBy(r => r.Id).Take(take)
                .Select(r => new { r.Id, r.ReturnNo, r.ReturnDate, r.Total, InvoiceNo = r.SalesInvoice.InvoiceNo })
                .ToListAsync(token);

            var byInvoice = db.SalesReturns.AsNoTracking().Where(r => !exclude.Contains(r.Id));
            byInvoice = exact
                ? byInvoice.Where(r => forms.Contains(r.SalesInvoice.InvoiceNo))
                : byInvoice.Where(r => EF.Functions.ILike(r.SalesInvoice.InvoiceNo, pattern, SearchQuery.EscapeChar));
            var second = await byInvoice.OrderByDescending(r => r.ReturnDate).ThenBy(r => r.Id).Take(take)
                .Select(r => new { r.Id, r.ReturnNo, r.ReturnDate, r.Total, InvoiceNo = r.SalesInvoice.InvoiceNo })
                .ToListAsync(token);

            var rows = first.Concat(second).DistinctBy(r => r.Id)
                .OrderByDescending(r => r.ReturnDate).ThenBy(r => r.Id).Take(take).ToList();
            if (rows.Count == 0) return [];
            currency ??= (await db.GetBaseCurrencyAsync(token)).Code;
            return rows.Select(r => new SearchItemDto(r.Id, r.ReturnNo, "Invoice " + r.InvoiceNo, null, r.ReturnDate, r.Total, currency)).ToList();
        }, ct);
    }
}
