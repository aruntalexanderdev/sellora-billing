using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Payments;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// UPI QR payment attempts (docs/features/upi-qr-payments.md). Lock order: invoice row, attempt row, UTR advisory lock. The payment itself
/// is recorded through <see cref="SalesPaymentLedger"/>, the same path as every other sales payment.
/// </summary>
public class UpiPaymentService(SelloraDbContext db, TimeProvider? clock = null, IBusinessClock? businessClock = null, IPaymentGatewayService? gateway = null) : IUpiPaymentService
{
    private readonly IBusinessClock businessDates = businessClock ?? new BusinessClock(db, clock);
    /// <summary>UPI-D7: a shown QR is valid for a fixed 15 minutes.</summary>
    public static readonly TimeSpan Validity = TimeSpan.FromMinutes(15);

    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    public async Task<UpiPaymentAttempt?> CreateAttemptAsync(Guid salesInvoiceId, CreateUpiAttemptInput input, Guid userId, CancellationToken ct = default)
    {
        await using var tx = await StockLocks.BeginAsync(db, ct);
        if (await Idempotency.FindAsync(db, userId, Idempotency.UpiAttempt, input.IdempotencyKey, ct) is { } existingId)
        {
            // A replay is answered only while the sale is still visible to the caller's branches (otherwise 404, like a first call).
            if (!await db.SalesInvoices.AnyAsync(i => i.Id == salesInvoiceId, ct)) return null;
            return await db.UpiPaymentAttempts.SingleOrDefaultAsync(a => a.Id == existingId && a.SalesInvoiceId == salesInvoiceId, ct)
                ?? throw new DomainValidationException("IdempotencyKey", "This Idempotency-Key was already used for another sale. Use a new key.");
        }

        var invoice = await SalesPaymentLedger.LockInvoiceAsync(db, salesInvoiceId, ct);
        if (invoice is null) return null;
        BranchRules.EnsureCanAccessDocument(db, invoice.BranchId);

        if (invoice.Status == SalesStatus.Cancelled)
        {
            throw new DomainValidationException("Status", "This sale is cancelled, so no QR can be shown for it.");
        }
        var due = invoice.DueAmount;
        if (due <= 0)
        {
            throw new DomainValidationException("Status", "This invoice is already fully paid.");
        }
        // UPI-D18: UPI only moves rupees.
        var baseCurrency = await db.GetCurrentCompanySettingsAsync(ct);
        if (!string.Equals(baseCurrency.BaseCurrencyCode, "INR", StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainValidationException("Status", "UPI QR payments need the company's base currency to be INR.");
        }

        var account = await FinancialAccountRules.LoadUpiAccountAsync(db, input.AccountId, invoice.BranchId, requireVpa: true, ct);

        if (input.Amount <= 0)
        {
            throw new DomainValidationException("Amount", "The QR amount must be greater than zero.");
        }
        PaymentReferences.EnsureAmountDecimals(input.Amount, "Amount");
        if (input.ExpectedDue is { } expectedDue && expectedDue != due)
        {
            throw new DomainValidationException("ExpectedDue", $"The amount due has changed to {due:F2}. Reload the invoice and try again.");
        }
        if (input.Amount > due)
        {
            throw new DomainValidationException("Amount", $"The QR amount cannot exceed the outstanding due of {due:F2}.");
        }

        // UPI-D8: a new QR first closes the previous Pending one and saves, so the one-Pending-per-invoice index never sees two.
        var now = Now;
        var pending = await db.UpiPaymentAttempts.Where(a => a.SalesInvoiceId == invoice.Id && a.Status == UpiPaymentAttemptStatus.Pending).ToListAsync(ct);
        foreach (var previous in pending)
        {
            if (previous.Provider != PaymentProvider.Manual)
            {
                // PG-D10: the cashier fell back from the gateway QR to the shop QR (manual UTR). The gateway QR is closed at the gateway afterwards.
                CloseGateway(previous, now, userId, "FallbackToManual");
                GatewaySupport.Audit(db, AuditActions.GatewayFallbackUsed, AuditTargets.UpiPaymentAttempt, previous.Id, userId, null, null, new { previous.SalesInvoiceId, previous.Amount });
            }
            else
            {
                Close(previous, now, userId);
            }
        }
        var closedGateway = pending.Where(p => p.Provider != PaymentProvider.Manual).Select(p => p.Id).ToList();
        if (pending.Count > 0) await db.SaveChangesAsync(ct);

        var attempt = new UpiPaymentAttempt
        {
            Id = Guid.NewGuid(),
            SalesInvoiceId = invoice.Id,
            AccountId = account.Id,
            Provider = PaymentProvider.Manual,
            Status = UpiPaymentAttemptStatus.Pending,
            Amount = input.Amount,
            PayeeVpa = account.UpiVpa!,
            PayeeName = account.UpiPayeeName!,
            ExpiresAt = now + Validity,
            CreatedAt = now,
            CreatedByUserId = userId,
        };
        db.UpiPaymentAttempts.Add(attempt);
        Idempotency.Record(db, userId, Idempotency.UpiAttempt, input.IdempotencyKey, attempt.Id);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        await CloseAtGatewayBestEffortAsync(closedGateway, ct);
        return attempt;
    }

    public async Task<SalesInvoice?> ConfirmAttemptAsync(Guid salesInvoiceId, Guid attemptId, ConfirmUpiAttemptInput input, Guid userId, CancellationToken ct = default)
    {
        var utr = PaymentReferences.NormalizeUtr(input.Utr);

        // transaction + idempotency -> invoice lock -> branch access -> attempt row lock, status and lazy expiry
        await using var tx = await StockLocks.BeginAsync(db, ct);
        if (await Idempotency.FindAsync(db, userId, Idempotency.UpiAttemptConfirm, input.IdempotencyKey, ct) is { } replayedAttemptId)
        {
            if (replayedAttemptId != attemptId)
            {
                throw new DomainValidationException("IdempotencyKey", "This Idempotency-Key was already used to confirm a different QR. Use a new key.");
            }
            // Not visible any more (branch access lost) -> null -> 404, like a first call.
            return await db.SalesInvoices.SingleOrDefaultAsync(i => i.Id == salesInvoiceId, ct);
        }

        var invoice = await SalesPaymentLedger.LockInvoiceAsync(db, salesInvoiceId, ct);
        if (invoice is null) return null;
        BranchRules.EnsureCanAccessDocument(db, invoice.BranchId);

        var attempt = await LockAttemptAsync(invoice.Id, attemptId, ct);
        if (attempt is null) return null;
        if (attempt.Provider != PaymentProvider.Manual)
        {
            // Payment gateway: a gateway QR is confirmed only by the gateway (webhook, status check). A typed UTR must never book it.
            throw new GatewayProblemException(409, GatewayCodes.GatewayAttempt, "This QR is confirmed automatically by the payment gateway. Wait for it, or show the shop QR instead.");
        }
        await EnsurePendingAsync(attempt, userId, tx, ct);

        // invoice status and amount <= current due
        if (invoice.Status == SalesStatus.Cancelled)
        {
            throw new DomainValidationException("Status", "This sale is cancelled and cannot receive payments.");
        }
        var due = invoice.DueAmount;
        if (due <= 0)
        {
            throw new DomainValidationException("Status", "This invoice is already fully paid.");
        }
        if (attempt.Amount > due)
        {
            throw new DomainValidationException("Amount", $"The QR amount is more than the outstanding due of {due:F2}. Cancel this QR and show a new one.");
        }

        // account scope re-check (the VPA need not still be set: the attempt carries its snapshot)
        await FinancialAccountRules.LoadUpiAccountAsync(db, attempt.AccountId, invoice.BranchId, requireVpa: false, ct);

        // record the payment (reference, provider, snapshot), claim the UTR (advisory lock inside), mark the attempt Confirmed
        var payment = await SalesPaymentLedger.RecordEntryAsync(db, invoice, PaymentEntryKind.Payment, attempt.Amount, PaymentMethod.Upi,
            await businessDates.TodayAsync(invoice.BranchId, ct), userId, attempt.AccountId, null, null, null,
            new PaymentExtras(utr, PaymentProvider.Manual, attempt.PayeeVpa, attempt.PayeeName), ct);
        await PaymentReferences.ClaimAsync(db, payment, PaymentMethod.Upi, utr, ct);

        var now = Now;
        attempt.Status = UpiPaymentAttemptStatus.Confirmed;
        attempt.ConfirmedSalesPaymentId = payment.Id;
        attempt.ConfirmedAt = now;
        attempt.ConfirmedByUserId = userId;
        Idempotency.Record(db, userId, Idempotency.UpiAttemptConfirm, input.IdempotencyKey, attempt.Id);

        await PaymentReferences.SaveAsync(db, ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return invoice;
    }

    public async Task<UpiPaymentAttempt?> CancelAttemptAsync(Guid salesInvoiceId, Guid attemptId, Guid userId, CancellationToken ct = default)
    {
        await using var tx = await StockLocks.BeginAsync(db, ct);
        var invoice = await SalesPaymentLedger.LockInvoiceAsync(db, salesInvoiceId, ct);
        if (invoice is null) return null;
        BranchRules.EnsureCanAccessDocument(db, invoice.BranchId);

        var attempt = await LockAttemptAsync(invoice.Id, attemptId, ct);
        if (attempt is null) return null;
        var isGateway = attempt.Provider != PaymentProvider.Manual;
        if (isGateway)
        {
            // PG-D4: no lazy expiry for a gateway QR (the job makes the final check); a cashier's cancel always cancels, then the QR is closed at the gateway.
            if (attempt.Status != UpiPaymentAttemptStatus.Pending) throw new UpiAttemptConflictException($"This QR is already {attempt.Status.ToString().ToLowerInvariant()}.");
            CloseGateway(attempt, Now, userId, "Cashier");
            GatewaySupport.Audit(db, AuditActions.GatewayAttemptCancelled, AuditTargets.UpiPaymentAttempt, attempt.Id, userId, null, null, new { Reason = "Cashier" });
        }
        else
        {
            await EnsurePendingAsync(attempt, userId, tx, ct);
            Close(attempt, Now, userId);
        }
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        if (isGateway) await CloseAtGatewayBestEffortAsync([attempt.Id], ct);
        return attempt;
    }

    // Row lock on the attempt, so two cashiers confirming (or one confirming while another cancels) are serialised (AC19).
    private async Task<UpiPaymentAttempt?> LockAttemptAsync(Guid salesInvoiceId, Guid attemptId, CancellationToken ct) =>
        db.Database.IsRelational()
            ? await db.UpiPaymentAttempts
                .FromSqlInterpolated($"SELECT * FROM \"UpiPaymentAttempts\" WHERE \"CompanyId\" = {db.CompanyContext.RequireCompanyId()} AND \"Id\" = {attemptId} AND \"SalesInvoiceId\" = {salesInvoiceId} FOR UPDATE")
                .SingleOrDefaultAsync(ct)
            : await db.UpiPaymentAttempts.SingleOrDefaultAsync(a => a.Id == attemptId && a.SalesInvoiceId == salesInvoiceId, ct);

    // Not Pending -> 409. Past its expiry -> the Expired status is persisted (committed) first, then 409 (UPI-D9: expiry is only written here).
    private async Task EnsurePendingAsync(UpiPaymentAttempt attempt, Guid userId, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? tx, CancellationToken ct)
    {
        if (attempt.Status != UpiPaymentAttemptStatus.Pending)
        {
            throw new UpiAttemptConflictException($"This QR is already {attempt.Status.ToString().ToLowerInvariant()}.");
        }
        if (Now >= attempt.ExpiresAt)
        {
            Close(attempt, Now, null, expired: true);
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
            throw new UpiAttemptConflictException("This QR has expired. Show a new QR.");
        }
    }

    private static void CloseGateway(UpiPaymentAttempt attempt, DateTimeOffset now, Guid userId, string reason)
    {
        attempt.Status = UpiPaymentAttemptStatus.Cancelled;
        attempt.ClosedAt = now;
        attempt.ClosedByUserId = userId;
        attempt.CloseReason = reason;
        attempt.NextCheckAt = null;
    }

    // Closing at the gateway is best effort after the commit: a failure leaves GatewayClosedAt empty and the job retries.
    private async Task CloseAtGatewayBestEffortAsync(IReadOnlyList<Guid> attemptIds, CancellationToken ct)
    {
        if (gateway is null) return;
        foreach (var id in attemptIds)
        {
            try { await gateway.CloseAtGatewayAsync(id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { /* the job retries */ }
        }
    }

    // Pending -> Expired (past its expiry, nobody acted) or Cancelled (a cashier did).
    private static void Close(UpiPaymentAttempt attempt, DateTimeOffset now, Guid? userId, bool expired = false)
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
    }
}
