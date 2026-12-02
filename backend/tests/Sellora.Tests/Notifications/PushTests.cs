using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Notifications;

/// <summary>Notifications N5: recipient resolution, payload, delivery outcomes, subscription upsert / delete, and the commit-time push signal. No real push service is ever called (fake <see cref="IPushSender"/>).</summary>
public class PushTests
{
    private const string Approve = "StockTransfers.Approve";
    private const string Key = "BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM";

    private sealed class FakeSender : IPushSender
    {
        public string Channel => PushChannels.WebPush;
        public bool IsEnabled { get; set; } = true;
        public Func<PushSubscription, PushSendResult> Result { get; set; } = _ => PushSendResult.Sent;
        public List<(string Endpoint, PushPayload Payload)> Calls { get; } = [];

        public Task<PushSendResult> SendAsync(PushSubscription subscription, PushPayload payload, CancellationToken ct)
        {
            lock (Calls) Calls.Add((subscription.Endpoint, payload));
            return Task.FromResult(Result(subscription));
        }
    }

    /// <summary>Real time plus an adjustable offset (the publisher stamps real time).</summary>
    private sealed class TestTime : TimeProvider
    {
        public TimeSpan Offset { get; set; }
        public DateTimeOffset Now => DateTimeOffset.UtcNow + Offset;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fixture
    {
        public RbacWorld W { get; } = new();
        public NotificationKit Kit { get; }
        public FakeSender Sender { get; } = new();
        public TestTime Time { get; } = new();
        public NotificationPushDispatcher Dispatcher { get; }

        public Fixture()
        {
            Kit = new NotificationKit(W.Db);
            var services = new ServiceCollection();
            services.AddScoped<CompanyContext>();
            services.AddScoped<BranchContext>();
            services.AddScoped<ICompanyContext>(sp => sp.GetRequiredService<CompanyContext>());
            services.AddScoped<IBranchContext>(sp => sp.GetRequiredService<BranchContext>());
            services.AddScoped(sp => new SelloraDbContext(W.Options, sp.GetRequiredService<ICompanyContext>(), sp.GetRequiredService<IBranchContext>()));
            Dispatcher = new NotificationPushDispatcher(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), [Sender], Time, NullLogger<NotificationPushDispatcher>.Instance);
        }

        public async Task<(User User, UserCompanyMembership M)> MemberWithSubAsync(string name, string[] codes, params Guid[] branches)
        {
            var (u, m) = branches.Length == 0 ? Kit.CompanyWide(name, codes) : Kit.BranchMember(name, codes, branches);
            await SubscribeAsync(u, $"https://fcm.googleapis.com/{name}");
            return (u, m);
        }

        public async Task<PushSubscription> SubscribeAsync(User u, string endpoint)
        {
            var sub = new PushSubscription { Id = Guid.NewGuid(), CompanyId = TestCompany.DefaultId, UserId = u.Id, Endpoint = endpoint, P256dh = Key, Auth = "auth" };
            W.Db.PushSubscriptions.Add(sub);
            await W.Db.SaveChangesAsync();
            W.Db.ChangeTracker.Clear();
            return sub;
        }

        public async Task<Guid> LastNotificationAsync() => (await W.Db.Notifications.AsNoTracking().OrderByDescending(n => n.CreatedAt).FirstAsync()).Id;

        public Task DispatchAsync(Guid id) => Dispatcher.DispatchAsync([new PushCandidate(TestCompany.DefaultId, id)], CancellationToken.None);

        public Task<List<PushSubscription>> SubsAsync() => W.Db.PushSubscriptions.AsNoTracking().OrderBy(s => s.Endpoint).ToListAsync();
    }

    // ------------------------------------------------------------------ recipient resolution

    [Fact]
    public async Task Action_PushesToBranchHolderWithSubscription_NotActorExcludedOrOtherBranchOrUnsubscribed()
    {
        var f = new Fixture();
        var (_, actor) = f.Kit.CompanyWide("actor", Approve);
        await f.SubscribeAsync((await f.W.Db.Users.AsNoTracking().SingleAsync(u => u.Id == actor.UserId)), "https://fcm.googleapis.com/actor");
        await f.MemberWithSubAsync("b1", [Approve], f.W.B1.Id);
        var (excluded, _) = await f.MemberWithSubAsync("excluded", [Approve], f.W.B1.Id);
        await f.MemberWithSubAsync("b2", [Approve], f.W.B2.Id);              // holds it at another branch only
        f.Kit.BranchMember("nosub", [Approve], f.W.B1.Id);                   // no subscription: never evaluated
        await f.MemberWithSubAsync("wrongperm", ["Sales.View"], f.W.B1.Id);  // same branch, wrong permission

        var e = NotificationKit.Action([Approve], [f.W.B1.Id], Guid.NewGuid()) with { ExcludedUserIds = [excluded.Id] };
        await f.Kit.PublishAsync(actor, e);
        await f.DispatchAsync(await f.LastNotificationAsync());

        Assert.Equal(["https://fcm.googleapis.com/b1"], f.Sender.Calls.Select(c => c.Endpoint).ToArray());
    }

    [Fact]
    public async Task Fyi_IsNeverPushed()
    {
        var f = new Fixture();
        var (_, actor) = f.Kit.CompanyWide("actor", Approve);
        await f.MemberWithSubAsync("reader", [Approve], f.W.B1.Id);

        await f.Kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [f.W.B1.Id]));
        await f.DispatchAsync(await f.LastNotificationAsync());

        Assert.Empty(f.Sender.Calls);
    }

    [Fact]
    public async Task ClosedAction_IsNotPushed()
    {
        var f = new Fixture();
        var (_, actor) = f.Kit.CompanyWide("actor", Approve);
        await f.MemberWithSubAsync("approver", [Approve], f.W.B1.Id);
        await f.Kit.PublishAsync(actor, NotificationKit.Action([Approve], [f.W.B1.Id], Guid.NewGuid()));
        var id = await f.LastNotificationAsync();
        var row = await f.W.Db.Notifications.SingleAsync(n => n.Id == id);
        row.IsOpen = false;
        await f.W.Db.SaveChangesAsync();

        await f.DispatchAsync(id);

        Assert.Empty(f.Sender.Calls);
    }

    [Fact]
    public async Task Announcement_IsPushed_WithGenericBody_ButNotBeforeItsScheduledRelease()
    {
        var f = new Fixture();
        var (_, sender) = f.Kit.CompanyWide("sender", Approve);
        await f.MemberWithSubAsync("reader", [Approve], f.W.B1.Id);
        var e = NotificationKit.Fyi([Approve], [f.W.B1.Id], category: NotificationCategories.Announcements) with { PublishedAt = f.Time.Now.AddHours(2) };
        await f.Kit.PublishAsync(sender, e);
        var id = await f.LastNotificationAsync();

        await f.DispatchAsync(id);
        Assert.Empty(f.Sender.Calls); // scheduled: not yet

        f.Time.Offset = TimeSpan.FromHours(3); // the N4 release enqueues it again
        await f.DispatchAsync(id);
        var call = Assert.Single(f.Sender.Calls);
        Assert.StartsWith("New announcement from ", call.Payload.Body);
    }

    [Fact]
    public async Task Payload_IsGeneric_HasRelativeDeepLink_AndTagIsTheNotificationId()
    {
        var f = new Fixture();
        var (_, actor) = f.Kit.CompanyWide("actor", Approve);
        await f.MemberWithSubAsync("approver", [Approve], f.W.B1.Id);
        var e = NotificationKit.Action([Approve], [f.W.B1.Id], Guid.NewGuid(), NotificationActionTypes.TransferApprove)
            with { Payload = new { totalValue = 98765.43m, productName = "Basmati Rice 25kg", message = "secret text" } };
        await f.Kit.PublishAsync(actor, e);
        var id = await f.LastNotificationAsync();

        await f.DispatchAsync(id);

        var p = Assert.Single(f.Sender.Calls).Payload;
        Assert.Equal("Sellora", p.Title);
        Assert.Equal("A transfer needs your approval", p.Body);
        Assert.Equal($"/?notification={id}", p.Url);
        Assert.Equal(id.ToString(), p.Tag);
        var all = p.Title + p.Body + p.Url;
        foreach (var leak in new[] { "98765", "Basmati", "secret", "TR-1" }) Assert.DoesNotContain(leak, all);
    }

    // ------------------------------------------------------------------ delivery outcomes

    [Fact]
    public async Task Gone_DeletesTheSubscription_AndSentResetsFailures()
    {
        var f = new Fixture();
        var (_, actor) = f.Kit.CompanyWide("actor", Approve);
        await f.MemberWithSubAsync("gone", [Approve], f.W.B1.Id);
        var (u, _) = await f.MemberWithSubAsync("ok", [Approve], f.W.B1.Id);
        var ok = await f.W.Db.PushSubscriptions.SingleAsync(s => s.UserId == u.Id);
        ok.FailureCount = 3;
        await f.W.Db.SaveChangesAsync();
        f.W.Db.ChangeTracker.Clear();
        f.Sender.Result = s => s.Endpoint.EndsWith("/gone") ? PushSendResult.Gone : PushSendResult.Sent;

        await f.Kit.PublishAsync(actor, NotificationKit.Action([Approve], [f.W.B1.Id], Guid.NewGuid()));
        await f.DispatchAsync(await f.LastNotificationAsync());

        var left = Assert.Single(await f.SubsAsync());
        Assert.EndsWith("/ok", left.Endpoint);
        Assert.Equal(0, left.FailureCount);
        Assert.NotNull(left.LastSuccessAt);
    }

    [Fact]
    public async Task Failure_IsCounted_AndTheRowIsDeletedAfterFiveConsecutiveFailedCycles()
    {
        var f = new Fixture();
        var (_, actor) = f.Kit.CompanyWide("actor", Approve);
        await f.MemberWithSubAsync("flaky", [Approve], f.W.B1.Id);
        f.Sender.Result = _ => PushSendResult.Failed;

        for (var i = 1; i <= NotificationPushDispatcher.MaxConsecutiveFailures; i++)
        {
            await f.Kit.PublishAsync(actor, NotificationKit.Action([Approve], [f.W.B1.Id], Guid.NewGuid()));
            await f.DispatchAsync(await f.LastNotificationAsync());
            var rows = await f.SubsAsync();
            if (i < NotificationPushDispatcher.MaxConsecutiveFailures)
            {
                var row = Assert.Single(rows);
                Assert.Equal(i, row.FailureCount);
                Assert.NotNull(row.LastFailureAt);
            }
            else Assert.Empty(rows);
        }
    }

    [Fact]
    public async Task Disabled_MakesNoCalls()
    {
        var f = new Fixture();
        f.Sender.IsEnabled = false;
        var (_, actor) = f.Kit.CompanyWide("actor", Approve);
        await f.MemberWithSubAsync("approver", [Approve], f.W.B1.Id);
        await f.Kit.PublishAsync(actor, NotificationKit.Action([Approve], [f.W.B1.Id], Guid.NewGuid()));

        await f.DispatchAsync(await f.LastNotificationAsync());

        Assert.False(f.Dispatcher.IsEnabled);
        Assert.Empty(f.Sender.Calls);
    }

    [Fact]
    public void WebPushSender_WithoutKeys_IsDisabled_AndConfiguredNeedsAllThreeSettings()
    {
        var sender = new WebPushSender(new HttpClient(), Options.Create(new PushOptions()), NullLogger<WebPushSender>.Instance);
        Assert.False(sender.IsEnabled);
        Assert.False(new PushOptions { VapidPublicKey = "a", VapidPrivateKey = "b" }.IsConfigured);
        Assert.True(new PushOptions { VapidPublicKey = "a", VapidPrivateKey = "b", Subject = "mailto:ops@example.test" }.IsConfigured);
    }

    // ------------------------------------------------------------------ subscriptions

    private static PushSubscriptionInput Sub(string endpoint) => new(endpoint, Key, "tBHItJI5svbpez7KI4CCXg", "UA");

    [Fact]
    public async Task Upsert_SameEndpointByAnotherUser_MovesItToThatUser()
    {
        var f = new Fixture();
        var (a, ma) = f.Kit.CompanyWide("a", Approve);
        var (b, mb) = f.Kit.CompanyWide("b", Approve);
        const string endpoint = "https://fcm.googleapis.com/shared-terminal";

        await new PushSubscriptionService(f.W.Db, NotificationKit.Context(ma), TimeProvider.System, Options.Create(new PushOptions())).UpsertAsync(Sub(endpoint));
        await new PushSubscriptionService(f.W.Db, NotificationKit.Context(mb), TimeProvider.System, Options.Create(new PushOptions())).UpsertAsync(Sub(endpoint));

        var row = Assert.Single(await f.SubsAsync());
        Assert.Equal(b.Id, row.UserId);
        Assert.NotEqual(a.Id, row.UserId);
    }

    [Fact]
    public async Task Upsert_SameEndpointInAnotherCompany_RemovesTheOtherCompanysRow_AndOnlyTheNewUserReceivesPushes()
    {
        var f = new Fixture();
        var (u, m) = f.Kit.BranchMember("a", [Approve], f.W.B1.Id);
        const string endpoint = "https://fcm.googleapis.com/x";
        await using (var other = new SelloraDbContext(f.W.Options, TestCompany.For(TestCompany.OtherId), TestCompany.Branch))
        {
            other.PushSubscriptions.Add(new PushSubscription { Id = Guid.NewGuid(), CompanyId = TestCompany.OtherId, UserId = Guid.NewGuid(), Endpoint = endpoint, P256dh = Key, Auth = "x" });
            await other.SaveChangesAsync();
        }

        await new PushSubscriptionService(f.W.Db, NotificationKit.Context(m), TimeProvider.System, Options.Create(new PushOptions())).UpsertAsync(Sub(endpoint));

        var all = await f.W.Db.PushSubscriptions.IgnoreQueryFilters().Where(s => s.Endpoint == endpoint).ToListAsync();
        var row = Assert.Single(all);
        Assert.Equal(TestCompany.DefaultId, row.CompanyId);
        Assert.Equal(u.Id, row.UserId);

        var (_, actor) = f.Kit.CompanyWide("actor", Approve);
        await f.Kit.PublishAsync(actor, NotificationKit.Action([Approve], [f.W.B1.Id], Guid.NewGuid()));
        await f.DispatchAsync(await f.LastNotificationAsync());
        Assert.Equal([endpoint], f.Sender.Calls.Select(c => c.Endpoint).ToArray());
    }

    [Theory]
    [InlineData("https://evil.example.test/x")]
    [InlineData("https://fcm.googleapis.com.evil.test/x")]
    [InlineData("https://notfcm.googleapis.com/x")]
    [InlineData("https://127.0.0.1/x")]
    [InlineData("https://[::1]/x")]
    [InlineData("https://user:pw@fcm.googleapis.com/x")]
    [InlineData("https://fcm.googleapis.com:8443/x")]
    public async Task Upsert_UnsupportedPushServiceHost_IsRejectedOnTheEndpointField(string endpoint)
    {
        var f = new Fixture();
        var (_, m) = f.Kit.CompanyWide("a", Approve);
        var ex = await Assert.ThrowsAsync<DomainValidationException>(() =>
            new PushSubscriptionService(f.W.Db, NotificationKit.Context(m), TimeProvider.System, Options.Create(new PushOptions())).UpsertAsync(Sub(endpoint)));
        Assert.Equal("endpoint", ex.Field);
        Assert.Empty(await f.SubsAsync());
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc")]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc")]
    [InlineData("https://FCM.Googleapis.com/x")]
    [InlineData("https://wns2-par02p.notify.windows.com/w/?token=abc")]
    [InlineData("https://web.push.apple.com/abc")]
    public void PushOptions_Defaults_AllowTheKnownPushServices(string endpoint) => Assert.True(new PushOptions().IsEndpointAllowed(endpoint));

    [Fact]
    public async Task Upsert_EleventhSubscription_DropsTheOldestOne()
    {
        var f = new Fixture();
        var (u, m) = f.Kit.CompanyWide("a", Approve);
        var service = new PushSubscriptionService(f.W.Db, NotificationKit.Context(m), TimeProvider.System, Options.Create(new PushOptions()));
        for (var i = 0; i < 10; i++)
        {
            f.W.Db.PushSubscriptions.Add(new PushSubscription { Id = Guid.NewGuid(), CompanyId = TestCompany.DefaultId, UserId = u.Id, Endpoint = $"https://fcm.googleapis.com/old{i:00}", P256dh = Key, Auth = "a", CreatedAt = DateTimeOffset.UtcNow.AddDays(-30 + i) });
        }
        await f.W.Db.SaveChangesAsync();

        await service.UpsertAsync(Sub("https://fcm.googleapis.com/new"));
        await service.UpsertAsync(Sub("https://fcm.googleapis.com/new2"));

        var endpoints = (await f.SubsAsync()).Select(s => s.Endpoint).ToList();
        Assert.Equal(10, endpoints.Count);
        Assert.DoesNotContain("https://fcm.googleapis.com/old00", endpoints);
        Assert.DoesNotContain("https://fcm.googleapis.com/old01", endpoints);
        Assert.Contains("https://fcm.googleapis.com/new", endpoints);
        Assert.Contains("https://fcm.googleapis.com/new2", endpoints);
    }

    [Fact]
    public async Task Sender_StoredRowWithUnsupportedHost_IsGone_WithoutARequest()
    {
        var vapid = WebPush.VapidHelper.GenerateVapidKeys();
        var sender = new WebPushSender(new HttpClient(new ThrowingHandler()), Options.Create(new PushOptions { VapidPublicKey = vapid.PublicKey, VapidPrivateKey = vapid.PrivateKey, Subject = "mailto:ops@example.test" }), NullLogger<WebPushSender>.Instance);
        var sub = new PushSubscription { Endpoint = "https://169.254.169.254/latest", P256dh = Key, Auth = "tBHItJI5svbpez7KI4CCXg" };
        Assert.True(sender.IsEnabled);
        Assert.Equal(PushSendResult.Gone, await sender.SendAsync(sub, new PushPayload("t", "b", "/", "tag"), CancellationToken.None));
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new InvalidOperationException("no request expected");
    }

    [Fact]
    public async Task DisabledUser_IsNotPushed()
    {
        var f = new Fixture();
        var (_, actor) = f.Kit.CompanyWide("actor", Approve);
        var (off, _) = await f.MemberWithSubAsync("off", [Approve], f.W.B1.Id);
        await f.MemberWithSubAsync("on", [Approve], f.W.B1.Id);
        var user = await f.W.Db.Users.SingleAsync(x => x.Id == off.Id);
        user.Status = UserStatus.Disabled;
        await f.W.Db.SaveChangesAsync();

        await f.Kit.PublishAsync(actor, NotificationKit.Action([Approve], [f.W.B1.Id], Guid.NewGuid()));
        await f.DispatchAsync(await f.LastNotificationAsync());

        Assert.Equal(["https://fcm.googleapis.com/on"], f.Sender.Calls.Select(c => c.Endpoint).ToArray());
    }

    [Fact]
    public async Task Delete_RemovesOwnRowOnly()
    {
        var f = new Fixture();
        var (a, ma) = f.Kit.CompanyWide("a", Approve);
        var (b, _) = f.Kit.CompanyWide("b", Approve);
        await f.SubscribeAsync(a, "https://fcm.googleapis.com/a");
        await f.SubscribeAsync(b, "https://fcm.googleapis.com/b");
        var service = new PushSubscriptionService(f.W.Db, NotificationKit.Context(ma), TimeProvider.System, Options.Create(new PushOptions()));

        Assert.False(await service.DeleteAsync("https://fcm.googleapis.com/b")); // someone else's
        Assert.True(await service.DeleteAsync("https://fcm.googleapis.com/a"));

        Assert.Equal(["https://fcm.googleapis.com/b"], (await f.SubsAsync()).Select(s => s.Endpoint).ToArray());
    }

    [Theory]
    [InlineData("http://fcm.googleapis.com/x", Key, "auth", "endpoint")]
    [InlineData("", Key, "auth", "endpoint")]
    [InlineData("https://fcm.googleapis.com/x", "", "auth", "p256dh")]
    [InlineData("https://fcm.googleapis.com/x", Key, "", "auth")]
    [InlineData("https://fcm.googleapis.com/x", "has spaces!", "auth", "p256dh")]
    public async Task Upsert_Invalid_ThrowsOnTheField(string endpoint, string p256dh, string auth, string field)
    {
        var f = new Fixture();
        var (_, m) = f.Kit.CompanyWide("a", Approve);
        var ex = await Assert.ThrowsAsync<DomainValidationException>(() =>
            new PushSubscriptionService(f.W.Db, NotificationKit.Context(m), TimeProvider.System, Options.Create(new PushOptions())).UpsertAsync(new PushSubscriptionInput(endpoint, p256dh, auth, null)));
        Assert.Equal(field, ex.Field);
        Assert.Empty(await f.SubsAsync());
    }

    [Fact]
    public async Task Upsert_TooLongEndpointOrAuth_Throws()
    {
        var f = new Fixture();
        var (_, m) = f.Kit.CompanyWide("a", Approve);
        var service = new PushSubscriptionService(f.W.Db, NotificationKit.Context(m), TimeProvider.System, Options.Create(new PushOptions()));
        var longEndpoint = await Assert.ThrowsAsync<DomainValidationException>(() => service.UpsertAsync(Sub("https://fcm.googleapis.com/" + new string('a', 2000))));
        Assert.Equal("endpoint", longEndpoint.Field);
        var longAuth = await Assert.ThrowsAsync<DomainValidationException>(() => service.UpsertAsync(new PushSubscriptionInput("https://fcm.googleapis.com/x", Key, new string('a', 101), null)));
        Assert.Equal("auth", longAuth.Field);
    }

    // ------------------------------------------------------------------ commit-time signal

    private sealed class RecordingSignal : INotificationSignal
    {
        public List<(Guid Company, Guid Id)> Pushes { get; } = [];
        public void Signal(Guid companyId) { }
        public void SignalPush(Guid companyId, Guid notificationId) => Pushes.Add((companyId, notificationId));
    }

    private static Notification New(string kind, string category, bool open) => new()
    {
        Id = Guid.NewGuid(), CompanyId = TestCompany.DefaultId, Type = "t", Category = category, Kind = kind, Priority = NotificationPriorities.Info, Payload = "{}", IsOpen = open,
        ActionType = kind == NotificationKinds.Action ? NotificationActionTypes.TransferApprove : null,
    };

    [Fact]
    public async Task Commit_SignalsPushOnlyForNewOpenActionsAndAnnouncements()
    {
        var signal = new RecordingSignal();
        var interceptor = new NotificationCommitInterceptor(signal, NullLogger<NotificationCommitInterceptor>.Instance);
        var options = new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).AddInterceptors(interceptor).Options;
        var db = TestCompany.NewDb(options);
        var action = New(NotificationKinds.Action, NotificationCategories.Stock, true);
        var announcement = New(NotificationKinds.Info, NotificationCategories.Announcements, false);
        db.Notifications.AddRange(action, announcement, New(NotificationKinds.Info, NotificationCategories.Stock, false), New(NotificationKinds.Action, NotificationCategories.Stock, false));

        await db.SaveChangesAsync();
        Assert.Equal([action.Id, announcement.Id], signal.Pushes.Select(p => p.Id).OrderBy(i => i == action.Id ? 0 : 1).ToArray());

        signal.Pushes.Clear();
        action.IsOpen = false; // a later change to an existing row is not a new push
        await db.SaveChangesAsync();
        Assert.Empty(signal.Pushes);
    }

    [Fact]
    public void Commit_RolledBackNotificationIsNeverSignalledForPush()
    {
        var signal = new RecordingSignal();
        var interceptor = new NotificationCommitInterceptor(signal, NullLogger<NotificationCommitInterceptor>.Instance);
        var options = new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = TestCompany.NewDb(options);
        db.Notifications.Add(New(NotificationKinds.Action, NotificationCategories.Stock, true));

        interceptor.Note(db);
        interceptor.Saved(inTransaction: true);
        interceptor.RolledBack();
        interceptor.Committed();

        Assert.Empty(signal.Pushes);
    }
}
