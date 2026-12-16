using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Features;
using Sellora.Domain.Notifications;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Infrastructure.Payments;

/// <summary>
/// The single state machine of gateway money (docs/features/payment-gateway.md, Implementation design): QR creation (tx, HTTP, tx), checks by poll / final check,
/// payment links, and <see cref="ApplyGatewayPaymentAsync"/> - the only path that turns gateway money into sales payments, whichever of webhook, poll or final check
/// reports it first. Lock order: invoice row, attempt/link row, advisory lock per provider payment id, UTR advisory lock. HTTP never runs inside a transaction.
/// </summary>
public sealed partial class PaymentGatewayService(
    SelloraDbContext db, PaymentGatewayRegistry registry, IGatewaySecretProtector protector, IOptions<PaymentGatewayOptions> options,
    ICompanyFeatureService? features = null, TimeProvider? clock = null) : IPaymentGatewayService
{
    private const int CheckFailureRetrySeconds = 60;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan NeedsReviewAfterExpiry = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan GatewayCloseMargin = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan OrphanAfter = TimeSpan.FromMinutes(2);

    private readonly BusinessClock businessDates = new(db, clock);
    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();
    private Guid CompanyId => db.CompanyContext.RequireCompanyId();

    // ---------------------------------------------------------------- availability

    public async Task<GatewayAvailability> GetAvailabilityAsync(CancellationToken ct = default)
    {
        static GatewayAvailability Off(string reason) => new(false, null, false, false, false, 15, 0m, 0m, reason);
        try
        {
            var o = options.Value;
            if (!o.Enabled) return Off("switched_off");
            if (db.CompanyContext.CompanyId is not { } companyId) return Off("no_company");
            if (features is not null && !await features.IsEnabledAsync(companyId, CompanyFeatureCatalog.PaymentGateway, ct)) return Off("feature_off");
            var c = await db.PaymentGatewayConnections.AsNoTracking().SingleOrDefaultAsync(ct);
            if (c is null || c.Status != GatewayConnectionStatus.Enabled || c.Mode != GatewayConnectionMode.Live) return Off("not_enabled");
            if (!registry.IsImplemented(c.Provider) || !await db.PaymentGatewayCatalogItems.AsNoTracking().AnyAsync(i => i.Provider == c.Provider && i.IsOffered, ct)) return Off("not_offered");
            var limits = registry.Get(c.Provider).GetLimits();
            return new GatewayAvailability(true, c.Provider, c.UseForPosUpi, c.UseForPaymentLinks, c.UseForCards, c.QrValidityMinutes, limits.MinAmount, limits.MaxAmount, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Off("error"); // fails closed
        }
    }

    private async Task<(PaymentGatewayConnection Conn, GatewayCredentials Creds, IPaymentGateway Gateway)> RequireUsableAsync(CancellationToken ct)
    {
        if (!options.Value.Enabled) throw GatewayProblemException.Unavailable("The payment gateway is switched off.");
        if (features is not null && !await features.IsEnabledAsync(CompanyId, CompanyFeatureCatalog.PaymentGateway, ct))
        {
            throw new GatewayProblemException(403, "feature_disabled", "This feature is not enabled for your company.");
        }
        var c = await db.PaymentGatewayConnections.AsNoTracking().SingleOrDefaultAsync(ct);
        if (c is null || c.Status != GatewayConnectionStatus.Enabled || c.Mode != GatewayConnectionMode.Live || c.SettlementAccountId is null
            || !registry.IsImplemented(c.Provider) || !await db.PaymentGatewayCatalogItems.AsNoTracking().AnyAsync(i => i.Provider == c.Provider && i.IsOffered, ct))
        {
            throw GatewayProblemException.Unavailable();
        }
        var creds = GatewaySupport.Credentials(protector, c) ?? throw GatewayProblemException.Unavailable("The gateway keys cannot be read. Ask an administrator to enter them again.");
        return (c, creds, registry.Get(c.Provider));
    }

    private async Task EnsureInrAsync(CancellationToken ct)
    {
        var settings = await db.GetCurrentCompanySettingsAsync(ct);
        if (!string.Equals(settings.BaseCurrencyCode, "INR", StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainValidationException("Status", "Gateway payments need the company's base currency to be INR.");
        }
    }

    // ---------------------------------------------------------------- QR

    public async Task<UpiPaymentAttempt?> CreateQrAsync(Guid salesInvoiceId, CreateGatewayQrInput input, Guid userId, CancellationToken ct = default)
    {
        var (conn, creds, gateway) = await RequireUsableAsync(ct);
        if (!conn.UseForPosUpi) throw new DomainValidationException("Status", "Gateway UPI QR is switched off in the payment gateway settings.");
        var limits = gateway.GetLimits();

        UpiPaymentAttempt attempt;
        string invoiceNo;
        await using (var tx = await StockLocks.BeginAsync(db, ct))
        {
            if (await Idempotency.FindAsync(db, userId, Idempotency.GatewayQr, input.IdempotencyKey, ct) is { } existingId)
            {
                if (!await db.SalesInvoices.AnyAsync(i => i.Id == salesInvoiceId, ct)) return null;
                return await db.UpiPaymentAttempts.SingleOrDefaultAsync(a => a.Id == existingId && a.SalesInvoiceId == salesInvoiceId, ct)
                    ?? throw new DomainValidationException("IdempotencyKey", "This Idempotency-Key was already used for another sale. Use a new key.");
            }

            var invoice = await SalesPaymentLedger.LockInvoiceAsync(db, salesInvoiceId, ct);
            if (invoice is null) return null;
            BranchRules.EnsureCanAccessDocument(db, invoice.BranchId);
            if (invoice.Status == SalesStatus.Cancelled) throw new DomainValidationException("Status", "This sale is cancelled, so no QR can be shown for it.");
            var due = invoice.DueAmount;
            if (due <= 0) throw new DomainValidationException("Status", "This invoice is already fully paid.");
            await EnsureInrAsync(ct);
            if (input.ExpectedDue is { } expectedDue && expectedDue != due)
            {
                throw new DomainValidationException("ExpectedDue", $"The amount due has changed to {due:F2}. Reload the invoice and try again.");
            }
            if (due < limits.MinAmount || due > limits.MaxAmount)
            {
                throw new DomainValidationException("Amount", $"The gateway accepts amounts from {limits.MinAmount:F2} to {limits.MaxAmount:F2}. This sale's due is {due:F2}.");
            }

            // UPI-D8 / PG rule 9: a new QR closes the previous Pending one first (and saves), so the one-Pending index never sees two.
            var now = Now;
            var pending = await db.UpiPaymentAttempts.Where(a => a.SalesInvoiceId == invoice.Id && a.Status == UpiPaymentAttemptStatus.Pending).ToListAsync(ct);
            foreach (var previous in pending) CloseAttempt(previous, now, userId, "NewQr");
            if (pending.Count > 0) await db.SaveChangesAsync(ct);

            attempt = new UpiPaymentAttempt
            {
                Id = Guid.NewGuid(),
                SalesInvoiceId = invoice.Id,
                AccountId = conn.SettlementAccountId!.Value,
                Provider = conn.Provider,
                ConnectionId = conn.Id,
                Status = UpiPaymentAttemptStatus.Pending,
                Amount = due,
                ExpiresAt = now.AddMinutes(conn.QrValidityMinutes),
                NextCheckAt = now + PollInterval,
                CreatedAt = now,
                CreatedByUserId = userId,
            };
            invoiceNo = invoice.InvoiceNo;
            db.UpiPaymentAttempts.Add(attempt);
            Idempotency.Record(db, userId, Idempotency.GatewayQr, input.IdempotencyKey, attempt.Id);
            GatewaySupport.Audit(db, AuditActions.GatewayAttemptCreated, AuditTargets.UpiPaymentAttempt, attempt.Id, userId, null, null,
                new { attempt.SalesInvoiceId, attempt.Amount, attempt.Provider, attempt.ExpiresAt });
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
        }

        // HTTP, outside any transaction.
        GatewayQr qr;
        try
        {
            qr = await gateway.CreateUpiQrAsync(creds, new GatewayQrRequest(attempt.Id.ToString("N"), attempt.Amount, $"Invoice {invoiceNo}", attempt.ExpiresAt + GatewayCloseMargin), ct);
        }
        catch (GatewayException ex)
        {
            // The gateway refused or did not answer: the attempt is cancelled locally (a QR that was created anyway is an orphan; money on it follows PG-D5).
            await using var failTx = await StockLocks.BeginAsync(db, ct);
            GatewaySupport.Detach<UpiPaymentAttempt>(db, attempt.Id);
            var row = await GatewaySupport.LockAttemptAsync(db, attempt.Id, ct);
            if (row is { Status: UpiPaymentAttemptStatus.Pending })
            {
                CloseAttempt(row, Now, null, "GatewayError");
                row.GatewayClosedAt = Now; // nothing to close: no QR id was stored
                row.LastCheckError = GatewaySupport.Sanitize(ex.Message, 500);
                GatewaySupport.Audit(db, AuditActions.GatewayAttemptCancelled, AuditTargets.UpiPaymentAttempt, row.Id, userId, null, null, new { Reason = "GatewayError", Error = ex.Message });
                await db.SaveChangesAsync(ct);
            }
            if (failTx is not null) await failTx.CommitAsync(ct);
            throw new GatewayProblemException(502, GatewayCodes.GatewayError, ex.Message, new Dictionary<string, object?> { ["fallbackAvailable"] = true });
        }

        await using (var tx2 = await StockLocks.BeginAsync(db, ct))
        {
            GatewaySupport.Detach<UpiPaymentAttempt>(db, attempt.Id);
            var row = await GatewaySupport.LockAttemptAsync(db, attempt.Id, ct) ?? throw new InvalidOperationException("The QR attempt disappeared.");
            row.ProviderQrId = qr.ProviderQrId;
            row.QrImageUrl = qr.ImageUrl;
            row.QrPayload = qr.Payload;
            // A concurrent "new QR" may have closed it meanwhile: the id is kept so the job closes this QR at the gateway.
            await db.SaveChangesAsync(ct);
            if (tx2 is not null) await tx2.CommitAsync(ct);
            return row;
        }
    }

    public async Task<bool> CheckAttemptAsync(Guid attemptId, CancellationToken ct = default)
    {
        var a = await db.UpiPaymentAttempts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attemptId, ct);
        if (a is null || a.Provider == PaymentProvider.Manual || a.Status != UpiPaymentAttemptStatus.Pending || a.ConnectionId is not { } connectionId) return false;
        var now = Now;
        var conn = await db.PaymentGatewayConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == connectionId, ct);
        var creds = conn is null ? null : GatewaySupport.Credentials(protector, conn);
        if (conn is null || creds is null)
        {
            await RecordAttemptCheckAsync(attemptId, now, "The gateway keys cannot be read.", ct);
            return false;
        }
        var gateway = registry.Get(conn.Provider);

        if (a.ProviderQrId is null)
        {
            // Creation still in flight, or it died between the two transactions: a QR without an id after a short grace period is an orphan.
            if (now - a.CreatedAt < OrphanAfter) return false;
            return await CancelOrphanAsync(a.Id, ct);
        }

        try
        {
            var expired = now >= a.ExpiresAt;
            if (expired && a.GatewayClosedAt is null)
            {
                // Final check: close at the gateway first (so nothing can be paid any more), then read what was paid.
                await gateway.CloseQrAsync(creds, a.ProviderQrId, ct);
            }
            var state = await gateway.GetQrAsync(creds, a.ProviderQrId, ct);
            var changed = false;
            foreach (var payment in state.Payments.Where(p => p.Status == GatewayPaymentStatus.Captured).OrderBy(p => p.PaidAt))
            {
                var outcome = await ApplyGatewayPaymentAsync(conn.Id, new GatewayPaymentSource(a.Id, null), payment, expired ? GatewayCapturedVia.FinalCheck : GatewayCapturedVia.Poll, ct);
                changed |= outcome.Kind != ApplyOutcomeKind.Duplicate && outcome.Kind != ApplyOutcomeKind.Ignored;
            }
            if (expired) return await ExpireAsync(a.Id, now, ct) || changed;
            await RecordAttemptCheckAsync(attemptId, now, null, ct);
            return changed;
        }
        catch (GatewayException ex)
        {
            await RecordAttemptCheckAsync(attemptId, now, ex.Message, ct);
            // PG-D21: a failing final check is retried for 30 minutes after expiry, then the attempt needs a person.
            if (now >= a.ExpiresAt + NeedsReviewAfterExpiry) return await MarkAttemptNeedsReviewAsync(a.Id, ex.Message, ct);
            return false;
        }
    }

    private async Task RecordAttemptCheckAsync(Guid attemptId, DateTimeOffset now, string? error, CancellationToken ct)
    {
        GatewaySupport.Detach<UpiPaymentAttempt>(db, attemptId);
        var row = await db.UpiPaymentAttempts.SingleOrDefaultAsync(x => x.Id == attemptId, ct);
        if (row is null || row.Status != UpiPaymentAttemptStatus.Pending) return;
        row.LastCheckedAt = now;
        if (error is null)
        {
            row.CheckFailures = 0;
            row.LastCheckError = null;
            row.NextCheckAt = now + PollInterval;
        }
        else
        {
            row.CheckFailures++;
            row.LastCheckError = GatewaySupport.Sanitize(error, 500);
            row.NextCheckAt = now.AddSeconds(CheckFailureRetrySeconds);
        }
        await db.SaveChangesAsync(ct);
    }

    // Pending attempt past its expiry with no payment found: Expired (definite answer). Under the locks, only if it is still Pending.
    private async Task<bool> ExpireAsync(Guid attemptId, DateTimeOffset now, CancellationToken ct)
    {
        await using var tx = await StockLocks.BeginAsync(db, ct);
        GatewaySupport.Detach<UpiPaymentAttempt>(db, attemptId);
        var row = await GatewaySupport.LockAttemptAsync(db, attemptId, ct);
        if (row is not { Status: UpiPaymentAttemptStatus.Pending }) return false;
        CloseAttempt(row, now, null, "Expired", expired: true);
        row.GatewayClosedAt = now;
        row.NextCheckAt = null;
        row.LastCheckedAt = now;
        GatewaySupport.Audit(db, AuditActions.GatewayAttemptExpired, AuditTargets.UpiPaymentAttempt, row.Id, null, "system", null, new { row.SalesInvoiceId, row.Amount });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return true;
    }

    private async Task<bool> CancelOrphanAsync(Guid attemptId, CancellationToken ct)
    {
        await using var tx = await StockLocks.BeginAsync(db, ct);
        GatewaySupport.Detach<UpiPaymentAttempt>(db, attemptId);
        var row = await GatewaySupport.LockAttemptAsync(db, attemptId, ct);
        if (row is not { Status: UpiPaymentAttemptStatus.Pending } || row.ProviderQrId is not null) return false;
        CloseAttempt(row, Now, null, "GatewayError");
        row.GatewayClosedAt = Now;
        GatewaySupport.Audit(db, AuditActions.GatewayAttemptCancelled, AuditTargets.UpiPaymentAttempt, row.Id, null, "system", null, new { Reason = "GatewayError", Detail = "QR was never created" });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return true;
    }

    private async Task<bool> MarkAttemptNeedsReviewAsync(Guid attemptId, string error, CancellationToken ct)
    {
        await using var tx = await StockLocks.BeginAsync(db, ct);
        GatewaySupport.Detach<UpiPaymentAttempt>(db, attemptId);
        var row = await GatewaySupport.LockAttemptAsync(db, attemptId, ct);
        if (row is not { Status: UpiPaymentAttemptStatus.Pending }) return false;
        row.Status = UpiPaymentAttemptStatus.NeedsReview; // ClosedAt stays null; outside the Pending unique index so a new QR is allowed
        row.NextCheckAt = null;
        row.LastCheckError = GatewaySupport.Sanitize(error, 500);
        GatewaySupport.Audit(db, AuditActions.GatewayAttemptNeedsReview, AuditTargets.UpiPaymentAttempt, row.Id, null, "system", null, new { row.SalesInvoiceId, row.Amount });
        var invoiceNo = await db.SalesInvoices.Where(i => i.Id == row.SalesInvoiceId).Select(i => i.InvoiceNo).FirstOrDefaultAsync(ct);
        await GatewayNotifications.StageAsync(db, NotificationTypes.PaymentGatewayReview, row.Id, $"gw-review:attempt:{row.Id}",
            new { kind = "qr", attemptId = row.Id, salesInvoiceId = row.SalesInvoiceId, invoiceNo, amount = row.Amount }, ct);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return true;
    }

    public async Task CloseAtGatewayAsync(Guid attemptId, CancellationToken ct = default)
    {
        var a = await db.UpiPaymentAttempts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attemptId, ct);
        if (a is null || a.Provider == PaymentProvider.Manual || a.ProviderQrId is null || a.GatewayClosedAt is not null || a.ConnectionId is not { } connectionId) return;
        if (a.Status is not (UpiPaymentAttemptStatus.Cancelled or UpiPaymentAttemptStatus.Expired)) return;
        var conn = await db.PaymentGatewayConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == connectionId, ct);
        var creds = conn is null ? null : GatewaySupport.Credentials(protector, conn);
        if (conn is null || creds is null) return;
        try
        {
            await registry.Get(conn.Provider).CloseQrAsync(creds, a.ProviderQrId, ct);
            GatewaySupport.Detach<UpiPaymentAttempt>(db, attemptId);
            var row = await db.UpiPaymentAttempts.SingleAsync(x => x.Id == attemptId, ct);
            row.GatewayClosedAt = Now;
            await db.SaveChangesAsync(ct);
        }
        catch (GatewayException ex)
        {
            GatewaySupport.Detach<UpiPaymentAttempt>(db, attemptId);
            var row = await db.UpiPaymentAttempts.SingleAsync(x => x.Id == attemptId, ct);
            row.CheckFailures++;
            row.LastCheckError = GatewaySupport.Sanitize(ex.Message, 500);
            await db.SaveChangesAsync(ct);
        }
    }

    internal static void CloseAttempt(UpiPaymentAttempt attempt, DateTimeOffset now, Guid? userId, string reason, bool expired = false)
    {
        if (expired || now >= attempt.ExpiresAt)
        {
            attempt.Status = UpiPaymentAttemptStatus.Expired;
            attempt.ClosedByUserId = null;
        }
        else
        {
            attempt.Status = UpiPaymentAttemptStatus.Cancelled;
            attempt.ClosedByUserId = userId;
        }
        attempt.ClosedAt = now;
        attempt.CloseReason = reason;
        attempt.NextCheckAt = null;
    }

    // ---------------------------------------------------------------- the single confirmation path

    public async Task<ApplyOutcome> ApplyGatewayPaymentAsync(
        Guid connectionId, GatewayPaymentSource source, GatewayPaymentInfo payment, GatewayCapturedVia via, CancellationToken ct = default)
    {
        var ignored = new ApplyOutcome(ApplyOutcomeKind.Ignored, null, 0m, 0m);
        if ((source.AttemptId is null) == (source.LinkId is null)) throw new ArgumentException("Exactly one of attempt or link is required.", nameof(source));
        if (payment.Status != GatewayPaymentStatus.Captured || payment.Amount <= 0) return ignored;
        var conn = await db.PaymentGatewayConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == connectionId, ct);
        if (conn is null || conn.Mode == GatewayConnectionMode.Test) return ignored; // PG-D20: test-mode money never reaches the books

        Guid invoiceId;
        if (source.AttemptId is { } attemptId)
        {
            var a = await db.UpiPaymentAttempts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attemptId && x.ConnectionId == connectionId, ct);
            if (a is null) return ignored;
            invoiceId = a.SalesInvoiceId;
        }
        else
        {
            var l = await db.PaymentLinks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == source.LinkId && x.ConnectionId == connectionId, ct);
            if (l is null) return ignored;
            invoiceId = l.SalesInvoiceId;
        }

        await using var tx = await StockLocks.BeginAsync(db, ct);
        GatewaySupport.Detach<SalesInvoice>(db, invoiceId);
        var invoice = await SalesPaymentLedger.LockInvoiceAsync(db, invoiceId, ct);
        if (invoice is null) return ignored;

        UpiPaymentAttempt? attempt = null;
        PaymentLink? link = null;
        if (source.AttemptId is { } aid)
        {
            GatewaySupport.Detach<UpiPaymentAttempt>(db, aid);
            attempt = await GatewaySupport.LockAttemptAsync(db, aid, ct);
        }
        else
        {
            GatewaySupport.Detach<PaymentLink>(db, source.LinkId!.Value);
            link = await GatewaySupport.LockLinkAsync(db, source.LinkId.Value, ct);
        }
        if (attempt is null && link is null) return ignored;
        await GatewaySupport.LockProviderPaymentAsync(db, conn.Provider, payment.ProviderPaymentId, ct);

        var existing = await db.GatewayPayments.AsNoTracking().Where(g => g.Provider == conn.Provider && g.ProviderPaymentId == payment.ProviderPaymentId)
            .Select(g => (Guid?)g.Id).FirstOrDefaultAsync(ct);
        if (existing is not null) return new ApplyOutcome(ApplyOutcomeKind.Duplicate, existing, 0m, 0m);

        var now = Now;
        var createdBy = attempt?.CreatedByUserId ?? link!.CreatedByUserId;
        var method = payment.Method ?? (attempt is not null ? PaymentMethod.Upi : PaymentMethod.BankTransfer);
        var claimRef = PaymentReferences.TryGatewayReference(method, payment.Utr);
        var last4 = method == PaymentMethod.Card && payment.CardLast4 is { Length: 4 } l4 && l4.All(char.IsAsciiDigit) ? l4 : null;
        var network = method == PaymentMethod.Card ? payment.CardNetwork : null;

        var gp = new GatewayPayment
        {
            Id = Guid.NewGuid(),
            ConnectionId = conn.Id,
            SalesInvoiceId = invoice.Id,
            Provider = conn.Provider,
            ProviderPaymentId = payment.ProviderPaymentId,
            UpiPaymentAttemptId = attempt?.Id,
            PaymentLinkId = link?.Id,
            Method = method,
            Amount = payment.Amount,
            Utr = payment.Utr is { Length: > 0 } u ? (u.Length > 50 ? u[..50] : u) : null,
            CardNetwork = network,
            CardLast4 = method == PaymentMethod.Card ? last4 : null,
            PaidAt = payment.PaidAt,
            CapturedVia = via,
            CreatedAt = now,
            CreatedByUserId = createdBy,
        };
        db.GatewayPayments.Add(gp);

        // PG-D19: the same UTR already booked by hand (manual fallback) -> matched, never booked twice.
        decimal matchedCovered = 0m;
        if (claimRef is not null)
        {
            await PaymentReferences.LockAsync(db, method, claimRef, ct);
            var claim = await db.PaymentReferenceClaims.AsNoTracking().FirstOrDefaultAsync(c => c.PaymentMethod == method && c.Reference == claimRef && c.ReleasedAt == null, ct);
            if (claim is null)
            {
                PaymentReferences.ClaimForGateway(db, gp.Id, method, claimRef);
            }
            else if (claim.SalesPaymentId is { } manualId)
            {
                var manualAmount = await db.SalesPayments.Where(p => p.Id == manualId).Select(p => (decimal?)p.Amount).FirstOrDefaultAsync(ct) ?? 0m;
                gp.MatchedSalesPaymentId = manualId;
                matchedCovered = Math.Min(payment.Amount, manualAmount);
            }
        }

        decimal applied = 0m;
        SalesPayment? salesPayment = null;
        if (gp.MatchedSalesPaymentId is null)
        {
            var due = invoice.DueAmount; // 0 for a cancelled sale
            applied = Math.Min(payment.Amount, due);
            if (applied > 0)
            {
                salesPayment = await RecordAppliedAsync(invoice, gp, conn, applied, createdBy, claimRef, null, ct);
            }
        }

        var excess = payment.Amount - applied - matchedCovered;
        gp.AppliedAmount = applied;
        gp.ReviewStatus = excess > 0 ? GatewayReviewStatus.Open : gp.MatchedSalesPaymentId is not null ? GatewayReviewStatus.Resolved : GatewayReviewStatus.None;

        // The attempt / link that carried the payment.
        if (attempt is not null)
        {
            if (attempt.Status is UpiPaymentAttemptStatus.Pending or UpiPaymentAttemptStatus.NeedsReview && salesPayment is not null)
            {
                attempt.Status = UpiPaymentAttemptStatus.Confirmed;
                attempt.ConfirmedSalesPaymentId = salesPayment.Id;
                attempt.ConfirmedAt = now;
                attempt.ConfirmedByUserId = null;
                attempt.NextCheckAt = null;
                attempt.GatewayClosedAt ??= now; // a single-use QR closes itself once paid
            }
            else if (attempt.Status == UpiPaymentAttemptStatus.Pending)
            {
                // Paid, but nothing was booked on it (invoice already settled, or matched to a manual payment): the QR is consumed.
                CloseAttempt(attempt, now, null, gp.MatchedSalesPaymentId is not null ? "Matched" : "PaidExcess");
                attempt.GatewayClosedAt ??= now;
            }
        }
        else if (link is { Status: PaymentLinkStatus.Creating or PaymentLinkStatus.Active })
        {
            link.Status = PaymentLinkStatus.Paid;
            link.PaidGatewayPaymentId = gp.Id;
            link.NextCheckAt = null;
            link.GatewayClosedAt ??= now;
        }

        if (attempt is not null && salesPayment is not null)
        {
            GatewaySupport.Audit(db, AuditActions.GatewayAttemptConfirmed, AuditTargets.UpiPaymentAttempt, attempt.Id, null, ActorLabel(via),
                null, new { gatewayPaymentId = gp.Id, gp.Amount, applied, via });
        }
        else if (link is not null && salesPayment is not null)
        {
            GatewaySupport.Audit(db, AuditActions.GatewayLinkPaid, AuditTargets.PaymentLink, link.Id, null, ActorLabel(via), null, new { gatewayPaymentId = gp.Id, gp.Amount, applied, via });
        }
        if (gp.MatchedSalesPaymentId is { } matchedId)
        {
            GatewaySupport.Audit(db, AuditActions.GatewayPaymentMatched, AuditTargets.GatewayPayment, gp.Id, null, ActorLabel(via), null, new { matchedSalesPaymentId = matchedId, matchedCovered, excess });
        }
        if (excess > 0)
        {
            GatewaySupport.Audit(db, AuditActions.GatewayExcessCreated, AuditTargets.GatewayPayment, gp.Id, null, ActorLabel(via), null,
                new { salesInvoiceId = invoice.Id, gp.Amount, applied, excess, matched = gp.MatchedSalesPaymentId is not null });
            await GatewayNotifications.StageAsync(db, NotificationTypes.PaymentGatewayExcess, gp.Id, $"gw-excess:{gp.Id}",
                new { gatewayPaymentId = gp.Id, salesInvoiceId = invoice.Id, invoiceNo = invoice.InvoiceNo, excess }, ct);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUnique(ex, "IX_GatewayPayments_Provider_ProviderPaymentId") || IsUnique(ex, PaymentReferences.ClaimUniqueIndex))
        {
            // A concurrent path won the database-level uniqueness (the backstop of the advisory lock): same outcome as a duplicate.
            if (tx is not null) await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var winner = await db.GatewayPayments.AsNoTracking().Where(g => g.Provider == conn.Provider && g.ProviderPaymentId == payment.ProviderPaymentId)
                .Select(g => (Guid?)g.Id).FirstOrDefaultAsync(ct);
            return new ApplyOutcome(ApplyOutcomeKind.Duplicate, winner, 0m, 0m);
        }
        if (tx is not null) await tx.CommitAsync(ct);

        var kind = gp.MatchedSalesPaymentId is not null ? ApplyOutcomeKind.Matched : applied > 0 ? ApplyOutcomeKind.Applied : ApplyOutcomeKind.Excess;
        return new ApplyOutcome(kind, gp.Id, applied, excess);
    }

    // Books `amount` of a gateway payment on the invoice: payment entry on the settlement account at the gross amount (PG-D8), linked to the gateway payment.
    private async Task<SalesPayment> RecordAppliedAsync(
        SalesInvoice invoice, GatewayPayment gp, PaymentGatewayConnection conn, decimal amount, Guid userId, string? claimRef, string? reason, CancellationToken ct)
    {
        var extras = new PaymentExtras(claimRef, conn.Provider, CardLast4: gp.CardLast4, CardNetwork: gp.CardNetwork,
            GatewayPaymentId: gp.Id, SourceReference: GatewaySupport.Sanitize(gp.Utr ?? gp.ProviderPaymentId, 100));
        var entry = await SalesPaymentLedger.RecordEntryAsync(db, invoice, PaymentEntryKind.Payment, amount, gp.Method,
            await businessDates.TodayAsync(invoice.BranchId, ct), userId, conn.SettlementAccountId, reason, null, null, extras, ct);
        return entry; // FinancialTransactions.SourceReference = UTR if present, else the provider payment id (PG-D18)
    }

    // ---------------------------------------------------------------- apply excess (PG-D14, PG-D31)

    public async Task<SalesInvoice?> ApplyExcessAsync(Guid gatewayPaymentId, ApplyExcessInput input, Guid userId, CancellationToken ct = default)
    {
        PaymentReferences.EnsureAmountDecimals(input.Amount, "Amount");
        if (input.Amount <= 0) throw new DomainValidationException("Amount", "The amount must be greater than zero.");

        await using var tx = await StockLocks.BeginAsync(db, ct);
        if (await Idempotency.FindAsync(db, userId, Idempotency.GatewayExcessApply, input.IdempotencyKey, ct) is { } replayed)
        {
            if (replayed != gatewayPaymentId) throw new DomainValidationException("IdempotencyKey", "This Idempotency-Key was already used for another payment. Use a new key.");
            return await db.SalesInvoices.SingleOrDefaultAsync(i => i.Id == input.SalesInvoiceId, ct);
        }

        var peek = await db.GatewayPayments.AsNoTracking().SingleOrDefaultAsync(g => g.Id == gatewayPaymentId, ct);
        if (peek is null) return null;

        // Lock order: invoices by id, then the gateway payment row.
        var ids = new[] { peek.SalesInvoiceId, input.SalesInvoiceId }.Distinct().Order().ToList();
        SalesInvoice? target = null;
        SalesInvoice? source = null;
        foreach (var id in ids)
        {
            GatewaySupport.Detach<SalesInvoice>(db, id);
            var locked = await SalesPaymentLedger.LockInvoiceAsync(db, id, ct);
            if (id == input.SalesInvoiceId) target = locked;
            if (id == peek.SalesInvoiceId) source = locked;
        }
        if (target is null) throw new DomainValidationException("SalesInvoiceId", "Select an invoice of this company.");
        if (source is null) return null;
        BranchRules.EnsureCanAccessDocument(db, target.BranchId);

        GatewaySupport.Detach<GatewayPayment>(db, gatewayPaymentId);
        var gp = await GatewaySupport.LockGatewayPaymentAsync(db, gatewayPaymentId, ct) ?? throw new InvalidOperationException("The gateway payment disappeared.");
        var conn = await db.PaymentGatewayConnections.AsNoTracking().SingleAsync(c => c.Id == gp.ConnectionId, ct);

        if (target.Status == SalesStatus.Cancelled) throw new DomainValidationException("SalesInvoiceId", "This sale is cancelled and cannot receive payments.");
        var customer = await db.Customers.AsNoTracking().Where(c => c.Id == source.CustomerId).Select(c => new { c.IsWalkIn }).SingleAsync(ct);
        if (customer.IsWalkIn) throw new DomainValidationException("SalesInvoiceId", "A walk-in customer's payment can only be applied to its own invoice.");
        if (target.CustomerId != source.CustomerId) throw new DomainValidationException("SalesInvoiceId", "The invoice must belong to the same customer.");
        var due = target.DueAmount;
        if (due <= 0) throw new DomainValidationException("SalesInvoiceId", "This invoice has nothing due.");

        var excess = GatewaySupport.Excess(gp, await GatewaySupport.MatchedCoveredAsync(db, gp, ct));
        if (input.Amount > excess) throw new DomainValidationException("Amount", $"Only {excess:F2} of this payment is waiting for a decision.");
        if (input.Amount > due) throw new DomainValidationException("Amount", $"The amount cannot exceed the outstanding due of {due:F2}.");

        var reason = string.IsNullOrWhiteSpace(input.Reason) ? "Gateway excess applied" : input.Reason.Trim();
        var claimRef = PaymentReferences.TryGatewayReference(gp.Method, gp.Utr);
        // The unique claim is held by the gateway payment already; the booked row only carries the reference text.
        await RecordAppliedAsync(target, gp, conn, input.Amount, userId, claimRef, reason, ct);
        gp.AppliedAmount += input.Amount;
        var remaining = GatewaySupport.Excess(gp, await GatewaySupport.MatchedCoveredAsync(db, gp, ct));
        gp.ReviewStatus = remaining > 0 ? GatewayReviewStatus.Open : GatewayReviewStatus.Resolved;
        Idempotency.Record(db, userId, Idempotency.GatewayExcessApply, input.IdempotencyKey, gp.Id);
        GatewaySupport.Audit(db, AuditActions.GatewayExcessResolved, AuditTargets.GatewayPayment, gp.Id, userId, null, new { excess },
            new { decision = "apply", salesInvoiceId = target.Id, amount = input.Amount, remaining, reason });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return target;
    }

    // ---------------------------------------------------------------- helpers

    private static string ActorLabel(GatewayCapturedVia via) => via == GatewayCapturedVia.Webhook ? "webhook" : "system";

    internal static bool IsUnique(DbUpdateException ex, string constraint) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg && pg.ConstraintName == constraint;
}
