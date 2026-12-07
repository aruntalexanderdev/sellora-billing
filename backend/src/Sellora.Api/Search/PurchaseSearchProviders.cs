using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Search;

/// <summary>Purchases by purchase number or supplier bill number (BR14). Supplier name is the document snapshot; no supplier contact data. Amounts are in the purchase currency.</summary>
public sealed class PurchaseSearchProvider(SelloraDbContext db) : ISearchProvider
{
    public string Type => SearchTypes.Purchases;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["Purchase.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.BranchScoped;

    public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct)
    {
        var forms = query.ExactForms;
        return SearchTiers.CollectAsync(query, 1, async (pattern, exclude, take, token) =>
        {
            var purchases = db.PurchaseOrders.AsNoTracking().Where(p => !exclude.Contains(p.Id));
            // Purchase number: equality on the unique B-tree in tier 1. The supplier bill number (free text) keeps ILIKE (trigram index).
            purchases = pattern == query.ExactPattern
                ? purchases.Where(p => forms.Contains(p.PurchaseNo)
                    || (p.SupplierInvoiceNumber != null && EF.Functions.ILike(p.SupplierInvoiceNumber, pattern, SearchQuery.EscapeChar)))
                : purchases.Where(p => EF.Functions.ILike(p.PurchaseNo, pattern, SearchQuery.EscapeChar)
                    || (p.SupplierInvoiceNumber != null && EF.Functions.ILike(p.SupplierInvoiceNumber, pattern, SearchQuery.EscapeChar)));
            var rows = await purchases
                .OrderByDescending(p => p.PurchaseDate).ThenBy(p => p.Id)
                .Take(take)
                .Select(p => new { p.Id, p.PurchaseNo, p.PurchaseDate, p.GrandTotal, p.Status, p.SupplierName, CurrencyCode = p.Currency.Code })
                .ToListAsync(token);
            return rows.Select(r => new SearchItemDto(r.Id, r.PurchaseNo, r.SupplierName, r.Status.ToString(), r.PurchaseDate, r.GrandTotal, r.CurrencyCode)).ToList();
        }, ct);
    }
}

/// <summary>Purchase returns by return number (BR14). Amounts are in the original purchase's currency.</summary>
public sealed class PurchaseReturnSearchProvider(SelloraDbContext db) : ISearchProvider
{
    public string Type => SearchTypes.PurchaseReturns;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["Purchase.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.BranchScoped;

    public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct)
    {
        var forms = query.ExactForms;
        return SearchTiers.CollectAsync(query, 1, async (pattern, exclude, take, token) =>
        {
            var returns = db.PurchaseReturns.AsNoTracking().Where(r => !exclude.Contains(r.Id));
            returns = pattern == query.ExactPattern
                ? returns.Where(r => forms.Contains(r.ReturnNo))
                : returns.Where(r => EF.Functions.ILike(r.ReturnNo, pattern, SearchQuery.EscapeChar));
            var rows = await returns
                .OrderByDescending(r => r.ReturnDate).ThenBy(r => r.Id)
                .Take(take)
                .Select(r => new { r.Id, r.ReturnNo, r.ReturnDate, r.Total, SupplierName = r.PurchaseOrder.SupplierName, CurrencyCode = r.PurchaseOrder.Currency.Code })
                .ToListAsync(token);
            return rows.Select(r => new SearchItemDto(r.Id, r.ReturnNo, r.SupplierName, null, r.ReturnDate, r.Total, r.CurrencyCode)).ToList();
        }, ct);
    }
}
