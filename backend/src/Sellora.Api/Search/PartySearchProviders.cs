using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Search;

/// <summary>Customers by NAME only (GS-D11, BR16): phone, email, address and tax number are neither matched nor selected. Inactive customers are included with a badge (OQ6).</summary>
public sealed class CustomerSearchProvider(SelloraDbContext db) : ISearchProvider
{
    public string Type => SearchTypes.Customers;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["Customers.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.CompanyWide;

    public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct) =>
        SearchTiers.CollectAsync(query, 2, async (pattern, exclude, take, token) =>
        {
            var rows = await db.Customers.AsNoTracking()
                .Where(c => EF.Functions.ILike(c.Name, pattern, SearchQuery.EscapeChar) && !exclude.Contains(c.Id))
                .OrderBy(c => c.Name).ThenBy(c => c.Id)
                .Take(take)
                .Select(c => new { c.Id, c.Name, c.IsActive })
                .ToListAsync(token);
            return rows.Select(r => new SearchItemDto(r.Id, r.Name, null, r.IsActive ? null : "Inactive", null, null)).ToList();
        }, ct);
}

/// <summary>Suppliers by NAME only (BR16). Inactive suppliers are included with a badge (OQ6).</summary>
public sealed class SupplierSearchProvider(SelloraDbContext db) : ISearchProvider
{
    public string Type => SearchTypes.Suppliers;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["Suppliers.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.CompanyWide;

    public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct) =>
        SearchTiers.CollectAsync(query, 2, async (pattern, exclude, take, token) =>
        {
            var rows = await db.Suppliers.AsNoTracking()
                .Where(s => EF.Functions.ILike(s.Name, pattern, SearchQuery.EscapeChar) && !exclude.Contains(s.Id))
                .OrderBy(s => s.Name).ThenBy(s => s.Id)
                .Take(take)
                .Select(s => new { s.Id, s.Name, s.IsActive })
                .ToListAsync(token);
            return rows.Select(r => new SearchItemDto(r.Id, r.Name, null, r.IsActive ? null : "Inactive", null, null)).ToList();
        }, ct);
}
