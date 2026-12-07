using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Search;

/// <summary>Sales invoices by invoice number (BR14). Branch scope comes from the automatic branch filter. The customer name (snapshot) is shown only with Customers.View (GS-D11); no contact data.</summary>
public sealed class InvoiceSearchProvider(SelloraDbContext db) : ISearchProvider
{
    public string Type => SearchTypes.Invoices;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["Sales.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.BranchScoped;

    public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct) =>
        SearchTiers.CollectAsync(query, 1, async (pattern, exclude, take, token) =>
        {
            var rows = await db.SalesInvoices.AsNoTracking()
                .Where(i => EF.Functions.ILike(i.InvoiceNo, pattern, SearchQuery.EscapeChar) && !exclude.Contains(i.Id))
                .OrderByDescending(i => i.InvoiceDate).ThenBy(i => i.Id)
                .Take(take)
                .Select(i => new { i.Id, i.InvoiceNo, i.InvoiceDate, i.GrandTotal, i.Status, i.CustomerName })
                .ToListAsync(token);
            return rows.Select(r => new SearchItemDto(r.Id, r.InvoiceNo,
                scope.CanSeeCustomerNames ? r.CustomerName : "Customer", r.Status.ToString(), r.InvoiceDate, r.GrandTotal)).ToList();
        }, ct);
}

/// <summary>Sales returns by return number or the original invoice number (BR14).</summary>
public sealed class SalesReturnSearchProvider(SelloraDbContext db) : ISearchProvider
{
    public string Type => SearchTypes.SalesReturns;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["Sales.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.BranchScoped;

    public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct) =>
        SearchTiers.CollectAsync(query, 1, async (pattern, exclude, take, token) =>
        {
            var rows = await db.SalesReturns.AsNoTracking()
                .Where(r => (EF.Functions.ILike(r.ReturnNo, pattern, SearchQuery.EscapeChar)
                        || EF.Functions.ILike(r.SalesInvoice.InvoiceNo, pattern, SearchQuery.EscapeChar))
                    && !exclude.Contains(r.Id))
                .OrderByDescending(r => r.ReturnDate).ThenBy(r => r.Id)
                .Take(take)
                .Select(r => new { r.Id, r.ReturnNo, r.ReturnDate, r.Total, InvoiceNo = r.SalesInvoice.InvoiceNo })
                .ToListAsync(token);
            return rows.Select(r => new SearchItemDto(r.Id, r.ReturnNo, "Invoice " + r.InvoiceNo, null, r.ReturnDate, r.Total)).ToList();
        }, ct);
}
