using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Sellora.Api.Notifications;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Notifications;

public class NotificationRealtimeTests
{
    private sealed class RecordingSignal : INotificationSignal
    {
        public List<Guid> Signals { get; } = [];
        public void Signal(Guid companyId) => Signals.Add(companyId);
    }

    private sealed class ThrowingSignal : INotificationSignal
    {
        public void Signal(Guid companyId) => throw new InvalidOperationException("boom");
    }

    private static (SelloraDbContext Db, NotificationCommitInterceptor Interceptor) NewDb(INotificationSignal signal)
    {
        var interceptor = new NotificationCommitInterceptor(signal, NullLogger<NotificationCommitInterceptor>.Instance);
        var options = new DbContextOptionsBuilder<SelloraDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(interceptor)
            .Options;
        return (TestCompany.NewDb(options), interceptor);
    }

    private static Notification NewNotification() => new()
    {
        Id = Guid.NewGuid(), CompanyId = TestCompany.DefaultId, Type = "test.event", Category = "Stock", Kind = NotificationKinds.Info, Priority = NotificationPriorities.Info, Payload = "{}",
    };

    [Fact]
    public async Task SaveChanges_WithNotificationRowAndNoTransaction_SignalsCompanyOnce()
    {
        var signal = new RecordingSignal();
        var (db, _) = NewDb(signal);
        db.Notifications.Add(NewNotification());

        await db.SaveChangesAsync();

        Assert.Equal([TestCompany.DefaultId], signal.Signals);
    }

    [Fact]
    public async Task SaveChanges_WithoutNotificationRows_SignalsNothing()
    {
        var signal = new RecordingSignal();
        var (db, _) = NewDb(signal);
        db.Units.Add(TestUnits.Piece());

        await db.SaveChangesAsync();

        Assert.Empty(signal.Signals);
    }

    [Fact]
    public void Saved_InsideTransaction_SignalsOnlyAfterCommit_OnceForSeveralSaves()
    {
        var signal = new RecordingSignal();
        var (db, interceptor) = NewDb(signal);

        db.Notifications.Add(NewNotification());
        interceptor.Note(db);
        interceptor.Saved(inTransaction: true); // the in-transaction path (InMemory has no transactions to observe)
        db.Notifications.Add(NewNotification());
        interceptor.Note(db);
        interceptor.Saved(inTransaction: true);
        Assert.Empty(signal.Signals);

        interceptor.Committed();
        interceptor.Committed();

        Assert.Equal([TestCompany.DefaultId], signal.Signals);
    }

    [Fact]
    public void Saved_InsideTransaction_ThenRollback_Discards()
    {
        var signal = new RecordingSignal();
        var (db, interceptor) = NewDb(signal);
        db.Notifications.Add(NewNotification());
        interceptor.Note(db);

        interceptor.Saved(inTransaction: true);
        interceptor.RolledBack();
        interceptor.Committed();

        Assert.Empty(signal.Signals);
    }

    [Fact]
    public void Flush_WhenSignalThrows_NeverReachesTheCaller()
    {
        var (db, interceptor) = NewDb(new ThrowingSignal());
        db.Notifications.Add(NewNotification());
        interceptor.Note(db);

        interceptor.Saved(inTransaction: false);
    }

    [Fact]
    public async Task Dispatch_CoalescesManySignalsOfOneCompany_IntoOneRefresh()
    {
        var queue = new NotificationSignalQueue();
        var sender = new RecordingBroadcaster();
        var service = new NotificationDispatchService(queue, sender, NullLogger<NotificationDispatchService>.Instance, TimeProvider.System, TimeSpan.FromMilliseconds(150));
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        await service.StartAsync(CancellationToken.None);
        for (var i = 0; i < 5; i++) queue.Signal(a);
        queue.Signal(b);
        await Task.Delay(600);
        await service.StopAsync(CancellationToken.None);

        Assert.Equal(1, sender.Sent.Count(x => x == a));
        Assert.Equal(1, sender.Sent.Count(x => x == b));
    }

    [Fact]
    public void GroupName_IsCompanyPrefixedId()
    {
        var id = Guid.NewGuid();
        Assert.Equal($"company:{id}", NotificationsHub.GroupName(id));
    }

    private sealed class RecordingBroadcaster : INotificationBroadcaster
    {
        public List<Guid> Sent { get; } = [];
        public Task SendRefreshAsync(Guid companyId, CancellationToken ct)
        {
            lock (Sent) Sent.Add(companyId);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void HubCompany_PrefersTheMiddlewareContext_FallsBackToTheSignedClaim_ForLongPolling()
    {
        // PR #65 CI: long polling gives the hub a cloned HttpContext with a new DI scope, so the scoped company context is empty there.
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        System.Security.Claims.ClaimsPrincipal User(string? company) => new(new System.Security.Claims.ClaimsIdentity(
            company is null ? [] : [new System.Security.Claims.Claim(Sellora.Domain.Auth.AuthClaimTypes.CompanyId, company)], "test"));

        Assert.Equal(a, NotificationsHub.ResolveCompanyId(User(b.ToString()), a));         // WebSockets / SSE: the middleware's context wins
        Assert.Equal(b, NotificationsHub.ResolveCompanyId(User(b.ToString()), null));      // long polling: the validated claim
        Assert.Equal(b, NotificationsHub.ResolveCompanyId(User(b.ToString()), Guid.Empty));
        Assert.Null(NotificationsHub.ResolveCompanyId(User(null), null));                  // no company: the hub aborts
        Assert.Null(NotificationsHub.ResolveCompanyId(User("not-a-guid"), null));
        Assert.Null(NotificationsHub.ResolveCompanyId(User(Guid.Empty.ToString()), null));
        Assert.Null(NotificationsHub.ResolveCompanyId(null, null));
    }
}
