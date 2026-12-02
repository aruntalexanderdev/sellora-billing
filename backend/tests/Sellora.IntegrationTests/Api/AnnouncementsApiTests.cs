using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.Api.BranchApiWorld;

namespace Sellora.IntegrationTests.Api;

/// <summary>
/// Notifications N3 (announcements) over the real pipeline on PostgreSQL: create / preview / recall through the API, the two-level targeting rule (AC35), the
/// 400 field mapping, idempotent create and recall, the recipient's bell (visible, then removed by recall; sender never sees it), and the company isolation of
/// every announcements action (a company-B caller gets 404 for A's announcement and a 400 for A's branch / role ids).
/// </summary>
[Collection(PostgresCollection.Name)]
public class AnnouncementsApiTests(PostgresFixture postgres)
{
    private const string Route = "/api/v1/announcements";

    private static readonly SemaphoreSlim IsolationGate = new(1, 1);
    private static IsolationWorld? _isolation;

    private async Task<IsolationWorld> IsolationAsync()
    {
        await IsolationGate.WaitAsync();
        try { return _isolation ??= await IsolationWorld.BuildAsync(postgres); }
        finally { IsolationGate.Release(); }
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string route, object? body = null, string? key = null)
    {
        var request = new HttpRequestMessage(method, route);
        if (body is not null) request.Content = JsonContent.Create(body, options: ApiHost.Json);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    private static object Create(Guid[]? branches = null, Guid[]? roles = null, string title = "Stock audit on Sunday", string message = "Please keep the aisles clear.",
        string priority = "Info", DateTimeOffset? scheduledAt = null, DateTimeOffset? expiresAt = null) =>
        new CreateAnnouncementRequest(title, message, priority, branches ?? [], roles ?? [], scheduledAt, expiresAt);

    private static Guid IdOf(JsonElement e) => e.GetProperty("id").GetGuid();

    private static async Task<List<string>> BellTitlesAsync(HttpClient client)
    {
        var json = await JsonAsync(await SendAsync(client, HttpMethod.Get, "/api/v1/notifications?tab=announcements&pageSize=100"));
        return json.GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("type").GetString() == "announcement")
            .Select(i => i.GetProperty("payload").GetProperty("title").GetString()!).ToList();
    }

    [Fact]
    public async Task Create_ReachesTheBranchRecipient_NeverTheSender_PreviewMatches_AndRecallRemovesItForTheReader()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (x, _) = await w.NewBranchAsync();
        var reader = await r.CreateAtAsync(x);
        var title = "Audit " + Guid.NewGuid().ToString("N")[..8];

        var preview = await SendAsync(w.Admin, HttpMethod.Post, Route + "/preview", new AnnouncementTargetsRequest([x], []));
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var previewCount = (await JsonAsync(preview)).GetProperty("recipientCount").GetInt32();
        Assert.True(previewCount >= 1);

        var created = await SendAsync(w.Admin, HttpMethod.Post, Route, Create([x], title: title), key: Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var dto = await JsonAsync(created);
        Assert.Equal("Active", dto.GetProperty("status").GetString());
        Assert.Equal(previewCount, dto.GetProperty("recipientCountAtSend").GetInt32());
        var id = IdOf(dto);

        Assert.Contains(title, await BellTitlesAsync(reader.Client));
        Assert.DoesNotContain(title, await BellTitlesAsync(w.Admin));

        var recall = await SendAsync(w.Admin, HttpMethod.Post, $"{Route}/{id}/recall", new RecallRequest("Wrong date"));
        Assert.Equal(HttpStatusCode.OK, recall.StatusCode);
        Assert.Equal("Recalled", (await JsonAsync(recall)).GetProperty("status").GetString());
        Assert.DoesNotContain(title, await BellTitlesAsync(reader.Client));

        // Idempotent: a second recall is 200 and writes no second audit event.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(w.Admin, HttpMethod.Post, $"{Route}/{id}/recall", new RecallRequest("Wrong date"))).StatusCode);
        await using var db = w.Host.Database.CreateDbContext();
        Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "announcement.recalled" && e.TargetId == id));
        var notificationId = await db.Announcements.Where(a => a.Id == id).Select(a => a.NotificationId).SingleAsync(); // Payload is jsonb: no LIKE
        var notification = await db.Notifications.SingleAsync(n => n.Id == notificationId);
        Assert.NotNull(notification.RevokedAt);
    }

    [Fact]
    public async Task Create_SameIdempotencyKey_ReturnsTheSameAnnouncement_AndStoresOne()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (x, _) = await w.NewBranchAsync();
        await r.CreateAtAsync(x);
        var key = Guid.NewGuid().ToString("N");
        var title = "Once " + key[..8];

        var first = await SendAsync(w.Admin, HttpMethod.Post, Route, Create([x], title: title), key: key);
        var second = await SendAsync(w.Admin, HttpMethod.Post, Route, Create([x], title: title), key: key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(IdOf(await JsonAsync(first)), IdOf(await JsonAsync(second)));
        await using var db = w.Host.Database.CreateDbContext();
        Assert.Equal(1, await db.Announcements.CountAsync(a => a.Title == title));
    }

    [Fact]
    public async Task BranchLevelSender_MayTargetOwnBranchOnly_AndMustNameABranch()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (x, _) = await w.NewBranchAsync(); var (y, _) = await w.NewBranchAsync();
        var sender = await r.CreateAtAsync(x);
        await r.CreateAtAsync(x);

        var other = await SendAsync(sender.Client, HttpMethod.Post, Route, Create([y]));
        var rolesOnly = await SendAsync(sender.Client, HttpMethod.Post, Route, Create(roles: [r.StaffRoleId]));
        var previewOther = await SendAsync(sender.Client, HttpMethod.Post, Route + "/preview", new AnnouncementTargetsRequest([y], []));
        var own = await SendAsync(sender.Client, HttpMethod.Post, Route, Create([x]));

        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
        Assert.Contains("branchids", await ErrorFieldsAsync(other));
        Assert.Equal(HttpStatusCode.BadRequest, rolesOnly.StatusCode);
        Assert.Contains("branchids", await ErrorFieldsAsync(rolesOnly));
        Assert.Equal(HttpStatusCode.BadRequest, previewOther.StatusCode);
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);
    }

    [Fact]
    public async Task CompanyLevelSender_RoleAtBranch_ReachesOnlyHoldersOfThatRoleThere()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (x, _) = await w.NewBranchAsync(); var (y, _) = await w.NewBranchAsync();
        var atX = await r.CreateAtAsync(x);
        var atY = await r.CreateAtAsync(y);
        var title = "Pair " + Guid.NewGuid().ToString("N")[..8];

        var created = await SendAsync(w.Admin, HttpMethod.Post, Route, Create([x], [r.StaffRoleId], title: title));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Contains(title, await BellTitlesAsync(atX.Client));
        Assert.DoesNotContain(title, await BellTitlesAsync(atY.Client));
    }

    [Fact]
    public async Task Create_InvalidInput_Is400OnTheRequestField()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (x, _) = await w.NewBranchAsync();
        await r.CreateAtAsync(x);
        var future = DateTimeOffset.UtcNow.AddDays(1);

        async Task Expect(object body, string field)
        {
            var response = await SendAsync(w.Admin, HttpMethod.Post, Route, body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains(field, await ErrorFieldsAsync(response));
        }

        await Expect(Create([x], title: "<b>Hi</b>"), "title");
        await Expect(Create([x], title: new string('t', 121)), "title");
        await Expect(Create([x], message: "x &#60; y"), "message");
        await Expect(Create([x], message: new string('m', 1001)), "message");
        await Expect(Create([x], priority: "Urgent"), "priority");
        await Expect(Create([Guid.NewGuid()]), "branchids");
        await Expect(Create([x], [Guid.NewGuid()]), "roleids");
        await Expect(Create([x], scheduledAt: DateTimeOffset.UtcNow.AddDays(-1)), "scheduledat");
        await Expect(Create([x], scheduledAt: future, expiresAt: future), "expiresat");
        await Expect(Create(), "recipients");
    }

    [Fact]
    public async Task Create_TargetingNobody_Is400OnRecipients()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (empty, _) = await w.NewBranchAsync(); // no member is allocated; company-wide members would still reach it, so aim at a role nobody holds there
        var unused = await w.Admin.PostAsJsonAsync("/api/v1/roles", new CreateRoleRequest("Nobody " + Guid.NewGuid().ToString("N")[..6], null, ["Masters.View"]), ApiHost.Json);
        Check(unused, "create unused role");

        var response = await SendAsync(w.Admin, HttpMethod.Post, Route, Create([empty], [IdOf(await JsonAsync(unused))]));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("recipients", await ErrorFieldsAsync(response));
    }

    [Fact]
    public async Task Recall_BySenderOrAdministrator_Works_ByAnotherHolder_Is403_AndUnknownIs404()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (x, _) = await w.NewBranchAsync();
        var sender = await r.CreateAtAsync(x);
        var colleague = await r.CreateAtAsync(x);

        var first = IdOf(await JsonAsync(await SendAsync(sender.Client, HttpMethod.Post, Route, Create([x], title: "S1 " + Guid.NewGuid().ToString("N")[..6]))));
        var second = IdOf(await JsonAsync(await SendAsync(sender.Client, HttpMethod.Post, Route, Create([x], title: "S2 " + Guid.NewGuid().ToString("N")[..6]))));

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(colleague.Client, HttpMethod.Post, $"{Route}/{first}/recall", new RecallRequest("mine now"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(sender.Client, HttpMethod.Post, $"{Route}/{first}/recall", new RecallRequest(" "))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(sender.Client, HttpMethod.Post, $"{Route}/{first}/recall", new RecallRequest("typo"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(w.Admin, HttpMethod.Post, $"{Route}/{second}/recall", new RecallRequest("admin override"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(w.Admin, HttpMethod.Post, $"{Route}/{Guid.NewGuid()}/recall", new RecallRequest("x"))).StatusCode);
    }

    [Fact]
    public async Task EveryAction_WithoutTheAnnouncePermission_Is403()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var nobody = await r.CreateAsync("dlg", r.DelegateRoleId, Sellora.Domain.Entities.CompanyAccessScope.CompanyWide);
        var id = Guid.NewGuid();

        foreach (var (method, route, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Get, Route, null), (HttpMethod.Get, $"{Route}/{id}", null),
            (HttpMethod.Post, Route + "/preview", new AnnouncementTargetsRequest([], [])),
            (HttpMethod.Post, Route, Create()), (HttpMethod.Post, $"{Route}/{id}/recall", new RecallRequest("x")),
        })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nobody.Client, method, route, body)).StatusCode);
        }
    }

    [Fact]
    public async Task List_ShowsOwnAnnouncements_AndAdministratorSeesAll()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (x, _) = await w.NewBranchAsync();
        var sender = await r.CreateAtAsync(x);
        var other = await r.CreateAtAsync(x);
        var mine = IdOf(await JsonAsync(await SendAsync(sender.Client, HttpMethod.Post, Route, Create([x], title: "Mine " + Guid.NewGuid().ToString("N")[..6]))));

        async Task<List<Guid>> Ids(HttpClient c) =>
            (await JsonAsync(await SendAsync(c, HttpMethod.Get, Route + "?pageSize=100"))).GetProperty("items").EnumerateArray().Select(IdOf).ToList();

        Assert.Contains(mine, await Ids(sender.Client));
        Assert.DoesNotContain(mine, await Ids(other.Client));
        Assert.Contains(mine, await Ids(w.Admin));
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(other.Client, HttpMethod.Get, $"{Route}/{mine}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(w.Admin, HttpMethod.Get, $"{Route}/{mine}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(w.Admin, HttpMethod.Get, Route + "?pageSize=101")).StatusCode);
    }

    [Fact]
    public async Task OtherCompanysAnnouncementAndIds_Are404Or400_AndNothingChanges()
    {
        var iso = await IsolationAsync();
        using var b = iso.Host.NewClient(iso.B.Token);
        var id = Guid.NewGuid();
        await using (var db = iso.Host.Database.CreateDbContext(iso.A.Company))
        {
            db.Announcements.Add(new Announcement
            {
                Id = id, CompanyId = iso.A.Company, Title = "A only", Message = "A only", Priority = "Info", SenderUserId = iso.A.UserId, SenderName = "A",
                Targets = [new AnnouncementTarget { Id = Guid.NewGuid(), CompanyId = iso.A.Company, AnnouncementId = id, Kind = "Branch", BranchId = iso.A.BranchId }],
            });
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(b, HttpMethod.Get, $"{Route}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(b, HttpMethod.Post, $"{Route}/{id}/recall", new RecallRequest("not mine"))).StatusCode);
        Assert.DoesNotContain(id, (await JsonAsync(await SendAsync(b, HttpMethod.Get, Route + "?pageSize=100"))).GetProperty("items").EnumerateArray().Select(IdOf));

        var preview = await SendAsync(b, HttpMethod.Post, Route + "/preview", new AnnouncementTargetsRequest([iso.A.BranchId], [iso.A.RoleId]));
        var create = await SendAsync(b, HttpMethod.Post, Route, Create([iso.A.BranchId]));
        Assert.Equal(HttpStatusCode.BadRequest, preview.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);

        await using var verify = iso.Host.Database.CreateDbContext(iso.A.Company);
        Assert.Null((await verify.Announcements.SingleAsync(a => a.Id == id)).RecalledAt);
    }
}
