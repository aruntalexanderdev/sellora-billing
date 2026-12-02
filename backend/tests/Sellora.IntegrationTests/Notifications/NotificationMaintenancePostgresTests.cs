using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.IntegrationTests.Api;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;

namespace Sellora.IntegrationTests.Notifications;

/// <summary>
/// Notifications N4 against real PostgreSQL (AC42-AC47): retention at read time per company (a change applies at once, open actions stay), the cleanup across two companies with
/// different retention, batching, the advisory lock (one run does the work), the scheduled-announcement release and the settings PUT contract.
/// </summary>
[Collection(PostgresCollection.Name)]
public class NotificationMaintenancePostgresTests(PostgresFixture postgres)
{
    private const string Approve = "StockTransfers.Approve";
    private static readonly Guid A = TestCompany.DefaultId;
    private static readonly Guid B = TestCompany.OtherId;

    private sealed class RecordingSignal : INotificationSignal
    {
        public List<Guid> Signals { get; } = [];
        public void Signal(Guid companyId) { lock (Signals) Signals.Add(companyId); }
    }

    private sealed class World : IAsyncDisposable
    {
        public required TestDatabase Database { get; init; }
        public RecordingSignal Signal { get; } = new();
        public NotificationMaintenanceJob Job { get; private set; } = null!;

        public static async Task<World> CreateAsync(PostgresFixture postgres, int retentionA = 90, int retentionB = 90)
        {
            var w = new World { Database = await postgres.CreateDatabaseAsync() };
            await using (var db = w.Database.CreateDbContext(A))
            {
                if (!await db.Companies.AnyAsync(c => c.Id == B)) db.Companies.Add(new Company { Id = B, Code = "OTH", Name = "Other Co" });
                var currency = await db.Currencies.FirstOrDefaultAsync() ?? db.Currencies.Add(new Currency { Id = Guid.NewGuid(), Code = "XTS", Name = "Test", Symbol = "T" }).Entity;
                await db.SaveChangesAsync();
                if (!await db.BusinessSettings.AnyAsync())
                    db.BusinessSettings.Add(new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "A", InvoicePrefix = "AA", BaseCurrencyId = currency.Id, NotificationRetentionDays = retentionA });
                else (await db.BusinessSettings.SingleAsync()).NotificationRetentionDays = retentionA;
                await db.SaveChangesAsync();
                await using var other = w.Database.CreateDbContext(B);
                other.BusinessSettings.Add(new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "B", InvoicePrefix = "BB", BaseCurrencyId = currency.Id, NotificationRetentionDays = retentionB });
                await other.SaveChangesAsync();
            }
            w.Job = w.NewJob(w.Signal);
            return w;
        }

        /// <summary>A job on its own service provider: a second instance stands in for another process (no shared in-process gate).</summary>
        public NotificationMaintenanceJob NewJob(INotificationSignal signal)
        {
            var services = new ServiceCollection();
            services.AddSingleton(new DbContextOptionsBuilder<SelloraDbContext>().UseNpgsql(Database.ConnectionString).Options);
            services.AddScoped<ICompanyContext>(_ => CompanyContext.None);
            services.AddScoped<IBranchContext>(_ => BranchContext.None);
            services.AddScoped<SelloraDbContext>();
            return new NotificationMaintenanceJob(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), signal, TimeProvider.System,
                NullLogger<NotificationMaintenanceJob>.Instance);
        }

        public async Task<Guid> AddAsync(Guid company, string type, TimeSpan age, bool open = false, bool recalled = false, TimeSpan? expiredAgo = null)
        {
            await using var db = Database.CreateDbContext(company);
            var published = DateTimeOffset.UtcNow - age;
            var n = new Notification
            {
                Id = Guid.NewGuid(), CompanyId = company, Type = type, Category = "Stock", Kind = open ? "Action" : "Info", Priority = open ? "Action" : "Info", Payload = "{}",
                ActionType = open ? NotificationActionTypes.TransferApprove : null, IsOpen = open, CreatedAt = published, PublishedAt = published,
                RevokedAt = recalled ? DateTimeOffset.UtcNow : null,
                ExpiresAt = expiredAgo is { } e ? DateTimeOffset.UtcNow - e : null,
            };
            db.Notifications.Add(n);
            await db.SaveChangesAsync();
            return n.Id;
        }

        public async Task<HashSet<string>> TypesAsync(Guid company)
        {
            await using var db = Database.CreateDbContext(company);
            return (await db.Notifications.AsNoTracking().Select(n => n.Type).ToListAsync()).ToHashSet();
        }

        public async Task<MaintenanceJobRun> JobRunAsync()
        {
            await using var db = Database.CreateDbContext(A);
            return await db.MaintenanceJobRuns.AsNoTracking().SingleAsync(j => j.JobName == MaintenanceJobRun.NotificationsCleanup);
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    // ------------------------------------------------------------------ cleanup (AC44, AC47)

    [Fact]
    public async Task Cleanup_DeletesOnlyExpiredRecalledAndPastRetentionNonOpenRows_PerOwningCompany()
    {
        await using var w = await World.CreateAsync(postgres, retentionA: 30, retentionB: 365);
        foreach (var company in new[] { A, B })
        {
            await w.AddAsync(company, "fresh", TimeSpan.FromDays(1));
            await w.AddAsync(company, "d60", TimeSpan.FromDays(60));            // past A's 30, within B's 365
            await w.AddAsync(company, "d400", TimeSpan.FromDays(400));          // past both
            await w.AddAsync(company, "open-d400", TimeSpan.FromDays(400), open: true); // AC44: open actions never expire
            await w.AddAsync(company, "recalled", TimeSpan.FromHours(1), recalled: true);
            await w.AddAsync(company, "expired", TimeSpan.FromHours(3), expiredAgo: TimeSpan.FromHours(1));
        }

        var result = await w.Job.RunCleanupAsync(MaintenanceTrigger.Timer, CancellationToken.None);

        Assert.Equal(CleanupOutcome.Completed, result.Outcome);
        Assert.Equal(new HashSet<string> { "fresh", "open-d400" }, await w.TypesAsync(A));
        Assert.Equal(new HashSet<string> { "fresh", "d60", "open-d400" }, await w.TypesAsync(B));
        var run = await w.JobRunAsync();
        Assert.Equal(result.Deleted, run.LastDeletedCount);
        Assert.Equal(7, run.LastDeletedCount); // A: d60, d400, recalled, expired; B: d400, recalled, expired
        Assert.NotNull(run.LastStartedAt);
        Assert.NotNull(run.LastCompletedAt);
        Assert.Null(run.LastError);
    }

    [Fact]
    public async Task Cleanup_CascadesAudiencesAndReads_AndKeepsTheAnnouncementRecord()
    {
        await using var w = await World.CreateAsync(postgres);
        var id = await w.AddAsync(A, "old", TimeSpan.FromDays(200));
        await using (var db = w.Database.CreateDbContext(A))
        {
            db.NotificationAudiences.Add(new NotificationAudience { CompanyId = A, NotificationId = id, AudienceKey = "k", PermissionCode = Approve, PublishedAt = DateTimeOffset.UtcNow.AddDays(-200) });
            db.Announcements.Add(new Announcement { Id = Guid.NewGuid(), CompanyId = A, NotificationId = id, Title = "t", Message = "m", Priority = AnnouncementPriorities.Info, SenderName = "s" });
            await db.SaveChangesAsync();
        }

        await w.Job.RunCleanupAsync(MaintenanceTrigger.Timer, CancellationToken.None);

        await using var check = w.Database.CreateDbContext(A);
        Assert.Empty(await check.Notifications.ToListAsync());
        Assert.Empty(await check.NotificationAudiences.ToListAsync());
        Assert.Null((await check.Announcements.SingleAsync()).NotificationId); // ON DELETE SET NULL
    }

    [Fact]
    public async Task Cleanup_2500ExpiredRows_RunsInThreeBatches()
    {
        await using var w = await World.CreateAsync(postgres);
        await using (var db = w.Database.CreateDbContext(A))
        {
            var past = DateTimeOffset.UtcNow.AddDays(-200);
            for (var i = 0; i < 2500; i++)
                db.Notifications.Add(new Notification { Id = Guid.NewGuid(), CompanyId = A, Type = "bulk", Category = "Stock", Kind = "Info", Priority = "Info", Payload = "{}", CreatedAt = past, PublishedAt = past });
            await db.SaveChangesAsync();
        }

        var result = await w.Job.RunCleanupAsync(MaintenanceTrigger.Timer, CancellationToken.None);

        Assert.Equal(new CleanupResult(CleanupOutcome.Completed, 2500, 3), result); // AC47: 1000 + 1000 + 500, never one unbounded statement
        Assert.Empty(await w.TypesAsync(A));
    }

    // ------------------------------------------------------------------ advisory lock (AC45, AC46)

    [Fact]
    public async Task Cleanup_WhileAnotherSessionHoldsTheAdvisoryLock_DoesNothing()
    {
        await using var w = await World.CreateAsync(postgres);
        await w.AddAsync(A, "old", TimeSpan.FromDays(200));
        await using var holder = new NpgsqlConnection(w.Database.ConnectionString);
        await holder.OpenAsync();
        await using (var cmd = new NpgsqlCommand($"SELECT pg_advisory_lock(hashtext('{NotificationMaintenanceJob.LockName}'))", holder)) await cmd.ExecuteScalarAsync();

        var result = await w.Job.RunCleanupAsync(MaintenanceTrigger.Timer, CancellationToken.None);

        Assert.Equal(CleanupOutcome.LockNotAcquired, result.Outcome);
        Assert.Contains("old", await w.TypesAsync(A));
        Assert.Null((await w.JobRunAsync()).LastCompletedAt);

        await using (var cmd = new NpgsqlCommand($"SELECT pg_advisory_unlock(hashtext('{NotificationMaintenanceJob.LockName}'))", holder)) await cmd.ExecuteScalarAsync();
        Assert.Equal(CleanupOutcome.Completed, (await w.Job.RunCleanupAsync(MaintenanceTrigger.Timer, CancellationToken.None)).Outcome); // released in the other session: free again
    }

    [Fact]
    public async Task Cleanup_TwoConcurrentPokes_OneDoesTheWork_AndLastCompletedAtIsWrittenOnce()
    {
        await using var w = await World.CreateAsync(postgres);
        await using (var db = w.Database.CreateDbContext(A))
        {
            var past = DateTimeOffset.UtcNow.AddDays(-200);
            for (var i = 0; i < 2500; i++)
                db.Notifications.Add(new Notification { Id = Guid.NewGuid(), CompanyId = A, Type = "bulk", Category = "Stock", Kind = "Info", Priority = "Info", Payload = "{}", CreatedAt = past, PublishedAt = past });
            await db.SaveChangesAsync();
        }

        var results = await Task.WhenAll(w.Job.RunCleanupAsync(MaintenanceTrigger.Poke, CancellationToken.None), w.Job.RunCleanupAsync(MaintenanceTrigger.Poke, CancellationToken.None));

        // Either the second attempt met the lock (LockNotAcquired) or it ran after the first finished and saw a fresh LastCompletedAt (Skipped): never two runs.
        Assert.Equal(1, results.Count(r => r.Outcome == CleanupOutcome.Completed));
        Assert.Equal(2500, results.Sum(r => r.Deleted));
        var first = (await w.JobRunAsync()).LastCompletedAt;
        Assert.NotNull(first);

        // AC45: a poke within 24 h of the last completed run does not run again.
        Assert.Equal(CleanupOutcome.Skipped, (await w.Job.RunCleanupAsync(MaintenanceTrigger.Poke, CancellationToken.None)).Outcome);
        Assert.Equal(first, (await w.JobRunAsync()).LastCompletedAt);
    }

    // ------------------------------------------------------------------ scheduled announcements (NT-D56)

    [Fact]
    public async Task ReleaseScheduled_DueAnnouncements_SignalTheirCompaniesOnce()
    {
        await using var w = await World.CreateAsync(postgres);
        await using (var db = w.Database.CreateDbContext(A))
        {
            Announcement New(DateTimeOffset? scheduled, DateTimeOffset? recalled = null) => new()
            {
                Id = Guid.NewGuid(), CompanyId = A, Title = "t", Message = "m", Priority = AnnouncementPriorities.Info, SenderName = "s",
                CreatedAt = DateTimeOffset.UtcNow.AddHours(-3), ScheduledAt = scheduled, RecalledAt = recalled,
            };
            db.Announcements.AddRange(New(DateTimeOffset.UtcNow.AddMinutes(-2)), New(DateTimeOffset.UtcNow.AddMinutes(-1)), New(DateTimeOffset.UtcNow.AddHours(2)),
                New(DateTimeOffset.UtcNow.AddMinutes(-2), recalled: DateTimeOffset.UtcNow.AddMinutes(-1)));
            await db.SaveChangesAsync();
        }
        await using (var other = w.Database.CreateDbContext(B))
        {
            other.Announcements.Add(new Announcement { Id = Guid.NewGuid(), CompanyId = B, Title = "t", Message = "m", Priority = AnnouncementPriorities.Info, SenderName = "s",
                CreatedAt = DateTimeOffset.UtcNow.AddHours(-3), ScheduledAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
            await other.SaveChangesAsync();
        }

        Assert.Equal(3, await w.Job.ReleaseScheduledAsync(CancellationToken.None));
        Assert.Equal(new HashSet<Guid> { A, B }, w.Signal.Signals.ToHashSet());
        Assert.Equal(2, w.Signal.Signals.Count); // one signal per company, not per announcement

        Assert.Equal(0, await w.Job.ReleaseScheduledAsync(CancellationToken.None)); // already stamped: nothing signalled again
        Assert.Equal(2, w.Signal.Signals.Count);
    }

    // ------------------------------------------------------------------ retention at read time (AC42, AC43, AC44)

    [Fact]
    public async Task List_UsesTheCompanyRetentionAtReadTime_ChangeAppliesImmediately_OpenActionsStay()
    {
        await using var w = await World.CreateAsync(postgres, retentionA: 90);
        await using var db = w.Database.CreateDbContext(A);
        var cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 4096 });

        var permission = await db.Permissions.SingleOrDefaultAsync(p => p.Code == Approve)
            ?? db.Permissions.Add(new Permission { Id = Guid.NewGuid(), Code = Approve, Module = "StockTransfers", Action = "Approve", Description = "x" }).Entity;
        var role = new Role { Id = Guid.NewGuid(), Name = "approver", ScopeType = RoleScope.Company };
        role.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionId = permission.Id });
        db.Roles.Add(role);

        async Task<(UserCompanyMembership M, MembershipContext C)> MemberAsync(string name, bool withRole)
        {
            var user = new User { Id = Guid.NewGuid(), FirstName = name, LastName = "T", Username = name, Email = $"{name}@selloramart.in", PasswordHash = "x", Status = UserStatus.Active };
            var m = new UserCompanyMembership { Id = Guid.NewGuid(), UserId = user.Id, CompanyId = A, Status = MembershipStatus.Active, AccessScope = CompanyAccessScope.CompanyWide, CreatedAt = DateTimeOffset.UtcNow.AddDays(-365) };
            db.Users.Add(user);
            db.UserCompanyMemberships.Add(m);
            if (withRole)
                db.UserRoleAssignments.Add(new UserRoleAssignment { Id = Guid.NewGuid(), CompanyId = A, UserCompanyMembershipId = m.Id, RoleId = role.Id, ScopeType = RoleScope.Company,
                    Status = AssignmentStatus.Active, StartAt = DateTimeOffset.UtcNow.AddDays(-365), CreatedAt = DateTimeOffset.UtcNow.AddDays(-365) });
            await db.SaveChangesAsync();
            var c = new MembershipContext();
            c.Set(m.Id, m.AccessVersion);
            return (m, c);
        }
        var (_, actorCtx) = await MemberAsync("actor", true);
        var (_, readerCtx) = await MemberAsync("reader", true);
        foreach (var rp in await db.RolePermissions.ToListAsync()) rp.GrantedAt = DateTimeOffset.UtcNow.AddDays(-365);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var publisher = new NotificationPublisher(db, actorCtx, TestCompany.Branch);
        NotificationEvent Event(string type, bool action) => new()
        {
            Type = type, Category = NotificationCategories.Stock, Kind = action ? NotificationKinds.Action : NotificationKinds.Info,
            Priority = action ? NotificationPriorities.Action : NotificationPriorities.Info, RequiredPermissions = [Approve], AudienceBranches = [null], Payload = new { n = 1 },
            Document = action ? new NotificationDocument(NotificationDocumentTypes.StockTransfer, Guid.NewGuid(), "TR-1") : null,
            SubjectType = action ? NotificationDocumentTypes.StockTransfer : null, SubjectId = action ? Guid.NewGuid() : null, ActionType = action ? NotificationActionTypes.TransferApprove : null,
        };
        await publisher.PublishAsync(Event("fyi", false));
        await publisher.PublishAsync(Event("open", true));
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("""UPDATE "Notifications" SET "PublishedAt" = now() - interval '30 days' WHERE "CompanyId" = {0}""", A);
        await db.Database.ExecuteSqlRawAsync("""UPDATE "NotificationAudiences" SET "PublishedAt" = now() - interval '30 days' WHERE "CompanyId" = {0}""", A);
        db.ChangeTracker.Clear();

        NotificationService Reader() => new(db, new NotificationAccessService(db, cache, readerCtx), TestCompany.Branch);
        async Task SetRetentionAsync(int days) => await db.Database.ExecuteSqlRawAsync("""UPDATE "BusinessSettings" SET "NotificationRetentionDays" = {0} WHERE "CompanyId" = {1}""", days, A);

        Assert.Equal(2, (await Reader().ListAsync(null, 1, 50)).Total);                                   // 90 days: both visible
        await SetRetentionAsync(7);
        Assert.Equal(["open"], (await Reader().ListAsync(null, 1, 50)).Items.Select(i => i.Type).ToArray()); // AC42 + AC43: hidden at once; AC44: the open action stays
        await SetRetentionAsync(60);
        Assert.Equal(2, (await Reader().ListAsync(null, 1, 50)).Total);                                   // back inside retention, visible again
        Assert.Contains("fyi", await w.TypesAsync(A));                                                     // nothing was deleted by reading
    }

    // ------------------------------------------------------------------ settings contract

    [Fact]
    public async Task SettingsPut_RetentionOutside7To365_Is400OnTheField_NullLeavesItUnchanged_ValueIsSaved()
    {
        var w = await BranchApiWorld.CreateDedicatedAsync(postgres);
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var s = await db.BusinessSettings.AsNoTracking().SingleAsync();
        UpdateBusinessSettingsRequest Req(int? days) => new(s.BusinessName, s.AddressLine, s.City, s.State, s.Gstin, s.Phone, s.Email, s.InvoicePrefix, s.BaseCurrencyId,
            null, null, s.CountryId, s.StateId, NotificationRetentionDays: days);

        foreach (var bad in new[] { 6, 366, 0, -5 })
        {
            var response = await w.Admin.PutAsJsonAsync("/api/v1/settings", Req(bad), ApiHost.Json);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("notificationretentiondays", await BranchApiWorld.ErrorFieldsAsync(response));
        }

        BranchApiWorld.Check(await w.Admin.PutAsJsonAsync("/api/v1/settings", Req(45), ApiHost.Json), "set retention");
        Assert.Equal(45, (await db.BusinessSettings.AsNoTracking().SingleAsync()).NotificationRetentionDays);

        var kept = await w.Admin.PutAsJsonAsync("/api/v1/settings", Req(null), ApiHost.Json);
        BranchApiWorld.Check(kept, "omit retention");
        Assert.Equal(45, (await kept.Content.ReadFromJsonAsync<BusinessSettingsDto>(ApiHost.Json))!.NotificationRetentionDays);
        Assert.Equal(45, (await db.BusinessSettings.AsNoTracking().SingleAsync()).NotificationRetentionDays);
    }

    [Fact]
    public async Task ReleaseScheduled_TwoProcessesAtOnce_ClaimEachAnnouncementExactlyOnce()
    {
        // N4 review M1: the atomic UPDATE ... WHERE "SignalSentAt" IS NULL ... RETURNING claim means a restart overlap cannot double-signal.
        await using var w = await World.CreateAsync(postgres);
        await using (var db = w.Database.CreateDbContext(A))
        {
            for (var i = 0; i < 40; i++)
                db.Announcements.Add(new Announcement
                {
                    Id = Guid.NewGuid(), CompanyId = A, Title = "t" + i, Message = "m", Priority = AnnouncementPriorities.Info, SenderName = "s",
                    CreatedAt = DateTimeOffset.UtcNow.AddHours(-3), ScheduledAt = DateTimeOffset.UtcNow.AddMinutes(-1),
                });
            await db.SaveChangesAsync();
        }
        var otherSignal = new RecordingSignal();
        var other = w.NewJob(otherSignal);

        var claimed = await Task.WhenAll(w.Job.ReleaseScheduledAsync(CancellationToken.None), other.ReleaseScheduledAsync(CancellationToken.None));

        Assert.Equal(40, claimed.Sum());                                   // every announcement released, none twice
        await using var check = w.Database.CreateDbContext(A);
        Assert.Equal(0, await check.Announcements.CountAsync(a => a.SignalSentAt == null));
        Assert.True(w.Signal.Signals.Count + otherSignal.Signals.Count is >= 1 and <= 2); // at most one signal per process for company A
    }
}

