using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Search;

/// <summary>Purchases by purchase number or supplier bill number (BR14). Supplier name is the document snapshot; no supplier contact data.</summary>
public sealed class PurchaseSearchProvider(SelloraDbContext db) : ISearchProvider
{
    public string Type => SearchTypes.Purchases;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["Purchase.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.BranchScoped;

    public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct) =>
        SearchTiers.CollectAsync(query, 1, async (pattern, exclude, take, token) =>
        {
            var rows = await db.PurchaseOrders.AsNoTracking()
                .Where(p => (EF.Functions.ILike(p.PurchaseNo, pattern, SearchQuery.EscapeChar)
                        || (p.SupplierInvoiceNumber != null && EF.Functions.ILike(p.SupplierInvoiceNumber, pattern, SearchQuery.EscapeChar)))
                    && !exclude.Contains(p.Id))
                .OrderByDescending(p => p.PurchaseDate).ThenBy(p => p.Id)
                .Take(take)
                .Select(p => new { p.Id, p.PurchaseNo, p.PurchaseDate, p.GrandTotal, p.Status, p.SupplierName })
                .ToListAsync(token);
            return rows.Select(r => new SearchItemDto(r.Id, r.PurchaseNo, r.SupplierName, r.Status.ToString(), r.PurchaseDate, r.GrandTotal)).ToList();
        }, ct);
}

/// <summary>Purchase returns by return number (BR14).</summary>
public sealed class PurchaseReturnSearchProvider(SelloraDbContext db) : ISearchProvider
{
    public string Type => SearchTypes.PurchaseReturns;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["Purchase.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.BranchScoped;

    public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct) =>
        SearchTiers.CollectAsync(query, 1, async (pattern, exclude, take, token) =>
        {
            var rows = await db.PurchaseReturns.AsNoTracking()
                .Where(r => EF.Functions.ILike(r.ReturnNo, pattern, SearchQuery.EscapeChar) && !exclude.Contains(r.Id))
                .OrderByDescending(r => r.ReturnDate).ThenBy(r => r.Id)
                .Take(take)
                .Select(r => new { r.Id, r.ReturnNo, r.ReturnDate, r.Total, SupplierName = r.PurchaseOrder.SupplierName })
                .ToListAsync(token);
            return rows.Select(r => new SearchItemDto(r.Id, r.ReturnNo, r.SupplierName, null, r.ReturnDate, r.Total)).ToList();
        }, ct);
}
