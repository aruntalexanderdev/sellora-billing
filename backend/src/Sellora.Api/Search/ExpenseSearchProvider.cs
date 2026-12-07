using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Search;

/// <summary>Expenses by expense number (BR14). Branch scope (company-level rows have a null branch) comes from the automatic branch filter.</summary>
public sealed class ExpenseSearchProvider(SelloraDbContext db) : ISearchProvider
{
    public string Type => SearchTypes.Expenses;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["Expenses.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.BranchScoped;

    public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct) =>
        SearchTiers.CollectAsync(query, 1, async (pattern, exclude, take, token) =>
        {
            var rows = await db.Expenses.AsNoTracking()
                .Where(e => EF.Functions.ILike(e.ExpenseNo, pattern, SearchQuery.EscapeChar) && !exclude.Contains(e.Id))
                .OrderByDescending(e => e.ExpenseDate).ThenBy(e => e.Id)
                .Take(take)
                .Select(e => new { e.Id, e.ExpenseNo, e.ExpenseDate, e.Amount, e.Status, CategoryName = e.Category.Name })
                .ToListAsync(token);
            return rows.Select(r => new SearchItemDto(r.Id, r.ExpenseNo, r.CategoryName,
                r.Status == ExpenseStatus.Cancelled ? nameof(ExpenseStatus.Cancelled) : null, r.ExpenseDate, r.Amount)).ToList();
        }, ct);
}
