using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sellora.Domain.Abstractions;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Payments;

/// <summary>Row shape of the claim statements (<c>RETURNING</c>).</summary>
public sealed class ClaimedGatewayRow
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
}

/// <summary>
/// The work of the payment gateway maintenance job (docs/features/payment-gateway.md, Background job). A platform job across all companies: each due row is
/// claimed with <c>UPDATE ... WHERE Id IN (SELECT ... FOR UPDATE SKIP LOCKED LIMIT 50) RETURNING</c> (a lease: the next check time moves forward first), so two API
/// instances never check the same row at once (AC36). The HTTP call and the booking run per row in their own DI scope with that row's company; the services
/// re-check under their row locks. Never throws: a failing row is logged (no secrets) and retried at its next check time.
/// </summary>
public sealed class PaymentGatewayJob(IServiceScopeFactory scopes, IOptions<PaymentGatewayOptions> options, TimeProvider time, ILogger<PaymentGatewayJob> logger)
{
    public const int BatchSize = 50;
    public const string PurgeLockName = "sellora:job:gateway-webhook-purge";
    public static readonly TimeSpan QrLease = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan CloseRetry = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan RefundLease = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan WebhookRetryAfter = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan PayloadRetention = TimeSpan.FromDays(90);
    public const int MaxWebhookAttempts = 20;

    private DateTimeOffset _lastPurge = DateTimeOffset.MinValue;

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        if (!options.Value.JobEnabled) return 0;
        var work = 0;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SelloraDbContext>();
            if (!db.Database.IsRelational()) return 0;
            var now = time.GetUtcNow();

            foreach (var row in await ClaimAsync(db, "UpiPaymentAttempts", "\"Status\" = 'Pending' AND \"Provider\" <> 'Manual' AND \"NextCheckAt\" <= {0}", now, QrLease, ct))
                work += await Row(row, (sp, id, c) => sp.GetRequiredService<IPaymentGatewayService>().CheckAttemptAsync(id, c), "attempt", ct);
            foreach (var row in await ClaimAsync(db, "PaymentLinks", "\"Status\" IN ('Creating', 'Active') AND \"NextCheckAt\" <= {0}", now, QrLease, ct))
                work += await Row(row, (sp, id, c) => sp.GetRequiredService<IPaymentGatewayService>().CheckLinkAsync(id, c), "link", ct);
            // Cancelled / expired rows whose QR or link is not yet closed at the gateway (the cancel call failed or the sale was cancelled).
            foreach (var row in await ClaimAsync(db, "UpiPaymentAttempts",
                         "\"Status\" IN ('Cancelled', 'Expired') AND \"Provider\" <> 'Manual' AND \"ProviderQrId\" IS NOT NULL AND \"GatewayClosedAt\" IS NULL AND (\"NextCheckAt\" IS NULL OR \"NextCheckAt\" <= {0})", now, CloseRetry, ct))
                work += await Row(row, async (sp, id, c) => { await sp.GetRequiredService<IPaymentGatewayService>().CloseAtGatewayAsync(id, c); return true; }, "attempt-close", ct);
            foreach (var row in await ClaimAsync(db, "PaymentLinks",
                         "\"Status\" IN ('Cancelled', 'Expired') AND \"ProviderLinkId\" IS NOT NULL AND \"GatewayClosedAt\" IS NULL AND (\"NextCheckAt\" IS NULL OR \"NextCheckAt\" <= {0})", now, CloseRetry, ct))
                work += await Row(row, async (sp, id, c) => { await sp.GetRequiredService<IPaymentGatewayService>().CloseLinkAtGatewayAsync(id, c); return true; }, "link-close", ct);
            foreach (var row in await ClaimAsync(db, "GatewayRefunds", "\"Status\" IN ('Requested', 'Pending') AND \"NextCheckAt\" <= {0}", now, RefundLease, ct))
                work += await Row(row, (sp, id, c) => sp.GetRequiredService<IGatewayRefundService>().ReconcileAsync(id, c), "refund", ct);

            work += await ReprocessWebhooksAsync(db, now, ct);
            await PurgeAsync(db, now, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "A payment gateway maintenance run failed.");
        }
        return work;
    }

    // Lease-claims due rows of one table: sets NextCheckAt = now + lease and returns the ids with their company.
    private static async Task<List<ClaimedGatewayRow>> ClaimAsync(SelloraDbContext db, string table, string predicate, DateTimeOffset now, TimeSpan lease, CancellationToken ct)
    {
        var leaseUntil = now + lease;
        var sql = "UPDATE \"" + table + "\" SET \"NextCheckAt\" = {0} WHERE \"Id\" IN (SELECT \"Id\" FROM \"" + table + "\" WHERE "
            + predicate.Replace("{0}", "{1}") + " ORDER BY \"NextCheckAt\" NULLS FIRST LIMIT " + BatchSize + " FOR UPDATE SKIP LOCKED) RETURNING \"Id\", \"CompanyId\"";
        return await db.Database.SqlQueryRaw<ClaimedGatewayRow>(sql, leaseUntil, now).ToListAsync(ct);
    }

    private async Task<int> Row(ClaimedGatewayRow row, Func<IServiceProvider, Guid, CancellationToken, Task<bool>> work, string kind, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            ScopeFor(scope.ServiceProvider, row.CompanyId);
            return await work(scope.ServiceProvider, row.Id, ct) ? 1 : 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Only the type and ids: gateway messages and keys never reach the log from here.
            logger.LogWarning("Payment gateway {Kind} {RowId} could not be processed ({ErrorType}); it is retried at its next check time.", kind, row.Id, ex.GetType().Name);
            return 0;
        }
    }

    /// <summary>Company context and an unrestricted branch scope for a job row (PG implementation design).</summary>
    public static void ScopeFor(IServiceProvider sp, Guid companyId)
    {
        sp.GetRequiredService<CompanyContext>().Set(companyId);
        sp.GetRequiredService<BranchContext>().Set(null, null);
    }

    private async Task<int> ReprocessWebhooksAsync(SelloraDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = now - WebhookRetryAfter;
        // Re-processing is idempotent (the single confirmation path), so two instances overlapping on an event is harmless.
        var rows = await db.GatewayWebhookEvents.IgnoreQueryFilters(GatewaySupport.CompanyFilter).AsNoTracking()
            .Where(e => (e.Outcome == Sellora.Domain.Entities.GatewayWebhookOutcome.Received || e.Outcome == Sellora.Domain.Entities.GatewayWebhookOutcome.Failed)
                        && e.ReceivedAt <= cutoff && e.Attempts < MaxWebhookAttempts)
            .OrderBy(e => e.ReceivedAt).Take(BatchSize).Select(e => new ClaimedGatewayRow { Id = e.Id, CompanyId = e.CompanyId }).ToListAsync(ct);
        var done = 0;
        foreach (var row in rows)
            done += await Row(row, (sp, id, c) => sp.GetRequiredService<IGatewayWebhookService>().ReprocessAsync(id, c), "webhook", ct);
        return done;
    }

    // PG-D28: raw bodies are kept 90 days, then purged (hash and fields stay). Daily, under a session advisory lock so only one instance does it.
    private async Task PurgeAsync(SelloraDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        if (now - _lastPurge < TimeSpan.FromHours(24)) return;
        await db.Database.OpenConnectionAsync(ct);
        var locked = false;
        try
        {
            locked = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock(hashtext({PurgeLockName})) AS \"Value\"").SingleAsync(ct);
            if (!locked) return;
            var cutoff = now - PayloadRetention;
            var purged = await db.Database.ExecuteSqlInterpolatedAsync(
                $"""UPDATE "GatewayWebhookEvents" SET "PayloadRaw" = NULL, "PayloadPurgedAt" = {now} WHERE "PayloadRaw" IS NOT NULL AND "ReceivedAt" < {cutoff}""", ct);
            _lastPurge = now;
            if (purged > 0) logger.LogInformation("Purged the raw payload of {Count} old gateway webhook event(s).", purged);
        }
        finally
        {
            if (locked)
            {
                try { await db.Database.SqlQuery<bool>($"SELECT pg_advisory_unlock(hashtext({PurgeLockName})) AS \"Value\"").SingleAsync(CancellationToken.None); }
                catch (Exception ex) { logger.LogWarning(ex, "Could not release the gateway purge advisory lock (it ends with the connection)."); }
            }
            await db.Database.CloseConnectionAsync();
        }
    }
}
