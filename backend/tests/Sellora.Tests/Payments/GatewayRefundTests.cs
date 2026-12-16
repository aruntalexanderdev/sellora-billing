using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Domain.Sales;

namespace Sellora.Tests.Payments;

/// <summary>Gateway refunds (AC26-AC28, PG-D6, PG-D17, PG-D31, PG-D33, PG-D34): reserve, call, book only on acceptance; caps; retry; record manually; reconcile.</summary>
public class GatewayRefundTests
{
    // A paid gateway sale where 10 of the 20 kg came back: 682.50 may be refunded.
    private static async Task<(GatewayWorld W, SalesInvoice Sale, GatewayPayment Gp, SalesReturn Return)> ReturnedSaleAsync()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        await w.ApplyAsync(attempt, w.Gateway.PayQr(attempt.ProviderQrId!, 1365m));
        var line = await w.Db.SalesInvoiceLines.AsNoTracking().SingleAsync(l => l.SalesInvoiceId == sale.Id);
        var ret = await w.Sales.CreateReturnAsync(new CreateSaleReturnInput(sale.Id, GatewayWorld.Day, "damaged", [new SaleReturnLineInput(line.Id, null, 10)]), w.User.Id);
        return (w, sale, await w.Db.GatewayPayments.AsNoTracking().SingleAsync(), ret);
    }

    private static RequestGatewayRefundInput Req(Guid gp, decimal amount, GatewayRefundPurpose purpose = GatewayRefundPurpose.SaleRefund, Guid? returnId = null, decimal? expected = null) =>
        new(gp, amount, purpose, returnId, "customer returned goods", expected, null);

    [Fact]
    public async Task PartialRefund_IsBookedOnlyWhenTheGatewayAccepts_OnTheSettlementAccount_AndCountsAgainstTheCap()
    {
        var (w, sale, gp, _) = await ReturnedSaleAsync();

        var refund = await w.Request(sale.Id, Req(gp.Id, 300m));

        Assert.Equal(GatewayRefundStatus.Processed, refund!.Status);
        Assert.NotNull(refund.ProviderRefundId);
        var entry = await w.Db.SalesPayments.AsNoTracking().SingleAsync(p => p.Id == refund.RefundSalesPaymentId);
        Assert.Equal(PaymentEntryKind.Refund, entry.Kind);
        Assert.Equal(300m, entry.Amount);
        Assert.Equal(PaymentProvider.Razorpay, entry.Provider);
        Assert.Equal(gp.Id, entry.GatewayPaymentId);
        var money = await w.Db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.SalesPaymentId == entry.Id);
        Assert.Equal(w.Settlement.Id, money.AccountId);
        Assert.Equal(MoneyDirection.Out, money.Direction);
        Assert.Equal(300m, (await w.Db.GatewayPayments.AsNoTracking().SingleAsync()).RefundedAmount);
        Assert.Equal(1065m, (await w.ReloadAsync(sale)).PaidAmount);
        Assert.Equal(1, w.Gateway.CallCount("CreateRefund"));
    }

    [Fact]
    public async Task Refund_AboveTheRemainingRefundableAmount_IsRefused_AndTheGatewayIsNeverCalled()
    {
        var (w, sale, gp, _) = await ReturnedSaleAsync();
        await w.Request(sale.Id, Req(gp.Id, 600m));

        // 82.50 is left on the invoice (and 765 on the payment): asking for more than the invoice may refund is refused.
        await GatewayWorld.FailsAsync(() => w.Request(sale.Id, Req(gp.Id, 100m)), "Amount");
        await GatewayWorld.FailsAsync(() => w.Request(sale.Id, Req(gp.Id, 0m)), "Amount");
        await GatewayWorld.FailsAsync(() => w.Request(sale.Id, Req(gp.Id, 10.005m)), "Amount");
        await GatewayWorld.FailsAsync(() => w.Request(sale.Id, Req(gp.Id, 50m, expected: 999m)), "ExpectedRefundable");
        await GatewayWorld.FailsAsync(() => w.Request(sale.Id, Req(Guid.NewGuid(), 50m)), "GatewayPaymentId");

        Assert.Equal(1, w.Gateway.CallCount("CreateRefund"));
        Assert.Equal(600m, (await w.Db.GatewayPayments.AsNoTracking().SingleAsync()).RefundedAmount);
    }

    [Fact]
    public async Task ARefundTheGatewayRejects_LeavesTheBooksUnchanged_ReleasesTheReservation_AndCanBeRetried()
    {
        var (w, sale, gp, _) = await ReturnedSaleAsync();
        w.Gateway.RefundFailure = GatewayErrorKind.Rejected;

        var failed = await w.Request(sale.Id, Req(gp.Id, 300m));

        Assert.Equal(GatewayRefundStatus.Failed, failed!.Status);
        Assert.NotNull(failed.FailureMessage);
        Assert.Null(failed.RefundSalesPaymentId);
        Assert.Equal(1, await w.Db.SalesPayments.CountAsync(p => p.Kind == PaymentEntryKind.Payment));
        Assert.Equal(0, await w.Db.SalesPayments.CountAsync(p => p.Kind == PaymentEntryKind.Refund));
        Assert.Equal(0m, (await w.Db.GatewayPayments.AsNoTracking().SingleAsync()).RefundedAmount);
        Assert.Equal(1365m, (await w.ReloadAsync(sale)).PaidAmount);
        Assert.Contains(w.Db.AuditEvents.AsNoTracking().ToList(), e => e.Action == AuditActions.GatewayRefundFailed && e.TargetId == failed.Id);

        w.Gateway.RefundFailure = null;
        var retried = await w.Refunds.RetryAsync(sale.Id, failed.Id, w.User.Id);

        Assert.Equal(GatewayRefundStatus.Processed, retried!.Status);
        Assert.Equal(failed.Id, retried.Id);
        Assert.Equal(1, await w.Db.SalesPayments.CountAsync(p => p.Kind == PaymentEntryKind.Refund));
        Assert.Equal(300m, (await w.Db.GatewayPayments.AsNoTracking().SingleAsync()).RefundedAmount);
        await GatewayWorld.ProblemAsync(() => w.Refunds.RetryAsync(sale.Id, failed.Id, w.User.Id), 409, "refund_not_failed"); // no longer Failed
    }

    [Fact]
    public async Task ARefundTheGatewayRejects_CanBeRecordedAsRefundedOutsideSellora_OnlyWithANote()
    {
        var (w, sale, gp, _) = await ReturnedSaleAsync();
        w.Gateway.RefundFailure = GatewayErrorKind.Rejected;
        var failed = (await w.Request(sale.Id, Req(gp.Id, 300m)))!;

        await GatewayWorld.FailsAsync(() => w.Refunds.RecordManualAsync(sale.Id, failed.Id, new RecordManualRefundInput(w.Settlement.Id, PaymentMethod.BankTransfer, "  "), w.User.Id), "Note");
        await w.Refunds.RecordManualAsync(sale.Id, failed.Id, new RecordManualRefundInput(w.Settlement.Id, PaymentMethod.BankTransfer, "paid by NEFT from the shop account"), w.User.Id);

        var row = await w.Db.GatewayRefunds.AsNoTracking().SingleAsync();
        Assert.Equal(GatewayRefundStatus.RecordedManually, row.Status);
        Assert.Equal("paid by NEFT from the shop account", row.ManualNote);
        var entry = await w.Db.SalesPayments.AsNoTracking().SingleAsync(p => p.Id == row.RefundSalesPaymentId);
        Assert.Null(entry.Provider == PaymentProvider.Razorpay ? "gateway" : null); // not booked as a gateway entry
        Assert.Null(entry.GatewayPaymentId);
        Assert.Equal(300m, (await w.Db.GatewayPayments.AsNoTracking().SingleAsync()).RefundedAmount); // the money did go back: counts against the cap
        await GatewayWorld.ProblemAsync(() => w.Refunds.RecordManualAsync(sale.Id, failed.Id, new RecordManualRefundInput(w.Settlement.Id, PaymentMethod.BankTransfer, "again"), w.User.Id), 409, "refund_not_failed");
    }

    [Fact]
    public async Task ARefundWhoseAnswerWasLost_StaysRequested_AndTheJobFindsItWithoutBookingTwice()
    {
        var (w, sale, gp, _) = await ReturnedSaleAsync();
        w.Gateway.RefundAnswerLost = true;

        var pending = await w.Request(sale.Id, Req(gp.Id, 300m));

        Assert.Equal(GatewayRefundStatus.Requested, pending!.Status); // never re-POSTed automatically
        Assert.Equal(0, await w.Db.SalesPayments.CountAsync(p => p.Kind == PaymentEntryKind.Refund));
        Assert.Equal(300m, (await w.Db.GatewayPayments.AsNoTracking().SingleAsync()).RefundedAmount); // the amount stays reserved

        w.Gateway.RefundAnswerLost = false;
        Assert.True(await w.Refunds.ReconcileAsync(pending.Id));
        Assert.False(await w.Refunds.ReconcileAsync(pending.Id));

        var row = await w.Db.GatewayRefunds.AsNoTracking().SingleAsync();
        Assert.Equal(GatewayRefundStatus.Processed, row.Status);
        Assert.Equal(1, await w.Db.SalesPayments.CountAsync(p => p.Kind == PaymentEntryKind.Refund));
        Assert.Equal(1, w.Gateway.CallCount("CreateRefund"));
    }

    [Fact]
    public async Task ARefundTheGatewayNeverRecorded_IsFailedAfter15Minutes_AndTheReservationIsReleased()
    {
        var (w, sale, gp, _) = await ReturnedSaleAsync();
        w.Gateway.RefundFailure = GatewayErrorKind.Timeout; // nothing stored at the gateway, no answer
        var pending = await w.Request(sale.Id, Req(gp.Id, 300m));
        w.Gateway.RefundFailure = null;

        Assert.False(await w.Refunds.ReconcileAsync(pending!.Id)); // too early to give up
        w.Time.Advance(TimeSpan.FromMinutes(16));
        Assert.True(await w.Refunds.ReconcileAsync(pending.Id));

        Assert.Equal(GatewayRefundStatus.Failed, (await w.Db.GatewayRefunds.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(0m, (await w.Db.GatewayPayments.AsNoTracking().SingleAsync()).RefundedAmount);
    }

    [Fact]
    public async Task APendingRefund_BecomesProcessedByWebhook_OrNeedsReviewKeepingTheLocalEntryWhenItFailsLater()
    {
        var (w, sale, gp, _) = await ReturnedSaleAsync();
        w.Gateway.RefundState = GatewayRefundState.Pending;
        var refund = (await w.Request(sale.Id, Req(gp.Id, 300m)))!;
        Assert.Equal(GatewayRefundStatus.Pending, refund.Status);

        var processed = await w.DeliverAsync(RazorpayPayloads.RefundEvent("refund.processed", refund.ProviderRefundId!, gp.ProviderPaymentId, 300m, "processed"), "evt_r1");
        Assert.Equal(WebhookResultKind.Applied, processed.Kind);
        Assert.Equal(GatewayRefundStatus.Processed, (await w.Db.GatewayRefunds.AsNoTracking().SingleAsync()).Status);

        // A second refund that the gateway accepts, then reports failed (PG-D33).
        var second = (await w.Request(sale.Id, Req(gp.Id, 100m)))!;
        await w.DeliverAsync(RazorpayPayloads.RefundEvent("refund.failed", second.ProviderRefundId!, gp.ProviderPaymentId, 100m, "failed"), "evt_r2");

        var review = await w.Db.GatewayRefunds.AsNoTracking().SingleAsync(r => r.Id == second.Id);
        Assert.Equal(GatewayRefundStatus.NeedsReview, review.Status);
        Assert.NotNull(review.RefundSalesPaymentId); // the local entry stays
        Assert.Equal(2, await w.Db.SalesPayments.CountAsync(p => p.Kind == PaymentEntryKind.Refund));
        Assert.Contains(w.Db.Notifications.AsNoTracking().ToList(), n => n.SubjectId == second.Id && n.Type == "payment.gateway-review");

        // Retry reuses the local entry (no second booking), the gateway accepts this time.
        var retried = await w.Refunds.RetryAsync(sale.Id, second.Id, w.User.Id);
        Assert.NotEqual(GatewayRefundStatus.Failed, retried!.Status);
        Assert.Equal(2, await w.Db.SalesPayments.CountAsync(p => p.Kind == PaymentEntryKind.Refund));
    }

    [Fact]
    public async Task ReturnRefund_ThroughTheGateway_IsBookedAfterTheReturnCommits_AndLinksToTheReturn()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        await w.ApplyAsync(attempt, w.Gateway.PayQr(attempt.ProviderQrId!, 1365m));
        var gp = await w.Db.GatewayPayments.AsNoTracking().SingleAsync();
        var line = await w.Db.SalesInvoiceLines.AsNoTracking().SingleAsync();

        var ret = await w.Sales.CreateReturnAsync(new CreateSaleReturnInput(sale.Id, GatewayWorld.Day, "damaged", [new SaleReturnLineInput(line.Id, null, 10)],
            new RefundDetails(300m, PaymentMethod.Upi) { GatewayPaymentId = gp.Id }), w.User.Id);

        Assert.Equal(0, await w.Db.SalesPayments.CountAsync(p => p.Kind == PaymentEntryKind.Refund)); // not booked with the return
        var refund = await w.Request(sale.Id, Req(gp.Id, 300m, GatewayRefundPurpose.ReturnRefund, ret.Id));

        Assert.Equal(ret.Id, (await w.Db.SalesPayments.AsNoTracking().SingleAsync(p => p.Id == refund!.RefundSalesPaymentId)).SalesReturnId);
        await GatewayWorld.FailsAsync(() => w.Request(sale.Id, Req(gp.Id, 50m, GatewayRefundPurpose.ReturnRefund, Guid.NewGuid())), "SalesReturnId");
        // A return whose refund cannot go through the gateway is refused before anything commits.
        await GatewayWorld.FailsAsync(() => w.Sales.CreateReturnAsync(new CreateSaleReturnInput(sale.Id, GatewayWorld.Day, "x", [new SaleReturnLineInput(line.Id, null, 1)],
            new RefundDetails(50m, PaymentMethod.Upi) { GatewayPaymentId = Guid.NewGuid() }), w.User.Id), "GatewayPaymentId");
    }

    [Fact]
    public async Task PaymentReversal_RefundsTheWholeBookedPayment_AndBooksAReversal_ButNotAfterAPartialRefund()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        await w.ApplyAsync(attempt, w.Gateway.PayQr(attempt.ProviderQrId!, 1365m));
        var gp = await w.Db.GatewayPayments.AsNoTracking().SingleAsync();

        await GatewayWorld.FailsAsync(() => w.Request(sale.Id, Req(gp.Id, 500m, GatewayRefundPurpose.PaymentReversal)), "Amount"); // a reversal is the whole payment

        var refund = await w.Request(sale.Id, Req(gp.Id, 1365m, GatewayRefundPurpose.PaymentReversal));

        var reversal = await w.Db.SalesPayments.AsNoTracking().SingleAsync(p => p.Id == refund!.RefundSalesPaymentId);
        Assert.Equal(PaymentEntryKind.Reversal, reversal.Kind);
        Assert.NotNull(reversal.ReversesPaymentId);
        var after = await w.Db.GatewayPayments.AsNoTracking().SingleAsync();
        Assert.Equal(1365m, after.AppliedAmount); // gross booked; the reversal is counted in RefundedAmount (PG-D46)
        Assert.Equal(1365m, after.RefundedAmount);
        Assert.Equal(0m, GatewayPaymentMath.Excess(after)); // the reversed money is never shown as excess to review
        Assert.Equal(0m, GatewayPaymentMath.Refundable(after));
        Assert.Equal(0m, (await w.ReloadAsync(sale)).PaidAmount);
        await GatewayWorld.FailsAsync(() => w.Request(sale.Id, Req(gp.Id, 1m, GatewayRefundPurpose.PaymentReversal)), "Amount"); // fully refunded
    }

    [Fact]
    public async Task ExcessRefund_NeverTouchesTheBooks_ClosesTheExcessAndCannotExceedIt()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        await w.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(1365m, PaymentMethod.Cash, 1365m), w.User.Id);
        var gp = (await w.ApplyAsync(attempt, w.Gateway.PayQr(attempt.ProviderQrId!, 1365m))).GatewayPaymentId!.Value;
        var paymentsBefore = await w.Db.SalesPayments.CountAsync();
        var moneyBefore = await w.Db.FinancialTransactions.CountAsync();

        var first = await w.Request(sale.Id, Req(gp, 500m, GatewayRefundPurpose.Excess));
        Assert.Equal(GatewayRefundStatus.Processed, first!.Status);
        Assert.Null(first.RefundSalesPaymentId);
        var mid = await w.Db.GatewayPayments.AsNoTracking().SingleAsync();
        Assert.Equal(500m, mid.ExcessRefundedAmount);
        Assert.Equal(GatewayReviewStatus.Open, mid.ReviewStatus);

        await GatewayWorld.FailsAsync(() => w.Request(sale.Id, Req(gp, 900m, GatewayRefundPurpose.Excess)), "Amount"); // only 865 is excess
        await w.Request(sale.Id, Req(gp, 865m, GatewayRefundPurpose.Excess));

        Assert.Equal(GatewayReviewStatus.Resolved, (await w.Db.GatewayPayments.AsNoTracking().SingleAsync()).ReviewStatus);
        Assert.Equal(paymentsBefore, await w.Db.SalesPayments.CountAsync()); // PG-D31: excess refunds never touch the ledger
        Assert.Equal(moneyBefore, await w.Db.FinancialTransactions.CountAsync());
        Assert.Equal(1365m, (await w.ReloadAsync(sale)).PaidAmount);
        await GatewayWorld.FailsAsync(() => w.Request(sale.Id, Req(gp, 1m, GatewayRefundPurpose.Excess)), "Amount");
    }

    [Fact]
    public async Task ARejectedExcessRefund_ReleasesTheExcessAgain()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        await w.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(1365m, PaymentMethod.Cash, 1365m), w.User.Id);
        var gp = (await w.ApplyAsync(attempt, w.Gateway.PayQr(attempt.ProviderQrId!, 1365m))).GatewayPaymentId!.Value;
        w.Gateway.RefundFailure = GatewayErrorKind.Rejected;

        var failed = await w.Request(sale.Id, Req(gp, 1365m, GatewayRefundPurpose.Excess));

        Assert.Equal(GatewayRefundStatus.Failed, failed!.Status);
        var row = await w.Db.GatewayPayments.AsNoTracking().SingleAsync();
        Assert.Equal(0m, row.ExcessRefundedAmount);
        Assert.Equal(0m, row.RefundedAmount);
        Assert.Equal(GatewayReviewStatus.Open, row.ReviewStatus);
    }

    [Fact]
    public async Task RefundsStayPossible_WithTheFeatureOff_PgD34()
    {
        var (w, sale, gp, _) = await ReturnedSaleAsync();
        w.Feature.On = false;
        w.Conn.Status = GatewayConnectionStatus.Disabled;
        await w.Db.SaveChangesAsync();

        var refund = await w.Request(sale.Id, Req(gp.Id, 100m));

        Assert.Equal(GatewayRefundStatus.Processed, refund!.Status);
    }
}
