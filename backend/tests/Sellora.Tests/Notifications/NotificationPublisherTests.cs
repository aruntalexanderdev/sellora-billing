using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Notifications;

public class NotificationPublisherTests
{
    private const string Approve = "StockTransfers.Approve";

    private static (RbacWorld W, NotificationKit Kit) NewWorld()
    {
        var w = new RbacWorld();
        return (w, new NotificationKit(w.Db));
    }

    [Fact]
    public async Task PublishAsync_WithoutMembership_StagesNothing()
    {
        var (w, _) = NewWorld();
        // Seeder, startup migrations, jobs and platform reset run without a membership context (AC20).
        var publisher = new NotificationPublisher(w.Db, new MembershipContext(), TestCompany.Branch);

        await publisher.PublishAsync(NotificationKit.Fyi([Approve], [w.B1.Id]));
        await publisher.CloseActionsAsync(Guid.NewGuid(), [NotificationActionTypes.TransferApprove]);
        await w.Db.SaveChangesAsync();

        Assert.Empty(w.Db.Notifications.Local);
        Assert.Equal(0, await w.Db.Notifications.CountAsync());
        Assert.Equal(0, await w.Db.NotificationAudiences.CountAsync());
    }

    [Fact]
    public async Task PublishAsync_StagesRowsOnly_NothingPersistedUntilSaveChanges()
    {
        var (w, kit) = NewWorld();
        var (_, actor) = kit.CompanyWide("alice", Approve);

        await kit.Publisher(actor).PublishAsync(NotificationKit.Fyi([Approve, "StockTransfers.View"], [w.B1.Id, w.B2.Id]));
        w.Db.ChangeTracker.Clear(); // a rolled back unit of work discards the staged rows (E18)

        Assert.Equal(0, await w.Db.Notifications.CountAsync());
    }

    [Fact]
    public async Task PublishAsync_Actor_NeverSeesOwnEvent_OthersDo()
    {
        var (w, kit) = NewWorld();
        var (_, actor) = kit.CompanyWide("alice", Approve);
        var (_, other) = kit.CompanyWide("bob", Approve);

        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id]));

        Assert.Equal(0, (await kit.Reader(actor).ListAsync(null, 1, 50)).Total);
        Assert.Equal(1, (await kit.Reader(other).ListAsync(null, 1, 50)).Total);
    }

    [Fact]
    public async Task PublishAsync_ExcludedUserIds_AreHiddenWhileOthersSee()
    {
        var (w, kit) = NewWorld();
        var (_, actor) = kit.CompanyWide("alice", Approve);
        var (maker, makerM) = kit.CompanyWide("maker", Approve);
        var (_, checker) = kit.CompanyWide("checker", Approve);

        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], excluded: [maker.Id]));

        Assert.Equal(0, (await kit.Reader(makerM).ListAsync(null, 1, 50)).Total);
        Assert.Equal(1, (await kit.Reader(checker).ListAsync(null, 1, 50)).Total);
        var row = await w.Db.Notifications.AsNoTracking().SingleAsync();
        Assert.Contains(maker.Id, row.ExcludedUserIds);
        Assert.Contains(row.ActorUserId!.Value, row.ExcludedUserIds);
    }

    [Fact]
    public async Task PublishAsync_SnapshotsActorNameAndBranch()
    {
        var (w, kit) = NewWorld();
        var (user, actor) = kit.CompanyWide("alice", Approve);
        var requested = BranchContext.Unrestricted(w.B1.Id);

        await kit.Publisher(actor, requested).PublishAsync(NotificationKit.Fyi([Approve], [w.B1.Id]));
        await w.Db.SaveChangesAsync();
        // The actor is renamed afterwards: the stored snapshot stays (AC9, E21).
        w.Db.ChangeTracker.Clear();
        (await w.Db.Users.SingleAsync(u => u.Id == user.Id)).FirstName = "Renamed";
        await w.Db.SaveChangesAsync();

        var row = await w.Db.Notifications.AsNoTracking().SingleAsync();
        Assert.Equal("alice Test", row.ActorName);
        Assert.Equal(w.B1.Name, row.ActorBranchName);
        Assert.Equal(user.Id, row.ActorUserId);
    }

    [Fact]
    public async Task PublishAsync_BuildsAudienceKeys_PerCodeAndBranch()
    {
        var (w, kit) = NewWorld();
        var (_, actor) = kit.CompanyWide("alice", Approve);

        await kit.PublishAsync(actor, NotificationKit.Fyi(["Sales.View", "Inventory.Price"], [w.B1.Id, null], anyHolder: true));

        var keys = (await w.Db.NotificationAudiences.AsNoTracking().Select(a => a.AudienceKey).ToListAsync()).Order().ToList();
        Assert.Equal(new[]
        {
            $"p:Inventory.Price:any", $"p:Inventory.Price:b:{w.B1.Id}", "p:Inventory.Price:company",
            $"p:Sales.View:any", $"p:Sales.View:b:{w.B1.Id}", "p:Sales.View:company",
        }.Order(StringComparer.Ordinal).ToList(), keys.Order(StringComparer.Ordinal).ToList());
        var publishedAt = (await w.Db.Notifications.AsNoTracking().SingleAsync()).PublishedAt;
        Assert.All(await w.Db.NotificationAudiences.AsNoTracking().ToListAsync(), a => Assert.Equal(publishedAt, a.PublishedAt));
    }

    [Fact]
    public async Task PublishAsync_SecondOpenActionForSameSubject_IsNotCreated()
    {
        var (w, kit) = NewWorld();
        var (_, actor) = kit.CompanyWide("alice", Approve);
        var subject = Guid.NewGuid();

        // Staged twice in one unit of work, then again after the first was saved (a retry): one open action.
        var publisher = kit.Publisher(actor);
        await publisher.PublishAsync(NotificationKit.Action([Approve], [w.B1.Id], subject));
        await publisher.PublishAsync(NotificationKit.Action([Approve], [w.B1.Id], subject));
        await w.Db.SaveChangesAsync();
        w.Db.ChangeTracker.Clear();
        await kit.PublishAsync(actor, NotificationKit.Action([Approve], [w.B1.Id], subject));

        Assert.Equal(1, await w.Db.Notifications.CountAsync());
    }

    [Fact]
    public async Task PublishAsync_ActionReopenedAfterClose_CreatesNewOpenItem()
    {
        var (w, kit) = NewWorld();
        var (_, actor) = kit.CompanyWide("alice", Approve);
        var subject = Guid.NewGuid();

        await kit.PublishAsync(actor, NotificationKit.Action([Approve], [w.B1.Id], subject));
        await kit.Publisher(actor).CloseActionsAsync(subject, [NotificationActionTypes.TransferApprove]);
        await w.Db.SaveChangesAsync();
        w.Db.ChangeTracker.Clear();
        await kit.PublishAsync(actor, NotificationKit.Action([Approve], [w.B1.Id], subject));

        Assert.Equal(2, await w.Db.Notifications.CountAsync());
        Assert.Equal(1, await w.Db.Notifications.CountAsync(n => n.IsOpen));
    }

    [Fact]
    public async Task PublishAsync_SameDedupKeyTwice_StoresOnce()
    {
        var (w, kit) = NewWorld();
        var (_, actor) = kit.CompanyWide("alice", Approve);

        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], dedupKey: "x:1"));
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], dedupKey: "x:1"));

        Assert.Equal(1, await w.Db.Notifications.CountAsync());
    }

    [Fact]
    public async Task CloseActionsAsync_ClosesForEveryone_AndStampsCloser()
    {
        var (w, kit) = NewWorld();
        var (_, requester) = kit.CompanyWide("alice", Approve);
        var (approverUser, approver) = kit.CompanyWide("bob", Approve);
        var (_, other) = kit.CompanyWide("carol", Approve);
        var subject = Guid.NewGuid();
        await kit.PublishAsync(requester, NotificationKit.Action([Approve], [w.B1.Id], subject));
        Assert.Equal(1, (await kit.Reader(approver).GetPendingActionsAsync()).Total);
        Assert.Equal(1, (await kit.Reader(other).GetPendingActionsAsync()).Total);

        // AC15: bob approves; the item closes for him and for carol, and an FYI is raised.
        var publisher = kit.Publisher(approver);
        await publisher.CloseActionsAsync(subject, [NotificationActionTypes.TransferApprove]);
        await publisher.PublishAsync(NotificationKit.Fyi([Approve], [w.B1.Id], type: "transfer.approved"));
        await w.Db.SaveChangesAsync();
        w.Db.ChangeTracker.Clear();

        var row = await w.Db.Notifications.AsNoTracking().SingleAsync(n => n.Kind == NotificationKinds.Action);
        Assert.False(row.IsOpen);
        Assert.Equal(approverUser.Id, row.ClosedByUserId);
        Assert.NotNull(row.ClosedAt);
        Assert.Equal(0, (await kit.Reader(approver).GetPendingActionsAsync()).Total);
        Assert.Equal(0, (await kit.Reader(other).GetPendingActionsAsync()).Total);
        Assert.Equal(0, (await kit.Reader(other).UnreadCountAsync()).UnreadActions);
        // NT-D10: the closed Action item leaves carol's bell; only the FYI remains.
        Assert.Equal(["transfer.approved"], (await kit.Reader(other).ListAsync(null, 1, 50)).Items.Select(i => i.Type).ToArray());
    }

    [Fact]
    public async Task CloseActionsAsync_RowStagedInSameUnitOfWork_IsClosedBeforeItIsSaved()
    {
        var (w, kit) = NewWorld();
        var (_, actor) = kit.CompanyWide("alice", Approve);
        var subject = Guid.NewGuid();

        var publisher = kit.Publisher(actor);
        await publisher.PublishAsync(NotificationKit.Action([Approve], [w.B1.Id], subject));
        await publisher.CloseActionsAsync(subject, [NotificationActionTypes.TransferApprove]);
        await w.Db.SaveChangesAsync();

        Assert.False((await w.Db.Notifications.AsNoTracking().SingleAsync()).IsOpen);
    }
}
