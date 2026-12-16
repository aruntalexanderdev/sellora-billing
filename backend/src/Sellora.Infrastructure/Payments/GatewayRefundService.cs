using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Infrastructure.Payments;

/// <summary>
/// Refunds of gateway payments (rule 17, PG-D6, PG-D17, PG-D33, PG-D34): tx1 reserves the amount against the payment's caps and inserts a Requested refund,
/// the HTTP call runs outside any transaction, tx2 books the local Refund / Reversal entry only once the gateway accepted it. A rejection releases the
/// reservation and leaves the books unchanged; a timeout leaves the refund Requested for the job to reconcile (no automatic POST retry).
/// A refund that fails after acceptance is NeedsReview: the local entry stays, retry reuses it or the admin records "refunded outside Sellora".
/// </summary>
public sealed class GatewayRefundService(
    SelloraDbContext db, PaymentGatewayRegistry registry, IGatewaySecretProtector protector, TimeProvider? clock = null) : IGatewayRefundService
{
    private static readonly TimeSpan ReconcileInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan GiveUpUnansweredAfter = TimeSpan.FromMinutes(15);

    private readonly BusinessClock businessDates = new(db, clock);
    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    // ---------------------------------------------------------------- request

    public async Task<GatewayRefund?> RequestAsync(Guid salesInvoiceId, RequestGatewayRefundInput input, Guid userId, CancellationToken ct = default)
    {
        PaymentReferences.EnsureAmountDecimals(input.Amount, "Amount");
        if (input.Amount <= 0) throw new DomainValidationException("Amount", "The refund amount must be greater than zero.");
        if (!Enum.IsDefined(input.Purpose)) throw new DomainValidationException("Purpose", "Select a valid refund purpose.");
        var reason = input.Reason?.Trim();
        if (string.IsNullOrEmpty(reason)) throw new DomainValidationException("Reason", "A reason is required.");
        if (reason.Length > 500) throw new DomainValidationException("Reason", "The reason must be at most 500 characters.");

        GatewayRefund refund;
        PaymentGatewayConnection conn;
        string providerPaymentId;
        await using (var tx = await StockLocks.BeginAsync(db, ct))
        {
            if (await Idempotency.FindAsync(db, userId, Idempotency.GatewayRefund, input.IdempotencyKey, ct) is { } existingId)
            {
                if (!await db.SalesInvoices.AnyAsync(i => i.Id == salesInvoiceId, ct)) return null;
                return await db.GatewayRefunds.SingleOrDefaultAsync(r => r.Id == existingId && r.SalesInvoiceId == salesInvoiceId, ct)
                    ?? throw new DomainValidationException("IdempotencyKey", "This Idempotency-Key was already used for another sale. Use a new key.");
            }

            GatewaySupport.Detach<SalesInvoice>(db, salesInvoiceId);
            var invoice = await SalesPaymentLedger.LockInvoiceAsync(db, salesInvoiceId, ct);
            if (invoice is null) return null;
            BranchRules.EnsureCanAccessDocument(db, invoice.BranchId);
            GatewaySupport.Detach<GatewayPayment>(db, input.GatewayPaymentId);
            var gp = await GatewaySupport.LockGatewayPaymentAsync(db, input.GatewayPaymentId, ct);
            if (gp is null || gp.SalesInvoiceId != invoice.Id) throw new DomainValidationException("GatewayPaymentId", "Select a gateway payment of this sale.");
            conn = await LoadConnectionAsync(gp.ConnectionId, ct);

            await ValidateAndReserveAsync(invoice, gp, input.Purpose, input.Amount, input.SalesReturnId, input.ExpectedRefundable, ct);

            var now = Now;
            refund = new GatewayRefund
            {
                Id = Guid.NewGuid(),
                GatewayPaymentId = gp.Id,
                SalesInvoiceId = invoice.Id,
                ConnectionId = conn.Id,
                Purpose = input.Purpose,
                Amount = input.Amount,
                Status = GatewayRefundStatus.Requested,
                SalesReturnId = input.Purpose == GatewayRefundPurpose.ReturnRefund ? input.SalesReturnId : null,
                Reason = reason,
                RequestedAt = now,
                NextCheckAt = now + ReconcileInterval,
                CreatedAt = now,
                CreatedByUserId = userId,
            };
            providerPaymentId = gp.ProviderPaymentId;
            db.GatewayRefunds.Add(refund);
            Idempotency.Record(db, userId, Idempotency.GatewayRefund, input.IdempotencyKey, refund.Id);
            GatewaySupport.Audit(db, AuditActions.GatewayRefundRequested, AuditTargets.GatewayRefund, refund.Id, userId, null, null,
                new { refund.GatewayPaymentId, refund.SalesInvoiceId, refund.Amount, refund.Purpose });
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
        }

        return await SendAsync(refund.Id, conn, providerPaymentId, userId, ct);
    }

    public async Task<GatewayRefund?> RetryAsync(Guid salesInvoiceId, Guid refundId, Guid userId, CancellationToken ct = default)
    {
        PaymentGatewayConnection conn;
        string providerPaymentId;
        await using (var tx = await StockLocks.BeginAsync(db, ct))
        {
            GatewaySupport.Detach<SalesInvoice>(db, salesInvoiceId);
            var invoice = await SalesPaymentLedger.LockInvoiceAsync(db, salesInvoiceId, ct);
            if (invoice is null) return null;
            BranchRules.EnsureCanAccessDocument(db, invoice.BranchId);
            GatewaySupport.Detach<GatewayRefund>(db, refundId);
            var refund = await GatewaySupport.LockRefundAsync(db, refundId, ct);
            if (refund is null || refund.SalesInvoiceId != invoice.Id) return null;
            if (refund.Status is not (GatewayRefundStatus.Failed or GatewayRefundStatus.NeedsReview))
            {
                throw new GatewayProblemException(409, "refund_not_failed", "Only a failed refund can be retried.");
            }
            GatewaySupport.Detach<GatewayPayment>(db, refund.GatewayPaymentId);
            var gp = await GatewaySupport.LockGatewayPaymentAsync(db, refund.GatewayPaymentId, ct) ?? throw new InvalidOperationException("The gateway payment disappeared.");
            conn = await LoadConnectionAsync(gp.ConnectionId, ct);
            if (refund.Status == GatewayRefundStatus.Failed)
            {
                // The reservation was released when it failed: take it again against the current caps.
                await ValidateAndReserveAsync(invoice, gp, refund.Purpose, refund.Amount, refund.SalesReturnId, null, ct);
            }
            refund.Status = GatewayRefundStatus.Requested;
            refund.FailureCode = null;
            refund.FailureMessage = null;
            refund.NextCheckAt = Now + ReconcileInterval;
            providerPaymentId = gp.ProviderPaymentId;
            GatewaySupport.Audit(db, AuditActions.GatewayRefundRequested, AuditTargets.GatewayRefund, refund.Id, userId, null, null, new { refund.Amount, refund.Purpose, retry = true });
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
        }

        // Look first: an earlier attempt may have been accepted although its answer was lost.
        var creds = GatewaySupport.Credentials(protector, conn) ?? throw GatewayProblemException.Unavailable("The gateway keys cannot be read. Ask an administrator to enter them again.");
        try
        {
            var existing = (await registry.Get(conn.Provider).ListRefundsAsync(creds, providerPaymentId, ct)).FirstOrDefault(r => r.Receipt == refundId.ToString("N"));
            if (existing is not null && existing.State != GatewayRefundState.Failed)
            {
                await ApplyProviderStateAsync(refundId, existing, ct);
                return await db.GatewayRefunds.AsNoTracking().SingleAsync(r => r.Id == refundId, ct);
            }
        }
        catch (GatewayException)
        {
            // The listing is a courtesy; the call below reports the real problem.
        }
        return await SendAsync(refundId, conn, providerPaymentId, userId, ct);
    }

    public async Task<SalesInvoice?> RecordManualAsync(Guid salesInvoiceId, Guid refundId, RecordManualRefundInput input, Guid userId, CancellationToken ct = default)
    {
        var note = input.Note?.Trim();
        if (string.IsNullOrEmpty(note)) throw new DomainValidationException("Note", "Explain how the refund was made outside Sellora.");
        if (note.Length > 500) throw new DomainValidationException("Note", "The note must be at most 500 characters.");

        await using var tx = await StockLocks.BeginAsync(db, ct);
        GatewaySupport.Detach<SalesInvoice>(db, salesInvoiceId);
        var invoice = await SalesPaymentLedger.LockInvoiceAsync(db, salesInvoiceId, ct);
        if (invoice is null) return null;
        BranchRules.EnsureCanAccessDocument(db, invoice.BranchId);
        GatewaySupport.Detach<GatewayRefund>(db, refundId);
        var refund = await GatewaySupport.LockRefundAsync(db, refundId, ct);
        if (refund is null || refund.SalesInvoiceId != invoice.Id) return null;
        if (refund.Status is not (GatewayRefundStatus.Failed or GatewayRefundStatus.NeedsReview))
        {
            throw new GatewayProblemException(409, "refund_not_failed", "Only a failed refund can be recorded as refunded outside Sellora.");
        }
        GatewaySupport.Detach<GatewayPayment>(db, refund.GatewayPaymentId);
        var gp = await GatewaySupport.LockGatewayPaymentAsync(db, refund.GatewayPaymentId, ct) ?? throw new InvalidOperationException("The gateway payment disappeared.");

        if (refund.Purpose != GatewayRefundPurpose.Excess) await FinancialAccountRules.EnsureRefundAccountAsync(db, input.PaymentMethod, input.AccountId, invoice.BranchId, ct);
        if (refund.Status == GatewayRefundStatus.Failed) await ValidateAndReserveAsync(invoice, gp, refund.Purpose, refund.Amount, refund.SalesReturnId, null, ct);

        if (refund.RefundSalesPaymentId is null && refund.Purpose != GatewayRefundPurpose.Excess)
        {
            var entry = await BookLocalEntryAsync(invoice, gp, refund, input.PaymentMethod, input.AccountId, null, null, ct);
            refund.RefundSalesPaymentId = entry.Id;
            await FinancialAccountRules.EnsurePendingDebitsWithinLimitsAsync(db, "AccountId", ct);
        }
        refund.Status = GatewayRefundStatus.RecordedManually;
        refund.ManualNote = note;
        refund.ProcessedAt = Now;
        refund.NextCheckAt = null;
        GatewaySupport.Audit(db, AuditActions.GatewayRefundRecordedManually, AuditTargets.GatewayRefund, refund.Id, userId, null, null, new { refund.Amount, refund.Purpose, note });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return invoice;
    }

    // ---------------------------------------------------------------- reservation / caps (PG-D17)

    // Runs under the invoice and gateway-payment locks. Throws 400 on a cap; otherwise reserves the amount on the payment.
    private async Task ValidateAndReserveAsync(
        SalesInvoice invoice, GatewayPayment gp, GatewayRefundPurpose purpose, decimal amount, Guid? salesReturnId, decimal? expectedRefundable, CancellationToken ct)
    {
        var refundable = GatewaySupport.Refundable(gp);
        if (refundable <= 0) throw new DomainValidationException("Amount", "This payment has already been refunded in full.");
        if (amount > refundable) throw new DomainValidationException("Amount", $"A refund cannot exceed the remaining refundable amount of {refundable:F2} of this payment.");

        if (purpose == GatewayRefundPurpose.Excess)
        {
            var excess = GatewaySupport.Excess(gp, await GatewaySupport.MatchedCoveredAsync(db, gp, ct));
            if (excess <= 0) throw new DomainValidationException("Amount", "This payment has no excess waiting for a decision.");
            if (amount > excess) throw new DomainValidationException("Amount", $"Only {excess:F2} of this payment is excess.");
            gp.ExcessRefundedAmount += amount;
        }
        else
        {
            var appliedRefundable = gp.AppliedAmount - (gp.RefundedAmount - gp.ExcessRefundedAmount);
            if (appliedRefundable <= 0) throw new DomainValidationException("Amount", "Nothing booked on this sale is left to refund through this payment.");
            if (amount > appliedRefundable) throw new DomainValidationException("Amount", $"Only {appliedRefundable:F2} booked through this payment can still be refunded.");
            // A reversal undoes the payment (the invoice becomes due again), so the invoice's own refundable amount (overpaid or returned) does not apply to it.
            var invoiceRefundable = invoice.RefundableAmount;
            if (purpose != GatewayRefundPurpose.PaymentReversal)
            {
                if (expectedRefundable is { } expected && expected != invoiceRefundable)
                {
                    throw new DomainValidationException("ExpectedRefundable", $"The refundable amount has changed to {invoiceRefundable:F2}. Reload the invoice and try again.");
                }
                if (invoiceRefundable <= 0) throw new DomainValidationException("Amount", "There is nothing to refund on this invoice.");
                if (amount > invoiceRefundable) throw new DomainValidationException("Amount", $"Refund cannot exceed the refundable amount of {invoiceRefundable:F2}.");
            }

            if (purpose == GatewayRefundPurpose.ReturnRefund)
            {
                if (salesReturnId is not { } returnId || !await db.SalesReturns.AnyAsync(r => r.Id == returnId && r.SalesInvoiceId == invoice.Id, ct))
                {
                    throw new DomainValidationException("SalesReturnId", "Select a return that belongs to this sale.");
                }
            }
            if (purpose == GatewayRefundPurpose.PaymentReversal)
            {
                var payment = await FindReversiblePaymentAsync(gp, ct);
                if (payment is null) throw new DomainValidationException("GatewayPaymentId", "This payment has no booked entry left to reverse.");
                if (gp.RefundedAmount - gp.ExcessRefundedAmount > 0 || amount != payment.Amount)
                {
                    throw new DomainValidationException("Amount", $"A reversal refunds the whole booked payment of {payment.Amount:F2}. Use a refund for part of it.");
                }
                if (invoice.PaidAmount < payment.Amount) throw new DomainValidationException("Amount", "This payment can't be reversed because part of it has since been refunded.");
            }
        }
        gp.RefundedAmount += amount;
        var remaining = GatewaySupport.Excess(gp, await GatewaySupport.MatchedCoveredAsync(db, gp, ct));
        if (purpose == GatewayRefundPurpose.Excess && remaining <= 0 && gp.ReviewStatus == GatewayReviewStatus.Open) gp.ReviewStatus = GatewayReviewStatus.Resolved;
    }

    private async Task ReleaseReservationAsync(GatewayPayment gp, GatewayRefund refund, CancellationToken ct)
    {
        gp.RefundedAmount = Math.Max(0m, gp.RefundedAmount - refund.Amount);
        if (refund.Purpose == GatewayRefundPurpose.Excess)
        {
            gp.ExcessRefundedAmount = Math.Max(0m, gp.ExcessRefundedAmount - refund.Amount);
            if (GatewaySupport.Excess(gp, await GatewaySupport.MatchedCoveredAsync(db, gp, ct)) > 0) gp.ReviewStatus = GatewayReviewStatus.Open;
        }
    }

    private Task<SalesPayment?> FindReversiblePaymentAsync(GatewayPayment gp, CancellationToken ct) =>
        db.SalesPayments.Where(p => p.GatewayPaymentId == gp.Id && p.Kind == PaymentEntryKind.Payment && !db.SalesPayments.Any(r => r.ReversesPaymentId == p.Id))
            .OrderBy(p => p.CreatedAt).FirstOrDefaultAsync(ct);

    // ---------------------------------------------------------------- HTTP + booking

    private async Task<GatewayRefund> SendAsync(Guid refundId, PaymentGatewayConnection conn, string providerPaymentId, Guid userId, CancellationToken ct)
    {
        // PG-D34: refunds stay possible while the connection holds readable keys, even with the feature off or the gateway un-offered.
        var creds = GatewaySupport.Credentials(protector, conn);
        if (creds is null)
        {
            await FailAsync(refundId, "keys_unreadable", "The gateway keys cannot be read. Ask an administrator to enter them again.", ct);
            return await db.GatewayRefunds.AsNoTracking().SingleAsync(r => r.Id == refundId, ct);
        }
        var refund = await db.GatewayRefunds.AsNoTracking().SingleAsync(r => r.Id == refundId, ct);
        try
        {
            var result = await registry.Get(conn.Provider).CreateRefundAsync(creds, providerPaymentId, new GatewayRefundRequest(refund.Id.ToString("N"), refund.Amount, refund.Reason), ct);
            await ApplyProviderStateAsync(refundId, result, ct);
        }
        catch (GatewayException ex) when (!ex.OutcomeUnknown)
        {
            await FailAsync(refundId, ex.ProviderCode ?? ex.Kind.ToString(), ex.Message, ct);
        }
        catch (GatewayException)
        {
            // Unknown outcome: stays Requested; the job asks the gateway whether it was accepted.
        }
        GatewaySupport.Detach<GatewayRefund>(db, refundId);
        return await db.GatewayRefunds.AsNoTracking().SingleAsync(r => r.Id == refundId, ct);
    }

    private async Task FailAsync(Guid refundId, string code, string message, CancellationToken ct)
    {
        await using var tx = await StockLocks.BeginAsync(db, ct);
        GatewaySupport.Detach<GatewayRefund>(db, refundId);
        var refund = await db.GatewayRefunds.SingleAsync(r => r.Id == refundId, ct);
        GatewaySupport.Detach<SalesInvoice>(db, refund.SalesInvoiceId);
        await SalesPaymentLedger.LockInvoiceAsync(db, refund.SalesInvoiceId, ct);
        refund = await GatewaySupport.LockRefundAsync(db, refundId, ct) ?? refund;
        if (refund.Status != GatewayRefundStatus.Requested) return;
        GatewaySupport.Detach<GatewayPayment>(db, refund.GatewayPaymentId);
        var gp = await GatewaySupport.LockGatewayPaymentAsync(db, refund.GatewayPaymentId, ct) ?? throw new InvalidOperationException("The gateway payment disappeared.");
        if (refund.RefundSalesPaymentId is not null)
        {
            // A retry of a refund whose local entry already exists: keep the entry and the reservation, a person decides (PG-D33).
            refund.Status = GatewayRefundStatus.NeedsReview;
            refund.FailureCode = GatewaySupport.Sanitize(code, 50);
            refund.FailureMessage = GatewaySupport.Sanitize(message, 500);
            refund.NextCheckAt = null;
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
            return;
        }
        refund.Status = GatewayRefundStatus.Failed;
        refund.FailureCode = GatewaySupport.Sanitize(code, 50);
        refund.FailureMessage = GatewaySupport.Sanitize(message, 500);
        refund.NextCheckAt = null;
        await ReleaseReservationAsync(gp, refund, ct);
        GatewaySupport.Audit(db, AuditActions.GatewayRefundFailed, AuditTargets.GatewayRefund, refund.Id, null, "system", null, new { refund.Amount, refund.Purpose, code = refund.FailureCode });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }

    // Applies what the gateway says about a refund (answer to our POST, reconcile, webhook) under the invoice, refund and payment locks.
    private async Task<bool> ApplyProviderStateAsync(Guid refundId, GatewayRefundResult r, CancellationToken ct)
    {
        await using var tx = await StockLocks.BeginAsync(db, ct);
        GatewaySupport.Detach<GatewayRefund>(db, refundId);
        var peek = await db.GatewayRefunds.AsNoTracking().SingleOrDefaultAsync(x => x.Id == refundId, ct);
        if (peek is null) return false;
        GatewaySupport.Detach<SalesInvoice>(db, peek.SalesInvoiceId);
        var invoice = await SalesPaymentLedger.LockInvoiceAsync(db, peek.SalesInvoiceId, ct);
        if (invoice is null) return false;
        var refund = await GatewaySupport.LockRefundAsync(db, refundId, ct);
        if (refund is null) return false;
        GatewaySupport.Detach<GatewayPayment>(db, refund.GatewayPaymentId);
        var gp = await GatewaySupport.LockGatewayPaymentAsync(db, refund.GatewayPaymentId, ct) ?? throw new InvalidOperationException("The gateway payment disappeared.");
        var conn = await LoadConnectionAsync(gp.ConnectionId, ct);
        var now = Now;

        switch (refund.Status)
        {
            case GatewayRefundStatus.Requested when r.State == GatewayRefundState.Failed && refund.RefundSalesPaymentId is not null:
            case GatewayRefundStatus.Pending or GatewayRefundStatus.Processed when r.State == GatewayRefundState.Failed:
                // PG-D33: failed after the gateway accepted it. The local entry stays; a person decides.
                refund.Status = GatewayRefundStatus.NeedsReview;
                refund.FailureCode = GatewaySupport.Sanitize(r.FailureCode ?? "refund_failed", 50);
                refund.FailureMessage = "The gateway reported the refund as failed after accepting it.";
                refund.NextCheckAt = null;
                GatewaySupport.Audit(db, AuditActions.GatewayRefundNeedsReview, AuditTargets.GatewayRefund, refund.Id, null, "system", null, new { refund.Amount, refund.Purpose });
                await GatewayNotifications.StageAsync(db, NotificationTypes.PaymentGatewayReview, refund.Id, $"gw-review:refund:{refund.Id}",
                    new { kind = "refund", refundId = refund.Id, salesInvoiceId = refund.SalesInvoiceId, invoiceNo = invoice.InvoiceNo, amount = refund.Amount }, ct);
                break;

            case GatewayRefundStatus.Requested:
                if (r.State == GatewayRefundState.Failed)
                {
                    refund.Status = GatewayRefundStatus.Failed;
                    refund.FailureCode = GatewaySupport.Sanitize(r.FailureCode ?? "refund_failed", 50);
                    refund.FailureMessage = "The gateway reported the refund as failed.";
                    refund.NextCheckAt = null;
                    await ReleaseReservationAsync(gp, refund, ct);
                    GatewaySupport.Audit(db, AuditActions.GatewayRefundFailed, AuditTargets.GatewayRefund, refund.Id, null, "system", null, new { refund.Amount, refund.Purpose, code = refund.FailureCode });
                    break;
                }
                refund.ProviderRefundId = r.ProviderRefundId;
                refund.Status = r.State == GatewayRefundState.Processed ? GatewayRefundStatus.Processed : GatewayRefundStatus.Pending;
                refund.ProcessedAt = r.State == GatewayRefundState.Processed ? now : null;
                refund.NextCheckAt = r.State == GatewayRefundState.Processed ? null : now + ReconcileInterval;
                if (refund.Purpose != GatewayRefundPurpose.Excess && refund.RefundSalesPaymentId is null)
                {
                    var entry = await BookLocalEntryAsync(invoice, gp, refund, gp.Method, conn.SettlementAccountId, conn.Provider, r.ProviderRefundId, ct);
                    refund.RefundSalesPaymentId = entry.Id;
                }
                GatewaySupport.Audit(db, AuditActions.GatewayRefundSucceeded, AuditTargets.GatewayRefund, refund.Id, null, "system", null,
                    new { refund.Amount, refund.Purpose, refund.Status, refund.ProviderRefundId });
                break;

            case GatewayRefundStatus.Pending when r.State == GatewayRefundState.Processed:
                refund.Status = GatewayRefundStatus.Processed;
                refund.ProcessedAt = now;
                refund.NextCheckAt = null;
                GatewaySupport.Audit(db, AuditActions.GatewayRefundSucceeded, AuditTargets.GatewayRefund, refund.Id, null, "system", null, new { refund.Amount, refund.Purpose, refund.Status });
                break;

            default:
                return false;
        }
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return true;
    }

    // The local Refund / Reversal entry (rule 17). Provider != null: booked through the gateway (linked to the gateway payment, settlement account).
    private async Task<SalesPayment> BookLocalEntryAsync(
        SalesInvoice invoice, GatewayPayment gp, GatewayRefund refund, PaymentMethod method, Guid? accountId, PaymentProvider? provider, string? reference, CancellationToken ct)
    {
        var date = await businessDates.TodayAsync(invoice.BranchId, ct);
        var extras = new PaymentExtras(reference is null ? null : GatewaySupport.Sanitize(reference, 50), provider, GatewayPaymentId: provider is null ? null : gp.Id);
        SalesPayment entry;
        if (refund.Purpose == GatewayRefundPurpose.PaymentReversal)
        {
            var original = await FindReversiblePaymentAsync(gp, ct) ?? throw new InvalidOperationException("The payment to reverse disappeared.");
            entry = await SalesPaymentLedger.RecordEntryAsync(db, invoice, PaymentEntryKind.Reversal, original.Amount, original.PaymentMethod, date, refund.CreatedByUserId,
                accountId, refund.Reason, original.Id, null, extras, ct);
            // AppliedAmount stays the gross amount booked: the reversed money is counted in RefundedAmount, so Excess (Amount - Applied - ExcessRefunded)
            // stays 0 and the applied-refundable (Applied - (Refunded - ExcessRefunded)) drops to 0. Lowering Applied here would show the reversed money as excess.
        }
        else
        {
            entry = await SalesPaymentLedger.RecordEntryAsync(db, invoice, PaymentEntryKind.Refund, refund.Amount, method, date, refund.CreatedByUserId,
                accountId, refund.Reason, null, refund.Purpose == GatewayRefundPurpose.ReturnRefund ? refund.SalesReturnId : null, extras, ct);
        }
        return entry;
    }

    // ---------------------------------------------------------------- job / webhook

    public async Task<bool> ReconcileAsync(Guid refundId, CancellationToken ct = default)
    {
        var refund = await db.GatewayRefunds.AsNoTracking().SingleOrDefaultAsync(r => r.Id == refundId, ct);
        if (refund is null || refund.Status is not (GatewayRefundStatus.Requested or GatewayRefundStatus.Pending)) return false;
        var now = Now;
        var gp = await db.GatewayPayments.AsNoTracking().SingleAsync(g => g.Id == refund.GatewayPaymentId, ct);
        var conn = await LoadConnectionAsync(gp.ConnectionId, ct);
        var creds = GatewaySupport.Credentials(protector, conn);
        if (creds is null)
        {
            await ScheduleNextAsync(refundId, ct);
            return false;
        }
        try
        {
            var list = await registry.Get(conn.Provider).ListRefundsAsync(creds, gp.ProviderPaymentId, ct);
            var match = list.FirstOrDefault(x => x.ProviderRefundId == refund.ProviderRefundId || x.Receipt == refund.Id.ToString("N"));
            if (match is not null) return await ApplyProviderStateAsync(refundId, match, ct);
            if (refund.Status == GatewayRefundStatus.Requested && now - refund.RequestedAt >= GiveUpUnansweredAfter)
            {
                await FailAsync(refundId, "not_accepted", "The gateway has no record of this refund request.", ct);
                return true;
            }
        }
        catch (GatewayException)
        {
            // try again at the next tick
        }
        await ScheduleNextAsync(refundId, ct);
        return false;
    }

    private async Task ScheduleNextAsync(Guid refundId, CancellationToken ct)
    {
        GatewaySupport.Detach<GatewayRefund>(db, refundId);
        var row = await db.GatewayRefunds.SingleOrDefaultAsync(r => r.Id == refundId, ct);
        if (row is null || row.Status is not (GatewayRefundStatus.Requested or GatewayRefundStatus.Pending)) return;
        row.CheckFailures++;
        row.NextCheckAt = Now + ReconcileInterval;
        await db.SaveChangesAsync(ct);
    }

    public async Task<GatewayRefund?> ApplyProviderRefundAsync(Guid connectionId, GatewayRefundResult update, CancellationToken ct = default)
    {
        var refund = await db.GatewayRefunds.AsNoTracking().FirstOrDefaultAsync(r => r.ConnectionId == connectionId && r.ProviderRefundId == update.ProviderRefundId, ct);
        if (refund is null && update.Receipt is { Length: > 0 } receipt && Guid.TryParseExact(receipt, "N", out var byReceipt))
        {
            refund = await db.GatewayRefunds.AsNoTracking().FirstOrDefaultAsync(r => r.ConnectionId == connectionId && r.Id == byReceipt, ct);
        }
        if (refund is null) return null; // refunded outside Sellora (or before it existed): nothing to update
        await ApplyProviderStateAsync(refund.Id, update, ct);
        GatewaySupport.Detach<GatewayRefund>(db, refund.Id);
        return await db.GatewayRefunds.AsNoTracking().SingleAsync(r => r.Id == refund.Id, ct);
    }

    private async Task<PaymentGatewayConnection> LoadConnectionAsync(Guid connectionId, CancellationToken ct) =>
        await db.PaymentGatewayConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == connectionId, ct)
        ?? throw GatewayProblemException.Unavailable("The gateway connection no longer exists.");
}
