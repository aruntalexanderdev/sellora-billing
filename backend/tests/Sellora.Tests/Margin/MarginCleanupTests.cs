using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Pricing;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Margin;

/// <summary>R3c: a bulk run line references its product and unit, so a unit it names is locked like a priced one and deleting a product with no history takes its run lines with it.</summary>
public class MarginCleanupTests
{
    private static async Task<(MarginFixture F, Product Product, ProductUnit Unit, BulkPriceService Bulk)> WithRunAsync()
    {
        var f = await MarginFixture.CreateAsync();
        var p = await f.ProductAsync(); // never bought: the run skips it with "no cost"
        var perms = new FakeEffectivePermissions("Inventory.Price");
        var bulk = new BulkPriceService(f.Db, new PricingService(f.Db, null, perms, f.W.Resolver), perms, f.W.Resolver);
        await bulk.PreviewAsync(new BulkPreviewInput(PriceLevel.Retail, null, PriceChangeMethod.OverCost, 10m, null, null, new BulkFilters(), "Check"), f.UserId);
        return (f, p.Product, p.Unit, bulk);
    }

    [Fact]
    public async Task UnitNamedByARunLine_IsLockedAsPriced()
    {
        var (f, _, unit, _) = await WithRunAsync();

        var reasons = await ProductUnitUsage.GetLockReasonsAsync(f.Db, [await f.Db.ProductUnits.AsNoTracking().SingleAsync(u => u.Id == unit.Id)], default);

        Assert.Equal(ProductUnitUsage.Prices, reasons[unit.Id]);
    }

    [Fact]
    public async Task DeleteProduct_WithOnlyRunLines_Succeeds_AndRemovesThem()
    {
        var (f, product, _, _) = await WithRunAsync();

        Assert.True(await new ProductService(f.Db).DeleteProductAsync(product.Id, f.UserId, null));

        Assert.Empty(f.Db.PriceChangeBatchLines);
        Assert.Empty(f.Db.Products.Where(p => p.Id == product.Id));
    }
}
