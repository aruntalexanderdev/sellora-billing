using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.Ai;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Notifications;

/// <summary>
/// Announcements (notifications N3, AC34-AC41) on EF InMemory: targeting rules (branch-level holders, company-level, role x branch), the 0-recipient refusal,
/// 400 field mapping, schedule / expiry visibility, recall (sender / Administrator / other, reader removal, audit, idempotent), idempotent create, the
/// preview equalling the actual reach, and the announcement audience keys of <see cref="NotificationAccessService"/>.
/// </summary>
public class AnnouncementServiceTests
{
    private const string Announce = "Notifications.Announce";

    private sealed class Fixture
    {
        public RbacWorld W { get; } = new();
        public NotificationKit Kit { get; }
        public Fixture() => Kit = new NotificationKit(W.Db);

        private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 1024 });

        public AnnouncementService Service(UserCompanyMembership m, IBranchContext? access = null)
        {
            var ctx = NotificationKit.Context(m);
            return new AnnouncementService(W.Db, ctx, new EffectivePermissionService(W.Db, _cache, ctx), Kit.Publisher(m), access ?? BranchContext.Unrestricted());
        }

        public (User, UserCompanyMembership) Admin(string name = "admin") => Kit.Member(name, CompanyAccessScope.CompanyWide, [W.Administrator]);

        /// <summary>A company-wide member holding Announce through a company role (company-level sender).</summary>
        public (User, UserCompanyMembership) CompanyLevelSender(string name = "sender") => Kit.CompanyWide(name, Announce);

        public (User, UserCompanyMembership) BranchSender(string name, params Guid[] branches) => Kit.BranchMember(name, [Announce], branches);

        public async Task<int> BellAsync(UserCompanyMembership m) => (await Kit.Reader(m).ListAsync("announcements", 1, 50)).Total;
    }

    private static CreateAnnouncementInput Input(Guid[]? branches = null, Guid[]? roles = null, string title = "Stock audit on Sunday", string message = "Keep aisles clear.",
        string priority = "Info", DateTimeOffset? scheduledAt = null, DateTimeOffset? expiresAt = null, string? key = null) =>
        new(title, message, priority, branches ?? [], roles ?? [], scheduledAt, expiresAt, key);

    private static async Task<DomainValidationException> RefusedAsync(Func<Task> act) => await Assert.ThrowsAsync<DomainValidationException>(act);

    // ------------------------------------------------------------------ targeting and reach (AC35, AC36, AC41, NT-D48)

    [Fact]
    public async Task Create_BranchTarget_ReachesBranchMembersAndCompanyWideMembers_NotOtherBranches_NotTheSender()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        var (_, atB1) = f.Kit.BranchMember("b1", ["Sales.View"], f.W.B1.Id);
        var (_, atB2) = f.Kit.BranchMember("b2", ["Sales.View"], f.W.B2.Id);
        var (_, wide) = f.Kit.CompanyWide("wide", "Sales.View");
        var (_, admin) = f.Admin();

        var item = await f.Service(sender).CreateAsync(Input([f.W.B1.Id]));

        Assert.Equal(AnnouncementStatuses.Active, item.Status);
        Assert.Equal(3, item.RecipientCountAtSend); // atB1, wide, admin (NT-D48)
        Assert.Equal(1, await f.BellAsync(atB1));
        Assert.Equal(0, await f.BellAsync(atB2));
        Assert.Equal(1, await f.BellAsync(wide));
        Assert.Equal(1, await f.BellAsync(admin));
        Assert.Equal(0, await f.BellAsync(sender)); // AC41 / BR5
    }

    [Fact]
    public async Task Create_RoleTarget_ReachesEveryHolderOfTheRole_AtAnyBranch()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        var cashier = f.Kit.CompanyRole("cashier", "Sales.View");
        var (_, c1) = f.Kit.Member("c1", CompanyAccessScope.AssignedBranches, [cashier], f.W.B1.Id);
        var (_, c2) = f.Kit.Member("c2", CompanyAccessScope.AssignedBranches, [cashier], f.W.B2.Id);
        var (_, other) = f.Kit.BranchMember("other", ["Sales.View"], f.W.B1.Id);

        var item = await f.Service(sender).CreateAsync(Input(roles: [cashier.Id]));

        Assert.Equal(2, item.RecipientCountAtSend);
        Assert.Equal(1, await f.BellAsync(c1));
        Assert.Equal(1, await f.BellAsync(c2));
        Assert.Equal(0, await f.BellAsync(other));
    }

    [Fact]
    public async Task Create_RoleAtBranch_ReachesOnlyUsersHoldingThatRoleAtThatBranch()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        var cashier = f.Kit.CompanyRole("cashier", "Sales.View");
        var branchRoleAtB1 = f.Kit.BranchRole("manager-b1", f.W.B1.Id, "Sales.View");
        var branchRoleAtB2 = f.Kit.BranchRole("manager-b2", f.W.B2.Id, "Sales.View");
        var (_, cashierB1) = f.Kit.Member("cashier-b1", CompanyAccessScope.AssignedBranches, [cashier], f.W.B1.Id);
        var (_, cashierB2) = f.Kit.Member("cashier-b2", CompanyAccessScope.AssignedBranches, [cashier], f.W.B2.Id);
        var (_, cashierWide) = f.Kit.Member("cashier-wide", CompanyAccessScope.CompanyWide, [cashier]);
        var (_, managerB1) = f.Kit.Member("manager-1", CompanyAccessScope.AssignedBranches, [branchRoleAtB1], f.W.B1.Id);
        var (_, managerB2) = f.Kit.Member("manager-2", CompanyAccessScope.AssignedBranches, [branchRoleAtB2], f.W.B2.Id);

        await f.Service(sender).CreateAsync(Input([f.W.B1.Id], [cashier.Id, branchRoleAtB1.Id])); // AC36: cashier at B1, manager-b1 at B1

        Assert.Equal(1, await f.BellAsync(cashierB1));
        Assert.Equal(0, await f.BellAsync(cashierB2));
        Assert.Equal(1, await f.BellAsync(cashierWide)); // company role x every accessible branch
        Assert.Equal(1, await f.BellAsync(managerB1));
        Assert.Equal(0, await f.BellAsync(managerB2));
    }

    [Fact]
    public async Task Preview_EqualsTheActualReach_AndExcludesTheSender()
    {
        var f = new Fixture();
        var (_, sender) = f.Admin();
        var (_, a) = f.Kit.BranchMember("a", ["Sales.View"], f.W.B1.Id);
        var (_, b) = f.Kit.BranchMember("b", ["Sales.View"], f.W.B1.Id, f.W.B2.Id);
        f.Kit.BranchMember("c", ["Sales.View"], f.W.B2.Id);
        f.Kit.CompanyWide("w", "Sales.View");
        var service = f.Service(sender);

        var preview = await service.PreviewAsync([f.W.B1.Id], []);
        var item = await service.CreateAsync(Input([f.W.B1.Id]));

        Assert.Equal(3, preview); // a, b, w - not the sender (also company-wide)
        Assert.Equal(preview, item.RecipientCountAtSend);
        var reached = new[] { a, b }.Sum(m => f.BellAsync(m).Result);
        Assert.Equal(2, reached);
        Assert.Equal(0, await service.PreviewAsync([], []));
    }

    [Fact]
    public async Task Create_ReachingNobody_IsRefusedOnRecipients_AndStoresNothing()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        var unused = f.Kit.CompanyRole("nobody-holds-this", "Sales.View");

        var ex = await RefusedAsync(() => f.Service(sender).CreateAsync(Input(roles: [unused.Id])));

        Assert.Equal("recipients", ex.Field);
        Assert.Equal(0, await f.W.Db.Announcements.CountAsync());
        Assert.Equal(0, await f.W.Db.Notifications.CountAsync());
    }

    [Fact]
    public async Task Create_BranchLevelSender_MayTargetOnlyOwnBranches_AndMustNameOne()
    {
        var f = new Fixture();
        var (_, sender) = f.BranchSender("bs", f.W.B1.Id);
        var role = f.Kit.CompanyRole("any", "Sales.View");
        f.Kit.Member("peer", CompanyAccessScope.AssignedBranches, [role], f.W.B1.Id);
        f.Kit.BranchMember("far", ["Sales.View"], f.W.B2.Id);
        var service = f.Service(sender);

        Assert.Equal("branchIds", (await RefusedAsync(() => service.CreateAsync(Input([f.W.B2.Id])))).Field); // AC35: another branch
        Assert.Equal("branchIds", (await RefusedAsync(() => service.CreateAsync(Input([f.W.B1.Id, f.W.B2.Id])))).Field);
        Assert.Equal("branchIds", (await RefusedAsync(() => service.CreateAsync(Input(roles: [role.Id])))).Field); // roles only: no branch named
        Assert.Equal("branchIds", (await RefusedAsync(() => service.PreviewAsync([f.W.B2.Id], []))).Field);

        var item = await service.CreateAsync(Input([f.W.B1.Id])); // own branch succeeds
        Assert.Equal(1, item.RecipientCountAtSend);
        var paired = await service.CreateAsync(Input([f.W.B1.Id], [role.Id]));
        Assert.Equal(1, paired.RecipientCountAtSend); // role x own branch: only the peer
    }

    [Fact]
    public async Task Create_CompanyLevelSender_MayTargetAnyBranchAndRole()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        f.Kit.BranchMember("far", ["Sales.View"], f.W.B2.Id);

        var item = await f.Service(sender).CreateAsync(Input([f.W.B2.Id, f.W.B1.Id]));

        Assert.Equal(1, item.RecipientCountAtSend);
        Assert.Equal([f.W.B2.Id, f.W.B1.Id], item.BranchIds);
    }

    // ------------------------------------------------------------------ validation (AC37, AC37b)

    [Theory]
    [InlineData("title", "<b>Hello</b>", "ok", "Info")]
    [InlineData("title", "a < b", "ok", "Info")] // not a tag: allowed
    [InlineData("title", "", "ok", "Info")]
    [InlineData("title", "{121}", "ok", "Info")]
    [InlineData("message", "ok", "<script>x</script>", "Info")]
    [InlineData("message", "ok", "caf&#233;", "Info")]
    [InlineData("message", "ok", "", "Info")]
    [InlineData("message", "ok", "{1001}", "Info")]
    [InlineData("priority", "ok", "ok", "Urgent")]
    [InlineData("priority", "ok", "ok", "")]
    public async Task Create_InvalidText_IsRefusedOnTheField(string field, string title, string message, string priority)
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        f.Kit.CompanyWide("reader", "Sales.View");
        string Expand(string v) => v == "{121}" ? new string('t', 121) : v == "{1001}" ? new string('m', 1001) : v;

        if (title == "a < b") // plain comparison text is fine
        {
            var ok = await f.Service(sender).CreateAsync(Input([f.W.B1.Id], title: title, message: message, priority: priority));
            Assert.Equal("a < b", ok.Title);
            return;
        }

        var ex = await RefusedAsync(() => f.Service(sender).CreateAsync(Input([f.W.B1.Id], title: Expand(title), message: Expand(message), priority: priority)));

        Assert.Equal(field, ex.Field);
    }

    [Fact]
    public async Task Create_ExactlyAtTheLimits_Succeeds_AndTextIsTrimmed()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        f.Kit.CompanyWide("reader", "Sales.View");

        var item = await f.Service(sender).CreateAsync(Input([f.W.B1.Id], title: "  " + new string('t', 120) + "  ", message: new string('m', 1000), priority: "warning"));

        Assert.Equal(120, item.Title.Length);
        Assert.Equal(AnnouncementPriorities.Warning, item.Priority);
    }

    [Fact]
    public async Task Create_BadSchedule_UnknownTargets_AndNoTargets_AreRefusedOnTheirFields()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        f.Kit.CompanyWide("reader", "Sales.View");
        var service = f.Service(sender);
        var now = DateTimeOffset.UtcNow;

        Assert.Equal("scheduledAt", (await RefusedAsync(() => service.CreateAsync(Input([f.W.B1.Id], scheduledAt: now.AddHours(-1))))).Field);
        Assert.Equal("expiresAt", (await RefusedAsync(() => service.CreateAsync(Input([f.W.B1.Id], expiresAt: now.AddHours(-1))))).Field);
        Assert.Equal("expiresAt", (await RefusedAsync(() => service.CreateAsync(Input([f.W.B1.Id], scheduledAt: now.AddDays(2), expiresAt: now.AddDays(1))))).Field);
        Assert.Equal("branchIds", (await RefusedAsync(() => service.CreateAsync(Input([Guid.NewGuid()])))).Field);
        Assert.Equal("roleIds", (await RefusedAsync(() => service.CreateAsync(Input([f.W.B1.Id], [Guid.NewGuid()])))).Field);
        Assert.Equal("recipients", (await RefusedAsync(() => service.CreateAsync(Input()))).Field);
    }

    // ------------------------------------------------------------------ idempotency

    [Fact]
    public async Task Create_SameIdempotencyKey_ReturnsTheSameAnnouncement_AndStoresOne()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        var (_, reader) = f.Kit.CompanyWide("reader", "Sales.View");
        var service = f.Service(sender);

        var first = await service.CreateAsync(Input([f.W.B1.Id], key: "k-1"));
        var second = await service.CreateAsync(Input([f.W.B1.Id], key: "k-1"));

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, await f.W.Db.Announcements.CountAsync());
        Assert.Equal(1, await f.W.Db.Notifications.CountAsync());
        Assert.Equal(1, await f.BellAsync(reader));
    }

    // ------------------------------------------------------------------ schedule and expiry (AC38, AC39)

    [Fact]
    public async Task Create_Scheduled_IsHiddenUntilItsTime_ThenVisible()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        var (_, reader) = f.Kit.CompanyWide("reader", "Sales.View");

        var item = await f.Service(sender).CreateAsync(Input([f.W.B1.Id], scheduledAt: DateTimeOffset.UtcNow.AddMilliseconds(1500)));

        Assert.Equal(AnnouncementStatuses.Scheduled, item.Status);
        Assert.Equal(0, await f.BellAsync(reader));
        await Task.Delay(1700);
        Assert.Equal(1, await f.BellAsync(reader));
        Assert.Equal(AnnouncementStatuses.Active, (await f.Service(sender).GetAsync(item.Id))!.Status);
    }

    [Fact]
    public async Task Create_WithExpiry_IsHiddenForEveryoneOnceItPasses()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        var (_, reader) = f.Kit.CompanyWide("reader", "Sales.View");

        var item = await f.Service(sender).CreateAsync(Input([f.W.B1.Id], expiresAt: DateTimeOffset.UtcNow.AddMilliseconds(1500)));

        Assert.Equal(1, await f.BellAsync(reader));
        await Task.Delay(1700);
        Assert.Equal(0, await f.BellAsync(reader));
        Assert.Equal(AnnouncementStatuses.Expired, (await f.Service(sender).GetAsync(item.Id))!.Status);
    }

    // ------------------------------------------------------------------ the mirrored notification

    [Fact]
    public async Task Create_MirrorsIntoOneAnnouncementsNotification_WithPayloadPriorityAndAudienceKeys()
    {
        var f = new Fixture();
        var (user, sender) = f.CompanyLevelSender();
        f.Kit.CompanyWide("reader", "Sales.View");
        var role = f.Kit.CompanyRole("r", "Sales.View");
        f.Kit.Member("holder", CompanyAccessScope.AssignedBranches, [role], f.W.B1.Id);

        var item = await f.Service(sender).CreateAsync(Input([f.W.B1.Id], [role.Id], priority: "Warning"));

        var n = await f.W.Db.Notifications.Include(x => x.Audiences).SingleAsync();
        Assert.Equal(NotificationCategories.Announcements, n.Category);
        Assert.Equal(NotificationKinds.Info, n.Kind);
        Assert.Equal("Warning", n.Priority);
        Assert.Equal("announcement", n.Type);
        Assert.Equal(user.Id, n.ActorUserId);
        Assert.Contains("\"title\":\"Stock audit on Sunday\"", n.Payload);
        Assert.Equal([NotificationAudienceKeys.AnnouncementRoleAtBranch(role.Id, f.W.B1.Id)], n.Audiences.Select(a => a.AudienceKey).ToArray());
        Assert.All(n.Audiences, a => Assert.Null(a.PermissionCode));
        Assert.Equal(n.Id, (await f.W.Db.Announcements.SingleAsync()).NotificationId);
        Assert.Equal(item.Id, (await f.W.Db.Announcements.SingleAsync()).Id);
    }

    [Fact]
    public async Task AudienceKeys_BranchesOnly_RolesOnly_AndPairs()
    {
        var (b1, b2, r1, r2) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal([$"a:branch:{b1}", $"a:branch:{b2}"], AnnouncementService.BuildAudienceKeys([b1, b2], []));
        Assert.Equal([$"a:role:{r1}", $"a:role:{r2}"], AnnouncementService.BuildAudienceKeys([], [r1, r2]));
        Assert.Equal(
            [$"a:role:{r1}:b:{b1}", $"a:role:{r1}:b:{b2}", $"a:role:{r2}:b:{b1}", $"a:role:{r2}:b:{b2}"],
            AnnouncementService.BuildAudienceKeys([b1, b2], [r1, r2]));
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------ recall (AC40)

    [Fact]
    public async Task Recall_BySender_RemovesItForReaders_AuditsOnce_AndIsIdempotent()
    {
        var f = new Fixture();
        var (user, sender) = f.CompanyLevelSender();
        var (_, reader) = f.Kit.CompanyWide("reader", "Sales.View");
        var service = f.Service(sender);
        var item = await service.CreateAsync(Input([f.W.B1.Id]));
        Assert.Equal(1, await f.BellAsync(reader));

        var first = await service.RecallAsync(item.Id, "  Wrong date ");
        var again = await service.RecallAsync(item.Id, "Wrong date");

        Assert.Equal(AnnouncementRecallStatus.Recalled, first.Status);
        Assert.Equal(AnnouncementStatuses.Recalled, first.Item!.Status);
        Assert.Equal(AnnouncementRecallStatus.Recalled, again.Status);
        Assert.Equal(0, await f.BellAsync(reader));
        var a = await f.W.Db.Announcements.AsNoTracking().SingleAsync();
        Assert.Equal("Wrong date", a.RecallReason);
        Assert.Equal(user.Id, a.RecalledByUserId);
        Assert.NotNull((await f.W.Db.Notifications.AsNoTracking().SingleAsync()).RevokedAt);
        var audit = await f.W.Db.AuditEvents.AsNoTracking().Where(e => e.Action == "announcement.recalled").ToListAsync();
        Assert.Single(audit);
        Assert.Equal(item.Id, audit[0].TargetId);
        Assert.Equal("Wrong date", audit[0].Reason);
    }

    [Fact]
    public async Task Recall_ByAdministrator_Works_ByAnotherAnnounceHolder_IsForbidden_UnknownIsNotFound()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        var (_, peer) = f.CompanyLevelSender("peer");
        var (_, admin) = f.Admin();
        f.Kit.CompanyWide("reader", "Sales.View");
        var item = await f.Service(sender).CreateAsync(Input([f.W.B1.Id]));

        Assert.Equal(AnnouncementRecallStatus.Forbidden, (await f.Service(peer).RecallAsync(item.Id, "mine now")).Status);
        Assert.Null((await f.W.Db.Announcements.AsNoTracking().SingleAsync()).RecalledAt);
        Assert.Equal(AnnouncementRecallStatus.NotFound, (await f.Service(admin).RecallAsync(Guid.NewGuid(), "x")).Status);
        Assert.Equal(AnnouncementRecallStatus.Recalled, (await f.Service(admin).RecallAsync(item.Id, "admin override")).Status);
        Assert.NotNull((await f.W.Db.Announcements.AsNoTracking().SingleAsync()).RecalledAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task Recall_WithoutAReason_IsRefusedOnReason_AndChangesNothing(string? reason)
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        f.Kit.CompanyWide("reader", "Sales.View");
        var service = f.Service(sender);
        var item = await service.CreateAsync(Input([f.W.B1.Id]));

        var ex = await RefusedAsync(() => service.RecallAsync(item.Id, reason));

        Assert.Equal("reason", ex.Field);
        Assert.Null((await f.W.Db.Announcements.AsNoTracking().SingleAsync()).RecalledAt);
        Assert.Equal(0, await f.W.Db.AuditEvents.CountAsync(e => e.Action == "announcement.recalled"));
    }

    // ------------------------------------------------------------------ list / get

    [Fact]
    public async Task List_ShowsOwnAnnouncements_AdministratorSeesAll_GetOfSomeoneElsesIsNull()
    {
        var f = new Fixture();
        var (_, one) = f.CompanyLevelSender("one");
        var (_, two) = f.CompanyLevelSender("two");
        var (_, admin) = f.Admin();
        f.Kit.CompanyWide("reader", "Sales.View");
        var mine = await f.Service(one).CreateAsync(Input([f.W.B1.Id], title: "one"));
        var theirs = await f.Service(two).CreateAsync(Input([f.W.B1.Id], title: "two"));

        Assert.Equal([mine.Id], (await f.Service(one).ListAsync(1, 25)).Items.Select(i => i.Id).ToArray());
        Assert.Equal(2, (await f.Service(admin).ListAsync(1, 25)).Total);
        Assert.Null(await f.Service(one).GetAsync(theirs.Id));
        Assert.NotNull(await f.Service(admin).GetAsync(theirs.Id));
        Assert.Equal("page", (await RefusedAsync(() => f.Service(one).ListAsync(0, 25))).Field);
        Assert.Equal("pageSize", (await RefusedAsync(() => f.Service(one).ListAsync(1, 101))).Field);
    }

    // ------------------------------------------------------------------ announcement keys of the access service

    [Fact]
    public async Task AccessKeys_AssignedBranchesMember_HoldsBranchRoleAndPairKeysForAllocatedBranchesOnly()
    {
        var f = new Fixture();
        var role = f.Kit.CompanyRole("staff", "Sales.View");
        var branchRole = f.Kit.BranchRole("lead", f.W.B1.Id, "Sales.View");
        var (_, m) = f.Kit.Member("m", CompanyAccessScope.AssignedBranches, [role, branchRole], f.W.B1.Id);

        var keys = (await NotificationAccessService.LoadAsync(f.W.Db, m.Id, default)).Keys.Keys.Where(k => k.StartsWith("a:")).OrderBy(k => k).ToArray();

        string[] expected =
        [
            NotificationAudienceKeys.AnnouncementBranch(f.W.B1.Id),
            NotificationAudienceKeys.AnnouncementRole(role.Id), NotificationAudienceKeys.AnnouncementRole(branchRole.Id),
            NotificationAudienceKeys.AnnouncementRoleAtBranch(role.Id, f.W.B1.Id), NotificationAudienceKeys.AnnouncementRoleAtBranch(branchRole.Id, f.W.B1.Id),
        ];
        Assert.Equal(expected.OrderBy(k => k).ToArray(), keys);
    }

    [Fact]
    public async Task AccessKeys_CompanyWideMemberAndAdministrator_HoldEveryActiveBranch_NoRolesHoldNone()
    {
        var f = new Fixture();
        var role = f.Kit.CompanyRole("staff", "Sales.View");
        var (_, wide) = f.Kit.Member("wide", CompanyAccessScope.CompanyWide, [role]);
        var (_, admin) = f.Admin();
        var (_, bare) = f.Kit.Member("bare", CompanyAccessScope.CompanyWide, []);
        var activeBranches = await f.W.Db.Branches.Where(b => b.IsActive).Select(b => b.Id).ToListAsync();

        foreach (var m in new[] { wide, admin })
        {
            var keys = (await NotificationAccessService.LoadAsync(f.W.Db, m.Id, default)).Keys.Keys.ToHashSet();
            Assert.All(activeBranches, b => Assert.Contains(NotificationAudienceKeys.AnnouncementBranch(b), keys));
        }
        var wideKeys = (await NotificationAccessService.LoadAsync(f.W.Db, wide.Id, default)).Keys.Keys.ToHashSet();
        Assert.All(activeBranches, b => Assert.Contains(NotificationAudienceKeys.AnnouncementRoleAtBranch(role.Id, b), wideKeys));
        Assert.Empty((await NotificationAccessService.LoadAsync(f.W.Db, bare.Id, default)).Keys);
    }

    [Fact]
    public async Task AccessKeys_AnAssignmentThatStartsLater_OnlyReachesAnnouncementsPublishedAfterIt()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        var (_, early) = f.Kit.BranchMember("early", ["Sales.View"], f.W.B1.Id);
        await f.Service(sender).CreateAsync(Input([f.W.B1.Id]));
        await Task.Delay(20);
        var (_, late) = f.Kit.BranchMember("late", ["Sales.View"], f.W.B1.Id);

        Assert.Equal(1, await f.BellAsync(early));
        Assert.Equal(0, await f.BellAsync(late)); // joined after it was published
    }

    [Fact]
    public async Task Create_MoreThanTheTargetCap_IsRefusedOnTheField()
    {
        // N3 review m3: role x branch keys stay bounded.
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        var tooMany = Enumerable.Range(0, AnnouncementService.MaxTargets + 1).Select(_ => Guid.NewGuid()).ToArray();

        Assert.Equal("branchIds", (await RefusedAsync(() => f.Service(sender).CreateAsync(Input(tooMany)))).Field);
        Assert.Equal("roleIds", (await RefusedAsync(() => f.Service(sender).CreateAsync(Input(roles: tooMany)))).Field);
    }

    [Fact]
    public async Task Create_ScheduledSlightlyInThePast_WithinTheSkew_IsSentNow_ButFurtherBackIsRefused()
    {
        // N3 review m6: a client clock a little behind the server must not get a 400 for "send now".
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        var (_, atB1) = f.Kit.BranchMember("b1", ["Sales.View"], f.W.B1.Id);

        var item = await f.Service(sender).CreateAsync(Input([f.W.B1.Id], scheduledAt: DateTimeOffset.UtcNow.AddSeconds(-20)));
        Assert.Null(item.ScheduledAt);                 // treated as immediate
        Assert.Equal(1, await f.BellAsync(atB1));

        var ex = await RefusedAsync(() => f.Service(sender).CreateAsync(Input([f.W.B1.Id], scheduledAt: DateTimeOffset.UtcNow.AddMinutes(-5))));
        Assert.Equal("scheduledAt", ex.Field);
    }

    [Fact]
    public async Task Create_CompanyRoleHolderLimitedToAssignedBranches_MayTargetOnlyThoseBranches()
    {
        // PR #66 CI: a company-level grant (PermittedBranches = null) still only reaches the branches the membership may access (AC35, NT-D30).
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        var (_, atB1) = f.Kit.BranchMember("b1", ["Sales.View"], f.W.B1.Id);
        var limited = new BranchContext();
        limited.Set(f.W.B1.Id, new HashSet<Guid> { f.W.B1.Id }, f.W.B1.Id);
        var service = f.Service(sender, limited);

        Assert.Equal("branchIds", (await RefusedAsync(() => service.CreateAsync(Input([f.W.B2.Id])))).Field);
        Assert.Equal("branchIds", (await RefusedAsync(() => service.PreviewAsync([f.W.B2.Id], []))).Field);
        Assert.Equal("branchIds", (await RefusedAsync(() => service.CreateAsync(Input(roles: [Guid.NewGuid()])))).Field); // must name a branch
        await service.CreateAsync(Input([f.W.B1.Id]));
        Assert.Equal(1, await f.BellAsync(atB1));
    }

    // ------------------------------------------------------------------ AI assist marker on title and message (ai-assist D16)

    [Fact]
    public async Task Create_WithAiMarkersOnTitleAndMessage_WritesOneEventPerField_WithoutText()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        f.Kit.BranchMember("b1", ["Sales.View"], f.W.B1.Id);

        await f.Service(sender).CreateAsync(Input([f.W.B1.Id]));
        var events = await AiAudit.EventsAsync(f.W.Db);
        Assert.Empty(events); // no marker declared: nothing written

        var marked = await f.Service(sender).CreateAsync(new CreateAnnouncementInput("Stock audit Sunday", "Keep aisles clear.", "Info", [f.W.B1.Id], [], null, null)
        {
            AiAssistedFields = [AiAudit.F("title"), AiAudit.F("message", AiAssistMode.TranslateToEnglish, "ml-Latn")],
        });

        events = await AiAudit.EventsAsync(f.W.Db);
        Assert.Equal(2, events.Count);
        var title = Assert.Single(events, e => e.After!.Contains("\"title\""));
        var message = Assert.Single(events, e => e.After!.Contains("\"message\""));
        AiAudit.AssertMarker(title, AuditTargets.Announcement, marked.Id, "title", freeText: ["Stock audit Sunday"]);
        AiAudit.AssertMarker(message, AuditTargets.Announcement, marked.Id, "message", AiAssistMode.TranslateToEnglish, "ml-Latn", "Keep aisles clear.");
    }

    [Fact]
    public async Task Create_AiMarkerOnAFieldAnnouncementsDoNotHave_Is400_AndStoresNothing()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        f.Kit.BranchMember("b1", ["Sales.View"], f.W.B1.Id);

        var ex = await RefusedAsync(() => f.Service(sender).CreateAsync(Input([f.W.B1.Id]) with { AiAssistedFields = [AiAudit.F("notes")] }));

        Assert.Equal("aiAssistedFields", ex.Field);
        Assert.Equal(0, await f.W.Db.Announcements.CountAsync());
        Assert.Empty(await AiAudit.EventsAsync(f.W.Db));
    }

    [Fact]
    public async Task Create_IdempotentReplayWithAMarker_WritesTheEventOnce()
    {
        var f = new Fixture();
        var (_, sender) = f.CompanyLevelSender();
        f.Kit.BranchMember("b1", ["Sales.View"], f.W.B1.Id);
        var input = Input([f.W.B1.Id], key: "ai-ann-1") with { AiAssistedFields = [AiAudit.F("message")] };

        var first = await f.Service(sender).CreateAsync(input);
        var replay = await f.Service(sender).CreateAsync(input);

        Assert.Equal(first.Id, replay.Id);
        Assert.Single(await AiAudit.EventsAsync(f.W.Db));
    }
}

