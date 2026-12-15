using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Domain.Sales;

namespace Sellora.Tests.Payments;

/// <summary>Payment gateway QR state machine and the single confirmation path (AC11-AC20, AC24, AC25, AC36). InMemory: advisory locks and unique indexes are not exercised (Postgres integration tests).</summary>
public class GatewayStateMachineTests
{
    // ---------------------------------------------------------------- QR creation

    [Fact]
    public async Task CreateQr_ForTheFullDue_IsPendingWithTheGatewayQrAndTheSettlementAccount()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();

        var attempt = await w.QrAsync(sale);

        Assert.Equal(UpiPaymentAttemptStatus.Pending, attempt.Status);
        Assert.Equal(PaymentProvider.Razorpay, attempt.Provider);
        Assert.Equal(w.Conn.Id, attempt.ConnectionId);
        Assert.Equal(1365m, attempt.Amount); // UPI-D26: always the full due
        Assert.Equal(w.Settlement.Id, attempt.AccountId);
        Assert.Null(attempt.PayeeVpa);
        Assert.NotNull(attempt.ProviderQrId);
        Assert.Equal(w.Time.Now.AddMinutes(15), attempt.ExpiresAt); // company QR validity, from server time
        Assert.Equal(w.Time.Now.AddSeconds(30), attempt.NextCheckAt);
    }

    [Fact]
    public async Task CreateQr_AgainOnTheSameSale_CancelsThePreviousOne_AndTheGatewayQrIsClosedAfterwards()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var first = await w.QrAsync(sale);

        var second = await w.QrAsync(sale);

        var old = await w.AttemptAsync(first.Id);
        Assert.Equal(UpiPaymentAttemptStatus.Cancelled, old.Status);
        Assert.Equal("NewQr", old.CloseReason);
        Assert.Null(old.GatewayClosedAt); // the job closes it at the gateway
        Assert.Equal(UpiPaymentAttemptStatus.Pending, (await w.AttemptAsync(second.Id)).Status);

        await w.Service.CloseAtGatewayAsync(first.Id);

        Assert.True(w.Gateway.Qrs[first.ProviderQrId!].Closed);
        Assert.NotNull((await w.AttemptAsync(first.Id)).GatewayClosedAt);
    }

    [Fact]
    public async Task CreateQr_WithTheSameIdempotencyKey_ReturnsTheSameAttempt_AndCallsTheGatewayOnce()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();

        var a = await w.QrAsync(sale, "key-1");
        var b = await w.QrAsync(sale, "key-1");

        Assert.Equal(a.Id, b.Id);
        Assert.Equal(1, w.Gateway.CallCount("CreateQr"));
    }

    [Fact]
    public async Task CreateQr_Refusals_AreNamedByField()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();

        await GatewayWorld.FailsAsync(() => w.Service.CreateQrAsync(sale.Id, new CreateGatewayQrInput(100m, null), w.User.Id), "ExpectedDue");

        w.Conn.UseForPosUpi = false;
        await w.Db.SaveChangesAsync();
        await GatewayWorld.FailsAsync(() => w.Service.CreateQrAsync(sale.Id, new CreateGatewayQrInput(null, null), w.User.Id), "Status"); // PG-D22: "UPI at POS" switch
    }

    [Fact]
    public async Task CreateQrAndLink_WhenTheBaseCurrencyIsNotInr_AreRefused_AndTheGatewayIsNeverCalled()
    {
        // AC31 / UPI-D18: gateway payments are INR only.
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.CreditSaleAsync();
        var usd = new Currency { Id = Guid.NewGuid(), Code = "USD", Name = "US Dollar", Symbol = "$" };
        w.Db.Add(usd);
        var settings = await w.Db.BusinessSettings.SingleAsync();
        settings.BaseCurrencyId = usd.Id;
        await w.Db.SaveChangesAsync();

        await GatewayWorld.FailsAsync(() => w.Service.CreateQrAsync(sale.Id, new CreateGatewayQrInput(null, null), w.User.Id), "Status");
        await GatewayWorld.FailsAsync(() => w.LinkAsync(sale, 100m), "Status");
        Assert.Equal(0, w.Gateway.CallCount("CreateQr"));
        Assert.Equal(0, w.Gateway.CallCount("CreateLink"));
    }

    [Fact]
    public async Task CreateQr_ForAPaidOrCancelledSale_IsRefused()
    {
        var w = await GatewayWorld.CreateAsync();
        var paid = await w.SaleAsync(1365m, PaymentMethod.Upi, null, "123456789012", w.Bank.Id);
        var cancelled = await w.SaleAsync();
        await w.Sales.CancelSaleAsync(cancelled.Id, w.User.Id);

        await GatewayWorld.FailsAsync(() => w.Service.CreateQrAsync(paid.Id, new CreateGatewayQrInput(null, null), w.User.Id), "Status");
        await GatewayWorld.FailsAsync(() => w.Service.CreateQrAsync(cancelled.Id, new CreateGatewayQrInput(null, null), w.User.Id), "Status");
    }

    [Fact]
    public async Task CreateQr_AmountOutsideTheGatewayLimits_IsRefusedBeforeCallingTheGateway()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        w.Gateway.Qrs.Clear();
        // A due above the adapter's maximum (PG-D29): the limit lives in the adapter; the sale's due is 1365, so push the limit check with a huge sale instead.
        var huge = await w.Sales.CreateSaleAsync(new CreateSaleInput(w.WalkIn.Id, GatewayWorld.Day, PaymentMethod.Upi, 0m,
            [new SaleLineInput(w.Product.Id, w.LooseKg.Id, 20, 6500m, 0)], null), w.User.Id); // 20 x 6500 + GST = 136,500

        await GatewayWorld.FailsAsync(() => w.Service.CreateQrAsync(huge.Id, new CreateGatewayQrInput(null, null), w.User.Id), "Amount");
        Assert.Equal(0, w.Gateway.CallCount("CreateQr"));
        _ = sale;
    }

    [Fact]
    public async Task CreateQr_WhenTheGatewayIsDown_CancelsTheAttempt_Returns502WithFallback_AndTheSaleStaysDue()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        w.Gateway.Failure = GatewayErrorKind.Unreachable;

        var ex = await GatewayWorld.ProblemAsync(() => w.Service.CreateQrAsync(sale.Id, new CreateGatewayQrInput(null, null), w.User.Id), 502, GatewayCodes.GatewayError);

        Assert.Equal(true, ex.Extensions["fallbackAvailable"]);
        var attempt = await w.Db.UpiPaymentAttempts.AsNoTracking().SingleAsync();
        Assert.Equal(UpiPaymentAttemptStatus.Cancelled, attempt.Status);
        Assert.Equal("GatewayError", attempt.CloseReason);
        Assert.Equal(1365m, (await w.ReloadAsync(sale)).DueAmount);
    }

    // ---------------------------------------------------------------- confirmation (AC12, AC13, AC14, AC36)

    [Fact]
    public async Task Webhook_ForAPendingQr_ConfirmsOnce_BooksTheGrossAmountIntoTheSettlementAccount_AndClaimsTheUtr()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        var payment = w.Gateway.PayQr(attempt.ProviderQrId!, 1365m);

        var result = await w.DeliverAsync(RazorpayPayloads.QrCredited(attempt.ProviderQrId!, payment.ProviderPaymentId, 1365m), "evt_1");

        Assert.Equal(WebhookResultKind.Applied, result.Kind);
        var confirmed = await w.AttemptAsync(attempt.Id);
        Assert.Equal(UpiPaymentAttemptStatus.Confirmed, confirmed.Status);
        var booked = await w.Db.SalesPayments.AsNoTracking().SingleAsync(p => p.SalesInvoiceId == sale.Id);
        Assert.Equal(confirmed.ConfirmedSalesPaymentId, booked.Id);
        Assert.Equal(PaymentMethod.Upi, booked.PaymentMethod);
        Assert.Equal(PaymentProvider.Razorpay, booked.Provider);
        Assert.Equal(1365m, booked.Amount);
        Assert.Equal("412345678901", booked.Reference);
        Assert.Equal(w.User.Id, booked.CreatedByUserId); // the cashier who showed the QR, not a system user
        var gp = await w.Db.GatewayPayments.AsNoTracking().SingleAsync();
        Assert.Equal(gp.Id, booked.GatewayPaymentId);
        Assert.Equal(1365m, gp.AppliedAmount);
        Assert.Equal(GatewayReviewStatus.None, gp.ReviewStatus);
        Assert.Equal(GatewayCapturedVia.Webhook, gp.CapturedVia);
        var money = await w.Db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.SalesPaymentId == booked.Id);
        Assert.Equal(w.Settlement.Id, money.AccountId);
        Assert.Equal("412345678901", money.SourceReference);
        Assert.Equal(gp.Id, (await w.Db.PaymentReferenceClaims.AsNoTracking().SingleAsync()).GatewayPaymentId); // the gateway payment holds the UTR claim
        Assert.Equal(PaymentStatus.Paid, (await w.ReloadAsync(sale)).PaymentStatus);
    }

    [Fact]
    public async Task Webhook_DeliveredTwice_ChangesNothing_AndTheSecondAnswerIsDuplicate()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        var payment = w.Gateway.PayQr(attempt.ProviderQrId!, 1365m);
        var body = RazorpayPayloads.QrCredited(attempt.ProviderQrId!, payment.ProviderPaymentId, 1365m);

        await w.DeliverAsync(body, "evt_1");
        var again = await w.DeliverAsync(body, "evt_1");

        Assert.Equal(WebhookResultKind.Duplicate, again.Kind);
        Assert.Equal(1, await w.Db.SalesPayments.CountAsync());
        Assert.Equal(1, await w.Db.GatewayPayments.CountAsync());
        Assert.Equal(1, await w.Db.PaymentReferenceClaims.CountAsync());
        Assert.Equal(1, await w.Db.GatewayWebhookEvents.CountAsync());
        Assert.Equal(1365m, (await w.ReloadAsync(sale)).PaidAmount);
    }

    [Fact]
    public async Task Webhook_ThenThePoll_BooksOnePayment_WhicheverReportsItFirst()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        var payment = w.Gateway.PayQr(attempt.ProviderQrId!, 1365m);

        await w.DeliverAsync(RazorpayPayloads.QrCredited(attempt.ProviderQrId!, payment.ProviderPaymentId, 1365m), "evt_1");
        await w.Service.CheckAttemptAsync(attempt.Id); // already Confirmed: nothing to do
        var late = await w.ApplyAsync(attempt, payment, GatewayCapturedVia.Poll); // a poll that read the payment before the webhook committed

        Assert.Equal(ApplyOutcomeKind.Duplicate, late.Kind);
        Assert.Equal(1, await w.Db.SalesPayments.CountAsync());
        Assert.Equal(1, await w.Db.GatewayPayments.CountAsync());
    }

    [Fact]
    public async Task PaymentCapturedEvent_WithOurReferenceNote_ConfirmsLikeTheQrEvent_AndBothTogetherBookOnce()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        var payment = w.Gateway.PayQr(attempt.ProviderQrId!, 1365m);

        await w.DeliverAsync(RazorpayPayloads.PaymentCaptured(payment.ProviderPaymentId, 1365m, attempt.Id.ToString("N")), "evt_cap");
        var second = await w.DeliverAsync(RazorpayPayloads.QrCredited(attempt.ProviderQrId!, payment.ProviderPaymentId, 1365m), "evt_qr");

        Assert.Equal(WebhookResultKind.Duplicate, second.Kind);
        Assert.Equal(1, await w.Db.SalesPayments.CountAsync());
    }

    [Fact]
    public async Task Poll_ConfirmsAPaidQr_BeforeExpiry_AndANoPaymentPollOnlyMovesTheNextCheck()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);

        w.Time.Advance(TimeSpan.FromSeconds(31));
        Assert.False(await w.Service.CheckAttemptAsync(attempt.Id));
        var checkedAttempt = await w.AttemptAsync(attempt.Id);
        Assert.Equal(UpiPaymentAttemptStatus.Pending, checkedAttempt.Status);
        Assert.Equal(w.Time.Now.AddSeconds(30), checkedAttempt.NextCheckAt);

        w.Gateway.PayQr(attempt.ProviderQrId!, 1365m);
        Assert.True(await w.Service.CheckAttemptAsync(attempt.Id));

        Assert.Equal(UpiPaymentAttemptStatus.Confirmed, (await w.AttemptAsync(attempt.Id)).Status);
        Assert.Equal(GatewayCapturedVia.Poll, (await w.Db.GatewayPayments.AsNoTracking().SingleAsync()).CapturedVia);
    }

    // ---------------------------------------------------------------- expiry (AC16, AC17, PG-D21)

    [Fact]
    public async Task Expiry_ClosesTheQrFirst_ThenExpiresItWhenNothingWasPaid()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);

        w.Time.Advance(TimeSpan.FromMinutes(16));
        Assert.True(await w.Service.CheckAttemptAsync(attempt.Id));

        var expired = await w.AttemptAsync(attempt.Id);
        Assert.Equal(UpiPaymentAttemptStatus.Expired, expired.Status);
        Assert.Equal("Expired", expired.CloseReason);
        Assert.NotNull(expired.GatewayClosedAt);
        Assert.True(w.Gateway.Qrs[attempt.ProviderQrId!].Closed);
        Assert.True(w.Gateway.Calls.IndexOf("CloseQr") < w.Gateway.Calls.IndexOf("GetQr")); // close first, then read what was paid
    }

    [Fact]
    public async Task Expiry_WhenTheCustomerPaidAtTheLastSecond_TheFinalCheckConfirmsInsteadOfExpiring()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        w.Gateway.PayQr(attempt.ProviderQrId!, 1365m);

        w.Time.Advance(TimeSpan.FromMinutes(15));
        await w.Service.CheckAttemptAsync(attempt.Id);

        Assert.Equal(UpiPaymentAttemptStatus.Confirmed, (await w.AttemptAsync(attempt.Id)).Status);
        Assert.Equal(GatewayCapturedVia.FinalCheck, (await w.Db.GatewayPayments.AsNoTracking().SingleAsync()).CapturedVia);
    }

    [Fact]
    public async Task Expiry_WhenTheFinalCheckFails_StaysPending_RetriesEvery60Seconds_AndNeedsReviewAfter30Minutes()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        w.Gateway.Failure = GatewayErrorKind.Timeout;

        w.Time.Advance(TimeSpan.FromMinutes(16));
        Assert.False(await w.Service.CheckAttemptAsync(attempt.Id));
        var failing = await w.AttemptAsync(attempt.Id);
        Assert.Equal(UpiPaymentAttemptStatus.Pending, failing.Status); // never Expired on an error (AC17)
        Assert.Equal(1, failing.CheckFailures);
        Assert.Equal(w.Time.Now.AddSeconds(60), failing.NextCheckAt);

        w.Time.Advance(TimeSpan.FromMinutes(31));
        Assert.True(await w.Service.CheckAttemptAsync(attempt.Id));

        var review = await w.AttemptAsync(attempt.Id);
        Assert.Equal(UpiPaymentAttemptStatus.NeedsReview, review.Status);
        Assert.Null(review.ClosedAt);
        var note = await w.Db.Notifications.AsNoTracking().Include(n => n.Audiences).SingleAsync();
        Assert.Equal("payment.gateway-review", note.Type);
        Assert.Contains(note.Audiences, a => a.PermissionCode == "Payments.GatewayManage");
        // PG-D21: a new QR is allowed (NeedsReview is outside the Pending rule) and later money still follows PG-D5.
        w.Gateway.Failure = null;
        Assert.NotNull(await w.QrAsync(sale));
        w.Gateway.PayQr(attempt.ProviderQrId!, 1365m);
        var outcome = await w.ApplyAsync(attempt, w.Gateway.Payments.Values.Single());
        Assert.Equal(ApplyOutcomeKind.Applied, outcome.Kind);
        Assert.Equal(UpiPaymentAttemptStatus.Confirmed, (await w.AttemptAsync(attempt.Id)).Status);
    }

    // ---------------------------------------------------------------- manual vs gateway (PG-D10, AC19, AC20)

    [Fact]
    public async Task ManualConfirm_OnAGatewayAttempt_Is409GatewayAttempt_AndBooksNothing()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);

        await GatewayWorld.ProblemAsync(() => w.Upi.ConfirmAttemptAsync(sale.Id, attempt.Id, new ConfirmUpiAttemptInput("123456789012"), w.User.Id), 409, GatewayCodes.GatewayAttempt);

        Assert.Equal(0, await w.Db.SalesPayments.CountAsync());
    }

    [Fact]
    public async Task CancelByTheCashier_CancelsTheGatewayAttempt_AndClosesTheQrAtTheGateway()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);

        await w.Upi.CancelAttemptAsync(sale.Id, attempt.Id, w.User.Id);

        var cancelled = await w.AttemptAsync(attempt.Id);
        Assert.Equal(UpiPaymentAttemptStatus.Cancelled, cancelled.Status);
        Assert.Equal("Cashier", cancelled.CloseReason);
        Assert.True(w.Gateway.Qrs[attempt.ProviderQrId!].Closed);
        Assert.NotNull(cancelled.GatewayClosedAt);
    }

    [Fact]
    public async Task FallbackToTheShopQr_CancelsTheGatewayQr_IsAudited_AndTheGatewayReportOfTheSameUtrIsMatchedNotBookedTwice()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var gatewayQr = await w.QrAsync(sale);

        var manual = await w.Upi.CreateAttemptAsync(sale.Id, new CreateUpiAttemptInput(w.Bank.Id, 1365m), w.User.Id);
        Assert.Equal("FallbackToManual", (await w.AttemptAsync(gatewayQr.Id)).CloseReason);
        Assert.Contains(w.Db.AuditEvents.AsNoTracking().ToList(), e => e.Action == AuditActions.GatewayFallbackUsed && e.TargetId == gatewayQr.Id);
        await w.Upi.ConfirmAttemptAsync(sale.Id, manual!.Id, new ConfirmUpiAttemptInput("412345678901"), w.User.Id);

        // The customer had in fact paid the gateway QR (same UTR); the gateway reports it later (late money on a cancelled QR).
        var late = w.Gateway.PayQr(gatewayQr.ProviderQrId!, 1365m, "412345678901");
        var outcome = await w.ApplyAsync(gatewayQr, late);

        Assert.Equal(ApplyOutcomeKind.Matched, outcome.Kind);
        Assert.Equal(1, await w.Db.SalesPayments.CountAsync()); // AC20: no second sales payment
        var gp = await w.Db.GatewayPayments.AsNoTracking().SingleAsync();
        Assert.NotNull(gp.MatchedSalesPaymentId);
        Assert.Equal(0m, outcome.Excess);
        Assert.Equal(1365m, (await w.ReloadAsync(sale)).PaidAmount);
    }

    [Fact]
    public async Task ConnectionInTestMode_RecordsNothing_PgD20()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        var payment = w.Gateway.PayQr(attempt.ProviderQrId!, 1365m);
        w.Conn.Mode = GatewayConnectionMode.Test;
        await w.Db.SaveChangesAsync();

        var result = await w.DeliverAsync(RazorpayPayloads.QrCredited(attempt.ProviderQrId!, payment.ProviderPaymentId, 1365m), "evt_t");

        Assert.Equal(WebhookResultKind.TestIgnored, result.Kind);
        Assert.Equal(0, await w.Db.SalesPayments.CountAsync());
        Assert.Equal(0, await w.Db.GatewayPayments.CountAsync());
    }

    // ---------------------------------------------------------------- late, excess and wrong amounts (PG-D5, AC24, AC25)

    [Fact]
    public async Task PaymentAfterTheSaleWasPaidByCash_IsAllExcess_AndTheInvoiceDoesNotChange()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        await w.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(1365m, PaymentMethod.Cash, 1365m), w.User.Id);
        var payment = w.Gateway.PayQr(attempt.ProviderQrId!, 1365m);

        var outcome = await w.ApplyAsync(attempt, payment);

        Assert.Equal(ApplyOutcomeKind.Excess, outcome.Kind);
        Assert.Equal(1365m, outcome.Excess);
        var gp = await w.Db.GatewayPayments.AsNoTracking().SingleAsync();
        Assert.Equal(0m, gp.AppliedAmount);
        Assert.Equal(GatewayReviewStatus.Open, gp.ReviewStatus);
        Assert.Equal(1, await w.Db.SalesPayments.CountAsync()); // only the cash payment
        Assert.Equal(1365m, (await w.ReloadAsync(sale)).PaidAmount);
        Assert.Equal(UpiPaymentAttemptStatus.Cancelled, (await w.AttemptAsync(attempt.Id)).Status); // the QR was consumed, nothing was booked on it
        Assert.Contains(w.Db.AuditEvents.AsNoTracking().ToList(), e => e.Action == AuditActions.GatewayExcessCreated);
        Assert.Equal(1, await w.Db.PaymentReferenceClaims.CountAsync()); // the UTR stays claimed by the gateway payment even as excess
    }

    [Fact]
    public async Task PaymentAfterTheQrExpired_AppliesUpToTheDue_AndTheRestIsExcess()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        w.Time.Advance(TimeSpan.FromMinutes(16));
        await w.Service.CheckAttemptAsync(attempt.Id); // Expired
        var payment = w.Gateway.PayQr(attempt.ProviderQrId!, 1500m, "555555555555"); // overpaid, and late

        var outcome = await w.ApplyAsync(attempt, payment);

        Assert.Equal(1365m, outcome.Applied);
        Assert.Equal(135m, outcome.Excess);
        Assert.Equal(PaymentStatus.Paid, (await w.ReloadAsync(sale)).PaymentStatus);
        var gp = await w.Db.GatewayPayments.AsNoTracking().SingleAsync();
        Assert.Equal(GatewayReviewStatus.Open, gp.ReviewStatus);
        Assert.Equal(UpiPaymentAttemptStatus.Expired, (await w.AttemptAsync(attempt.Id)).Status); // history is not rewritten
    }

    [Fact]
    public async Task ApplyExcess_ToAnotherDueInvoiceOfTheSameCustomer_BooksIt_AndAWalkInOrAnotherCustomerIsRefused()
    {
        var w = await GatewayWorld.CreateAsync();
        var first = await w.CreditSaleAsync();
        var attempt = await w.QrAsync(first);
        await w.Sales.AddPaymentAsync(first.Id, new AddSalePaymentInput(1365m, PaymentMethod.Cash, 1365m), w.User.Id);
        var gp = (await w.ApplyAsync(attempt, w.Gateway.PayQr(attempt.ProviderQrId!, 1365m))).GatewayPaymentId!.Value;
        var second = await w.CreditSaleAsync();
        var other = await w.SaleAsync(); // walk-in customer

        await GatewayWorld.FailsAsync(() => w.Service.ApplyExcessAsync(gp, new ApplyExcessInput(other.Id, 100m, null, null), w.User.Id), "SalesInvoiceId");
        await GatewayWorld.FailsAsync(() => w.Service.ApplyExcessAsync(gp, new ApplyExcessInput(second.Id, 2000m, null, null), w.User.Id), "Amount");

        await w.Service.ApplyExcessAsync(gp, new ApplyExcessInput(second.Id, 1000m, "customer prepaid", null), w.User.Id);

        Assert.Equal(1000m, (await w.ReloadAsync(second)).PaidAmount);
        var row = await w.Db.GatewayPayments.AsNoTracking().SingleAsync();
        Assert.Equal(1000m, row.AppliedAmount);
        Assert.Equal(GatewayReviewStatus.Open, row.ReviewStatus); // 365 still waits
        var booked = await w.Db.SalesPayments.AsNoTracking().SingleAsync(p => p.GatewayPaymentId == gp);
        Assert.Equal(second.Id, booked.SalesInvoiceId);
        Assert.Equal(PaymentProvider.Razorpay, booked.Provider);

        await w.Service.ApplyExcessAsync(gp, new ApplyExcessInput(second.Id, 365m, null, null), w.User.Id);
        Assert.Equal(GatewayReviewStatus.Resolved, (await w.Db.GatewayPayments.AsNoTracking().SingleAsync()).ReviewStatus);
        await GatewayWorld.FailsAsync(() => w.Service.ApplyExcessAsync(gp, new ApplyExcessInput(second.Id, 1m, null, null), w.User.Id), "SalesInvoiceId"); // nothing left to apply, and nothing due either
    }

    // ---------------------------------------------------------------- cancel / return closes open items (edge cases)

    [Fact]
    public async Task CancellingTheSale_CancelsItsOpenGatewayQrAndLinks()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        var link = await w.LinkAsync(await w.SaleAsync(), 300m); // another sale's link is untouched
        var ownLink = await w.LinkAsync(sale, 500m);

        await w.Sales.CancelSaleAsync(sale.Id, w.User.Id);

        var a = await w.AttemptAsync(attempt.Id);
        Assert.Equal(UpiPaymentAttemptStatus.Cancelled, a.Status);
        Assert.Equal("SaleCancelled", a.CloseReason);
        w.Db.ChangeTracker.Clear();
        Assert.Equal(PaymentLinkStatus.Cancelled, (await w.Db.PaymentLinks.AsNoTracking().SingleAsync(l => l.Id == ownLink.Id)).Status);
        Assert.Equal(PaymentLinkStatus.Active, (await w.Db.PaymentLinks.AsNoTracking().SingleAsync(l => l.Id == link.Id)).Status);
    }

    [Fact]
    public async Task ReversingAGatewayPayment_IsRefused_PaymentId()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        await w.ApplyAsync(attempt, w.Gateway.PayQr(attempt.ProviderQrId!, 1365m));
        var booked = await w.Db.SalesPayments.AsNoTracking().SingleAsync();

        var message = await GatewayWorld.FailsAsync(() => w.Sales.ReversePaymentAsync(sale.Id, booked.Id, new ReversePaymentInput("mistake"), w.User.Id), "PaymentId");

        Assert.Contains("gateway", message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1365m, (await w.ReloadAsync(sale)).PaidAmount);
    }
}
