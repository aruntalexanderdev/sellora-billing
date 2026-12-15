using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Payments;

/// <summary>Shared helpers of the gateway services: credentials, audit rows, open-item counts.</summary>
internal static class GatewaySupport
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static readonly string[] CompanyFilter = [CompanyQueryFilter.Name];

    /// <summary>Decrypts the stored keys, or null when a key is missing or can no longer be read (rotated Data Protection ring: enter the keys again).
    /// <paramref name="requireWebhookSecret"/> false: the secret is only needed to verify deliveries, not to call the gateway.</summary>
    public static GatewayCredentials? Credentials(IGatewaySecretProtector protector, PaymentGatewayConnection c, bool requireWebhookSecret = false)
    {
        if (c.KeyIdProtected is null || c.KeySecretProtected is null) return null;
        if (!protector.TryUnprotect(c.KeyIdProtected, out var keyId) || !protector.TryUnprotect(c.KeySecretProtected, out var secret)) return null;
        string? webhook = null;
        if (c.WebhookSecretProtected is not null && protector.TryUnprotect(c.WebhookSecretProtected, out var w)) webhook = w;
        if (requireWebhookSecret && webhook is null) return null;
        return new GatewayCredentials(keyId, secret, webhook, c.Mode);
    }

    /// <summary>Stages an audit row in the caller's unit of work. <paramref name="actorUserId"/> null = a system actor named by
    /// <paramref name="actorLabel"/> ("webhook", "system"). Payloads never carry secrets.</summary>
    public static void Audit(
        SelloraDbContext db, string action, string targetType, Guid targetId, Guid? actorUserId, string? actorLabel, object? before, object? after, string? correlationId = null)
    {
        db.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            CompanyId = db.CompanyContext.RequireCompanyId(),
            OccurredAt = DateTimeOffset.UtcNow,
            ActorUserId = actorUserId,
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            Reason = actorUserId is null ? actorLabel : null,
            Before = before is null ? null : JsonSerializer.Serialize(before, Json),
            After = after is null ? null : JsonSerializer.Serialize(after, Json),
            CorrelationId = correlationId is { Length: > 64 } c ? c[..64] : correlationId,
        });
    }

    public static async Task<GatewayOpenItemCounts> CountOpenItemsAsync(SelloraDbContext db, Guid connectionId, bool ignoreCompanyFilter, CancellationToken ct)
    {
        var attempts = db.UpiPaymentAttempts.AsQueryable();
        var links = db.PaymentLinks.AsQueryable();
        var refunds = db.GatewayRefunds.AsQueryable();
        if (ignoreCompanyFilter)
        {
            attempts = attempts.IgnoreQueryFilters(CompanyFilter);
            links = links.IgnoreQueryFilters(CompanyFilter);
            refunds = refunds.IgnoreQueryFilters(CompanyFilter);
        }
        var a = await attempts.CountAsync(x => x.ConnectionId == connectionId
            && (x.Status == UpiPaymentAttemptStatus.Pending || x.Status == UpiPaymentAttemptStatus.NeedsReview), ct);
        var l = await links.CountAsync(x => x.ConnectionId == connectionId
            && (x.Status == PaymentLinkStatus.Creating || x.Status == PaymentLinkStatus.Active || x.Status == PaymentLinkStatus.NeedsReview), ct);
        var r = await refunds.CountAsync(x => x.ConnectionId == connectionId
            && (x.Status == GatewayRefundStatus.Requested || x.Status == GatewayRefundStatus.Pending || x.Status == GatewayRefundStatus.NeedsReview), ct);
        return new GatewayOpenItemCounts(a, l, r);
    }

    /// <summary>Drops an unmodified tracked copy so the next locking read returns the committed row (a long-lived scope may hold a stale one).</summary>
    public static void Detach<T>(SelloraDbContext db, Guid id) where T : class
    {
        foreach (var entry in db.ChangeTracker.Entries<T>().Where(e => e.State == EntityState.Unchanged && e.Property("Id").CurrentValue is Guid g && g == id).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    /// <summary>Money of a gateway payment waiting for a decision: Amount - applied - excess-refunded - the part already covered by a matched manual payment.</summary>
    public static decimal Excess(GatewayPayment g, decimal matchedCovered) => GatewayPaymentMath.Excess(g, matchedCovered);

    public static async Task<decimal> MatchedCoveredAsync(SelloraDbContext db, GatewayPayment g, CancellationToken ct)
    {
        if (g.MatchedSalesPaymentId is not { } id) return 0m;
        var amount = await db.SalesPayments.Where(p => p.Id == id).Select(p => (decimal?)p.Amount).SingleOrDefaultAsync(ct) ?? 0m;
        return Math.Min(g.Amount, amount);
    }

    /// <summary>Refundable now: never more than what was paid minus what was already (or is being) refunded.</summary>
    public static decimal Refundable(GatewayPayment g) => GatewayPaymentMath.Refundable(g);

    public static string Sanitize(string? text, int max = 500)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text.Length <= max ? text : text[..max];
    }

    /// <summary>FOR UPDATE on one row (no-op under the in-memory provider).</summary>
    public static async Task<GatewayPayment?> LockGatewayPaymentAsync(SelloraDbContext db, Guid id, CancellationToken ct) =>
        db.Database.IsRelational()
            ? await db.GatewayPayments
                .FromSqlInterpolated($"SELECT * FROM \"GatewayPayments\" WHERE \"CompanyId\" = {db.CompanyContext.RequireCompanyId()} AND \"Id\" = {id} FOR UPDATE")
                .SingleOrDefaultAsync(ct)
            : await db.GatewayPayments.SingleOrDefaultAsync(g => g.Id == id, ct);

    public static async Task<GatewayRefund?> LockRefundAsync(SelloraDbContext db, Guid id, CancellationToken ct) =>
        db.Database.IsRelational()
            ? await db.GatewayRefunds
                .FromSqlInterpolated($"SELECT * FROM \"GatewayRefunds\" WHERE \"CompanyId\" = {db.CompanyContext.RequireCompanyId()} AND \"Id\" = {id} FOR UPDATE")
                .SingleOrDefaultAsync(ct)
            : await db.GatewayRefunds.SingleOrDefaultAsync(r => r.Id == id, ct);

    public static async Task<UpiPaymentAttempt?> LockAttemptAsync(SelloraDbContext db, Guid id, CancellationToken ct) =>
        db.Database.IsRelational()
            ? await db.UpiPaymentAttempts
                .FromSqlInterpolated($"SELECT * FROM \"UpiPaymentAttempts\" WHERE \"CompanyId\" = {db.CompanyContext.RequireCompanyId()} AND \"Id\" = {id} FOR UPDATE")
                .SingleOrDefaultAsync(ct)
            : await db.UpiPaymentAttempts.SingleOrDefaultAsync(a => a.Id == id, ct);

    public static async Task<PaymentLink?> LockLinkAsync(SelloraDbContext db, Guid id, CancellationToken ct) =>
        db.Database.IsRelational()
            ? await db.PaymentLinks
                .FromSqlInterpolated($"SELECT * FROM \"PaymentLinks\" WHERE \"CompanyId\" = {db.CompanyContext.RequireCompanyId()} AND \"Id\" = {id} FOR UPDATE")
                .SingleOrDefaultAsync(ct)
            : await db.PaymentLinks.SingleOrDefaultAsync(l => l.Id == id, ct);

    /// <summary>Transaction-scoped advisory lock on (company, provider, provider payment id): the same payment is applied once, whichever path arrives first.</summary>
    public static async Task LockProviderPaymentAsync(SelloraDbContext db, PaymentProvider provider, string providerPaymentId, CancellationToken ct)
    {
        if (!db.Database.IsRelational()) return;
        var key = $"sellora:gwpay:{db.CompanyContext.RequireCompanyId()}:{provider}:{providerPaymentId}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({key}))", ct);
    }
}
