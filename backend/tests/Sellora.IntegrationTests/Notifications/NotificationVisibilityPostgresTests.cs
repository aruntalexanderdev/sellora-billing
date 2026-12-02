using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Companies;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Domain.Permissions;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;

namespace Sellora.IntegrationTests.Notifications;

/// <summary>
/// The read-time visibility query (spec "Read-time visibility query") against real PostgreSQL: the same scenarios and expected results as the InMemory
/// <c>NotificationServiceTests</c> (branch user, company-wide, no permission, since-access, excluded users via the <c>uuid[]</c> column), plus what InMemory cannot
/// prove: the bucketed OR, the array filter, the capped count/badge windows and the read marks translate to SQL and behave identically.
/// </summary>
[Collection(PostgresCollection.Name)]
public class NotificationVisibilityPostgresTests(PostgresFixture postgres)
{
    private const string Approve = "StockTransfers.Approve";
    private const string Dispatch = "StockTransfers.Dispatch";

    /// <summary>A migrated database with branches Main (B0), B1, B2 and one reader / publisher context.</summary>
    private sealed class World(TestDatabase database, SelloraDbContext db, Guid b1, Guid b2) : IAsyncDisposable
    {
        public Guid B0 => DefaultTenant.BranchId;
        public Guid B1 { get; } = b1;
        public Guid B2 { get; } = b2;
        public SelloraDbContext Db => db;
        private Dictionary<string, Permission>? _permissions;
        private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 4096 });

        public static async Task<World> CreateAsync(PostgresFixture postgres)
        {
            var database = await postgres.CreateDatabaseAsync();
            var db = database.CreateDbContext();
            var b1 = BranchBuilder.Extra("NB1", "Branch One");
            var b2 = BranchBuilder.Extra("NB2", "Branch Two");
            db.Branches.AddRange(b1, b2);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var world = new World(database, db, b1.Id, b2.Id);
            await world.LoadPermissionsAsync();
            return world;
        }

        private async Task LoadPermissionsAsync()
        {
            var existing = await db.Permissions.AsNoTracking().ToListAsync();
            var missing = PermissionCatalog.All.Where(p => existing.All(e => e.Code != p.Code))
                .Select(p => new Permission { Id = Guid.NewGuid(), Code = p.Code, Module = p.Module, Action = p.Action, Description = p.Description }).ToList();
            if (missing.Count > 0) { db.Permissions.AddRange(missing); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); }
            _permissions = (await db.Permissions.AsNoTracking().ToListAsync()).ToDictionary(p => p.Code);
        }

        private async Task<Role> RoleAsync(string name, RoleScope scope, Guid? branch, string[] codes)
        {
            var role = new Role { Id = Guid.NewGuid(), Name = name, ScopeType = scope, BranchId = branch };
            foreach (var code in codes) role.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionId = _permissions![code].Id });
            db.Roles.Add(role);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return role;
        }

        public async Task<(User User, UserCompanyMembership M)> MemberAsync(string name, CompanyAccessScope scope, (RoleScope Scope, Guid? Branch, string[] Codes)[] roles, params Guid[] allocated)
        {
            var user = new User { Id = Guid.NewGuid(), FirstName = name, LastName = "Test", Username = name, Email = $"{name}@selloramart.in", PasswordHash = "x", Status = UserStatus.Active };
            var m = new UserCompanyMembership { Id = Guid.NewGuid(), UserId = user.Id, CompanyId = DefaultTenant.CompanyId, Status = MembershipStatus.Active, AccessScope = scope };
            db.Users.Add(user);
            db.UserCompanyMemberships.Add(m);
            var i = 0;
            foreach (var (roleScope, branch, codes) in roles)
            {
                var role = await RoleAsync($"{name}-role-{i++}", roleScope, branch, codes);
                db.UserRoleAssignments.Add(new UserRoleAssignment
                {
                    Id = Guid.NewGuid(), CompanyId = m.CompanyId, UserCompanyMembershipId = m.Id, RoleId = role.Id, ScopeType = role.ScopeType, BranchId = roleScope == RoleScope.Branch ? branch : null,
                    Status = AssignmentStatus.Active, StartAt = DateTimeOffset.UtcNow.AddMinutes(-1), CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
                });
            }
            for (var k = 0; k < allocated.Length; k++)
            {
                db.UserBranchAssignments.Add(new UserBranchAssignment
                {
                    Id = Guid.NewGuid(), CompanyId = m.CompanyId, UserCompanyMembershipId = m.Id, BranchId = allocated[k], IsPrimary = k == 0,
                    Status = AssignmentStatus.Active, StartAt = DateTimeOffset.UtcNow.AddMinutes(-1),
                });
            }
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return (user, m);
        }

        public Task<(User User, UserCompanyMembership M)> CompanyWideAsync(string name, params string[] codes) =>
            MemberAsync(name, CompanyAccessScope.CompanyWide, [(RoleScope.Company, null, codes)]);

        public Task<(User User, UserCompanyMembership M)> BranchMemberAsync(string name, string[] codes, params Guid[] branches) =>
            MemberAsync(name, CompanyAccessScope.AssignedBranches, branches.Select(b => (RoleScope.Branch, (Guid?)b, codes)).ToArray(), branches);

        private static MembershipContext Context(UserCompanyMembership m)
        {
            var c = new MembershipContext();
            c.Set(m.Id, m.AccessVersion);
            return c;
        }

        public NotificationService Reader(UserCompanyMembership m) => new(db, new NotificationAccessService(db, _cache, Context(m)), TestCompany.Branch);

        public async Task PublishAsync(UserCompanyMembership actor, NotificationEvent e)
        {
            await new NotificationPublisher(db, Context(actor), TestCompany.Branch).PublishAsync(e);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }

        public async ValueTask DisposeAsync()
        {
            await db.DisposeAsync();
            await database.DisposeAsync();
        }
    }

    private static NotificationEvent Fyi(string[] permissions, Guid?[] branches, string type = "test.fyi", bool anyHolder = false, IReadOnlyCollection<Guid>? excluded = null,
        string category = NotificationCategories.Stock) => new()
    {
        Type = type, Category = category, Kind = NotificationKinds.Info, Priority = NotificationPriorities.Info,
        RequiredPermissions = permissions, AudienceBranches = branches, AnyHolder = anyHolder, LabelBranchId = branches.FirstOrDefault(b => b.HasValue),
        Payload = new { n = 1 }, ExcludedUserIds = excluded ?? [],
    };

    private static NotificationEvent Action(string[] permissions, Guid?[] branches, Guid subjectId, string actionType = NotificationActionTypes.TransferApprove, string type = "test.action") => new()
    {
        Type = type, Category = NotificationCategories.Stock, Kind = NotificationKinds.Action, Priority = NotificationPriorities.Action,
        RequiredPermissions = permissions, AudienceBranches = branches, LabelBranchId = branches.FirstOrDefault(b => b.HasValue),
        Document = new NotificationDocument(NotificationDocumentTypes.StockTransfer, subjectId, "TR-1"),
        SubjectType = NotificationDocumentTypes.StockTransfer, SubjectId = subjectId, ActionType = actionType, Payload = new { n = 1 },
    };

    private static async Task<int> TotalAsync(World w, UserCompanyMembership m, string? tab = null) => (await w.Reader(m).ListAsync(tab, 1, 50)).Total;

    [Fact]
    public async Task List_BranchUserCompanyWideAndNoPermission_SeeWhatInMemorySees()
    {
        await using var w = await World.CreateAsync(postgres);
        var (_, actor) = await w.CompanyWideAsync("actor", Approve);
        var (_, atB1) = await w.BranchMemberAsync("atb1", [Approve], w.B1);
        var (_, atB2) = await w.BranchMemberAsync("atb2", [Approve], w.B2);
        var (_, wrongPermission) = await w.BranchMemberAsync("cashier", ["Sales.View"], w.B1);
        var (_, noRole) = await w.MemberAsync("nobody", CompanyAccessScope.AssignedBranches, [], w.B1);
        var (_, wide) = await w.CompanyWideAsync("wide", Approve);
        var (_, wideOtherPermission) = await w.CompanyWideAsync("wide-sales", "Sales.View");
        var (_, limited) = await w.MemberAsync("limited", CompanyAccessScope.AssignedBranches, [(RoleScope.Company, null, [Approve])], w.B1);

        await w.PublishAsync(actor, Fyi([Approve], [w.B1], "at-b1"));
        await w.PublishAsync(actor, Fyi([Approve], [w.B2], "at-b2"));
        await w.PublishAsync(actor, Fyi([Approve], [null], "company-level"));

        Assert.Equal(["at-b1"], (await w.Reader(atB1).ListAsync(null, 1, 50)).Items.Select(i => i.Type).ToArray());          // AC3: branch grant only at its branch
        Assert.Equal(["at-b2"], (await w.Reader(atB2).ListAsync(null, 1, 50)).Items.Select(i => i.Type).ToArray());
        Assert.Equal(0, await TotalAsync(w, wrongPermission));                                                                 // AC2
        Assert.Equal(0, await TotalAsync(w, noRole));
        Assert.Equal(["at-b1", "at-b2", "company-level"], (await w.Reader(wide).ListAsync(null, 1, 50)).Items.Select(i => i.Type).Order().ToArray()); // AC4
        Assert.Equal(0, await TotalAsync(w, wideOtherPermission));
        Assert.Equal(["at-b1"], (await w.Reader(limited).ListAsync(null, 1, 50)).Items.Select(i => i.Type).ToArray());        // company role, allocated to B1 only
        Assert.Equal(0, (await w.Reader(actor).ListAsync(null, 1, 50)).Total);                                                 // AC8: the actor never sees their own event
        Assert.Equal(3, (await w.Reader(wide).UnreadCountAsync()).Unread);
    }

    [Fact]
    public async Task List_EventAtTwoBranches_IsShownOnceWithBothLabels()
    {
        await using var w = await World.CreateAsync(postgres);
        var (_, actor) = await w.CompanyWideAsync("actor", Approve);
        var (_, both) = await w.MemberAsync("both", CompanyAccessScope.AssignedBranches,
            [(RoleScope.Branch, w.B1, [Approve]), (RoleScope.Branch, w.B2, [Approve]), (RoleScope.Company, null, [Approve])], w.B1, w.B2);

        await w.PublishAsync(actor, Fyi([Approve], [w.B1, w.B2]));

        var page = await w.Reader(both).ListAsync(null, 1, 50);
        var item = Assert.Single(page.Items);
        Assert.Equal(1, page.Total);
        Assert.Equal(2, item.Branches.Count);
    }

    [Fact]
    public async Task List_UserWhoGainedAccessAfterTheEvent_DoesNotSeeIt()
    {
        await using var w = await World.CreateAsync(postgres);
        var (_, actor) = await w.CompanyWideAsync("actor", Approve);
        var (_, early) = await w.BranchMemberAsync("early", [Approve], w.B1);
        await Task.Delay(15);
        await w.PublishAsync(actor, Fyi([Approve], [w.B1], "old"));
        await Task.Delay(15);
        // Access that starts now: its grant (role permission GrantedAt) and assignment start after the first event.
        var (_, late) = await w.BranchMemberAsync("late", [Approve], w.B1);
        await w.Db.RolePermissions.Where(rp => rp.Role.Name.StartsWith("late-")).ExecuteUpdateAsync(s => s.SetProperty(rp => rp.GrantedAt, DateTimeOffset.UtcNow));
        await w.Db.UserRoleAssignments.Where(a => a.Role.Name.StartsWith("late-")).ExecuteUpdateAsync(s => s.SetProperty(a => a.StartAt, DateTimeOffset.UtcNow));
        await w.Db.UserBranchAssignments.Where(a => a.Membership.User.Username == "late").ExecuteUpdateAsync(s => s.SetProperty(a => a.StartAt, DateTimeOffset.UtcNow));
        await Task.Delay(15);
        await w.PublishAsync(actor, Fyi([Approve], [w.B1], "new"));

        Assert.Equal(["new", "old"], (await w.Reader(early).ListAsync(null, 1, 50)).Items.Select(i => i.Type).Order().ToArray());
        Assert.Equal(["new"], (await w.Reader(late).ListAsync(null, 1, 50)).Items.Select(i => i.Type).ToArray()); // AC7
    }

    [Fact]
    public async Task List_ExcludedUserIdsArray_FiltersTheMakerAndTheActor_AndRoundTripsThroughUuidArray()
    {
        await using var w = await World.CreateAsync(postgres);
        var (_, actor) = await w.CompanyWideAsync("alice", Approve);
        var (maker, makerM) = await w.CompanyWideAsync("maker", Approve);
        var (_, checker) = await w.CompanyWideAsync("checker", Approve);

        await w.PublishAsync(actor, Fyi([Approve], [w.B1], excluded: [maker.Id]));

        Assert.Equal(0, await TotalAsync(w, makerM));
        Assert.Equal(1, await TotalAsync(w, checker));
        Assert.Equal(0, await TotalAsync(w, actor));
        var row = await w.Db.Notifications.AsNoTracking().SingleAsync();
        Assert.Contains(maker.Id, row.ExcludedUserIds);
        Assert.Contains(row.ActorUserId!.Value, row.ExcludedUserIds);
        Assert.Equal(1L, await w.Db.Notifications.CountAsync(n => n.ExcludedUserIds.Contains(maker.Id))); // the array predicate itself translates (@> / ANY)
        Assert.NotNull(await w.Reader(checker).GetAsync(row.Id)); // the by-id lookup applies the same predicate
        Assert.Null(await w.Reader(makerM).GetAsync(row.Id));
    }

    [Fact]
    public async Task AnyHolderMasterEvent_ReachesBranchLevelHolders_ButNotOtherPermissions()
    {
        await using var w = await World.CreateAsync(postgres);
        var (_, actor) = await w.CompanyWideAsync("actor", "Inventory.Price", "Tax.Manage");
        var (_, branchSales) = await w.BranchMemberAsync("sales", ["Sales.View"], w.B1);
        var (_, other) = await w.BranchMemberAsync("buyer", ["Purchase.View"], w.B1);
        var (_, branchTax) = await w.BranchMemberAsync("tv", ["Tax.View"], w.B1);
        var (_, wideTax) = await w.CompanyWideAsync("wide-tax", "Tax.View");

        // NT-D47: a branch-less master event reaches any holder of a branch-eligible code, incl. branch-level holders.
        await w.PublishAsync(actor, Fyi(["Sales.View", "Inventory.Price"], [], "price.changed", anyHolder: true, category: NotificationCategories.Masters));
        // Tax.* are company-only codes: a branch role cannot carry them (as EffectivePermissionService), so only company-wide holders see tax events.
        await w.PublishAsync(actor, Fyi(["Tax.View", "Tax.Manage"], [], "tax.changed", anyHolder: true, category: NotificationCategories.Masters));

        Assert.Equal(1, await TotalAsync(w, branchSales, "masters"));
        Assert.Equal(0, await TotalAsync(w, other));
        Assert.Equal(0, await TotalAsync(w, branchTax));
        Assert.Equal(1, await TotalAsync(w, wideTax, "masters"));
    }

    [Fact]
    public async Task ReadState_PerUserMarkAndReadAll_AndPendingActionsIgnoreIt()
    {
        await using var w = await World.CreateAsync(postgres);
        var (_, actor) = await w.CompanyWideAsync("actor", Approve, Dispatch);
        var (_, u5) = await w.CompanyWideAsync("u5", Approve, Dispatch);
        var (_, u8) = await w.CompanyWideAsync("u8", Approve, Dispatch);
        for (var i = 0; i < 7; i++) await w.PublishAsync(actor, Action([Approve], [w.B1], Guid.NewGuid()));
        await w.PublishAsync(actor, Action([Dispatch], [w.B1], Guid.NewGuid(), NotificationActionTypes.TransferDispatch));
        await w.PublishAsync(actor, Fyi([Approve], [w.B1], "fyi"));
        var first = (await w.Reader(u5).ListAsync(null, 1, 50)).Items.First();

        Assert.True(await w.Reader(u5).MarkReadAsync(first.Id));
        Assert.True(await w.Reader(u5).MarkReadAsync(first.Id)); // idempotent (unique key never surfaces)
        await w.Reader(u5).MarkReadAsync([first.Id, Guid.NewGuid()]); // an unknown / invisible id is ignored
        w.Db.ChangeTracker.Clear();
        Assert.Equal(8, await TotalAsync(w, u5));                                                           // AC13: gone for u5 ...
        Assert.Equal(9, await TotalAsync(w, u8));                                                           // ... still there for u8
        Assert.False(await w.Reader(actor).MarkReadAsync(first.Id));                                         // the actor cannot see it: not found

        await w.Reader(u5).ReadAllAsync(null);
        w.Db.ChangeTracker.Clear();
        Assert.Equal(0, (await w.Reader(u5).UnreadCountAsync()).Unread);
        Assert.Equal(9, (await w.Reader(u8).UnreadCountAsync()).Unread);                                    // AC13: read-all is per user

        var pending = await w.Reader(u5).GetPendingActionsAsync();                                           // NT-D45: open work counted regardless of read state
        Assert.Equal(8, pending.Total);
        Assert.Equal(7, pending.Groups.Single(g => g.ActionType == NotificationActionTypes.TransferApprove).Count);
        Assert.Equal(5, pending.Groups.Single(g => g.ActionType == NotificationActionTypes.TransferApprove).Items.Count);
    }

    [Fact]
    public async Task List_PinsActionsFirst_FiltersTabs_PagesAndCapsTheBadgeAtOneHundred()
    {
        await using var w = await World.CreateAsync(postgres);
        var (_, actor) = await w.CompanyWideAsync("actor", Approve);
        var (_, reader) = await w.CompanyWideAsync("reader", Approve, "Purchase.View");
        await w.PublishAsync(actor, Action([Approve], [w.B1], Guid.NewGuid(), type: "act"));
        await Task.Delay(5);
        await w.PublishAsync(actor, Fyi([Approve], [w.B1], "stock-fyi"));
        await Task.Delay(5);
        await w.PublishAsync(actor, Fyi([Approve], [w.B1], "purchase-fyi", category: NotificationCategories.Purchase));

        Assert.Equal(["act", "purchase-fyi", "stock-fyi"], (await w.Reader(reader).ListAsync(null, 1, 50)).Items.Select(i => i.Type).ToArray()); // AC16
        Assert.Equal(["purchase-fyi"], (await w.Reader(reader).ListAsync("purchase", 1, 50)).Items.Select(i => i.Type).ToArray());
        Assert.Equal(["act"], (await w.Reader(reader).ListAsync("action", 1, 50)).Items.Select(i => i.Type).ToArray());
        var page2 = await w.Reader(reader).ListAsync(null, 2, 2);
        Assert.Equal((3, 1), (page2.Total, page2.Items.Count));

        // 110 more items staged in one unit of work: the badge window (Take 100) and its open-action count translate.
        var publisher = new NotificationPublisher(w.Db, MembershipOf(actor), TestCompany.Branch);
        for (var i = 0; i < 110; i++) await publisher.PublishAsync(Fyi([Approve], [w.B1], "bulk"));
        await w.Db.SaveChangesAsync();
        w.Db.ChangeTracker.Clear();
        var counts = await w.Reader(reader).UnreadCountAsync();
        Assert.Equal(100, counts.Unread);
        Assert.Equal(1, counts.UnreadActions);
        Assert.NotNull(counts.Latest);
    }

    private static MembershipContext MembershipOf(UserCompanyMembership m)
    {
        var c = new MembershipContext();
        c.Set(m.Id, m.AccessVersion);
        return c;
    }

    [Fact]
    public async Task ReadAll_UpToCappedAtNow_AndItemsPublishedAfterTheWatermarkStillArrive()
    {
        await using var w = await World.CreateAsync(postgres);
        var (_, actor) = await w.CompanyWideAsync("actor", Approve);
        var (_, reader) = await w.CompanyWideAsync("reader", Approve);
        await w.PublishAsync(actor, Fyi([Approve], [w.B1], "before"));
        await Task.Delay(20);

        await w.Reader(reader).ReadAllAsync(DateTimeOffset.UtcNow.AddDays(30)); // a future UpTo is capped at now
        w.Db.ChangeTracker.Clear();
        var state = await w.Db.NotificationReadStates.AsNoTracking().SingleAsync();
        Assert.True(state.ReadAllBefore <= DateTimeOffset.UtcNow);
        await Task.Delay(20);
        await w.PublishAsync(actor, Fyi([Approve], [w.B1], "after"));

        Assert.Equal(["after"], (await w.Reader(reader).ListAsync(null, 1, 50)).Items.Select(i => i.Type).ToArray());
    }

    [Fact]
    public async Task ExpiredRecalledAndFutureItems_AreHidden_OpenActionsNeverExpire()
    {
        await using var w = await World.CreateAsync(postgres);
        var (_, actor) = await w.CompanyWideAsync("actor", Approve);
        var (_, reader) = await w.CompanyWideAsync("reader", Approve);
        await w.PublishAsync(actor, Fyi([Approve], [w.B1], "expired"));
        await w.PublishAsync(actor, Fyi([Approve], [w.B1], "recalled"));
        await w.PublishAsync(actor, Fyi([Approve], [w.B1], "future"));
        await w.PublishAsync(actor, Fyi([Approve], [w.B1], "visible"));
        await w.PublishAsync(actor, Action([Approve], [w.B1], Guid.NewGuid(), type: "old-open-action"));
        await w.Db.Notifications.Where(n => n.Type == "expired").ExecuteUpdateAsync(s => s.SetProperty(n => n.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        await w.Db.Notifications.Where(n => n.Type == "recalled").ExecuteUpdateAsync(s => s.SetProperty(n => n.RevokedAt, DateTimeOffset.UtcNow));
        await w.Db.Notifications.Where(n => n.Type == "future").ExecuteUpdateAsync(s => s.SetProperty(n => n.PublishedAt, DateTimeOffset.UtcNow.AddDays(1)));
        // Older than the 90-day retention: hidden for items, never for an open action.
        await w.Db.Notifications.Where(n => n.Type == "old-open-action").ExecuteUpdateAsync(s => s.SetProperty(n => n.PublishedAt, DateTimeOffset.UtcNow.AddDays(-200)));
        await w.Db.NotificationAudiences.Where(a => a.Notification.Type == "old-open-action").ExecuteUpdateAsync(s => s.SetProperty(a => a.PublishedAt, DateTimeOffset.UtcNow.AddDays(-200)));
        // NT-D4: the reader must have had access before the old item was published, or since-access hides it regardless of retention.
        var longAgo = DateTimeOffset.UtcNow.AddDays(-365);
        await w.Db.UserCompanyMemberships.Where(m => m.Id == reader.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, longAgo));
        await w.Db.RolePermissions.ExecuteUpdateAsync(s => s.SetProperty(rp => rp.GrantedAt, longAgo));
        await w.Db.UserRoleAssignments.ExecuteUpdateAsync(s => s.SetProperty(a => a.StartAt, longAgo));
        w.Db.ChangeTracker.Clear();

        Assert.Equal(["old-open-action", "visible"], (await w.Reader(reader).ListAsync(null, 1, 50)).Items.Select(i => i.Type).Order().ToArray());
    }

    [Fact]
    public async Task AnotherCompanysNotification_IsNeverListedReadOrTargeted_EvenWithAMatchingAudienceKey()
    {
        // Company isolation for every NotificationsController action (IsolationCases.CoveredElsewhere): a row of company B whose
        // audience key and permission code match company A's reader exactly is still invisible to A (company query filter).
        await using var w = await World.CreateAsync(postgres);
        var (_, actor) = await w.CompanyWideAsync("actor", Approve);
        var (readerUser, reader) = await w.CompanyWideAsync("reader", Approve);
        await w.PublishAsync(actor, Fyi([Approve], [w.B1], "own"));

        var otherCompany = Guid.NewGuid();
        var foreignId = Guid.NewGuid();
        await w.Db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Companies"
            SELECT (jsonb_populate_record(NULL::"Companies", to_jsonb(c) || jsonb_build_object('Id', {0}::text, 'Code', 'ISO-B'))).*
            FROM "Companies" c WHERE c."Id" = {1};
            """, otherCompany, DefaultTenant.CompanyId);
        await w.Db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Notifications" ("Id","CompanyId","Type","Category","Kind","Priority","Payload","CreatedAt","PublishedAt","DocumentType","DocumentId","BranchId")
            VALUES ({0},{1},'foreign','Stock','Info','Info','{{}}'::jsonb, now(), now(), 'StockTransfer', {0}, {2});
            INSERT INTO "NotificationAudiences" ("NotificationId","AudienceKey","CompanyId","PermissionCode","PublishedAt")
            SELECT {0}, {3}, {1}, {4}, n."PublishedAt" FROM "Notifications" n WHERE n."Id" = {0};
            """, foreignId, otherCompany, w.B1, $"p:{Approve}:b:{w.B1}", Approve);

        var r = w.Reader(reader);
        Assert.Equal(["own"], (await r.ListAsync(null, 1, 50)).Items.Select(i => i.Type).ToArray());
        Assert.Equal(1, (await r.UnreadCountAsync()).Unread);
        Assert.Null(await r.GetAsync(foreignId));
        Assert.Null(await r.CheckTargetAsync(foreignId));
        Assert.False(await r.MarkReadAsync(foreignId));
        await r.MarkReadAsync([foreignId]);
        w.Db.ChangeTracker.Clear();
        Assert.Equal(0L, await w.Db.NotificationReads.IgnoreQueryFilters().LongCountAsync(x => x.UserId == readerUser.Id));
        Assert.Equal(0, (await r.GetPendingActionsAsync()).Total);
    }
}

