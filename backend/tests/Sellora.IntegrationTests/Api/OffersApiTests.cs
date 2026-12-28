using System.Net;
using System.Text.Json;
using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.Api.BranchApiWorld;

namespace Sellora.IntegrationTests.Api;

/// <summary>R5a offers over HTTP on PostgreSQL with real branch roles: the approval round trip and its notifications (AC10-AC12), branch isolation (AC13), the company-only approval code
/// (AC14), xmin versions (409) and the JSON contract the screens use.</summary>
[Collection(PostgresCollection.Name)]
public class OffersApiTests(PostgresFixture postgres)
{
    private const string Route = "/api/v1/offers";
    private static int _seq;
    private static string N(string prefix) => prefix + Interlocked.Increment(ref _seq) + Guid.NewGuid().ToString("N")[..4];

    private sealed record Setup(BranchApiWorld W, Guid Kochi, Guid Thrissur, RestrictedUser KochiAdmin, RestrictedUser ThrissurAdmin);

    /// <summary>Two branches, each with a user whose only offer rights come from a branch role there.</summary>
    private async Task<Setup> SetupAsync()
    {
        var w = await GetAsync(postgres);
        var users = await RestrictedUserWorld.GetWorldAsync(postgres);
        var (kochi, _) = await w.NewBranchAsync();
        var (thrissur, _) = await w.NewBranchAsync();
        return new Setup(w, kochi, thrissur, await BranchAdminAsync(w, users, kochi), await BranchAdminAsync(w, users, thrissur));
    }

    private static async Task<RestrictedUser> BranchAdminAsync(BranchApiWorld w, RestrictedUserWorld users, Guid branch)
    {
        var none = await RoleAsync(w, new CreateRoleRequest(N("NoOffers"), null, ["Sales.View"]));
        var admin = await RoleAsync(w, new CreateRoleRequest(N("BranchOffers"), null, ["Offers.View", "Offers.Manage"], RoleScope.Branch, branch));
        var user = await users.CreateAsync("of", none, CompanyAccessScope.AssignedBranches, [branch], branch);
        Check(await w.SendAsync(HttpMethod.Post, $"/api/v1/users/{user.Id}/roles", new AssignRoleRequest(admin, "offers")), "assign branch role");
        return user;
    }

    private static async Task<Guid> RoleAsync(BranchApiWorld w, CreateRoleRequest request)
    {
        var response = await w.SendAsync(HttpMethod.Post, "/api/v1/roles", request);
        Check(response, "create role");
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    // For the Special level only: the host is shared, and a live offer at Retail would change the totals of other tests' sales.
    private static readonly string[] Levels = ["Special"];

    private static object Body(BranchApiWorld w, decimal value = 10m, uint? version = null, string name = "Evening Deal") => new
    {
        name, kind = "LinePercent", value, startsAt = "2026-01-01T00:00", endsAt = "2099-01-01T00:00", windowStart = "17:00", windowEnd = "19:00", weekdays = 31, allBranches = true, priceLevels = Levels,
        targets = new[] { new { targetType = "Product", productId = w.ProductId } }, version,
    };

    private static async Task<JsonElement> OkAsync(Task<HttpResponseMessage> send)
    {
        var response = await send;
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return await JsonAsync(response);
    }

    private static Guid Id(JsonElement detail) => detail.GetProperty("offer").GetProperty("id").GetGuid();
    private static uint Version(JsonElement detail) => detail.GetProperty("offer").GetProperty("version").GetUInt32();
    private static string Status(JsonElement detail) => detail.GetProperty("offer").GetProperty("status").GetString()!;
    private static string[] Actions(JsonElement detail) => detail.GetProperty("offer").GetProperty("actions").EnumerateArray().Select(a => a.GetString()!).ToArray();

    private static Task<HttpResponseMessage> CommandAsync(BranchApiWorld w, JsonElement detail, string command, HttpClient? client = null, Guid? branch = null) =>
        w.SendAsync(HttpMethod.Post, $"{Route}/{Id(detail)}/{command}", new { version = Version(detail), reason = "too high" }, branch, client);

    private static async Task<JsonElement> PendingAsync(Setup s)
    {
        var draft = await OkAsync(s.W.SendAsync(HttpMethod.Post, Route, Body(s.W), s.Kochi, s.KochiAdmin.Client));
        return await OkAsync(CommandAsync(s.W, draft, "submit", s.KochiAdmin.Client, s.Kochi));
    }

    private static async Task<List<string>> NotificationsAsync(BranchApiWorld w, Guid offerId, HttpClient? client = null, Guid? branch = null)
    {
        var page = await OkAsync(w.SendAsync(HttpMethod.Get, "/api/v1/notifications?tab=all&pageSize=50", branch: branch, client: client));
        return page.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("documentId").ValueKind == JsonValueKind.String && i.GetProperty("documentId").GetGuid() == offerId)
            .Select(i => i.GetProperty("type").GetString()!).ToList();
    }

    [Fact]
    public async Task BranchOffer_IsCreatedSubmittedApprovedAndEdited_AndTheRightPeopleAreTold()
    {
        var s = await SetupAsync();

        var created = await s.W.SendAsync(HttpMethod.Post, Route, Body(s.W), s.Kochi, s.KochiAdmin.Client);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var draft = await JsonAsync(created);
        var offer = draft.GetProperty("offer");
        Assert.Equal(("Draft", s.Kochi, false), (Status(draft), offer.GetProperty("branch").GetProperty("id").GetGuid(), offer.GetProperty("allBranches").GetBoolean()));
        Assert.StartsWith("2026-01-01T00:00", offer.GetProperty("startsAt").GetString());
        Assert.StartsWith("17:00", offer.GetProperty("windowStart").GetString());
        Assert.NotEqual("", offer.GetProperty("targets")[0].GetProperty("name").GetString());

        var pending = await OkAsync(CommandAsync(s.W, draft, "submit", s.KochiAdmin.Client, s.Kochi));
        Assert.Equal("Pending", Status(pending));
        Assert.Equal(["offer.approval-needed"], await NotificationsAsync(s.W, Id(draft)));            // the administrator, working in another branch
        Assert.Empty(await NotificationsAsync(s.W, Id(draft), s.KochiAdmin.Client, s.Kochi));

        var approved = await OkAsync(CommandAsync(s.W, pending, "approve"));
        Assert.Equal("Active", Status(approved));
        Assert.Equal(["offer.approved"], await NotificationsAsync(s.W, Id(draft), s.KochiAdmin.Client, s.Kochi));
        Assert.Empty(await NotificationsAsync(s.W, Id(draft), s.ThrissurAdmin.Client, s.Thrissur));

        var edited = await OkAsync(s.W.SendAsync(HttpMethod.Put, $"{Route}/{Id(draft)}", Body(s.W, 12m, Version(approved)), s.Kochi, s.KochiAdmin.Client));
        Assert.Equal("Pending", Status(edited));
        Assert.Equal(["offer.updated", "offer.approved", "offer.submitted", "offer.created"], edited.GetProperty("history").EnumerateArray().Select(h => h.GetProperty("action").GetString()!));
        Assert.All(edited.GetProperty("history").EnumerateArray(), h => Assert.NotEqual("", h.GetProperty("userName").GetString()));
    }

    [Fact]
    public async Task Reject_TellsTheBranch_WithTheReason()
    {
        var s = await SetupAsync();
        var pending = await PendingAsync(s);

        var rejected = await OkAsync(CommandAsync(s.W, pending, "reject"));

        Assert.Equal(("Rejected", "too high"), (Status(rejected), rejected.GetProperty("rejectionReason").GetString()));
        Assert.Equal(["offer.rejected"], await NotificationsAsync(s.W, Id(pending), s.KochiAdmin.Client, s.Kochi));
    }

    [Fact]
    public async Task AnotherBranch_Gets404ForEverything_AndNothingChanges()
    {
        var s = await SetupAsync();
        var pending = await PendingAsync(s);
        var url = $"{Route}/{Id(pending)}";
        Task<HttpResponseMessage> Thrissur(HttpMethod m, string route, object? body = null) => s.W.SendAsync(m, route, body, s.Thrissur, s.ThrissurAdmin.Client);
        var version = new { version = Version(pending), reason = "x" };

        Assert.Equal(HttpStatusCode.NotFound, (await Thrissur(HttpMethod.Get, url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Thrissur(HttpMethod.Put, url, Body(s.W, 99m, Version(pending)))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Thrissur(HttpMethod.Delete, url)).StatusCode);
        foreach (var command in new[] { "submit", "pause", "resume", "end" }) Assert.Equal(HttpStatusCode.NotFound, (await Thrissur(HttpMethod.Post, $"{url}/{command}", version)).StatusCode);
        Assert.DoesNotContain(Id(pending), (await OkAsync(Thrissur(HttpMethod.Get, Route + "?pageSize=100"))).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));

        var now = await OkAsync(s.W.SendAsync(HttpMethod.Get, url));
        Assert.Equal((Version(pending), "Pending"), (Version(now), Status(now)));
    }

    [Fact]
    public async Task ABranchRole_CannotApprove_AndCannotBeGivenTheRight()
    {
        var s = await SetupAsync();
        var pending = await PendingAsync(s);

        Assert.Equal(HttpStatusCode.Forbidden, (await CommandAsync(s.W, pending, "approve", s.KochiAdmin.Client, s.Kochi)).StatusCode);
        var role = await s.W.SendAsync(HttpMethod.Post, "/api/v1/roles", new CreateRoleRequest(N("Bad"), null, ["Offers.View", "Offers.Approve"], RoleScope.Branch, s.Kochi));
        Assert.Equal(HttpStatusCode.BadRequest, role.StatusCode);
    }

    [Fact]
    public async Task CompanyOffer_IsReadOnlyForABranch_WithoutItsHistory()
    {
        var s = await SetupAsync();
        var draft = await OkAsync(s.W.SendAsync(HttpMethod.Post, Route, Body(s.W, name: "Company Deal")));
        var active = await OkAsync(CommandAsync(s.W, draft, "submit"));
        Assert.Equal(("Active", JsonValueKind.Null), (Status(active), active.GetProperty("offer").GetProperty("branch").ValueKind));

        var seen = await OkAsync(s.W.SendAsync(HttpMethod.Get, $"{Route}/{Id(draft)}", branch: s.Kochi, client: s.KochiAdmin.Client));
        Assert.Empty(Actions(seen));
        Assert.Equal(0, seen.GetProperty("history").GetArrayLength());
        Assert.Equal(HttpStatusCode.Forbidden, (await CommandAsync(s.W, active, "pause", s.KochiAdmin.Client, s.Kochi)).StatusCode);
    }

    [Fact]
    public async Task AStaleVersion_Is409_AlsoWhenOnlyTheTargetsChanged()
    {
        var s = await SetupAsync();
        var category = (await OkAsync(s.W.SendAsync(HttpMethod.Post, "/api/v1/product-categories", new { code = N("OF").ToUpperInvariant(), name = N("Offers") }))).GetProperty("id").GetGuid();
        var draft = await OkAsync(s.W.SendAsync(HttpMethod.Post, Route, Body(s.W)));
        var changedTargets = new
        {
            name = "Evening Deal", kind = "LinePercent", value = 10m, startsAt = "2026-01-01T00:00", endsAt = "2099-01-01T00:00", windowStart = "17:00", windowEnd = "19:00", weekdays = 31, allBranches = true, priceLevels = Levels,
            targets = new object[] { new { targetType = "Product", productId = s.W.ProductId }, new { targetType = "Category", categoryId = category } }, version = Version(draft),
        };
        var updated = await OkAsync(s.W.SendAsync(HttpMethod.Put, $"{Route}/{Id(draft)}", changedTargets));
        Assert.Equal(2, updated.GetProperty("offer").GetProperty("targets").GetArrayLength());
        Assert.NotEqual(Version(draft), Version(updated));

        Assert.Equal(HttpStatusCode.Conflict, (await CommandAsync(s.W, draft, "submit")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CommandAsync(s.W, updated, "submit")).StatusCode);
    }

    [Fact]
    public async Task Create_InvalidTerms_Is400OnTheField_AndATimeZoneIsRefused()
    {
        var w = await GetAsync(postgres);
        var noTargets = await w.SendAsync(HttpMethod.Post, Route, new { name = "X", kind = "LinePercent", value = 10, startsAt = "2026-01-01T00:00", endsAt = "2099-01-01T00:00", allBranches = true });
        var zoned = await w.SendAsync(HttpMethod.Post, Route, new
        {
            name = "X", kind = "LinePercent", value = 10, startsAt = "2026-01-01T00:00:00Z", endsAt = "2099-01-01T00:00:00+05:30", allBranches = true, targets = new[] { new { targetType = "Product", productId = w.ProductId } },
        });

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (noTargets.StatusCode, zoned.StatusCode));
        Assert.Equal(["targets"], await ErrorFieldsAsync(noTargets));
        Assert.Equal(["endsat", "startsat"], (await ErrorFieldsAsync(zoned)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ItemPicker_FindsCategoriesProductsAndBarcodes_ForABranchUserWithoutInventoryRights()
    {
        var s = await SetupAsync();
        var (code, barcode) = (N("PK").ToUpperInvariant(), "890" + Random.Shared.NextInt64(1_000_000_000, 9_999_999_999));
        var category = (await OkAsync(s.W.SendAsync(HttpMethod.Post, "/api/v1/product-categories", new { code, name = code + " Snacks" }))).GetProperty("id").GetGuid();
        var product = Guid.NewGuid();
        await using (var db = s.W.Host.Database.CreateDbContext(s.W.CompanyId))
        {
            var known = db.ProductUnits.Single(u => u.Id == s.W.ProductUnitId);
            var source = db.Products.Single(p => p.Id == s.W.ProductId);
            db.Products.Add(new Product { Id = product, Sku = code + "-1", Name = code + " Chips", BaseUnitId = source.BaseUnitId, TaxId = source.TaxId, CategoryId = category });
            db.ProductUnits.Add(new ProductUnit { Id = Guid.NewGuid(), ProductId = product, UnitId = known.UnitId, IsBaseUnit = true, IsSellable = true, ConversionFactorToBase = 1m, Barcode = barcode });
            await db.SaveChangesAsync();
        }
        Task<JsonElement> Pick(string query) => OkAsync(s.W.SendAsync(HttpMethod.Get, $"{Route}/items?{query}", branch: s.Kochi, client: s.KochiAdmin.Client));

        var byName = await Pick("search=" + code.ToLowerInvariant());
        Assert.Equal((category, 1), (byName.GetProperty("categories")[0].GetProperty("id").GetGuid(), byName.GetProperty("categories")[0].GetProperty("productCount").GetInt32()));
        Assert.Equal((product, JsonValueKind.Null, false), (byName.GetProperty("products")[0].GetProperty("productId").GetGuid(), byName.GetProperty("products")[0].GetProperty("productUnitId").ValueKind, byName.GetProperty("exact").GetBoolean()));

        var scanned = await Pick($"search={barcode}&byUnit=true");
        Assert.Equal((product, true, JsonValueKind.String), (scanned.GetProperty("products")[0].GetProperty("productId").GetGuid(), scanned.GetProperty("exact").GetBoolean(), scanned.GetProperty("products")[0].GetProperty("productUnitId").ValueKind));
        Assert.Equal(HttpStatusCode.Forbidden, (await s.W.SendAsync(HttpMethod.Get, "/api/v1/products", branch: s.Kochi, client: s.KochiAdmin.Client)).StatusCode);

        Assert.Contains(category, (await Pick("")).GetProperty("categories").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()));
        Assert.Equal(1, (await Pick($"categoryId={category}")).GetProperty("products").GetArrayLength());
    }

    [Fact]
    public async Task List_FiltersAndCounts_AndTranslatesOnPostgres()
    {
        var s = await SetupAsync();
        await PendingAsync(s);

        var pending = await OkAsync(s.W.SendAsync(HttpMethod.Get, $"{Route}?status=Pending&branchId={s.Kochi}&kind=LinePercent&search=evening&pageSize=5"));

        Assert.Equal(1, pending.GetProperty("total").GetInt32());
        Assert.Equal(1, pending.GetProperty("counts").GetProperty("Pending").GetInt32());
        Assert.Equal(["Approve", "Reject", "Edit", "End"], pending.GetProperty("items")[0].GetProperty("actions").EnumerateArray().Select(a => a.GetString()!));
    }
}
