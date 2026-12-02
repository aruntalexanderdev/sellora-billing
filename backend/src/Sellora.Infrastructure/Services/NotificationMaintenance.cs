using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>What started a cleanup attempt. The hourly timer always runs; a poke (first request after wake-up) runs only when the last completed run is 24 h old (AC45).</summary>
public enum MaintenanceTrigger { Timer, Poke }

public enum CleanupOutcome { Skipped, LockNotAcquired, Completed, Failed, NotSupported }

public sealed record CleanupResult(CleanupOutcome Outcome, int Deleted = 0, int Batches = 0);

public sealed record BatchLoopResult(int Deleted, int Batches, bool BudgetExhausted);

/// <summary>Pure decisions of the notification cleanup (NT-D32), separated so they are unit-testable without a database.</summary>
public static class NotificationCleanupPolicy
{
    public const int BatchSize = 1000;
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan MinInterval = TimeSpan.FromHours(24);

    public static bool ShouldRun(MaintenanceTrigger trigger, DateTimeOffset? lastCompletedAt, DateTimeOffset now) =>
        trigger == MaintenanceTrigger.Timer || lastCompletedAt is null || now - lastCompletedAt.Value >= MinInterval;

    /// <summary>Calls <paramref name="deleteBatch"/> until it returns fewer rows than <paramref name="batchSize"/> (nothing left) or the time budget is used up (AC47).</summary>
    public static async Task<BatchLoopResult> RunBatchesAsync(Func<CancellationToken, Task<int>> deleteBatch, int batchSize, TimeSpan budget, TimeProvider time, CancellationToken ct)
    {
        var start = time.GetTimestamp();
        var deleted = 0;
        var batches = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var n = await deleteBatch(ct);
            batches++;
            deleted += n;
            if (n < batchSize) return new BatchLoopResult(deleted, batches, false);
            if (time.GetElapsedTime(start) >= budget) return new BatchLoopResult(deleted, batches, true);
        }
    }
}

/// <summary>
/// In-memory throttle for the opportunistic trigger (AC45). Each API request calls <see cref="Poke"/>; it is a couple of atomic operations and never waits for
/// the job. At most one poke per <see cref="Interval"/> reaches the maintenance service, which then decides from the database whether a run is due.
/// </summary>
public sealed class NotificationMaintenancePoke(TimeProvider time)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    private long _nextCheckTicks; // UTC ticks; 0 = due immediately (first request after process start/wake-up)
    private readonly System.Threading.Channels.Channel<bool> _channel = System.Threading.Channels.Channel.CreateBounded<bool>(
        new System.Threading.Channels.BoundedChannelOptions(1) { FullMode = System.Threading.Channels.BoundedChannelFullMode.DropWrite, SingleReader = true });

    public System.Threading.Channels.ChannelReader<bool> Reader => _channel.Reader;

    /// <summary>True when this call armed a check (and woke the service).</summary>
    public bool Poke()
    {
        var now = time.GetUtcNow().UtcTicks;
        var next = Interlocked.Read(ref _nextCheckTicks);
        if (now < next) return false;
        if (Interlocked.CompareExchange(ref _nextCheckTicks, now + Interval.Ticks, next) != next) return false;
        return _channel.Writer.TryWrite(true);
    }
}

/// <summary>Row shape of the release claim (<c>RETURNING</c>).</summary>
public sealed class ReleasedAnnouncement
{
    public Guid CompanyId { get; set; }
    public Guid? NotificationId { get; set; }
}

/// <summary>
/// The work of the notifications maintenance service: cleanup (retention, recalled, expired) and the release of due scheduled announcements.
/// This is a platform job, not a request: it deliberately runs across every company, so it uses raw SQL / the Company-filter bypass with explicit predicates.
/// It never throws; failures are logged and recorded in <see cref="MaintenanceJobRun.LastError"/>.
/// </summary>
public sealed class NotificationMaintenanceJob(IServiceScopeFactory scopes, INotificationSignal signal, TimeProvider time, ILogger<NotificationMaintenanceJob> logger)
{
    public const string LockName = "sellora:job:notifications-cleanup";
    private static readonly string[] CompanyFilter = [CompanyQueryFilter.Name];
    private readonly SemaphoreSlim _releaseGate = new(1, 1);

    public int BatchSize { get; init; } = NotificationCleanupPolicy.BatchSize;
    public TimeSpan Budget { get; init; } = NotificationCleanupPolicy.Budget;

    // ------------------------------------------------------------------ cleanup

    public async Task<CleanupResult> RunCleanupAsync(MaintenanceTrigger trigger, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SelloraDbContext>();
            if (!db.Database.IsRelational()) return new CleanupResult(CleanupOutcome.NotSupported);

            // A session-level advisory lock lives on one connection: keep this context's connection open for the whole run (AC46).
            await db.Database.OpenConnectionAsync(ct);
            var locked = false;
            try
            {
                locked = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock(hashtext({LockName})) AS \"Value\"").SingleAsync(ct);
                if (!locked) return new CleanupResult(CleanupOutcome.LockNotAcquired);
                return await RunLockedAsync(db, trigger, ct);
            }
            finally
            {
                if (locked)
                {
                    try { await db.Database.SqlQuery<bool>($"SELECT pg_advisory_unlock(hashtext({LockName})) AS \"Value\"").SingleAsync(CancellationToken.None); }
                    catch (Exception ex) { logger.LogWarning(ex, "Could not release the notification cleanup advisory lock (it ends with the connection)."); }
                }
                await db.Database.CloseConnectionAsync();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new CleanupResult(CleanupOutcome.Skipped);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Notification cleanup could not run (database unreachable or schema not migrated yet).");
            return new CleanupResult(CleanupOutcome.Failed);
        }
    }

    private async Task<CleanupResult> RunLockedAsync(SelloraDbContext db, MaintenanceTrigger trigger, CancellationToken ct)
    {
        var job = await db.MaintenanceJobRuns.SingleOrDefaultAsync(j => j.JobName == MaintenanceJobRun.NotificationsCleanup, ct);
        if (job is null)
        {
            job = new MaintenanceJobRun { JobName = MaintenanceJobRun.NotificationsCleanup };
            db.MaintenanceJobRuns.Add(job);
        }
        if (!NotificationCleanupPolicy.ShouldRun(trigger, job.LastCompletedAt, time.GetUtcNow())) return new CleanupResult(CleanupOutcome.Skipped);

        job.LastStartedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);

        try
        {
            var result = await NotificationCleanupPolicy.RunBatchesAsync(c => DeleteBatchAsync(db, BatchSize, c), BatchSize, Budget, time, ct);
            // A run cut off by the time budget is not "completed": the next poke continues the backlog instead of waiting 24 h (N4 review m3).
            if (!result.BudgetExhausted) job.LastCompletedAt = time.GetUtcNow();
            job.LastDeletedCount = result.Deleted;
            job.LastError = null;
            await db.SaveChangesAsync(CancellationToken.None);
            if (result.BudgetExhausted) logger.LogInformation("Notification cleanup used its time budget after {Deleted} rows; the next run continues.", result.Deleted);
            return new CleanupResult(CleanupOutcome.Completed, result.Deleted, result.Batches);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Notification cleanup failed.");
            try
            {
                db.ChangeTracker.Clear();
                await db.MaintenanceJobRuns.Where(j => j.JobName == MaintenanceJobRun.NotificationsCleanup)
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.LastError, ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message), CancellationToken.None);
            }
            catch (Exception inner) { logger.LogWarning(inner, "Could not record the cleanup error."); }
            return new CleanupResult(CleanupOutcome.Failed);
        }
    }

    /// <summary>One batch: rows that are not open and past their own company's retention (default 90 without a settings row), or recalled, or expired. Audiences and reads cascade.</summary>
    private Task<int> DeleteBatchAsync(SelloraDbContext db, int limit, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "Notifications" WHERE "Id" IN (
                SELECT n."Id" FROM "Notifications" n
                LEFT JOIN "BusinessSettings" b ON b."CompanyId" = n."CompanyId"
                WHERE n."RevokedAt" IS NOT NULL
                   OR (n."ExpiresAt" IS NOT NULL AND n."ExpiresAt" < {now})
                   OR (NOT n."IsOpen" AND n."PublishedAt" < {now} - make_interval(days => COALESCE(b."NotificationRetentionDays", 90)))
                LIMIT {limit})
            """, ct);
    }

    // ------------------------------------------------------------------ scheduled announcements (NT-D56)

    /// <summary>
    /// Scheduled announcements are already visible at their time through <c>PublishedAt</c>; this adds the live push. Finds the due, not recalled ones that were never
    /// signalled, stamps <c>SignalSentAt</c> and signals their companies once. Cheap (indexed-size table, one small query), so it runs every minute.
    /// </summary>
    public async Task<int> ReleaseScheduledAsync(CancellationToken ct)
    {
        // The poke loop and the 1-minute loop may both call this: serialise them in-process; across processes the claim below is atomic (N4 review M1).
        if (!await _releaseGate.WaitAsync(0, ct)) return 0;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SelloraDbContext>();
            var now = time.GetUtcNow();
            if (db.Database.IsRelational())
            {
                // Atomic claim: only the statement that flips SignalSentAt from NULL gets the row, so a release is signalled exactly once,
                // even with two instances (restart overlap). SKIP LOCKED lets a concurrent claimer take other rows instead of waiting.
                var released = await db.Database.SqlQuery<ReleasedAnnouncement>($"""
                    UPDATE "Announcements" SET "SignalSentAt" = {now}
                    WHERE "Id" IN (
                        SELECT "Id" FROM "Announcements"
                        WHERE "ScheduledAt" IS NOT NULL AND "ScheduledAt" <= {now} AND "RecalledAt" IS NULL AND "SignalSentAt" IS NULL
                        ORDER BY "ScheduledAt" LIMIT 500 FOR UPDATE SKIP LOCKED)
                      AND "SignalSentAt" IS NULL
                    RETURNING "CompanyId", "NotificationId"
                    """).ToListAsync(ct);
                foreach (var companyId in released.Select(r => r.CompanyId).Distinct()) signal.Signal(companyId);
                // N5: the release is also the moment the announcement is pushed (it was skipped at creation because PublishedAt was in the future).
                foreach (var r in released.Where(r => r.NotificationId is not null)) signal.SignalPush(r.CompanyId, r.NotificationId!.Value);
                return released.Count;
            }
            // Non-relational provider (unit tests): tracked read-then-save, safe under the in-process gate.
            // Platform job across all companies: the Company filter is bypassed on purpose; each row carries its own CompanyId.
            var due = await db.Announcements.IgnoreQueryFilters(CompanyFilter)
                .Where(a => a.ScheduledAt != null && a.ScheduledAt <= now && a.RecalledAt == null && a.SignalSentAt == null)
                .OrderBy(a => a.ScheduledAt).Take(500).ToListAsync(ct);
            if (due.Count == 0) return 0;
            foreach (var a in due) a.SignalSentAt = now;
            await db.SaveChangesAsync(ct);
            foreach (var companyId in due.Select(a => a.CompanyId).Distinct()) signal.Signal(companyId);
            foreach (var a in due.Where(a => a.NotificationId is not null)) signal.SignalPush(a.CompanyId, a.NotificationId!.Value);
            return due.Count;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Releasing scheduled announcements failed.");
            return 0;
        }
        finally
        {
            _releaseGate.Release();
        }
    }
}
