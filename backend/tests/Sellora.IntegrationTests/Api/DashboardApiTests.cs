using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.Api.BranchApiWorld;

namespace Sellora.IntegrationTests.Api;

/// <summary>R4 dashboard over real HTTP on Postgres: widget permission checks (AC-10), Company view denial (AC-16), layout isolation (AC-12, AC-13), validation (AC-11) and the deprecated endpoint.</summary>
[Collection(PostgresCollection.Name)]
public class DashboardApiTests(PostgresFixture postgres)
{
    private const string Layout = "/api/v1/dashboard/layout";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static IsolationWorld? _isolation;

    private static Task<HttpResponseMessage> Put(HttpClient c, params (string Key, string Size)[] widgets) =>
        c.PutAsJsonAsync(Layout, new SaveDashboardLayoutRequest(1, widgets.Select(w => new DashboardWidgetPlacementDto(w.Key, w.Size)).ToList()), ApiHost.Json);

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadFromJsonAsync<JsonElement>(ApiHost.Json);
    }

    private static string[] Keys(JsonElement layout) => layout.GetProperty("widgets").EnumerateArray().Select(w => w.GetProperty("key").GetString()!).ToArray();

    [Fact]
    public async Task Widget_WithoutItsPermission_Is403_AndWithItIs200()
    {
        var w = (await RestrictedUserWorld.GetWorldAsync(postgres)).World;
        var salesOnly = await w.Host.LimitedClientAsync(w.Admin, "Sales.View");

        foreach (var denied in new[] { "today-purchases", "recent-purchases", "stock-value", "low-stock", "above-mrp-sales", "cost-variance" })
            Assert.Equal(HttpStatusCode.Forbidden, (await salesOnly.GetAsync($"/api/v1/dashboard/widgets/{denied}")).StatusCode);
        foreach (var allowed in new[] { "today-sales", "customer-due", "recent-sales" })
            Assert.Equal(HttpStatusCode.OK, (await salesOnly.GetAsync($"/api/v1/dashboard/widgets/{allowed}")).StatusCode);
    }

    [Fact]
    public async Task Layout_WithoutPermissions_ListsOnlyPermittedWidgets_AndRefusesOthersOnSave()
    {
        var w = (await RestrictedUserWorld.GetWorldAsync(postgres)).World;
        var salesOnly = await w.Host.LimitedClientAsync(w.Admin, "Sales.View");

        var layout = await Json(await salesOnly.GetAsync(Layout));
        Assert.True(layout.GetProperty("isDefault").GetBoolean());
        Assert.Equal(["pending-actions", "today-sales", "customer-due", "recent-sales"], Keys(layout));

        var rejected = await Put(salesOnly, ("stock-value", "S"));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("widgets[0].key", await rejected.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task WidgetCompanyView_ForBranchAssignedUser_Is403CompanyScopeDenied()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (a, _) = await w.NewBranchAsync(); var (b, _) = await w.NewBranchAsync();
        var user = await r.CreateAsync("dw", r.StaffRoleId, CompanyAccessScope.AssignedBranches, [a, b], primary: a);

        var denied = await w.SendAsync(HttpMethod.Get, "/api/v1/dashboard/widgets/today-sales?scope=company", branch: a, client: user.Client);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Contains("company_scope_denied", await denied.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(HttpMethod.Get, "/api/v1/dashboard/widgets/today-sales", branch: a, client: user.Client)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(HttpMethod.Get, "/api/v1/dashboard/widgets/today-sales?scope=company", client: w.Admin)).StatusCode);
        var invalid = await w.SendAsync(HttpMethod.Get, "/api/v1/dashboard/widgets/today-sales?scope=nope", client: w.Admin);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("scope_invalid", await invalid.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Layout_SavedByOneUser_IsNotVisibleToAnother_AndResetIsIdempotent()
    {
        var w = (await RestrictedUserWorld.GetWorldAsync(postgres)).World;
        var one = await w.Host.LimitedClientAsync(w.Admin, "Sales.View", "Purchase.View");
        var two = await w.Host.LimitedClientAsync(w.Admin, "Sales.View", "Purchase.View");

        var saved = await Json(await Put(one, ("recent-sales", "L"), ("today-sales", "M")));
        Assert.False(saved.GetProperty("isDefault").GetBoolean());
        Assert.Equal(["recent-sales", "today-sales"], Keys(saved));

        Assert.Equal(["recent-sales", "today-sales"], Keys(await Json(await one.GetAsync(Layout))));
        var other = await Json(await two.GetAsync(Layout));
        Assert.True(other.GetProperty("isDefault").GetBoolean());
        Assert.Equal(["pending-actions", "today-sales", "today-purchases", "customer-due", "recent-sales", "recent-purchases"], Keys(other));
        Assert.Equal(HttpStatusCode.NoContent, (await two.DeleteAsync(Layout)).StatusCode); // two has no row; one's layout stays
        Assert.Equal(["recent-sales", "today-sales"], Keys(await Json(await one.GetAsync(Layout))));

        Assert.Equal(HttpStatusCode.NoContent, (await one.DeleteAsync(Layout)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await one.DeleteAsync(Layout)).StatusCode);
        Assert.True((await Json(await one.GetAsync(Layout))).GetProperty("isDefault").GetBoolean());
    }

    [Fact]
    public async Task Layout_EmptyIsSavedAsNotDefault_AndBadRequestsLeaveItUnchanged()
    {
        var w = (await RestrictedUserWorld.GetWorldAsync(postgres)).World;
        var user = await w.Host.LimitedClientAsync(w.Admin, "Sales.View");
        var empty = await Json(await Put(user));
        Assert.False(empty.GetProperty("isDefault").GetBoolean());

        foreach (var bad in new[] { new[] { ("nope", "S") }, new[] { ("today-sales", "L") }, new[] { ("today-sales", "S"), ("today-sales", "S") } })
            Assert.Equal(HttpStatusCode.BadRequest, (await Put(user, bad)).StatusCode);
        var wrongVersion = await user.PutAsJsonAsync(Layout, new SaveDashboardLayoutRequest(2, []), ApiHost.Json);
        Assert.Equal(HttpStatusCode.BadRequest, wrongVersion.StatusCode);
        Assert.Contains("version", await wrongVersion.Content.ReadAsStringAsync());

        var after = await Json(await user.GetAsync(Layout));
        Assert.False(after.GetProperty("isDefault").GetBoolean());
        Assert.Empty(Keys(after));
    }

    [Fact]
    public async Task Layout_InAnotherCompany_IsSeparate()
    {
        await Gate.WaitAsync();
        try { _isolation ??= await IsolationWorld.BuildAsync(postgres); }
        finally { Gate.Release(); }
        var world = _isolation;
        using var a = world.Host.NewClient(world.A.Token);
        using var b = world.Host.NewClient(world.B.Token);

        Assert.Equal(["recent-sales"], Keys(await Json(await Put(a, ("recent-sales", "L")))));
        var seenByB = await Json(await b.GetAsync(Layout));
        Assert.True(seenByB.GetProperty("isDefault").GetBoolean());

        Assert.Equal(["customer-due"], Keys(await Json(await Put(b, ("customer-due", "S")))));
        Assert.Equal(["recent-sales"], Keys(await Json(await a.GetAsync(Layout))));

        Assert.Equal(HttpStatusCode.NoContent, (await a.DeleteAsync(Layout)).StatusCode);
        Assert.Equal(["customer-due"], Keys(await Json(await b.GetAsync(Layout))));
        await b.DeleteAsync(Layout);
    }

    [Fact]
    public async Task DeprecatedDashboard_StillReturnsTheSameFiguresAsTheWidgets_WithDeprecationHeader()
    {
        var w = (await RestrictedUserWorld.GetWorldAsync(postgres)).World;
        var (x, _) = await w.NewBranchAsync();
        await w.SaleAsync(x);

        var old = await w.SendAsync(HttpMethod.Get, "/api/v1/dashboard", branch: x, client: w.Admin);
        Assert.Equal(HttpStatusCode.OK, old.StatusCode);
        Assert.Equal("true", Assert.Single(old.Headers.GetValues("Deprecation")));
        var dto = await old.Content.ReadFromJsonAsync<JsonElement>(ApiHost.Json);

        async Task<JsonElement> Widget(string key) => await Json(await w.SendAsync(HttpMethod.Get, $"/api/v1/dashboard/widgets/{key}", branch: x, client: w.Admin));
        Assert.Equal(dto.GetProperty("todaysSales").ToString(), (await Widget("today-sales")).ToString());
        Assert.Equal(dto.GetProperty("todaysPurchases").ToString(), (await Widget("today-purchases")).ToString());
        Assert.Equal(dto.GetProperty("currentStockValue").GetDecimal(), (await Widget("stock-value")).GetProperty("amount").GetDecimal());
        Assert.Equal(dto.GetProperty("outstandingCustomerDue").GetDecimal(), (await Widget("customer-due")).GetProperty("amount").GetDecimal());
        Assert.Equal(dto.GetProperty("lowStockItems").ToString(), (await Widget("low-stock")).ToString());
        Assert.Equal(dto.GetProperty("recentSales").ToString(), (await Widget("recent-sales")).ToString());
        Assert.Equal(dto.GetProperty("recentPurchases").ToString(), (await Widget("recent-purchases")).ToString());
        Assert.Equal(1, (await Widget("today-sales")).GetProperty("transactionCount").GetInt32());

        var mrp = await Widget("above-mrp-sales");
        Assert.Equal(0, mrp.GetProperty("lineCount").GetInt32());
        var variance = await Widget("cost-variance");
        Assert.True(variance.TryGetProperty("from", out _) && variance.TryGetProperty("count", out _));
    }
}
