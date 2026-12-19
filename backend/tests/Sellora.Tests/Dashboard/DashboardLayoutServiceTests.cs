using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Dashboard;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Dashboard;

public class DashboardLayoutServiceTests
{
    private static readonly IReadOnlySet<string> All = DashboardWidgetCatalog.All.Select(w => w.Key).ToHashSet();
    private static readonly Guid UserA = Guid.NewGuid();
    private static readonly Guid UserB = Guid.NewGuid();

    private readonly DbContextOptions<SelloraDbContext> options = new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

    private SelloraDbContext Db(Guid? companyId = null) => new(options, companyId is null ? TestCompany.Context : TestCompany.For(companyId.Value), TestCompany.Branch);
    private static DashboardLayoutService Service(SelloraDbContext db) => new(db, NullLogger<DashboardLayoutService>.Instance);
    private static DashboardWidgetPlacement P(string key, string size = "S", JsonElement? settings = null) => new(key, size, settings);
    private static SaveDashboardLayoutInput Save(params DashboardWidgetPlacement[] w) => new(1, w);
    private static string[] Keys(DashboardLayoutResult r) => r.Widgets.Select(w => w.Key).ToArray();

    private static async Task<DomainValidationException> Fails(Task<DashboardLayoutResult> t) => await Assert.ThrowsAsync<DomainValidationException>(() => t);

    // ---- validation ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Save_UnknownKey_FailsOnWidgetKey()
    {
        using var db = Db();
        var ex = await Fails(Service(db).SaveAsync(UserA, Save(P("today-sales"), P("nope")), All));
        Assert.Equal("widgets[1].key", Assert.Single(ex.Errors).Field);
        Assert.False(await db.UserDashboardLayouts.AnyAsync());
    }

    [Fact]
    public async Task Save_SizeNotAllowed_FailsOnWidgetSize()
    {
        using var db = Db();
        var ex = await Fails(Service(db).SaveAsync(UserA, Save(P("today-sales", "L")), All));
        Assert.Equal("widgets[0].size", Assert.Single(ex.Errors).Field);
    }

    [Fact]
    public async Task Save_DuplicateKey_FailsOnSecondEntry()
    {
        using var db = Db();
        var ex = await Fails(Service(db).SaveAsync(UserA, Save(P("today-sales"), P("today-sales")), All));
        Assert.Equal("widgets[1].key", Assert.Single(ex.Errors).Field);
    }

    [Fact]
    public async Task Save_KeyNotPermitted_FailsOnWidgetKey()
    {
        using var db = Db();
        var permitted = All.Where(k => k != "stock-value").ToHashSet();
        var ex = await Fails(Service(db).SaveAsync(UserA, Save(P("stock-value")), permitted));
        Assert.Equal("widgets[0].key", Assert.Single(ex.Errors).Field);
    }

    [Theory]
    [InlineData("{\"a\":1}")]
    [InlineData("\"x\"")]
    [InlineData("[]")]
    public async Task Save_SettingsNotNullOrEmptyObject_FailsOnWidgetSettings(string json)
    {
        using var db = Db();
        var settings = JsonDocument.Parse(json).RootElement.Clone();
        var ex = await Fails(Service(db).SaveAsync(UserA, Save(P("today-sales", "S", settings)), All));
        Assert.Equal("widgets[0].settings", Assert.Single(ex.Errors).Field);
    }

    [Fact]
    public async Task Save_SettingsNullOrEmptyObject_Accepted()
    {
        using var db = Db();
        var empty = JsonDocument.Parse("{}").RootElement.Clone();
        var nul = JsonDocument.Parse("null").RootElement.Clone();
        var r = await Service(db).SaveAsync(UserA, Save(P("today-sales", "S", empty), P("customer-due", "S", nul)), All);
        Assert.Equal(["today-sales", "customer-due"], Keys(r));
    }

    [Fact]
    public async Task Save_WrongVersion_FailsOnVersion()
    {
        using var db = Db();
        var ex = await Fails(Service(db).SaveAsync(UserA, new SaveDashboardLayoutInput(2, [P("today-sales")]), All));
        Assert.Equal("version", Assert.Single(ex.Errors).Field);
    }

    [Fact]
    public async Task Save_TooManyWidgets_FailsOnWidgets()
    {
        using var db = Db();
        var many = Enumerable.Range(0, DashboardWidgetCatalog.All.Count + 1).Select(i => P("today-sales")).ToArray();
        var ex = await Fails(Service(db).SaveAsync(UserA, Save(many), All));
        Assert.Contains(ex.Errors, e => e.Field == "widgets");
    }

    [Fact]
    public async Task Save_SeveralProblems_ReportsAllFields()
    {
        using var db = Db();
        var ex = await Fails(Service(db).SaveAsync(UserA, new SaveDashboardLayoutInput(3, [P("nope"), P("today-sales", "L")]), All));
        Assert.Equal(["version", "widgets[0].key", "widgets[1].size"], ex.Errors.Select(e => e.Field).ToArray());
    }

    [Fact]
    public async Task Save_AllCatalogueWidgets_Accepted()
    {
        using var db = Db();
        var r = await Service(db).SaveAsync(UserA, Save(DashboardWidgetCatalog.All.Select(w => P(w.Key, w.DefaultSize)).ToArray()), All);
        Assert.Equal(DashboardWidgetCatalog.All.Count, r.Widgets.Count);
        Assert.False(r.IsDefault);
    }

    // ---- merge --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Save_HiddenStoredEntriesStayAtTheirRelativePosition()
    {
        using var db = Db();
        var all = Service(db);
        await all.SaveAsync(UserA, Save(P("today-sales"), P("stock-value"), P("customer-due"), P("low-stock", "M"), P("recent-sales", "M")), All);

        // Inventory.View is lost: stock-value and low-stock are hidden. The user saves a reordered layout.
        var noInventory = All.Where(k => k is not ("stock-value" or "low-stock")).ToHashSet();
        var visible = await all.GetAsync(UserA, noInventory);
        Assert.Equal(["today-sales", "customer-due", "recent-sales"], Keys(visible));
        await all.SaveAsync(UserA, Save(P("recent-sales", "M"), P("today-sales"), P("customer-due")), noInventory);

        // Back to full rights: stock-value follows today-sales' old anchor... which is now after recent-sales.
        var back = await all.GetAsync(UserA, All);
        // stored order was today-sales, [stock-value], customer-due, [low-stock], recent-sales; anchors are today-sales and customer-due.
        Assert.Equal(["recent-sales", "today-sales", "stock-value", "customer-due", "low-stock"], Keys(back));
    }

    [Fact]
    public async Task Save_HiddenEntryBeforeEveryKeptEntry_GoesFirst()
    {
        using var db = Db();
        var svc = Service(db);
        await svc.SaveAsync(UserA, Save(P("stock-value"), P("today-sales")), All);
        var noInventory = All.Where(k => k != "stock-value").ToHashSet();
        await svc.SaveAsync(UserA, Save(P("today-sales"), P("customer-due")), noInventory);
        Assert.Equal(["stock-value", "today-sales", "customer-due"], Keys(await svc.GetAsync(UserA, All)));
    }

    [Fact]
    public async Task Save_TwoAdjacentHiddenEntries_KeepTheirOrder()
    {
        using var db = Db();
        var svc = Service(db);
        await svc.SaveAsync(UserA, Save(P("today-sales"), P("stock-value"), P("low-stock", "M"), P("recent-sales", "M")), All);
        var noInventory = All.Where(k => k is not ("stock-value" or "low-stock")).ToHashSet();
        await svc.SaveAsync(UserA, Save(P("today-sales"), P("recent-sales", "L")), noInventory);
        Assert.Equal(["today-sales", "stock-value", "low-stock", "recent-sales"], Keys(await svc.GetAsync(UserA, All)));
    }

    [Fact]
    public async Task Save_PermittedWidgetRemovedByUser_IsDropped()
    {
        using var db = Db();
        var svc = Service(db);
        await svc.SaveAsync(UserA, Save(P("today-sales"), P("stock-value")), All);
        await svc.SaveAsync(UserA, Save(P("today-sales")), All);
        Assert.Equal(["today-sales"], Keys(await svc.GetAsync(UserA, All)));
    }

    [Fact]
    public async Task Save_UnknownStoredKey_IsDropped()
    {
        using var db = Db();
        db.UserDashboardLayouts.Add(new UserDashboardLayout
        {
            Id = Guid.NewGuid(), UserId = UserA,
            LayoutJson = "{\"widgets\":[{\"key\":\"retired\",\"size\":\"S\",\"settings\":null},{\"key\":\"today-sales\",\"size\":\"S\",\"settings\":null}]}",
        });
        await db.SaveChangesAsync();
        var svc = Service(db);
        await svc.SaveAsync(UserA, Save(P("today-sales")), All);
        Assert.DoesNotContain("retired", (await db.UserDashboardLayouts.SingleAsync()).LayoutJson);
    }

    // ---- get ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Get_NoRow_ReturnsTheDefaultLayoutOfEightWidgets()
    {
        using var db = Db();
        var r = await Service(db).GetAsync(UserA, All);
        Assert.True(r.IsDefault);
        Assert.Equal(1, r.Version);
        Assert.Equal(["pending-actions", "today-sales", "today-purchases", "stock-value", "customer-due", "low-stock", "recent-sales", "recent-purchases"], Keys(r));
        Assert.Equal(["L", "S", "S", "S", "S", "L", "M", "M"], r.Widgets.Select(w => w.Size).ToArray());
        Assert.Equal(10, r.Catalogue.Count);
    }

    [Fact]
    public async Task Get_NoRow_FiltersByPermittedKeys()
    {
        using var db = Db();
        var salesOnly = new HashSet<string> { "pending-actions", "today-sales", "customer-due", "recent-sales" };
        var r = await Service(db).GetAsync(UserA, salesOnly);
        Assert.Equal(["pending-actions", "today-sales", "customer-due", "recent-sales"], Keys(r));
        Assert.Equal(salesOnly.Count, r.Catalogue.Count);
    }

    [Fact]
    public async Task Get_EmptySavedLayout_IsNotDefault()
    {
        using var db = Db();
        var svc = Service(db);
        await svc.SaveAsync(UserA, Save(), All);
        var r = await svc.GetAsync(UserA, All);
        Assert.False(r.IsDefault);
        Assert.Empty(r.Widgets);
    }

    [Fact]
    public async Task Get_UnknownStoredKey_IsDroppedAndOthersRender()
    {
        using var db = Db();
        db.UserDashboardLayouts.Add(new UserDashboardLayout
        {
            Id = Guid.NewGuid(), UserId = UserA,
            LayoutJson = "{\"widgets\":[{\"key\":\"retired\",\"size\":\"S\"},{\"key\":\"low-stock\",\"size\":\"M\"}]}",
        });
        await db.SaveChangesAsync();
        var r = await Service(db).GetAsync(UserA, All);
        Assert.False(r.IsDefault);
        Assert.Equal(["low-stock"], Keys(r));
        Assert.Equal("M", r.Widgets[0].Size);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"widgets\":5}")]
    public async Task Get_UnparsableJson_ReturnsDefaultWithoutThrowing(string json)
    {
        using var db = Db();
        db.UserDashboardLayouts.Add(new UserDashboardLayout { Id = Guid.NewGuid(), UserId = UserA, LayoutJson = json });
        await db.SaveChangesAsync();
        var r = await Service(db).GetAsync(UserA, All);
        Assert.False(r.IsDefault);
        Assert.Equal(8, r.Widgets.Count);
    }

    [Fact]
    public async Task Get_SavedLayout_ShowsOnlyPermittedWidgets()
    {
        using var db = Db();
        var svc = Service(db);
        await svc.SaveAsync(UserA, Save(P("today-sales"), P("stock-value")), All);
        var r = await svc.GetAsync(UserA, All.Where(k => k != "stock-value").ToHashSet());
        Assert.Equal(["today-sales"], Keys(r));
        Assert.DoesNotContain(r.Catalogue, c => c.Key == "stock-value");
    }

    // ---- reset and isolation ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Reset_RemovesTheRowAndIsIdempotent()
    {
        using var db = Db();
        var svc = Service(db);
        await svc.ResetAsync(UserA); // no row: no error
        await svc.SaveAsync(UserA, Save(P("today-sales")), All);
        await svc.ResetAsync(UserA);
        await svc.ResetAsync(UserA);
        Assert.False(await db.UserDashboardLayouts.AnyAsync());
        Assert.True((await svc.GetAsync(UserA, All)).IsDefault);
    }

    [Fact]
    public async Task Save_TwiceForTheSameUser_UpdatesOneRow()
    {
        using var db = Db();
        var svc = Service(db);
        await svc.SaveAsync(UserA, Save(P("today-sales")), All);
        await svc.SaveAsync(UserA, Save(P("customer-due")), All);
        Assert.Equal(1, await db.UserDashboardLayouts.CountAsync());
        Assert.Equal(["customer-due"], Keys(await svc.GetAsync(UserA, All)));
    }

    [Fact]
    public async Task Layouts_AreIsolatedPerUser()
    {
        using var db = Db();
        var svc = Service(db);
        await svc.SaveAsync(UserA, Save(P("today-sales")), All);
        Assert.True((await svc.GetAsync(UserB, All)).IsDefault);
        await svc.ResetAsync(UserB);
        Assert.Equal(["today-sales"], Keys(await svc.GetAsync(UserA, All)));
    }

    [Fact]
    public async Task Layouts_AreIsolatedPerCompany()
    {
        using (var x = Db())
            await Service(x).SaveAsync(UserA, Save(P("today-sales")), All);
        using var y = Db(TestCompany.OtherId);
        var other = Service(y);
        Assert.True((await other.GetAsync(UserA, All)).IsDefault);
        await other.SaveAsync(UserA, Save(P("customer-due")), All);
        await other.ResetAsync(UserA);

        using var x2 = Db();
        Assert.Equal(["today-sales"], Keys(await Service(x2).GetAsync(UserA, All)));
    }
}
