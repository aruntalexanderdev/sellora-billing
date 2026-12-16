using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Infrastructure.Payments;

// Payment links (rules 12-13, PG-D23, PG-D25): several per sale, partial amounts, open total <= due, fixed 7 days.
public sealed partial class PaymentGatewayService
{
    public static readonly TimeSpan LinkValidity = TimeSpan.FromDays(7);
    private static readonly TimeSpan LinkFastPollWindow = TimeSpan.FromMinutes(30);

    public async Task<PaymentLink?> CreateLinkAsync(Guid salesInvoiceId, CreatePaymentLinkInput input, Guid userId, CancellationToken ct = default)
    {
        var (conn, creds, gateway) = await RequireUsableAsync(ct);
        if (!conn.UseForPaymentLinks) throw new DomainValidationException("Status", "Payment links are switched off in the payment gateway settings.");
        if (input.Amount <= 0) throw new DomainValidationException("Amount", "The amount must be greater than zero.");
        PaymentReferences.EnsureAmountDecimals(input.Amount, "Amount");
        var limits = gateway.GetLimits();
        if (input.Amount < limits.MinAmount || input.Amount > limits.MaxAmount)
        {
            throw new DomainValidationException("Amount", $"The gateway accepts amounts from {limits.MinAmount:F2} to {limits.MaxAmount:F2}.");
        }

        PaymentLink link;
        string invoiceNo;
        string? customerName = null, customerPhone = null;
        await using (var tx = await StockLocks.BeginAsync(db, ct))
        {
            if (await Idempotency.FindAsync(db, userId, Idempotency.PaymentLink, input.IdempotencyKey, ct) is { } existingId)
            {
                if (!await db.SalesInvoices.AnyAsync(i => i.Id == salesInvoiceId, ct)) return null;
                return await db.PaymentLinks.SingleOrDefaultAsync(l => l.Id == existingId && l.SalesInvoiceId == salesInvoiceId, ct)
                    ?? throw new DomainValidationException("IdempotencyKey", "This Idempotency-Key was already used for another sale. Use a new key.");
            }

            var invoice = await SalesPaymentLedger.LockInvoiceAsync(db, salesInvoiceId, ct);
            if (invoice is null) return null;
            BranchRules.EnsureCanAccessDocument(db, invoice.BranchId);
            if (invoice.Status == SalesStatus.Cancelled) throw new DomainValidationException("Status", "This sale is cancelled, so no payment link can be created for it.");
            var due = invoice.DueAmount;
            if (due <= 0) throw new DomainValidationException("Status", "This invoice is already fully paid.");
            await EnsureInrAsync(ct);
            if (input.ExpectedDue is { } expectedDue && expectedDue != due)
            {
                throw new DomainValidationException("ExpectedDue", $"The amount due has changed to {due:F2}. Reload the invoice and try again.");
            }

            var now = Now;
            // PG-D23: the open links together may not exceed the due. A link past its expiry no longer counts.
            var open = await db.PaymentLinks.Where(l => l.SalesInvoiceId == invoice.Id && (l.Status == PaymentLinkStatus.Active || l.Status == PaymentLinkStatus.Creating) && l.ExpiresAt > now)
                .SumAsync(l => (decimal?)l.Amount, ct) ?? 0m;
            if (input.Amount > due - open)
            {
                throw new DomainValidationException("Amount", $"The amount cannot exceed the due ({due:F2}) less the {open:F2} already on open payment links.");
            }

            var customer = await db.Customers.AsNoTracking().Where(c => c.Id == invoice.CustomerId).Select(c => new { c.Name, c.Phone, c.IsWalkIn }).SingleOrDefaultAsync(ct);
            if (customer is { IsWalkIn: false }) { customerName = customer.Name; customerPhone = customer.Phone; }

            var methods = new List<string> { "Upi", "NetBanking" };
            if (conn.UseForCards) methods.Add("Card");
            link = new PaymentLink
            {
                Id = Guid.NewGuid(),
                SalesInvoiceId = invoice.Id,
                ConnectionId = conn.Id,
                Provider = conn.Provider,
                Status = PaymentLinkStatus.Creating,
                Amount = input.Amount,
                CustomerId = customer is { IsWalkIn: false } ? invoice.CustomerId : null,
                AllowedMethods = string.Join(',', methods),
                ExpiresAt = now + LinkValidity,
                NextCheckAt = now.AddSeconds(CheckFailureRetrySeconds),
                CreatedAt = now,
                CreatedByUserId = userId,
            };
            invoiceNo = invoice.InvoiceNo;
            db.PaymentLinks.Add(link);
            Idempotency.Record(db, userId, Idempotency.PaymentLink, input.IdempotencyKey, link.Id);
            GatewaySupport.Audit(db, AuditActions.GatewayLinkCreated, AuditTargets.PaymentLink, link.Id, userId, null, null,
                new { link.SalesInvoiceId, link.Amount, link.AllowedMethods, link.ExpiresAt });
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
        }

        GatewayLink created;
        try
        {
            created = await gateway.CreateLinkAsync(creds, new GatewayLinkRequest(link.Id.ToString("N"), link.Amount, $"Invoice {invoiceNo}", link.ExpiresAt,
                customerName, customerPhone, AllowUpi: true, AllowCard: conn.UseForCards, AllowNetBanking: true), ct);
        }
        catch (GatewayException ex)
        {
            if (!ex.OutcomeUnknown)
            {
                // Definite refusal: nothing exists at the gateway. (An unknown outcome stays Creating; the job looks the link up by its reference.)
                await using var failTx = await StockLocks.BeginAsync(db, ct);
                GatewaySupport.Detach<PaymentLink>(db, link.Id);
                var row = await GatewaySupport.LockLinkAsync(db, link.Id, ct);
                if (row is { Status: PaymentLinkStatus.Creating })
                {
                    row.Status = PaymentLinkStatus.Failed;
                    row.NextCheckAt = null;
                    row.LastCheckError = GatewaySupport.Sanitize(ex.Message, 500);
                    await db.SaveChangesAsync(ct);
                }
                if (failTx is not null) await failTx.CommitAsync(ct);
            }
            throw new GatewayProblemException(502, GatewayCodes.GatewayError, ex.Message);
        }

        await using (var tx2 = await StockLocks.BeginAsync(db, ct))
        {
            GatewaySupport.Detach<PaymentLink>(db, link.Id);
            var row = await GatewaySupport.LockLinkAsync(db, link.Id, ct) ?? throw new InvalidOperationException("The payment link disappeared.");
            row.ProviderLinkId = created.ProviderLinkId;
            row.ShortUrl = created.ShortUrl;
            if (row.Status == PaymentLinkStatus.Creating) row.Status = PaymentLinkStatus.Active;
            await db.SaveChangesAsync(ct);
            if (tx2 is not null) await tx2.CommitAsync(ct);
            return row;
        }
    }

    public async Task<PaymentLink?> CancelLinkAsync(Guid salesInvoiceId, Guid linkId, Guid userId, CancellationToken ct = default)
    {
        PaymentLink link;
        await using (var tx = await StockLocks.BeginAsync(db, ct))
        {
            var invoice = await SalesPaymentLedger.LockInvoiceAsync(db, salesInvoiceId, ct);
            if (invoice is null) return null;
            BranchRules.EnsureCanAccessDocument(db, invoice.BranchId);
            GatewaySupport.Detach<PaymentLink>(db, linkId);
            var row = await GatewaySupport.LockLinkAsync(db, linkId, ct);
            if (row is null || row.SalesInvoiceId != invoice.Id) return null;
            if (row.Status != PaymentLinkStatus.Active)
            {
                throw new GatewayProblemException(409, "link_not_active", $"This payment link is {row.Status.ToString().ToLowerInvariant()}, so it cannot be cancelled.");
            }
            row.Status = PaymentLinkStatus.Cancelled;
            row.CancelledAt = Now;
            row.CancelledByUserId = userId;
            row.NextCheckAt = null;
            GatewaySupport.Audit(db, AuditActions.GatewayLinkCancelled, AuditTargets.PaymentLink, row.Id, userId, null, null, new { row.SalesInvoiceId, row.Amount });
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
            link = row;
        }
        try { await CloseLinkAtGatewayAsync(link.Id, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* best effort: the job retries */ }
        GatewaySupport.Detach<PaymentLink>(db, link.Id);
        return await db.PaymentLinks.AsNoTracking().SingleAsync(l => l.Id == link.Id, ct);
    }

    public async Task CloseLinkAtGatewayAsync(Guid linkId, CancellationToken ct = default)
    {
        var l = await db.PaymentLinks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == linkId, ct);
        if (l is null || l.ProviderLinkId is null || l.GatewayClosedAt is not null || l.Status is not (PaymentLinkStatus.Cancelled or PaymentLinkStatus.Expired)) return;
        var conn = await db.PaymentGatewayConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == l.ConnectionId, ct);
        var creds = conn is null ? null : GatewaySupport.Credentials(protector, conn);
        if (conn is null || creds is null) return;
        try
        {
            await registry.Get(conn.Provider).CancelLinkAsync(creds, l.ProviderLinkId, ct);
            GatewaySupport.Detach<PaymentLink>(db, linkId);
            var row = await db.PaymentLinks.SingleAsync(x => x.Id == linkId, ct);
            row.GatewayClosedAt = Now;
            await db.SaveChangesAsync(ct);
        }
        catch (GatewayException ex)
        {
            GatewaySupport.Detach<PaymentLink>(db, linkId);
            var row = await db.PaymentLinks.SingleAsync(x => x.Id == linkId, ct);
            row.CheckFailures++;
            row.LastCheckError = GatewaySupport.Sanitize(ex.Message, 500);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<bool> CheckLinkAsync(Guid linkId, CancellationToken ct = default)
    {
        var l = await db.PaymentLinks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == linkId, ct);
        if (l is null || l.Status is not (PaymentLinkStatus.Creating or PaymentLinkStatus.Active)) return false;
        var now = Now;
        var conn = await db.PaymentGatewayConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == l.ConnectionId, ct);
        var creds = conn is null ? null : GatewaySupport.Credentials(protector, conn);
        if (conn is null || creds is null)
        {
            await RecordLinkCheckAsync(linkId, now, "The gateway keys cannot be read.", ct);
            return false;
        }
        var gateway = registry.Get(conn.Provider);

        try
        {
            if (l.ProviderLinkId is null)
            {
                // Created at the gateway but the answer was lost (or still in flight): look it up by the reference sent at creation.
                if (now - l.CreatedAt < OrphanAfter) return false;
                var found = await gateway.FindLinkByReferenceAsync(creds, l.Id.ToString("N"), ct);
                return await SettleCreatingAsync(linkId, found, ct);
            }

            var state = await gateway.GetLinkAsync(creds, l.ProviderLinkId, ct);
            var changed = false;
            foreach (var payment in state.Payments.Where(p => p.Status == GatewayPaymentStatus.Captured).OrderBy(p => p.PaidAt))
            {
                var outcome = await ApplyGatewayPaymentAsync(conn.Id, new GatewayPaymentSource(null, l.Id), payment, now >= l.ExpiresAt ? GatewayCapturedVia.FinalCheck : GatewayCapturedVia.Poll, ct);
                changed |= outcome.Kind is not (ApplyOutcomeKind.Duplicate or ApplyOutcomeKind.Ignored);
            }
            var expired = now >= l.ExpiresAt || state.Status is GatewayLinkStatus.Expired;
            if (state.Status == GatewayLinkStatus.Cancelled && state.Payments.Count == 0) return await EndLinkAsync(linkId, PaymentLinkStatus.Cancelled, now, ct) || changed;
            if (expired && state.Payments.Count == 0) return await EndLinkAsync(linkId, PaymentLinkStatus.Expired, now, ct) || changed;
            await RecordLinkCheckAsync(linkId, now, null, ct);
            return changed;
        }
        catch (GatewayException ex)
        {
            await RecordLinkCheckAsync(linkId, now, ex.Message, ct);
            if (now >= l.ExpiresAt + NeedsReviewAfterExpiry) return await MarkLinkNeedsReviewAsync(linkId, ex.Message, ct);
            return false;
        }
    }

    private async Task<bool> SettleCreatingAsync(Guid linkId, GatewayLink? found, CancellationToken ct)
    {
        await using var tx = await StockLocks.BeginAsync(db, ct);
        GatewaySupport.Detach<PaymentLink>(db, linkId);
        var row = await GatewaySupport.LockLinkAsync(db, linkId, ct);
        if (row is not { Status: PaymentLinkStatus.Creating }) return false;
        if (found is not null)
        {
            row.ProviderLinkId = found.ProviderLinkId;
            row.ShortUrl = found.ShortUrl;
            row.Status = PaymentLinkStatus.Active;
        }
        else
        {
            row.Status = PaymentLinkStatus.Failed;
            row.NextCheckAt = null;
            row.LastCheckError = "The gateway never created this link.";
        }
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return true;
    }

    private async Task<bool> EndLinkAsync(Guid linkId, PaymentLinkStatus status, DateTimeOffset now, CancellationToken ct)
    {
        await using var tx = await StockLocks.BeginAsync(db, ct);
        GatewaySupport.Detach<PaymentLink>(db, linkId);
        var row = await GatewaySupport.LockLinkAsync(db, linkId, ct);
        if (row is null || row.Status is not (PaymentLinkStatus.Active or PaymentLinkStatus.Creating)) return false;
        row.Status = status;
        if (status == PaymentLinkStatus.Cancelled) row.CancelledAt = now;
        row.GatewayClosedAt = now; // already ended at the gateway
        row.NextCheckAt = null;
        GatewaySupport.Audit(db, status == PaymentLinkStatus.Expired ? AuditActions.GatewayLinkExpired : AuditActions.GatewayLinkCancelled, AuditTargets.PaymentLink, row.Id,
            null, "system", null, new { row.SalesInvoiceId, row.Amount });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return true;
    }

    private async Task RecordLinkCheckAsync(Guid linkId, DateTimeOffset now, string? error, CancellationToken ct)
    {
        GatewaySupport.Detach<PaymentLink>(db, linkId);
        var row = await db.PaymentLinks.SingleOrDefaultAsync(x => x.Id == linkId, ct);
        if (row is null || row.Status is not (PaymentLinkStatus.Creating or PaymentLinkStatus.Active)) return;
        row.LastCheckedAt = now;
        if (error is null)
        {
            row.CheckFailures = 0;
            row.LastCheckError = null;
            // Every 60 s for the first 30 minutes, then every 15 minutes; one more look exactly at expiry.
            var interval = now - row.CreatedAt < LinkFastPollWindow ? TimeSpan.FromSeconds(60) : TimeSpan.FromMinutes(15);
            var next = now + interval;
            row.NextCheckAt = now < row.ExpiresAt && next > row.ExpiresAt ? row.ExpiresAt : next;
        }
        else
        {
            row.CheckFailures++;
            row.LastCheckError = GatewaySupport.Sanitize(error, 500);
            row.NextCheckAt = now.AddSeconds(CheckFailureRetrySeconds);
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task<bool> MarkLinkNeedsReviewAsync(Guid linkId, string error, CancellationToken ct)
    {
        await using var tx = await StockLocks.BeginAsync(db, ct);
        GatewaySupport.Detach<PaymentLink>(db, linkId);
        var row = await GatewaySupport.LockLinkAsync(db, linkId, ct);
        if (row is null || row.Status is not (PaymentLinkStatus.Creating or PaymentLinkStatus.Active)) return false;
        row.Status = PaymentLinkStatus.NeedsReview;
        row.NextCheckAt = null;
        row.LastCheckError = GatewaySupport.Sanitize(error, 500);
        var invoiceNo = await db.SalesInvoices.Where(i => i.Id == row.SalesInvoiceId).Select(i => i.InvoiceNo).FirstOrDefaultAsync(ct);
        await GatewayNotifications.StageAsync(db, NotificationTypes.PaymentGatewayReview, row.Id, $"gw-review:link:{row.Id}",
            new { kind = "link", linkId = row.Id, salesInvoiceId = row.SalesInvoiceId, invoiceNo, amount = row.Amount }, ct);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return true;
    }
}
