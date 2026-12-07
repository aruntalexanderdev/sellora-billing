using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Search;

/// <summary>
/// Products by name (2+ characters), SKU, or exact barcode of an active product unit (BR7, BR8, BR14). Rows carry no price or cost (AC30).
/// <see cref="SearchGroup.BarcodeProductId"/> is set when exactly one product owns the barcode (the SPA jumps to it).
/// </summary>
public sealed class ProductSearchProvider(SelloraDbContext db) : ISearchProvider
{
    public string Type => SearchTypes.Products;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["Inventory.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.CompanyWide;

    public async Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct)
    {
        // Exact barcode on active units (served by IX_ProductUnits_CompanyId_Barcode). The company filter applies automatically.
        var text = query.Text;
        var barcodeProducts = await db.ProductUnits.AsNoTracking()
            .Where(u => u.IsActive && u.Barcode == text)
            .Select(u => u.ProductId).Distinct().Take(2).ToListAsync(ct);

        var matchName = query.Length >= 2;
        var forms = query.ExactForms;
        var group = await SearchTiers.CollectAsync(query, 1, async (pattern, exclude, take, token) =>
        {
            // Barcode hits are exact lookups: they join tier 1 only (the exact pattern is the first one asked, with nothing collected yet).
            var includeBarcode = exclude.Count == 0 && pattern == query.ExactPattern;
            var products = db.Products.AsNoTracking().Where(p => !exclude.Contains(p.Id));
            var exact = pattern == query.ExactPattern;
            // Tier 1: SKU by equality on the unique (CompanyId, Sku) B-tree; the name keeps ILIKE (trigram); prefix / contains use ILIKE for both.
            products = (matchName, includeBarcode, exact) switch
            {
                (true, true, true) => products.Where(p => forms.Contains(p.Sku)
                    || EF.Functions.ILike(p.Name, pattern, SearchQuery.EscapeChar) || barcodeProducts.Contains(p.Id)),
                (true, false, true) => products.Where(p => forms.Contains(p.Sku)
                    || EF.Functions.ILike(p.Name, pattern, SearchQuery.EscapeChar)),
                (false, true, true) => products.Where(p => forms.Contains(p.Sku) || barcodeProducts.Contains(p.Id)),
                (_, _, true) => products.Where(p => forms.Contains(p.Sku)),
                (true, true, false) => products.Where(p => EF.Functions.ILike(p.Sku, pattern, SearchQuery.EscapeChar)
                    || EF.Functions.ILike(p.Name, pattern, SearchQuery.EscapeChar) || barcodeProducts.Contains(p.Id)),
                (true, false, false) => products.Where(p => EF.Functions.ILike(p.Sku, pattern, SearchQuery.EscapeChar)
                    || EF.Functions.ILike(p.Name, pattern, SearchQuery.EscapeChar)),
                (false, true, false) => products.Where(p => EF.Functions.ILike(p.Sku, pattern, SearchQuery.EscapeChar) || barcodeProducts.Contains(p.Id)),
                _ => products.Where(p => EF.Functions.ILike(p.Sku, pattern, SearchQuery.EscapeChar)),
            };
            var rows = await products.OrderBy(p => p.Name).ThenBy(p => p.Id).Take(take)
                .Select(p => new { p.Id, p.Name, p.Sku, p.IsActive, BaseUnit = p.BaseUnit.ShortCode })
                .ToListAsync(token);
            return rows.Select(r => new SearchItemDto(r.Id, r.Name, r.Sku + " · " + r.BaseUnit, r.IsActive ? null : "Inactive", null, null)).ToList();
        }, ct);

        return group with { BarcodeProductId = barcodeProducts.Count == 1 ? barcodeProducts[0] : null };
    }
}
