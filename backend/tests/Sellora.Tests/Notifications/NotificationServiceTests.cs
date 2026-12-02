using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Data;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Notifications;

/// <summary>Visibility (BR1-BR4), per-user read state, tabs, counts, pending actions and deep-link checks, on EF InMemory (the bucketed LINQ predicate).</summary>
public class NotificationServiceTests
{
    private const string Approve = "StockTransfers.Approve";
    private const string TransferView = "StockTransfers.View";

    private static (RbacWorld W, NotificationKit Kit, UserCompanyMembership Actor) NewWorld()
    {
        var w = new RbacWorld();
        var kit = new NotificationKit(w.Db);
        var (_, actor) = kit.CompanyWide("actor", Approve);
        return (w, kit, actor);
    }

    private static async Task<int> TotalAsync(NotificationKit kit, UserCompanyMembership m, string? tab = null) => (await kit.Reader(m).ListAsync(tab, 1, 50)).Total;

    // ------------------------------------------------------------------ visibility

    [Fact]
    public async Task List_BranchUserWithPermission_SeesEventOfTheirBranchOnly()
    {
        var (w, kit, actor) = NewWorld();
        var (_, atB1) = kit.BranchMember("b1", [Approve], w.B1.Id);
        var (_, atB2) = kit.BranchMember("b2", [Approve], w.B2.Id);

        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id]));

        Assert.Equal(1, await TotalAsync(kit, atB1));
        Assert.Equal(0, await TotalAsync(kit, atB2)); // AC3: holds it only at another branch
    }

    [Fact]
    public async Task List_SameBranchWithoutThePermission_IsNotVisible()
    {
        var (w, kit, actor) = NewWorld();
        var (_, wrongPermission) = kit.BranchMember("cashier", ["Sales.View"], w.B1.Id);
        var (_, noRole) = kit.Member("nobody", CompanyAccessScope.AssignedBranches, [], w.B1.Id);

        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id]));

        Assert.Equal(0, await TotalAsync(kit, wrongPermission)); // AC2 / BR1
        Assert.Equal(0, await TotalAsync(kit, noRole));
    }

    [Fact]
    public async Task List_CompanyWideHolder_SeesEveryBranch_NonHolderDoesNot()
    {
        var (w, kit, actor) = NewWorld();
        var (_, holder) = kit.CompanyWide("admin-ish", Approve);
        var (_, nonHolder) = kit.CompanyWide("reader", "Sales.View");

        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B2.Id]));

        Assert.Equal(1, await TotalAsync(kit, holder)); // AC4
        Assert.Equal(0, await TotalAsync(kit, nonHolder));
    }

    [Fact]
    public async Task List_AssignedBranchesMemberWithCompanyRole_SeesOnlyAllocatedBranches()
    {
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.Member("limited", CompanyAccessScope.AssignedBranches, [kit.CompanyRole("limited-role", Approve)], w.B1.Id);

        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "a"));
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B2.Id], type: "b"));

        var page = await kit.Reader(m).ListAsync(null, 1, 50);
        Assert.Equal("a", Assert.Single(page.Items).Type);
    }

    [Fact]
    public async Task List_EventAtTwoBranches_IsShownOnceWithBothLabels_AndOnceForWideAndBranchGrant()
    {
        var (w, kit, actor) = NewWorld();
        var (_, both) = kit.BranchMember("both", [Approve], w.B1.Id, w.B2.Id);
        // E8: company-level scope AND an assigned branch with the permission: still one item.
        var (_, wideAndBranch) = kit.Member("wide", CompanyAccessScope.CompanyWide, [kit.CompanyRole("wide-role", Approve), kit.BranchRole("wide-b1", w.B1.Id, Approve)], w.B1.Id);

        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id, w.B2.Id]));

        var page = await kit.Reader(both).ListAsync(null, 1, 50);
        var item = Assert.Single(page.Items);
        Assert.Equal(new[] { w.B1.Id, w.B2.Id }.Order(), item.Branches.Select(b => b.Id).Order()); // E9
        Assert.Equal(1, await TotalAsync(kit, wideAndBranch));
    }

    [Fact]
    public async Task List_CompanyLevelEvent_ReachesOnlyCompanyWideHolders()
    {
        var (_, kit, actor) = NewWorld();
        var (_, wide) = kit.CompanyWide("wide", "StockTransfers.Resolve");
        var (_, assigned) = kit.Member("assigned", CompanyAccessScope.AssignedBranches, [kit.CompanyRole("assigned-role", "StockTransfers.Resolve")], (await kit.Db.Branches.FirstAsync()).Id);

        await kit.PublishAsync(actor, NotificationKit.Fyi(["StockTransfers.Resolve"], [null]));

        Assert.Equal(1, await TotalAsync(kit, wide));
        Assert.Equal(0, await TotalAsync(kit, assigned)); // NT-D47: Resolve is company-only
    }

    [Fact]
    public async Task List_AnyHolderMasterEvent_ReachesBranchLevelHolders_NotOtherPermissions()
    {
        var (w, kit, actor) = NewWorld();
        var (_, branchSales) = kit.BranchMember("sales", ["Sales.View"], w.B1.Id);
        var (_, wideInventory) = kit.CompanyWide("pricer", "Inventory.Price");
        var (_, purchaseOnly) = kit.BranchMember("buyer", ["Purchase.View"], w.B1.Id);

        // AC11/AC12: a selling-price change goes to Sales.View or Inventory.Price holders, not to Purchase-only users.
        await kit.PublishAsync(actor, NotificationKit.Fyi(["Sales.View", "Inventory.Price"], [], anyHolder: true, category: NotificationCategories.Masters));

        Assert.Equal(1, await TotalAsync(kit, branchSales));
        Assert.Equal(1, await TotalAsync(kit, wideInventory));
        Assert.Equal(0, await TotalAsync(kit, purchaseOnly));
    }

    [Fact]
    public async Task List_UserWhoGainedAccessAfterTheEvent_DoesNotSeeIt()
    {
        var (w, kit, actor) = NewWorld();
        var (_, early) = kit.BranchMember("early", [Approve], w.B1.Id);
        await Task.Delay(15);
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "old"));
        await Task.Delay(15);
        var (_, late) = kit.BranchMember("late", [Approve], w.B1.Id); // NT-D4 / AC7
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "new"));

        Assert.Equal(["new", "old"], (await kit.Reader(early).ListAsync(null, 1, 50)).Items.Select(i => i.Type).Order().ToArray());
        Assert.Equal(["new"], (await kit.Reader(late).ListAsync(null, 1, 50)).Items.Select(i => i.Type).ToArray());
    }

    [Fact]
    public async Task List_PermissionRevokedAfterwards_ItemVanishesWithoutDataChange()
    {
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.BranchMember("b1", [Approve], w.B1.Id);
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id]));
        Assert.Equal(1, await TotalAsync(kit, m));

        w.Db.RolePermissions.RemoveRange(await w.Db.RolePermissions.Where(rp => rp.Role.ScopeType == RoleScope.Branch).ToListAsync());
        await w.Db.SaveChangesAsync();
        await w.BumpAsync(m); // every access change bumps AccessVersion, so the cached access is never looked up again (NT-D54)
        w.Db.ChangeTracker.Clear();

        Assert.Equal(0, (await kit.Reader(m, accessVersion: await w.VersionOfAsync(m)).ListAsync(null, 1, 50)).Total); // AC6
        Assert.Equal(1, await w.Db.Notifications.CountAsync());
    }

    [Fact]
    public async Task List_RegrantedPermission_OlderItemsStayHidden()
    {
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.BranchMember("b1", [Approve], w.B1.Id);
        await Task.Delay(15);
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id]));
        await Task.Delay(15);

        // E3: the permission is re-granted now (new GrantedAt); the item predates it.
        var grant = await w.Db.RolePermissions.Include(rp => rp.Role).SingleAsync(rp => rp.Role.ScopeType == RoleScope.Branch);
        grant.GrantedAt = DateTimeOffset.UtcNow;
        await w.Db.SaveChangesAsync();
        await w.BumpAsync(m);
        w.Db.ChangeTracker.Clear();

        Assert.Equal(0, (await kit.Reader(m, accessVersion: await w.VersionOfAsync(m)).ListAsync(null, 1, 50)).Total);
    }

    [Fact]
    public async Task List_ExpiredAndRecalledAndFutureItems_AreHidden_OpenActionsNeverExpire()
    {
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.CompanyWide("reader", Approve);
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "old"));
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "revoked"));
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "future"));
        await kit.PublishAsync(actor, NotificationKit.Action([Approve], [w.B1.Id], Guid.NewGuid(), type: "open-old"));
        var rows = await w.Db.Notifications.ToListAsync();
        var oldAt = DateTimeOffset.UtcNow.AddDays(-200);
        foreach (var n in rows.Where(n => n.Type is "old" or "open-old"))
        {
            n.PublishedAt = oldAt;
            n.CreatedAt = oldAt;
        }
        rows.Single(n => n.Type == "revoked").RevokedAt = DateTimeOffset.UtcNow;
        rows.Single(n => n.Type == "future").PublishedAt = DateTimeOffset.UtcNow.AddHours(1);
        await w.Db.SaveChangesAsync();
        // Audience rows copy PublishedAt; keep them consistent so the since/bucket predicate sees the same instant.
        foreach (var a in await w.Db.NotificationAudiences.ToListAsync())
        {
            a.PublishedAt = rows.Single(n => n.Id == a.NotificationId).PublishedAt;
        }
        await w.Db.SaveChangesAsync();
        w.Db.ChangeTracker.Clear();
        // The reader's access "since" is its membership creation, so give it an old creation to see the old rows.
        (await w.Db.UserCompanyMemberships.SingleAsync(x => x.Id == m.Id)).CreatedAt = DateTimeOffset.UtcNow.AddDays(-365);
        foreach (var rp in await w.Db.RolePermissions.ToListAsync()) rp.GrantedAt = DateTimeOffset.UtcNow.AddDays(-365);
        foreach (var a in await w.Db.UserRoleAssignments.ToListAsync()) a.StartAt = DateTimeOffset.UtcNow.AddDays(-365);
        await w.Db.SaveChangesAsync();
        w.Db.ChangeTracker.Clear();

        var types = (await kit.Reader(m).ListAsync(null, 1, 50)).Items.Select(i => i.Type).ToArray();

        Assert.Equal(["open-old"], types); // BR26 / E19: only the unresolved action survives beyond retention
    }

    // ------------------------------------------------------------------ read state

    [Fact]
    public async Task MarkRead_HidesItemForThatUserOnly_AndIsIdempotent()
    {
        var (w, kit, actor) = NewWorld();
        var (_, u5) = kit.CompanyWide("u5", Approve);
        var (_, u8) = kit.CompanyWide("u8", Approve);
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id]));
        var id = (await kit.Reader(u5).ListAsync(null, 1, 50)).Items.Single().Id;

        Assert.True(await kit.Reader(u5).MarkReadAsync(id));
        Assert.True(await kit.Reader(u5).MarkReadAsync(id)); // idempotent

        Assert.Equal(0, await TotalAsync(kit, u5)); // AC13, AC14
        Assert.Equal(1, await TotalAsync(kit, u8));
        Assert.Equal(1, await w.Db.NotificationReads.CountAsync());
    }

    [Fact]
    public async Task MarkRead_InvisibleNotification_IsNotFound_AndBatchIgnoresInvisibleIds()
    {
        var (w, kit, actor) = NewWorld();
        var (_, outsider) = kit.BranchMember("out", ["Sales.View"], w.B1.Id);
        var (_, insider) = kit.CompanyWide("in", Approve);
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id]));
        var id = (await kit.Reader(insider).ListAsync(null, 1, 50)).Items.Single().Id;

        Assert.False(await kit.Reader(outsider).MarkReadAsync(id));
        await kit.Reader(outsider).MarkReadAsync([id, Guid.NewGuid()]);

        Assert.Equal(0, await w.Db.NotificationReads.CountAsync());
        Assert.Equal(1, await TotalAsync(kit, insider));
    }

    [Fact]
    public async Task MarkRead_Batch_AboveTwoHundred_IsAFieldError()
    {
        var (_, kit, actor) = NewWorld();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => kit.Reader(actor).MarkReadAsync(Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToList()));

        Assert.Contains(ex.Errors, e => e.Field == "ids");
    }

    [Fact]
    public async Task ReadAll_AffectsOnlyTheCallingUser_AndLaterItemsStillArrive()
    {
        var (w, kit, actor) = NewWorld();
        var (_, u5) = kit.CompanyWide("u5", Approve);
        var (_, u8) = kit.CompanyWide("u8", Approve);
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "one"));
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "two"));

        await kit.Reader(u5).ReadAllAsync(null);
        await Task.Delay(15);
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "three"));

        Assert.Equal(["three"], (await kit.Reader(u5).ListAsync(null, 1, 50)).Items.Select(i => i.Type).ToArray());
        Assert.Equal(3, await TotalAsync(kit, u8)); // AC13
    }

    [Fact]
    public async Task ReadAll_UpToCappedAtNow_NeverMovesBackwards()
    {
        var (w, kit, actor) = NewWorld();
        var (user, m) = kit.CompanyWide("u", Approve);

        await kit.Reader(m).ReadAllAsync(DateTimeOffset.UtcNow.AddDays(5));
        var first = (await w.Db.NotificationReadStates.AsNoTracking().SingleAsync(s => s.UserId == user.Id)).ReadAllBefore;
        await kit.Reader(m).ReadAllAsync(DateTimeOffset.UtcNow.AddMinutes(-30));
        var second = (await w.Db.NotificationReadStates.AsNoTracking().SingleAsync(s => s.UserId == user.Id)).ReadAllBefore;

        Assert.True(first <= DateTimeOffset.UtcNow);
        Assert.Equal(first, second);
    }

    // ------------------------------------------------------------------ list shape

    [Fact]
    public async Task List_ActionItemsArePinnedFirst_ThenNewestFirst()
    {
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.CompanyWide("reader", Approve);
        await kit.PublishAsync(actor, NotificationKit.Action([Approve], [w.B1.Id], Guid.NewGuid(), type: "act"));
        await Task.Delay(5);
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "newer-fyi"));
        await Task.Delay(5);
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "newest-fyi"));

        var order = (await kit.Reader(m).ListAsync(null, 1, 50)).Items.Select(i => i.Type).ToArray();

        Assert.Equal(["act", "newest-fyi", "newer-fyi"], order); // AC16
    }

    [Fact]
    public async Task List_TabsFilterByCategoryAndAction_BadTabAndPageSizeAreFieldErrors()
    {
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.CompanyWide("reader", Approve, "Purchase.View");
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "stock", category: NotificationCategories.Stock));
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "purchase", category: NotificationCategories.Purchase));
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "masters", category: NotificationCategories.Masters));
        await kit.PublishAsync(actor, NotificationKit.Action([Approve], [w.B1.Id], Guid.NewGuid(), type: "act"));
        var reader = kit.Reader(m);

        Assert.Equal(new[] { "act", "stock" }, (await reader.ListAsync("stock", 1, 50)).Items.Select(i => i.Type).Order().ToArray());
        Assert.Equal(new[] { "purchase" }, (await reader.ListAsync("purchase", 1, 50)).Items.Select(i => i.Type).ToArray());
        Assert.Equal(new[] { "masters" }, (await reader.ListAsync("masters", 1, 50)).Items.Select(i => i.Type).ToArray());
        Assert.Equal(new[] { "act" }, (await reader.ListAsync("action", 1, 50)).Items.Select(i => i.Type).ToArray());
        Assert.Empty((await reader.ListAsync("announcements", 1, 50)).Items);
        Assert.Equal(4, (await reader.ListAsync("all", 1, 50)).Total);
        Assert.Contains((await Assert.ThrowsAsync<DomainValidationException>(() => reader.ListAsync("nope", 1, 50))).Errors, e => e.Field == "tab");
        Assert.Contains((await Assert.ThrowsAsync<DomainValidationException>(() => reader.ListAsync("all", 1, 101))).Errors, e => e.Field == "pageSize");
    }

    [Fact]
    public async Task List_PagesResults()
    {
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.CompanyWide("reader", Approve);
        for (var i = 0; i < 5; i++) await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: $"t{i}"));

        var page2 = await kit.Reader(m).ListAsync("all", 2, 2);

        Assert.Equal(5, page2.Total);
        Assert.Equal(2, page2.Items.Count);
    }

    [Fact]
    public async Task List_Item_CarriesActorSnapshotLabelsAndGroupKey()
    {
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.CompanyWide("reader", Approve);
        var doc = Guid.NewGuid();
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], documentId: doc));

        var item = Assert.Single((await kit.Reader(m).ListAsync(null, 1, 50)).Items);

        Assert.Equal("actor Test", item.ActorName);
        Assert.Equal($"{NotificationDocumentTypes.StockTransfer}:{doc}", item.GroupKey); // BR12
        Assert.Equal(w.B1.Id, item.BranchId);
        Assert.Equal(w.B1.Name, Assert.Single(item.Branches).Name);
        Assert.Contains("\"n\":1", item.Payload);
    }

    [Fact]
    public async Task UnreadCount_IsCappedAtOneHundred()
    {
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.CompanyWide("reader", Approve);
        for (var i = 0; i < 105; i++) await kit.Publisher(actor).PublishAsync(NotificationKit.Fyi([Approve], [w.B1.Id]));
        await w.Db.SaveChangesAsync();
        w.Db.ChangeTracker.Clear();

        var count = await kit.Reader(m).UnreadCountAsync();

        Assert.Equal(100, count.Unread); // AC21: the badge shows 99+
        Assert.NotNull(count.Latest);
    }

    [Fact]
    public async Task GetAsync_VisibleReadItem_StillOpens_InvisibleIsNull()
    {
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.CompanyWide("reader", Approve);
        var (_, outsider) = kit.BranchMember("out", ["Sales.View"], w.B1.Id);
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id]));
        var id = (await kit.Reader(m).ListAsync(null, 1, 50)).Items.Single().Id;
        await kit.Reader(m).MarkReadAsync(id);

        Assert.NotNull(await kit.Reader(m).GetAsync(id));
        Assert.Null(await kit.Reader(outsider).GetAsync(id));
    }

    // ------------------------------------------------------------------ pending actions

    [Fact]
    public async Task PendingActions_CountOpenItemsByType_IgnoringReadState()
    {
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.CompanyWide("approver", Approve, "StockTransfers.Dispatch");
        for (var i = 0; i < 3; i++) await kit.PublishAsync(actor, NotificationKit.Action([Approve], [w.B1.Id], Guid.NewGuid()));
        await kit.PublishAsync(actor, NotificationKit.Action(["StockTransfers.Dispatch"], [w.B1.Id], Guid.NewGuid(), NotificationActionTypes.TransferDispatch));
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id]));
        await kit.Reader(m).ReadAllAsync(null); // NT-D45: the card counts open work whether or not it was read

        var summary = await kit.Reader(m).GetPendingActionsAsync();

        Assert.Equal(4, summary.Total);
        Assert.Equal(3, summary.Groups.Single(g => g.ActionType == NotificationActionTypes.TransferApprove).Count);
        Assert.Equal(1, summary.Groups.Single(g => g.ActionType == NotificationActionTypes.TransferDispatch).Count);
        Assert.Equal(0, (await kit.Reader(m).UnreadCountAsync()).Unread);
    }

    [Fact]
    public async Task PendingActions_ListsAtMostFiveItemsPerGroup_AndOnlyVisibleOnes()
    {
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.BranchMember("b1", [Approve], w.B1.Id);
        for (var i = 0; i < 7; i++) await kit.PublishAsync(actor, NotificationKit.Action([Approve], [w.B1.Id], Guid.NewGuid()));
        await kit.PublishAsync(actor, NotificationKit.Action([Approve], [w.B2.Id], Guid.NewGuid()));

        var group = Assert.Single((await kit.Reader(m).GetPendingActionsAsync()).Groups);

        Assert.Equal(7, group.Count);
        Assert.Equal(5, group.Items.Count);
        Assert.All(group.Items, i => Assert.Equal(w.B1.Id, i.BranchId));
    }

    // ------------------------------------------------------------------ deep link

    [Fact]
    public async Task CheckTarget_MissingDocument_NotFound_ExistingDocument_Ok_InvisibleNotification_Null()
    {
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.CompanyWide("reader", Approve);
        var (_, outsider) = kit.BranchMember("out", ["Sales.View"], w.B1.Id);
        var existing = new StockTransfer { Id = Guid.NewGuid(), TransferNo = "TR-1", BranchId = w.B1.Id, SourceBranchId = w.B1.Id, DestinationBranchId = w.B2.Id, Status = StockTransferStatus.Requested };
        w.Db.StockTransfers.Add(existing);
        await w.Db.SaveChangesAsync();
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], documentId: existing.Id, type: "present"));
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], documentId: Guid.NewGuid(), type: "gone"));
        var items = (await kit.Reader(m).ListAsync(null, 1, 50)).Items;

        var ok = await kit.Reader(m).CheckTargetAsync(items.Single(i => i.Type == "present").Id);
        var gone = await kit.Reader(m).CheckTargetAsync(items.Single(i => i.Type == "gone").Id);

        Assert.Equal(NotificationTargetStatus.Ok, ok!.Status);
        Assert.Equal(existing.Id, ok.DocumentId);
        Assert.Equal(NotificationTargetStatus.NotFound, gone!.Status);
        Assert.Null(await kit.Reader(outsider).CheckTargetAsync(items[0].Id)); // 404: the notification itself is not visible
    }

    [Fact]
    public async Task CheckTarget_DocumentOfAnotherBranch_NoAccess_AndSwitchBranchWhenAccessible()
    {
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.CompanyWide("reader", Approve);
        var atB2 = new StockTransfer { Id = Guid.NewGuid(), TransferNo = "TR-2", BranchId = w.B2.Id, SourceBranchId = w.B2.Id, DestinationBranchId = w.B2.Id, Status = StockTransferStatus.Requested };
        w.Db.StockTransfers.Add(atB2);
        await w.Db.SaveChangesAsync();
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B2.Id], documentId: atB2.Id));
        var id = (await kit.Reader(m).ListAsync(null, 1, 50)).Items.Single().Id;

        var onlyB1 = new BranchContext();
        onlyB1.Set(w.B1.Id, new HashSet<Guid> { w.B1.Id });
        var noAccess = await kit.Reader(m, onlyB1).CheckTargetAsync(id);

        var working = BranchContext.Unrestricted(w.B1.Id); // can access every branch, works in B1
        var switchTo = await kit.Reader(m, working).CheckTargetAsync(id);

        Assert.Equal(NotificationTargetStatus.NoAccess, noAccess!.Status);
        Assert.Equal(NotificationTargetStatus.Ok, switchTo!.Status);
        Assert.Equal(w.B2.Id, switchTo.SwitchToBranchId); // AC5: the deep link switches the working branch
    }

    [Fact]
    public async Task CheckTarget_DestinationOnlyUserWorkingElsewhere_SwitchesToTheDestination()
    {
        // Review M2: the label branch is the source (B1); a user who can only reach the destination (B2) and works in a third branch
        // must be switched to B2, not left where the branch read filter hides the transfer.
        var (w, kit, actor) = NewWorld();
        var (_, m) = kit.CompanyWide("reader", Approve);
        var transfer = new StockTransfer { Id = Guid.NewGuid(), TransferNo = "TR-3", BranchId = w.B1.Id, SourceBranchId = w.B1.Id, DestinationBranchId = w.B2.Id, Status = StockTransferStatus.Dispatched };
        w.Db.StockTransfers.Add(transfer);
        await w.Db.SaveChangesAsync();
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id, w.B2.Id], documentId: transfer.Id));
        var id = (await kit.Reader(m).ListAsync(null, 1, 50)).Items.Single().Id;

        var elsewhere = Guid.NewGuid();
        var destinationOnly = new BranchContext();
        destinationOnly.Set(elsewhere, new HashSet<Guid> { elsewhere, w.B2.Id });
        var target = await kit.Reader(m, destinationOnly).CheckTargetAsync(id);

        var inDestination = new BranchContext();
        inDestination.Set(w.B2.Id, new HashSet<Guid> { w.B2.Id });
        var stay = await kit.Reader(m, inDestination).CheckTargetAsync(id);

        Assert.Equal(NotificationTargetStatus.Ok, target!.Status);
        Assert.Equal(w.B2.Id, target.SwitchToBranchId);
        Assert.Equal(NotificationTargetStatus.Ok, stay!.Status);
        Assert.Null(stay.SwitchToBranchId); // already working in a branch that sees the document
    }
}
