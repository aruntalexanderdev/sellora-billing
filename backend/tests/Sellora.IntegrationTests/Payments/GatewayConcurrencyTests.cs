using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Data;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;

namespace Sellora.IntegrationTests.Payments;

/// <summary>
/// The payment gateway under real PostgreSQL locks (docs/features/payment-gateway.md: AC12..AC36, PG-D17, PG-D19, PG-D40, rule 11): the paths the in-memory provider cannot show.
/// Races are made deterministic with <see cref="LockRace"/>: a gate holds the invoice row (the first lock every money path takes), the writers are started one at a time and
/// each is waited on until it queues behind the gate, then the gate is released and they run in queue order.
/// </summary>
[Collection(PostgresCollection.Name)]
public class GatewayConcurrencyTests(PostgresFixture postgres)
{
    private const string InvoiceLock = """%FROM "SalesInvoices"%FOR UPDATE%""";

    // ---- (1) webhook and status poll apply the same provider payment ------------------------------------------------------

    [Fact]
    public async Task ApplyGatewayPayment_WebhookAndPollReportTheSamePaymentTogether_OneGatewayPaymentOneSalesPaymentTheOtherIsDuplicate()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var (invoiceId, attempt) = await world.NewQrAsync(1000m);
        world.Pay(attempt, 1000m, "pay_race_1");
        var (body, signature) = world.Signed(PgPayloads.QrCredited(attempt.ProviderQrId!, "pay_race_1", 1000m, UpiWorld.Utr1));

        WebhookResult? hook = null;
        var polled = false;
        await using var race = await LockRace.BeginAsync(database, LockRace.LockRow("SalesInvoices", "Id", invoiceId));
        var webhook = await race.StartAsync("webhook", async db => hook = await world.Webhooks(db).HandleAsync("razorpay", world.ConnectionId, body, signature, "evt_race_1"));
        await race.WaitBlockedAsync(webhook, InvoiceLock);
        var poll = await race.StartAsync("poll", async db => polled = await world.Gateway(db).CheckAttemptAsync(attempt.Id));
        await race.WaitBlockedAsync(poll, InvoiceLock);

        var outcomes = await race.ReleaseAsync();

        Assert.All(outcomes, Assert.Null);
        // whichever got the invoice first booked it; the other found it already booked
        Assert.True((hook!.Kind == WebhookResultKind.Applied && !polled) || (hook.Kind == WebhookResultKind.Duplicate && polled), $"webhook {hook.Kind}, poll changed={polled}");
        await AssertBookedOnceAsync(database, invoiceId, attempt.Id, 1000m);
        await GatewayValidation.AssertCleanAsync(database, "after a webhook and a poll applied the same payment");
    }

    [Fact]
    public async Task ApplyGatewayPayment_SixConcurrentReportsOfTheSamePayment_ExactlyOneAppliedTheRestDuplicate()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var (invoiceId, attempt) = await world.NewQrAsync(1000m);
        var payment = world.Pay(attempt, 1000m, "pay_race_6");
        using var start = new Barrier(6);

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            await using var db = database.CreateDbContext();
            start.SignalAndWait();
            return await world.Gateway(db).ApplyGatewayPaymentAsync(world.ConnectionId, new GatewayPaymentSource(attempt.Id, null), payment, GatewayCapturedVia.Poll);
        })));

        Assert.Equal(1, results.Count(r => r.Kind == ApplyOutcomeKind.Applied));
        Assert.Equal(5, results.Count(r => r.Kind == ApplyOutcomeKind.Duplicate));
        Assert.Single(results.Select(r => r.GatewayPaymentId).Distinct());
        await AssertBookedOnceAsync(database, invoiceId, attempt.Id, 1000m);
        await GatewayValidation.AssertCleanAsync(database, "after six concurrent reports");
    }

    // ---- (2) the same webhook event delivered twice ------------------------------------------------------------------------

    [Fact]
    public async Task HandleWebhook_SameEventQueuedTwiceBehindTheInvoice_OneStoredEventOnePaymentTheSecondIsDuplicate()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var (invoiceId, attempt) = await world.NewQrAsync(1000m);
        world.Pay(attempt, 1000m, "pay_evt_1");
        var (body, signature) = world.Signed(PgPayloads.QrCredited(attempt.ProviderQrId!, "pay_evt_1", 1000m, UpiWorld.Utr1));

        var kinds = new WebhookResultKind?[2];
        await using var race = await LockRace.BeginAsync(database, LockRace.LockRow("SalesInvoices", "Id", invoiceId));
        var first = await race.StartAsync("delivery-1", async db => kinds[0] = (await world.Webhooks(db).HandleAsync("razorpay", world.ConnectionId, body, signature, "evt_same")).Kind);
        await race.WaitBlockedAsync(first, InvoiceLock);
        var second = await race.StartAsync("delivery-2", async db => kinds[1] = (await world.Webhooks(db).HandleAsync("razorpay", world.ConnectionId, body, signature, "evt_same")).Kind);
        await race.WaitBlockedAsync(second, InvoiceLock);

        var outcomes = await race.ReleaseAsync();

        Assert.All(outcomes, Assert.Null);
        Assert.Equal(new WebhookResultKind?[] { WebhookResultKind.Applied, WebhookResultKind.Duplicate }, kinds);
        await using var check = database.CreateDbContext();
        var stored = await check.GatewayWebhookEvents.SingleAsync(e => e.ProviderEventId == "evt_same");
        Assert.Contains(stored.Outcome, new[] { GatewayWebhookOutcome.Applied, GatewayWebhookOutcome.Duplicate }); // see the report: the second delivery's mark may overwrite Applied
        Assert.NotNull(stored.GatewayPaymentId);
        await AssertBookedOnceAsync(database, invoiceId, attempt.Id, 1000m);
    }

    [Fact]
    public async Task HandleWebhook_UncommittedRowWithTheSameEventIdHeldByAnotherRequest_WaitsThenAnswersDuplicateAndStoresNoSecondEvent()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var (invoiceId, attempt) = await world.NewQrAsync(1000m);
        world.Pay(attempt, 1000m, "pay_evt_2");
        var (body, signature) = world.Signed(PgPayloads.QrCredited(attempt.ProviderQrId!, "pay_evt_2", 1000m, UpiWorld.Utr1));

        // The other request has inserted the event but not committed: this one passes the "already stored?" read, then waits on the unique index.
        await using var race = await LockRace.BeginAsync(database, gate => gate.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "GatewayWebhookEvents" ("Id","CompanyId","ConnectionId","Provider","ProviderEventId","EventType","PayloadSha256","Outcome","ReceivedAt","Attempts")
            VALUES (gen_random_uuid(), {0}, {1}, 'Razorpay', 'evt_insert_race', 'qr_code.credited', repeat('a',64), 'Applied', now(), 1)
            """, Sellora.Domain.Companies.DefaultTenant.CompanyId, world.ConnectionId));
        WebhookResult? result = null;
        var writer = await race.StartAsync("delivery", async db => result = await world.Webhooks(db).HandleAsync("razorpay", world.ConnectionId, body, signature, "evt_insert_race"));
        await race.WaitBlockedAsync(writer, """%INSERT INTO "GatewayWebhookEvents"%""");

        var outcomes = await race.ReleaseAsync(commit: true);

        Assert.Null(outcomes[0]);
        Assert.Equal(WebhookResultKind.Duplicate, result!.Kind);
        await using var check = database.CreateDbContext();
        Assert.Equal(1, await check.GatewayWebhookEvents.CountAsync(e => e.ProviderEventId == "evt_insert_race"));
        Assert.Equal(0, await check.GatewayPayments.CountAsync(g => g.SalesInvoiceId == invoiceId)); // the winner owns the processing; nothing was booked by the loser
    }

    [Fact]
    public async Task HandleWebhook_EightParallelDeliveriesOfEachOfThreeEvents_OneStoredEventPerIdAndNoDeliveryThrows()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var sales = new List<(Guid InvoiceId, UpiPaymentAttempt Attempt, string Body, string Signature, string EventId)>();
        for (var i = 1; i <= 3; i++)
        {
            var (invoiceId, attempt) = await world.NewQrAsync(1000m);
            world.Pay(attempt, 1000m, $"pay_par_{i}", utr: $"40000000010{i}");
            var (body, signature) = world.Signed(PgPayloads.QrCredited(attempt.ProviderQrId!, $"pay_par_{i}", 1000m, $"40000000010{i}"));
            sales.Add((invoiceId, attempt, System.Text.Encoding.UTF8.GetString(body), signature, $"evt_par_{i}"));
        }
        using var start = new Barrier(24);

        var results = await Task.WhenAll(sales.SelectMany(s => Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            await using var db = database.CreateDbContext();
            var bytes = System.Text.Encoding.UTF8.GetBytes(s.Body);
            start.SignalAndWait();
            return (s.EventId, (await world.Webhooks(db).HandleAsync("razorpay", world.ConnectionId, bytes, s.Signature, s.EventId)).Kind);
        }))));

        await using var check = database.CreateDbContext();
        foreach (var s in sales)
        {
            Assert.Equal(1, await check.GatewayWebhookEvents.CountAsync(e => e.ProviderEventId == s.EventId));
            Assert.Equal(1, results.Count(r => r.EventId == s.EventId && r.Kind == WebhookResultKind.Applied));
            await AssertBookedOnceAsync(database, s.InvoiceId, s.Attempt.Id, 1000m);
        }
        await GatewayValidation.AssertCleanAsync(database, "after parallel webhook deliveries");
    }

    // ---- (3) two job instances claim due rows -------------------------------------------------------------------------------

    [Fact]
    public async Task RunOnce_TwoJobInstancesWithOneDueRowLockedByAnotherTransaction_EachFreeRowCheckedOnceAndTheLockedRowSkipped()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var attempts = new List<UpiPaymentAttempt>();
        for (var i = 0; i < 6; i++) attempts.Add((await world.NewQrAsync(100m + i)).Attempt);
        world.Clock.Advance(TimeSpan.FromMinutes(1)); // NextCheckAt (creation + 30 s) is now due for all six
        var locked = attempts[0];

        await using (var race = await LockRace.BeginAsync(database, LockRace.LockRow("UpiPaymentAttempts", "Id", locked.Id)))
        {
            // both instances run while one row is held by an open transaction: FOR UPDATE SKIP LOCKED must pass it by instead of waiting
            await Task.WhenAll(world.NewJob().RunOnceAsync(CancellationToken.None), world.NewJob().RunOnceAsync(CancellationToken.None)).WaitAsync(LockRace.BlockTimeout);
            await race.ReleaseAsync();
        }

        foreach (var a in attempts.Skip(1)) Assert.Equal(1, world.Fake.Reads(a.ProviderQrId!));
        Assert.Equal(0, world.Fake.Reads(locked.ProviderQrId!));

        await world.NewJob().RunOnceAsync(CancellationToken.None); // the released row is the only one still due (the others were rescheduled 30 s ahead)
        Assert.Equal(1, world.Fake.Reads(locked.ProviderQrId!));
        foreach (var a in attempts.Skip(1)) Assert.Equal(1, world.Fake.Reads(a.ProviderQrId!));
    }

    [Fact]
    public async Task RunOnce_TwoJobInstancesRunTogetherOverTwentyDueRows_EachRowCheckedExactlyOnce()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var attempts = new List<UpiPaymentAttempt>();
        for (var i = 0; i < 20; i++) attempts.Add((await world.NewQrAsync(100m + i)).Attempt);
        world.Clock.Advance(TimeSpan.FromMinutes(1));
        var jobs = new[] { world.NewJob(), world.NewJob() };
        using var start = new Barrier(2);

        await Task.WhenAll(jobs.Select(j => Task.Run(() =>
        {
            start.SignalAndWait();
            return j.RunOnceAsync(CancellationToken.None);
        })));

        foreach (var a in attempts) Assert.Equal(1, world.Fake.Reads(a.ProviderQrId!));
        await using var check = database.CreateDbContext();
        Assert.All(await check.UpiPaymentAttempts.Where(a => a.Provider == PaymentProvider.Razorpay).ToListAsync(), a =>
        {
            Assert.Equal(UpiPaymentAttemptStatus.Pending, a.Status);
            Assert.True(a.NextCheckAt > world.Clock.GetUtcNow()); // rescheduled, no longer due
        });
    }

    [Fact]
    public async Task RunOnce_DueQrAlreadyPaidAtTheGateway_ConfirmsItOnceEvenWhenTwoJobInstancesRun()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var (invoiceId, attempt) = await world.NewQrAsync(1000m);
        world.Pay(attempt, 1000m, "pay_job_1");
        world.Clock.Advance(TimeSpan.FromMinutes(1));

        await Task.WhenAll(world.NewJob().RunOnceAsync(CancellationToken.None), world.NewJob().RunOnceAsync(CancellationToken.None));

        await AssertBookedOnceAsync(database, invoiceId, attempt.Id, 1000m);
        await GatewayValidation.AssertCleanAsync(database, "after two job instances");
    }

    // ---- (4) manual fallback confirm vs gateway report with the same UTR (PG-D19, PG-D40) ------------------------------------

    [Fact]
    public async Task ApplyGatewayPayment_ManualConfirmOfTheSameUtrWinsTheInvoice_GatewayPaymentIsMatchedAndNothingIsBookedTwice()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var (invoiceId, gatewayAttempt, manual, payment) = await FallbackSetupAsync(world);

        ApplyOutcome? applied = null;
        await using var race = await LockRace.BeginAsync(database, LockRace.LockRow("SalesInvoices", "Id", invoiceId));
        var confirm = await race.StartAsync("manual-confirm", db => world.Manual(db).ConfirmAttemptAsync(invoiceId, manual.Id, new ConfirmUpiAttemptInput(UpiWorld.Utr1), world.UserId));
        await race.WaitBlockedAsync(confirm, InvoiceLock);
        var report = await race.StartAsync("gateway-report", async db => applied = await world.Gateway(db).ApplyGatewayPaymentAsync(
            world.ConnectionId, new GatewayPaymentSource(gatewayAttempt.Id, null), payment, GatewayCapturedVia.Webhook));
        await race.WaitBlockedAsync(report, InvoiceLock);

        var outcomes = await race.ReleaseAsync();

        Assert.All(outcomes, Assert.Null);
        Assert.Equal(ApplyOutcomeKind.Matched, applied!.Kind);
        await using var check = database.CreateDbContext();
        var manualPayment = await check.SalesPayments.SingleAsync(p => p.SalesInvoiceId == invoiceId && p.Kind == PaymentEntryKind.Payment);
        Assert.Null(manualPayment.GatewayPaymentId);
        var gp = await check.GatewayPayments.SingleAsync(g => g.SalesInvoiceId == invoiceId);
        Assert.Equal((manualPayment.Id, 0m, GatewayReviewStatus.Resolved), (gp.MatchedSalesPaymentId, gp.AppliedAmount, gp.ReviewStatus));
        Assert.Equal(1000m, (await check.SalesInvoices.SingleAsync(i => i.Id == invoiceId)).PaidAmount);
        var claim = await check.PaymentReferenceClaims.SingleAsync(c => c.Reference == UpiWorld.Utr1 && c.ReleasedAt == null);
        Assert.Equal(manualPayment.Id, claim.SalesPaymentId);
        var paymentIds = await check.SalesPayments.Where(p => p.SalesInvoiceId == invoiceId).Select(p => p.Id).ToListAsync();
        Assert.Equal(1, await check.FinancialTransactions.CountAsync(t => t.SalesPaymentId != null && paymentIds.Contains((Guid)t.SalesPaymentId)));
        await GatewayValidation.AssertCleanAsync(database, "after the manual confirm won the UTR");
    }

    [Fact]
    public async Task ConfirmAttempt_GatewayReportOfTheSameUtrWinsTheInvoice_ManualConfirmIsRefusedAndThePaymentIsBookedOnce()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var (invoiceId, gatewayAttempt, manual, payment) = await FallbackSetupAsync(world);

        ApplyOutcome? applied = null;
        await using var race = await LockRace.BeginAsync(database, LockRace.LockRow("SalesInvoices", "Id", invoiceId));
        var report = await race.StartAsync("gateway-report", async db => applied = await world.Gateway(db).ApplyGatewayPaymentAsync(
            world.ConnectionId, new GatewayPaymentSource(gatewayAttempt.Id, null), payment, GatewayCapturedVia.Webhook));
        await race.WaitBlockedAsync(report, InvoiceLock);
        var confirm = await race.StartAsync("manual-confirm", db => world.Manual(db).ConfirmAttemptAsync(invoiceId, manual.Id, new ConfirmUpiAttemptInput(UpiWorld.Utr1), world.UserId));
        await race.WaitBlockedAsync(confirm, InvoiceLock);

        var outcomes = await race.ReleaseAsync();

        Assert.Null(outcomes[0]);
        Assert.IsType<DomainValidationException>(outcomes[1]); // the sale is already paid in full (and the UTR is claimed): the typed UTR cannot book it again
        Assert.Equal(ApplyOutcomeKind.Applied, applied!.Kind);
        await using var check = database.CreateDbContext();
        var gp = await check.GatewayPayments.SingleAsync(g => g.SalesInvoiceId == invoiceId);
        var booked = await check.SalesPayments.SingleAsync(p => p.SalesInvoiceId == invoiceId && p.Kind == PaymentEntryKind.Payment);
        Assert.Equal((gp.Id, 1000m), (booked.GatewayPaymentId, booked.Amount));
        Assert.Equal(1000m, (await check.SalesInvoices.SingleAsync(i => i.Id == invoiceId)).PaidAmount);
        Assert.Equal(gp.Id, (await check.PaymentReferenceClaims.SingleAsync(c => c.Reference == UpiWorld.Utr1 && c.ReleasedAt == null)).GatewayPaymentId);
        Assert.Equal(UpiPaymentAttemptStatus.Pending, (await check.UpiPaymentAttempts.SingleAsync(a => a.Id == manual.Id)).Status); // the unused manual QR stays for the cashier to cancel
        await GatewayValidation.AssertCleanAsync(database, "after the gateway report won the UTR");
    }

    // ---- (5) refund caps under concurrent requests (PG-D17) -----------------------------------------------------------------

    [Fact]
    public async Task RequestRefund_FourConcurrentExcessRefundsOf200AgainstAnExcessOf500_OnlyTwoAreAcceptedAndTheTotalNeverExceedsTheCap()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var (invoiceId, attempt) = await world.NewQrAsync(1000m);
        var outcome = await world.ApplyAsync(attempt, world.Pay(attempt, 1500m, "pay_excess_1")); // 1000 booked, 500 excess
        Assert.Equal((ApplyOutcomeKind.Applied, 500m), (outcome.Kind, outcome.Excess)); // 1000 booked + 500 excess is Applied with Excess = 500 (Excess kind = nothing applied)
        var paymentId = outcome.GatewayPaymentId!.Value;

        await using var race = await LockRace.BeginAsync(database, LockRace.LockRow("SalesInvoices", "Id", invoiceId));
        for (var i = 1; i <= 4; i++)
        {
            var writer = await race.StartAsync($"refund-{i}", db => world.Refunds(db).RequestAsync(invoiceId,
                new RequestGatewayRefundInput(paymentId, 200m, GatewayRefundPurpose.Excess, null, "customer paid too much", null, null), world.UserId));
            await race.WaitBlockedAsync(writer, InvoiceLock);
        }

        var outcomes = await race.ReleaseAsync();

        Assert.Equal(2, outcomes.Count(o => o is null));
        Assert.All(outcomes.Where(o => o is not null), o => Assert.Equal("Amount", Assert.IsType<DomainValidationException>(o).Field));
        await using var check = database.CreateDbContext();
        var gp = await check.GatewayPayments.SingleAsync(g => g.Id == paymentId);
        var refunds = await check.GatewayRefunds.Where(r => r.GatewayPaymentId == paymentId).ToListAsync();
        Assert.Equal(2, refunds.Count);
        Assert.All(refunds, r => Assert.Equal(GatewayRefundStatus.Processed, r.Status));
        Assert.Equal((400m, 400m), (gp.RefundedAmount, gp.ExcessRefundedAmount));
        Assert.True(gp.RefundedAmount <= gp.Amount && gp.ExcessRefundedAmount <= gp.Amount - gp.AppliedAmount);
        Assert.Equal(2, world.Fake.CallCount("CreateRefund")); // a refused request never reaches the gateway
        await GatewayValidation.AssertCleanAsync(database, "after concurrent excess refunds");
    }

    [Fact]
    public async Task RequestRefund_TwoConcurrentReversalsOfTheSamePayment_OneIsAcceptedTheOtherRefusedAndOnlyOneReversalIsBooked()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var (invoiceId, attempt) = await world.NewQrAsync(1000m);
        var outcome = await world.ApplyAsync(attempt, world.Pay(attempt, 1000m, "pay_rev_1"));
        var paymentId = outcome.GatewayPaymentId!.Value;

        await using var race = await LockRace.BeginAsync(database, LockRace.LockRow("SalesInvoices", "Id", invoiceId));
        for (var i = 1; i <= 2; i++)
        {
            var writer = await race.StartAsync($"reverse-{i}", db => world.Refunds(db).RequestAsync(invoiceId,
                new RequestGatewayRefundInput(paymentId, 1000m, GatewayRefundPurpose.PaymentReversal, null, "wrong sale", null, null), world.UserId));
            await race.WaitBlockedAsync(writer, InvoiceLock);
        }

        var outcomes = await race.ReleaseAsync();

        Assert.Equal(1, outcomes.Count(o => o is null));
        Assert.IsType<DomainValidationException>(outcomes.Single(o => o is not null));
        await using var check = database.CreateDbContext();
        Assert.Equal(1, await check.SalesPayments.CountAsync(p => p.SalesInvoiceId == invoiceId && p.Kind == PaymentEntryKind.Reversal));
        Assert.Equal(0m, (await check.SalesInvoices.SingleAsync(i => i.Id == invoiceId)).PaidAmount);
        var gp = await check.GatewayPayments.SingleAsync(g => g.Id == paymentId);
        Assert.Equal((1000m, 1000m, 0m), (gp.RefundedAmount, gp.AppliedAmount, GatewayPaymentMath.Excess(gp))); // PG-D46: gross applied, no phantom excess
        await GatewayValidation.AssertCleanAsync(database, "after concurrent reversals");
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------------

    /// <summary>A sale whose gateway QR was paid at the gateway (UTR 1) and whose cashier fell back to the shop QR (a manual attempt for the same amount, same UTR typed later).</summary>
    private static async Task<(Guid InvoiceId, UpiPaymentAttempt GatewayAttempt, UpiPaymentAttempt Manual, GatewayPaymentInfo Payment)> FallbackSetupAsync(GatewayPgWorld world)
    {
        var (invoiceId, gatewayAttempt) = await world.NewQrAsync(1000m);
        var payment = world.Pay(gatewayAttempt, 1000m, "pay_utr_1", UpiWorld.Utr1);
        var manual = await world.Upi.CreateAttemptAsync(world.Database, invoiceId, 1000m, world.Clock); // closes the Pending gateway QR (PG-D10)
        await using var db = world.Database.CreateDbContext();
        Assert.Equal(UpiPaymentAttemptStatus.Cancelled, (await db.UpiPaymentAttempts.SingleAsync(a => a.Id == gatewayAttempt.Id)).Status);
        return (invoiceId, gatewayAttempt, manual, payment);
    }

    /// <summary>One gateway payment of <paramref name="amount"/>, one booked sales payment linked to it, the invoice paid once, the attempt Confirmed.</summary>
    private static async Task AssertBookedOnceAsync(TestDatabase database, Guid invoiceId, Guid attemptId, decimal amount)
    {
        await using var check = database.CreateDbContext();
        var gp = await check.GatewayPayments.SingleAsync(g => g.SalesInvoiceId == invoiceId);
        var payments = await check.SalesPayments.Where(p => p.SalesInvoiceId == invoiceId).ToListAsync();
        var booked = Assert.Single(payments);
        Assert.Equal((gp.Id, PaymentEntryKind.Payment, amount), (booked.GatewayPaymentId, booked.Kind, booked.Amount));
        Assert.Equal((amount, 0m, GatewayReviewStatus.None), (gp.AppliedAmount, gp.Amount - gp.AppliedAmount, gp.ReviewStatus));
        Assert.Equal(amount, (await check.SalesInvoices.SingleAsync(i => i.Id == invoiceId)).PaidAmount);
        Assert.Equal(1, await check.FinancialTransactions.CountAsync(t => t.SalesPaymentId == booked.Id));
        var attempt = await check.UpiPaymentAttempts.SingleAsync(a => a.Id == attemptId);
        Assert.Equal((UpiPaymentAttemptStatus.Confirmed, booked.Id), (attempt.Status, attempt.ConfirmedSalesPaymentId));
    }
}
