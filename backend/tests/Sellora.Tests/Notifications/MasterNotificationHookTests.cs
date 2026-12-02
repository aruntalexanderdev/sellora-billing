using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Domain.Notifications;
using Sellora.Domain.Taxes;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TaxProfiles;

namespace Sellora.Tests.Notifications;

/// <summary>Master-data hook points not covered elsewhere (BR14, AC10, AC18, NT-D47, NT-D50): tax profile version, tax assignment + grouped clear, product create / update.</summary>
public class MasterNotificationHookTests
{
    private sealed record Setup(TaxWorld W, NotificationKit Kit, UserCompanyMembership Actor, UserCompanyMembership TaxViewer, UserCompanyMembership InventoryViewer, UserCompanyMembership SalesOnly)
    {
        public NotificationPublisher Publisher => Kit.Publisher(Actor);
    }

    private static async Task<Setup> NewAsync()
    {
        var w = await TaxWorld.CreateAsync("IN");
        var kit = new NotificationKit(w.Db);
        var actor = kit.CompanyWide("admin", "Tax.Manage", "Inventory.View").Membership;
        var tax = kit.CompanyWide("tax-viewer", "Tax.View").Membership;
        var inv = kit.CompanyWide("inv-viewer", "Inventory.View").Membership;
        var sales = kit.CompanyWide("sales", "Sales.View").Membership;
        await Task.Delay(10);
        return new Setup(w, kit, actor, tax, inv, sales);
    }

    private static async Task<List<NotificationItem>> ItemsAsync(Setup s, UserCompanyMembership m) =>
        (await s.Kit.Reader(m).ListAsync("masters", 1, 100)).Items.OrderBy(i => i.PublishedAt).ToList();

    [Fact]
    public async Task AddVersion_RaisesTaxFyiWithEffectiveDate_ForTaxHoldersOnly()
    {
        var s = await NewAsync();
        var profile = await s.W.ProfileAsync("GST-18");
        var effective = TaxWorld.Today.AddDays(30);
        await new TaxProfileService(s.W.Db, s.W.Clock, s.Publisher).AddVersionAsync(profile.Id, TaxWorld.Version(effective, await s.W.GstSetAsync(20m)), null);
        s.W.Db.ChangeTracker.Clear();

        var item = Assert.Single(await ItemsAsync(s, s.TaxViewer));
        Assert.Equal(NotificationTypes.TaxProfileVersionAdded, item.Type);
        Assert.Contains(effective.ToString("yyyy-MM-dd"), item.Payload); // AC10: the effective date
        Assert.Empty(await ItemsAsync(s, s.SalesOnly));
        Assert.Empty(await ItemsAsync(s, s.InventoryViewer));
    }

    [Fact]
    public async Task UpsertAssignment_CreatedThenChanged_RaisesTwo_UnchangedRaisesNone()
    {
        var s = await NewAsync();
        var category = await s.W.AddCategoryAsync("BEV", "Beverages");
        var gst5 = await s.W.ProfileAsync("GST-5");
        var gst18 = await s.W.ProfileAsync("GST-18");
        var service = new TaxAssignmentService(s.W.Db, s.W.Clock, s.Publisher);

        await service.UpsertAsync(new(TaxScope.Category, category.Id, s.W.India.Id, gst5.Id, null));
        await service.UpsertAsync(new(TaxScope.Category, category.Id, s.W.India.Id, gst5.Id, null)); // same profiles: nothing changed
        await service.UpsertAsync(new(TaxScope.Category, category.Id, s.W.India.Id, gst18.Id, null));
        s.W.Db.ChangeTracker.Clear();

        var items = await ItemsAsync(s, s.TaxViewer);
        Assert.Equal(2, items.Count);
        Assert.All(items, i => Assert.Equal(NotificationTypes.TaxAssignmentChanged, i.Type));
        Assert.Contains("\"change\":\"created\"", items[0].Payload);
        Assert.Contains("\"change\":\"changed\"", items[1].Payload);
        Assert.Empty(await ItemsAsync(s, s.SalesOnly));
    }

    [Fact]
    public async Task ClearRedundantOverrides_RaisesOneGroupedItemWithTheTrueCount_AndNothingWhenNoneCleared()
    {
        var s = await NewAsync();
        var gst18 = await s.W.ProfileAsync("GST-18");
        var service = new TaxAssignmentService(s.W.Db, s.W.Clock, s.Publisher);
        var a = await s.W.AddProductAsync("RA");
        var b = await s.W.AddProductAsync("RB");
        await service.UpsertAsync(new(TaxScope.Product, a.Id, s.W.India.Id, gst18.Id, gst18.Id)); // equal to the company default: redundant
        await service.UpsertAsync(new(TaxScope.Product, b.Id, s.W.India.Id, gst18.Id, gst18.Id));
        s.W.Db.ChangeTracker.Clear();
        var before = (await ItemsAsync(s, s.TaxViewer)).Count;

        Assert.Equal(0, await service.ClearRedundantOverridesAsync(s.W.Uae.Id)); // another country: no row, no item
        Assert.Equal(before, (await ItemsAsync(s, s.TaxViewer)).Count);

        Assert.Equal(2, await service.ClearRedundantOverridesAsync(s.W.India.Id));
        s.W.Db.ChangeTracker.Clear();

        var cleared = (await ItemsAsync(s, s.TaxViewer)).Where(i => i.Type == NotificationTypes.TaxAssignmentOverridesCleared).ToList();
        var item = Assert.Single(cleared); // AC18-style grouping: one item, not one per product
        Assert.Contains("\"count\":2", item.Payload);
    }

    [Fact]
    public async Task ProductCreateAndUpdate_RaiseInventoryFyis_WithOldToNewChanges_AndNotForOtherPermissions()
    {
        var s = await NewAsync();
        var service = new ProductService(s.W.Db, s.Publisher);
        UpsertProductInput Input(string name, decimal reorder) => new("NTF-1", name, null, null, s.W.Piece.Id, reorder,
            [new ProductUnitInputItem(null, s.W.Piece.Id, null, null, null, null, true, true, true, true, true)]);

        var product = await service.CreateProductAsync(Input("Pen", 5m));
        await service.UpdateProductAsync(product.Id, Input("Gel Pen", 8m));
        s.W.Db.ChangeTracker.Clear();

        var items = await ItemsAsync(s, s.InventoryViewer);
        Assert.Equal([NotificationTypes.ProductCreated, NotificationTypes.ProductUpdated], items.Select(i => i.Type).ToArray());
        Assert.Contains("\"field\":\"name\"", items[1].Payload);
        Assert.Contains("\"old\":\"Pen\"", items[1].Payload);
        Assert.Contains("\"new\":\"Gel Pen\"", items[1].Payload);
        Assert.Contains("\"field\":\"reorderLevel\"", items[1].Payload);
        Assert.DoesNotContain("\"field\":\"sku\"", items[1].Payload); // unchanged fields are not listed
        Assert.Empty(await ItemsAsync(s, s.SalesOnly));
        Assert.Empty(await ItemsAsync(s, s.TaxViewer));
    }
}
