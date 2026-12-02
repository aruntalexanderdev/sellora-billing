using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.Branches;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Notifications;

/// <summary>Notifications N4 on InMemory: the pure cleanup decisions and batching loop, the request poke throttle, scheduled-announcement release, retention at read time and the settings contract.</summary>
public class NotificationMaintenanceTests
{
    private const string Approve = "StockTransfers.Approve";

    private sealed class FakeTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        private long _ticks;
        public override DateTimeOffset GetUtcNow() => _now;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan by) { _now += by; _ticks += (long)by.TotalMilliseconds; }
    }

    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------------ decisions

    [Theory]
    [InlineData(MaintenanceTrigger.Timer, 1, true)]    // the hourly timer always runs
    [InlineData(MaintenanceTrigger.Poke, 1, false)]    // AC45: a poke does nothing within 24 h
    [InlineData(MaintenanceTrigger.Poke, 23, false)]
    [InlineData(MaintenanceTrigger.Poke, 24, true)]
    [InlineData(MaintenanceTrigger.Poke, 30, true)]
    public void ShouldRun_DependsOnTriggerAndAgeOfTheLastRun(MaintenanceTrigger trigger, int hoursAgo, bool expected) =>
        Assert.Equal(expected, NotificationCleanupPolicy.ShouldRun(trigger, T0.AddHours(-hoursAgo), T0));

    [Fact]
    public void ShouldRun_NeverRun_PokeRuns() => Assert.True(NotificationCleanupPolicy.ShouldRun(MaintenanceTrigger.Poke, null, T0));

    [Fact]
    public async Task RunBatches_2500Rows_TakesThreeBatchesOf1000()
    {
        var remaining = 2500;
        var sizes = new List<int>();
        var result = await NotificationCleanupPolicy.RunBatchesAsync(_ =>
        {
            var n = Math.Min(1000, remaining);
            remaining -= n;
            sizes.Add(n);
            return Task.FromResult(n);
        }, 1000, TimeSpan.FromSeconds(60), new FakeTime(T0), CancellationToken.None);

        Assert.Equal([1000, 1000, 500], sizes);
        Assert.Equal(new BatchLoopResult(2500, 3, false), result); // AC47: never one unbounded statement
    }

    [Fact]
    public async Task RunBatches_ExactMultiple_EndsWithAnEmptyBatch()
    {
        var remaining = 2000;
        var result = await NotificationCleanupPolicy.RunBatchesAsync(_ =>
        {
            var n = Math.Min(1000, remaining);
            remaining -= n;
            return Task.FromResult(n);
        }, 1000, TimeSpan.FromSeconds(60), new FakeTime(T0), CancellationToken.None);
        Assert.Equal(new BatchLoopResult(2000, 3, false), result);
    }

    [Fact]
    public async Task RunBatches_StopsAtTheTimeBudget_AndReportsIt()
    {
        var time = new FakeTime(T0);
        var result = await NotificationCleanupPolicy.RunBatchesAsync(_ =>
        {
            time.Advance(TimeSpan.FromSeconds(40));
            return Task.FromResult(1000); // always more to delete
        }, 1000, TimeSpan.FromSeconds(60), time, CancellationToken.None);
        Assert.Equal(new BatchLoopResult(2000, 2, true), result);
    }

    // ------------------------------------------------------------------ poke (AC45)

    [Fact]
    public void Poke_FirstRequestArms_ThenThrottled_ThenArmsAgainAfterTheInterval()
    {
        var time = new FakeTime(T0);
        var poke = new NotificationMaintenancePoke(time);

        Assert.True(poke.Poke());
        Assert.True(poke.Reader.TryRead(out _));
        Assert.False(poke.Poke());
        time.Advance(NotificationMaintenancePoke.Interval - TimeSpan.FromSeconds(1));
        Assert.False(poke.Poke());
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(poke.Poke());
        Assert.True(poke.Reader.TryRead(out _)); // one wake-up queued
    }

    // ------------------------------------------------------------------ job on InMemory

    private sealed class JobFixture
    {
        public RbacWorld W { get; } = new();
        public NotificationSignalQueue Queue { get; } = new();
        public FakeTime Time { get; } = new(DateTimeOffset.UtcNow);
        public NotificationMaintenanceJob Job { get; }

        public JobFixture()
        {
            var services = new ServiceCollection();
            services.AddSingleton(W.Options);
            services.AddScoped<ICompanyContext>(_ => CompanyContext.None);
            services.AddScoped<IBranchContext>(_ => BranchContext.None);
            services.AddScoped<SelloraDbContext>();
            Job = new NotificationMaintenanceJob(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), Queue, Time, NullLogger<NotificationMaintenanceJob>.Instance);
        }

        public Announcement Add(DateTimeOffset? scheduledAt, DateTimeOffset? signalSentAt = null, DateTimeOffset? recalledAt = null, Guid? company = null)
        {
            var a = new Announcement
            {
                Id = Guid.NewGuid(), CompanyId = company ?? Sellora.Domain.Companies.DefaultTenant.CompanyId, Title = "t", Message = "m", Priority = AnnouncementPriorities.Info,
                SenderName = "s", ScheduledAt = scheduledAt, SignalSentAt = signalSentAt, RecalledAt = recalledAt,
            };
            W.Db.Announcements.Add(a);
            W.Db.SaveChanges();
            return a;
        }

        public List<Guid> Signalled()
        {
            var list = new List<Guid>();
            while (Queue.Reader.TryRead(out var id)) list.Add(id);
            return list;
        }
    }

    [Fact]
    public async Task ReleaseScheduled_DueAnnouncement_IsStampedAndSignalledOnce()
    {
        var f = new JobFixture();
        var due = f.Add(f.Time.GetUtcNow().AddMinutes(-5));

        Assert.Equal(1, await f.Job.ReleaseScheduledAsync(CancellationToken.None));
        Assert.Equal([Sellora.Domain.Companies.DefaultTenant.CompanyId], f.Signalled());
        Assert.NotNull((await f.W.Db.Announcements.AsNoTracking().SingleAsync(a => a.Id == due.Id)).SignalSentAt);

        Assert.Equal(0, await f.Job.ReleaseScheduledAsync(CancellationToken.None)); // second tick: nothing left, no second signal
        Assert.Empty(f.Signalled());
    }

    [Fact]
    public async Task ReleaseScheduled_FutureRecalledAndAlreadySignalled_AreLeftAlone()
    {
        var f = new JobFixture();
        var now = f.Time.GetUtcNow();
        f.Add(now.AddHours(1));
        f.Add(now.AddMinutes(-5), recalledAt: now.AddMinutes(-1));
        f.Add(now.AddMinutes(-5), signalSentAt: now.AddMinutes(-4));
        f.Add(null, signalSentAt: now); // immediate send: stamped at create (N3)

        Assert.Equal(0, await f.Job.ReleaseScheduledAsync(CancellationToken.None));
        Assert.Empty(f.Signalled());
    }

    [Fact]
    public async Task RunCleanup_OnANonRelationalProvider_DoesNothingAndDoesNotThrow()
    {
        var f = new JobFixture();
        Assert.Equal(CleanupOutcome.NotSupported, (await f.Job.RunCleanupAsync(MaintenanceTrigger.Timer, CancellationToken.None)).Outcome);
    }

    // ------------------------------------------------------------------ retention at read time (AC42-AC44)

    private static async Task SetRetentionAsync(SelloraDbContext db, int days)
    {
        var s = await db.BusinessSettings.SingleOrDefaultAsync();
        if (s is null) db.BusinessSettings.Add(new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "T", InvoicePrefix = "T", BaseCurrencyId = Guid.NewGuid(), NotificationRetentionDays = days });
        else s.NotificationRetentionDays = days;
        await db.SaveChangesAsync();
    }

    private static async Task AgeAsync(SelloraDbContext db, string type, int days)
    {
        var at = DateTimeOffset.UtcNow.AddDays(-days);
        (await db.Notifications.SingleAsync(n => n.Type == type)).PublishedAt = at;
        foreach (var a in await db.NotificationAudiences.Where(a => a.NotificationId == db.Notifications.Single(n => n.Type == type).Id).ToListAsync()) a.PublishedAt = at;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task List_UsesTheCompanyRetention_AChangeAppliesImmediately_OpenActionsStay()
    {
        var w = new RbacWorld();
        var kit = new NotificationKit(w.Db);
        var (_, actor) = kit.CompanyWide("actor", Approve);
        var (_, reader) = kit.CompanyWide("reader", Approve);
        await kit.PublishAsync(actor, NotificationKit.Fyi([Approve], [w.B1.Id], type: "fyi"));
        await kit.PublishAsync(actor, NotificationKit.Action([Approve], [w.B1.Id], Guid.NewGuid(), type: "open"));
        await AgeAsync(w.Db, "fyi", 30);
        await AgeAsync(w.Db, "open", 30);
        // The reader's access predates the items ("since" buckets), as in NotificationServiceTests.
        (await w.Db.UserCompanyMemberships.SingleAsync(x => x.Id == reader.Id)).CreatedAt = DateTimeOffset.UtcNow.AddDays(-365);
        foreach (var rp in await w.Db.RolePermissions.ToListAsync()) rp.GrantedAt = DateTimeOffset.UtcNow.AddDays(-365);
        foreach (var a in await w.Db.UserRoleAssignments.ToListAsync()) a.StartAt = DateTimeOffset.UtcNow.AddDays(-365);
        await w.Db.SaveChangesAsync();

        Assert.Equal(2, (await kit.Reader(reader).ListAsync(null, 1, 50)).Total); // no settings row: 90 days

        await SetRetentionAsync(w.Db, 7);
        var hidden = await kit.Reader(reader).ListAsync(null, 1, 50);
        Assert.Equal(["open"], hidden.Items.Select(i => i.Type)); // AC43 hidden; AC44 the open action stays

        await SetRetentionAsync(w.Db, 60);
        Assert.Equal(2, (await kit.Reader(reader).ListAsync(null, 1, 50)).Total); // AC42: no cache, applies at once
    }

    // ------------------------------------------------------------------ settings contract

    private static async Task<(SettingsController C, Guid Currency, SelloraDbContext Db, string Prefix)> SettingsAsync()
    {
        var w = await BranchWorld.CreateAsync();
        var db = w.Db();
        db.Companies.Add(new Company { Id = Sellora.Domain.Companies.DefaultTenant.CompanyId, Code = "DEF", Name = "Sellora Mart" });
        await db.SaveChangesAsync();
        var c = new SettingsController(db, new BranchService(db, new StockLocationUsageService(db)))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, w.UserId.ToString())], "test")) } },
        };
        return (c, w.CurrencyId, db, (await db.BusinessSettings.SingleAsync()).InvoicePrefix);
    }

    [Fact]
    public async Task SettingsPut_RetentionIsSavedAndReturned_NullLeavesItUnchanged()
    {
        var (c, currency, db, prefix) = await SettingsAsync();
        UpdateBusinessSettingsRequest Req(int? days) => new("Sellora Mart", null, null, null, null, null, null, prefix, currency, NotificationRetentionDays: days);

        Assert.Equal(90, Assert.IsType<BusinessSettingsDto>(Assert.IsType<OkObjectResult>((await c.Update(Req(null), CancellationToken.None)).Result).Value).NotificationRetentionDays);
        var set = Assert.IsType<BusinessSettingsDto>(Assert.IsType<OkObjectResult>((await c.Update(Req(30), CancellationToken.None)).Result).Value);
        Assert.Equal(30, set.NotificationRetentionDays);
        var kept = Assert.IsType<BusinessSettingsDto>(Assert.IsType<OkObjectResult>((await c.Update(Req(null), CancellationToken.None)).Result).Value);
        Assert.Equal(30, kept.NotificationRetentionDays); // an old client that omits it does not reset it
        Assert.Equal(30, (await db.BusinessSettings.AsNoTracking().SingleAsync()).NotificationRetentionDays);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(366)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task SettingsPut_RetentionOutside7To365_IsRejectedOnTheField(int days)
    {
        var (c, currency, db, prefix) = await SettingsAsync();
        var ex = await Assert.ThrowsAsync<DomainValidationException>(() =>
            c.Update(new("Sellora Mart", null, null, null, null, null, null, prefix, currency, NotificationRetentionDays: days), CancellationToken.None));
        Assert.Equal("notificationRetentionDays", ex.Field);
        Assert.Equal(90, (await db.BusinessSettings.AsNoTracking().SingleAsync()).NotificationRetentionDays);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(365)]
    public async Task SettingsPut_RetentionBoundaries_AreAccepted(int days)
    {
        var (c, currency, _, prefix) = await SettingsAsync();
        var dto = Assert.IsType<BusinessSettingsDto>(Assert.IsType<OkObjectResult>((await c.Update(
            new("Sellora Mart", null, null, null, null, null, null, prefix, currency, NotificationRetentionDays: days), CancellationToken.None)).Result).Value);
        Assert.Equal(days, dto.NotificationRetentionDays);
    }
}
