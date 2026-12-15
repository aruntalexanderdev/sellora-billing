using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Payments;

/// <summary>
/// The anonymous webhook (rule 11, PG-D13, PG-D28, PG-D35). The company comes from the connection id in the URL; the signature is verified with that connection's
/// webhook secret before anything is stored. Only signature-valid deliveries are stored, once per provider event id (the unique index is the idempotency key); an
/// invalid signature is audited without the body and never takes an event id. Money goes through <see cref="IPaymentGatewayService.ApplyGatewayPaymentAsync"/> only.
/// </summary>
public sealed class GatewayWebhookService(
    SelloraDbContext db, PaymentGatewayRegistry registry, IGatewaySecretProtector protector, IPaymentGatewayService gateway, IGatewayRefundService refunds,
    CompanyContext? companyContext = null, BranchContext? branchContext = null, TimeProvider? clock = null) : IGatewayWebhookService
{
    private static readonly TimeSpan UnmatchedGrace = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TouchInterval = TimeSpan.FromSeconds(60);
    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    public async Task<WebhookResult> HandleAsync(string provider, Guid connectionId, byte[] rawBody, string? signature, string? eventId, CancellationToken ct = default)
    {
        if (!Enum.TryParse<PaymentProvider>(provider, ignoreCase: true, out var parsedProvider) || parsedProvider == PaymentProvider.Manual || !registry.IsImplemented(parsedProvider))
        {
            throw new WebhookTargetNotFoundException();
        }
        var conn = await db.PaymentGatewayConnections.IgnoreQueryFilters(GatewaySupport.CompanyFilter).AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == connectionId && c.Provider == parsedProvider, ct) ?? throw new WebhookTargetNotFoundException();

        // The anonymous request has no company yet: it is the connection's company from here on.
        if (db.CompanyContext.CompanyId is null)
        {
            (companyContext ?? throw new InvalidOperationException("No company context is available for the webhook.")).Set(conn.CompanyId);
            branchContext?.Set(null, null);
        }
        else if (db.CompanyContext.CompanyId != conn.CompanyId)
        {
            throw new WebhookTargetNotFoundException();
        }

        var adapter = registry.Get(conn.Provider);
        var creds = GatewaySupport.Credentials(protector, conn, requireWebhookSecret: true);
        if (creds?.WebhookSecret is null || !adapter.VerifyWebhookSignature(creds.WebhookSecret, rawBody, signature))
        {
            await RecordRejectedAsync(conn, ct);
            throw new WebhookSignatureException();
        }

        var sha = Convert.ToHexStringLower(SHA256.HashData(rawBody));
        var eventKey = string.IsNullOrWhiteSpace(eventId) ? "sha256:" + sha : eventId.Trim();
        if (eventKey.Length > 100) eventKey = eventKey[..100];

        GatewayEvent parsed;
        try
        {
            parsed = adapter.ParseEvent(rawBody, eventKey);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            parsed = new GatewayEvent(eventKey, "unparseable", GatewayEventKind.Other, null, null, null, null, null);
        }

        var existing = await db.GatewayWebhookEvents.SingleOrDefaultAsync(e => e.ConnectionId == conn.Id && e.ProviderEventId == eventKey, ct);
        if (existing is not null)
        {
            if (existing.Outcome is GatewayWebhookOutcome.Received or GatewayWebhookOutcome.Failed) return await ProcessStoredAsync(existing, conn, ct);
            GatewaySupport.Audit(db, AuditActions.GatewayWebhookDuplicate, AuditTargets.GatewayWebhookEvent, existing.Id, null, "webhook", null, new { existing.EventType, existing.Outcome });
            await db.SaveChangesAsync(ct);
            return new WebhookResult(WebhookResultKind.Duplicate);
        }

        var now = Now;
        var row = new GatewayWebhookEvent
        {
            Id = Guid.NewGuid(),
            ConnectionId = conn.Id,
            Provider = conn.Provider,
            ProviderEventId = eventKey,
            EventType = GatewaySupport.Sanitize(parsed.Type, 60),
            ProviderEntityId = parsed.EntityId is { } entity ? GatewaySupport.Sanitize(entity, 64) : null,
            PayloadSha256 = sha,
            PayloadRaw = Encoding.UTF8.GetString(rawBody),
            Outcome = GatewayWebhookOutcome.Received,
            ReceivedAt = now,
        };
        db.GatewayWebhookEvents.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (PaymentGatewayService.IsUnique(ex, "IX_GatewayWebhookEvents_ConnectionId_ProviderEventId"))
        {
            db.ChangeTracker.Clear();
            return new WebhookResult(WebhookResultKind.Duplicate); // the same delivery arrived in parallel; the other request processes it
        }
        await TouchAsync(conn, success: true, ct);
        return await ProcessAsync(row, parsed, conn, ct);
    }

    public async Task<bool> ReprocessAsync(Guid webhookEventId, CancellationToken ct = default)
    {
        var row = await db.GatewayWebhookEvents.SingleOrDefaultAsync(e => e.Id == webhookEventId, ct);
        if (row is null || row.Outcome is not (GatewayWebhookOutcome.Received or GatewayWebhookOutcome.Failed)) return false;
        var conn = await db.PaymentGatewayConnections.AsNoTracking().SingleAsync(c => c.Id == row.ConnectionId, ct);
        var result = await ProcessStoredAsync(row, conn, ct);
        return result.Kind != WebhookResultKind.Duplicate;
    }

    private async Task<WebhookResult> ProcessStoredAsync(GatewayWebhookEvent row, PaymentGatewayConnection conn, CancellationToken ct)
    {
        if (row.PayloadRaw is null)
        {
            row.Outcome = GatewayWebhookOutcome.Ignored;
            row.ProcessedAt = Now;
            await db.SaveChangesAsync(ct);
            return new WebhookResult(WebhookResultKind.Ignored);
        }
        GatewayEvent parsed;
        try
        {
            parsed = registry.Get(conn.Provider).ParseEvent(Encoding.UTF8.GetBytes(row.PayloadRaw), row.ProviderEventId);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            parsed = new GatewayEvent(row.ProviderEventId, "unparseable", GatewayEventKind.Other, null, null, null, null, null);
        }
        return await ProcessAsync(row, parsed, conn, ct);
    }

    private async Task<WebhookResult> ProcessAsync(GatewayWebhookEvent row, GatewayEvent e, PaymentGatewayConnection conn, CancellationToken ct)
    {
        try
        {
            var (kind, paymentId, refundId) = conn.Mode == GatewayConnectionMode.Test
                ? (WebhookResultKind.TestIgnored, (Guid?)null, (Guid?)null) // PG-D20
                : await DispatchAsync(e, conn, ct);

            // Money may arrive before the QR id is stored (the create call answers after the customer could already have paid): wait a few minutes before calling it unmatched.
            if (kind == WebhookResultKind.Unmatched && Now - row.ReceivedAt < UnmatchedGrace)
            {
                await MarkAsync(row.Id, GatewayWebhookOutcome.Received, null, null, null, ct);
                return new WebhookResult(WebhookResultKind.Unmatched);
            }

            var outcome = kind switch
            {
                WebhookResultKind.Applied => GatewayWebhookOutcome.Applied,
                WebhookResultKind.Duplicate => GatewayWebhookOutcome.Duplicate,
                WebhookResultKind.Matched => GatewayWebhookOutcome.Matched,
                WebhookResultKind.Unmatched => GatewayWebhookOutcome.Unmatched,
                WebhookResultKind.TestIgnored => GatewayWebhookOutcome.TestIgnored,
                _ => GatewayWebhookOutcome.Ignored,
            };
            await MarkAsync(row.Id, outcome, paymentId, refundId, null, ct, audit: kind == WebhookResultKind.Unmatched ? AuditActions.GatewayWebhookUnmatched : null, e);
            return new WebhookResult(kind);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            await MarkAsync(row.Id, GatewayWebhookOutcome.Failed, null, null, ex.GetType().Name, ct);
            await TouchAsync(conn, success: false, ct, ex.GetType().Name);
            throw; // 500: the gateway redelivers and the job re-processes
        }
    }

    private async Task<(WebhookResultKind Kind, Guid? PaymentId, Guid? RefundId)> DispatchAsync(GatewayEvent e, PaymentGatewayConnection conn, CancellationToken ct)
    {
        switch (e.Kind)
        {
            case GatewayEventKind.QrCredited:
            {
                if (e.Payment is null || e.QrId is null) return (WebhookResultKind.Ignored, null, null);
                var attempt = await db.UpiPaymentAttempts.AsNoTracking().FirstOrDefaultAsync(a => a.ConnectionId == conn.Id && a.ProviderQrId == e.QrId, ct);
                if (attempt is null) return (WebhookResultKind.Unmatched, null, null);
                return Map(await gateway.ApplyGatewayPaymentAsync(conn.Id, new GatewayPaymentSource(attempt.Id, null), e.Payment, GatewayCapturedVia.Webhook, ct));
            }
            case GatewayEventKind.LinkPaid:
            {
                if (e.Payment is null || e.LinkId is null) return (WebhookResultKind.Ignored, null, null);
                var link = await db.PaymentLinks.AsNoTracking().FirstOrDefaultAsync(l => l.ConnectionId == conn.Id && l.ProviderLinkId == e.LinkId, ct);
                if (link is null) return (WebhookResultKind.Unmatched, null, null);
                return Map(await gateway.ApplyGatewayPaymentAsync(conn.Id, new GatewayPaymentSource(null, link.Id), e.Payment, GatewayCapturedVia.Webhook, ct));
            }
            case GatewayEventKind.PaymentCaptured:
            {
                if (e.Payment is null) return (WebhookResultKind.Ignored, null, null);
                // payment.captured carries no QR / link id; the reference note (our attempt or link id) is the match. Without it the QR / link event settles it.
                if (e.Payment.Reference is { } reference && Guid.TryParseExact(reference, "N", out var id))
                {
                    if (await db.UpiPaymentAttempts.AsNoTracking().AnyAsync(a => a.ConnectionId == conn.Id && a.Id == id, ct))
                    {
                        return Map(await gateway.ApplyGatewayPaymentAsync(conn.Id, new GatewayPaymentSource(id, null), e.Payment, GatewayCapturedVia.Webhook, ct));
                    }
                    if (await db.PaymentLinks.AsNoTracking().AnyAsync(l => l.ConnectionId == conn.Id && l.Id == id, ct))
                    {
                        return Map(await gateway.ApplyGatewayPaymentAsync(conn.Id, new GatewayPaymentSource(null, id), e.Payment, GatewayCapturedVia.Webhook, ct));
                    }
                    return (WebhookResultKind.Unmatched, null, null);
                }
                var known = await db.GatewayPayments.AsNoTracking().Where(g => g.ConnectionId == conn.Id && g.ProviderPaymentId == e.Payment.ProviderPaymentId)
                    .Select(g => (Guid?)g.Id).FirstOrDefaultAsync(ct);
                return known is null ? (WebhookResultKind.Ignored, null, null) : (WebhookResultKind.Duplicate, known, null);
            }
            case GatewayEventKind.RefundUpdated:
            {
                if (e.Refund is null) return (WebhookResultKind.Ignored, null, null);
                var refund = await refunds.ApplyProviderRefundAsync(conn.Id, e.Refund, ct);
                return refund is null ? (WebhookResultKind.Unmatched, null, null) : (WebhookResultKind.Applied, refund.GatewayPaymentId, refund.Id);
            }
            default:
                return (WebhookResultKind.Ignored, null, null);
        }
    }

    private static (WebhookResultKind, Guid?, Guid?) Map(ApplyOutcome o) => o.Kind switch
    {
        ApplyOutcomeKind.Applied or ApplyOutcomeKind.Excess => (WebhookResultKind.Applied, o.GatewayPaymentId, null),
        ApplyOutcomeKind.Matched => (WebhookResultKind.Matched, o.GatewayPaymentId, null),
        ApplyOutcomeKind.Duplicate => (WebhookResultKind.Duplicate, o.GatewayPaymentId, null),
        _ => (WebhookResultKind.Unmatched, null, null),
    };

    private async Task MarkAsync(
        Guid eventRowId, GatewayWebhookOutcome outcome, Guid? paymentId, Guid? refundId, string? error, CancellationToken ct, string? audit = null, GatewayEvent? e = null)
    {
        GatewaySupport.Detach<GatewayWebhookEvent>(db, eventRowId);
        var row = await db.GatewayWebhookEvents.SingleAsync(x => x.Id == eventRowId, ct);
        row.Outcome = outcome;
        row.Attempts++;
        row.GatewayPaymentId = paymentId ?? row.GatewayPaymentId;
        row.GatewayRefundId = refundId ?? row.GatewayRefundId;
        row.Error = error is null ? null : GatewaySupport.Sanitize(error, 500);
        if (outcome != GatewayWebhookOutcome.Received) row.ProcessedAt = Now;
        if (audit is not null)
        {
            GatewaySupport.Audit(db, audit, AuditTargets.GatewayWebhookEvent, row.Id, null, "webhook", null, new { row.EventType, row.ProviderEntityId, e?.QrId, e?.LinkId });
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task RecordRejectedAsync(PaymentGatewayConnection conn, CancellationToken ct)
    {
        // No body, no event id: only the fact (and the connection's "last webhook failed" banner).
        GatewaySupport.Audit(db, AuditActions.GatewayWebhookRejected, AuditTargets.PaymentGatewayConnection, conn.Id, null, "webhook", null, new { reason = "invalid_signature" });
        await db.SaveChangesAsync(ct);
        await TouchAsync(conn, success: false, ct, "The signature of a delivery did not match. Check the webhook secret.");
    }

    // At most one write a minute per connection: the row carries the settings page's optimistic-concurrency token, so a busy webhook must not make every save a conflict.
    private async Task TouchAsync(PaymentGatewayConnection conn, bool success, CancellationToken ct, string? error = null)
    {
        var now = Now;
        var last = success ? conn.LastWebhookAt : conn.LastWebhookFailedAt;
        if (last is { } l && now - l < TouchInterval) return;
        var message = error is null ? null : GatewaySupport.Sanitize(error, 200);
        if (db.Database.IsRelational())
        {
            var id = conn.Id;
            if (success) await db.PaymentGatewayConnections.Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.LastWebhookAt, now), ct);
            else await db.PaymentGatewayConnections.Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.LastWebhookFailedAt, now).SetProperty(c => c.LastWebhookError, message), ct);
        }
        else
        {
            var row = await db.PaymentGatewayConnections.SingleAsync(c => c.Id == conn.Id, ct);
            if (success) row.LastWebhookAt = now;
            else { row.LastWebhookFailedAt = now; row.LastWebhookError = message; }
            await db.SaveChangesAsync(ct);
        }
    }
}
