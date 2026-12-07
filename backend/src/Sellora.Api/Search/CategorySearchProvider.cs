using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Search;

/// <summary>
/// Product categories and subcategories in one group (GS-D31): name (2+ characters, trigram) or code (exact, also at one character).
/// Company-wide like products, so it needs Inventory.View. A subcategory row carries its category in <see cref="SearchItemDto.ParentId"/>
/// so the SPA can open the product list filtered by both. Categories are listed before subcategories within a tier.
/// </summary>
public sealed class CategorySearchProvider(SelloraDbContext db) : ISearchProvider
{
    public string Type => SearchTypes.Categories;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["Inventory.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.CompanyWide;

    public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct)
    {
        var matchName = query.Length >= 2;
        var forms = query.ExactForms;
        return SearchTiers.CollectAsync(query, 1, async (pattern, exclude, take, token) =>
        {
            var exact = pattern == query.ExactPattern;

            var categories = db.ProductCategories.AsNoTracking().Where(c => !exclude.Contains(c.Id));
            categories = (matchName, exact) switch
            {
                (true, true) => categories.Where(c => forms.Contains(c.Code) || EF.Functions.ILike(c.Name, pattern, SearchQuery.EscapeChar)),
                (false, true) => categories.Where(c => forms.Contains(c.Code)),
                (true, false) => categories.Where(c => EF.Functions.ILike(c.Code, pattern, SearchQuery.EscapeChar)
                    || EF.Functions.ILike(c.Name, pattern, SearchQuery.EscapeChar)),
                _ => categories.Where(c => EF.Functions.ILike(c.Code, pattern, SearchQuery.EscapeChar)),
            };
            var categoryRows = await categories.OrderBy(c => c.Name).ThenBy(c => c.Id).Take(take)
                .Select(c => new { c.Id, c.Name, c.Code, c.IsActive })
                .ToListAsync(token);

            var items = categoryRows
                .Select(c => new SearchItemDto(c.Id, c.Name, c.Code, c.IsActive ? null : "Inactive", null, null))
                .ToList();
            var remaining = take - items.Count;
            if (remaining <= 0) return items;

            var subcategories = db.ProductSubcategories.AsNoTracking().Where(s => !exclude.Contains(s.Id));
            subcategories = (matchName, exact) switch
            {
                (true, true) => subcategories.Where(s => forms.Contains(s.Code) || EF.Functions.ILike(s.Name, pattern, SearchQuery.EscapeChar)),
                (false, true) => subcategories.Where(s => forms.Contains(s.Code)),
                (true, false) => subcategories.Where(s => EF.Functions.ILike(s.Code, pattern, SearchQuery.EscapeChar)
                    || EF.Functions.ILike(s.Name, pattern, SearchQuery.EscapeChar)),
                _ => subcategories.Where(s => EF.Functions.ILike(s.Code, pattern, SearchQuery.EscapeChar)),
            };
            var subcategoryRows = await subcategories.OrderBy(s => s.Name).ThenBy(s => s.Id).Take(remaining)
                .Select(s => new { s.Id, s.Name, s.Code, s.IsActive, s.CategoryId, CategoryName = s.Category.Name })
                .ToListAsync(token);

            items.AddRange(subcategoryRows.Select(s => new SearchItemDto(
                s.Id, s.Name, s.CategoryName + " · " + s.Code, s.IsActive ? "Subcategory" : "Subcategory · Inactive", null, null,
                ParentId: s.CategoryId)));
            return items;
        }, ct);
    }
}
