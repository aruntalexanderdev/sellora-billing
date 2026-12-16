using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;

namespace Sellora.IntegrationTests.Payments;

/// <summary>
/// The final check of an expired gateway QR on PostgreSQL (docs/features/payment-gateway.md: PG-D4, PG-D21): a failing gateway is retried every minute for 30 minutes after
/// expiry, then the attempt needs a person. The service and the job take a <see cref="TimeProvider"/>, so the tests move a <see cref="ManualClock"/> instead of waiting.
/// </summary>
[Collection(PostgresCollection.Name)]
public class GatewayFinalCheckTests(PostgresFixture postgres)
{
    /// <summary>PostgreSQL <c>timestamptz</c> keeps microseconds and Npgsql truncates the 100 ns ticks of a <see cref="DateTimeOffset"/> on write: compare at that precision (the 30-minute rule itself is unchanged).</summary>
    private static DateTimeOffset Micro(DateTimeOffset value) => new(value.Ticks - value.Ticks % 10, value.Offset);

    private static async Task<UpiPaymentAttempt> ReloadAsync(TestDatabase database, Guid attemptId)
    {
        await using var db = database.CreateDbContext();
        return await db.UpiPaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId);
    }

    [Fact]
    public async Task RunOnce_GatewayFailsFromBeforeExpiry_RetriesEveryMinuteThenNeedsReviewExactlyThirtyMinutesAfterExpiry()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var (invoiceId, attempt) = await world.NewQrAsync(1000m);
        world.Fake.Failure = GatewayErrorKind.Unreachable;
        var job = world.NewJob();

        UpiPaymentAttempt current = attempt;
        for (var minute = 1; minute <= 60 && current.Status == UpiPaymentAttemptStatus.Pending; minute++)
        {
            world.Clock.Advance(TimeSpan.FromMinutes(1));
            await job.RunOnceAsync(CancellationToken.None);
            current = await ReloadAsync(database, attempt.Id);
        }

        Assert.Equal(UpiPaymentAttemptStatus.NeedsReview, current.Status);
        Assert.Equal(TimeSpan.FromMinutes(30), Micro(world.Clock.GetUtcNow()) - Micro(attempt.ExpiresAt)); // retried until, and only until, 30 minutes after expiry
        Assert.Null(current.NextCheckAt);
        Assert.Null(current.ClosedAt); // NeedsReview is outside the one-Pending index and is not "closed"
        Assert.True(current.CheckFailures >= 30, $"CheckFailures {current.CheckFailures}");
        Assert.False(string.IsNullOrEmpty(current.LastCheckError));
        await using (var db = database.CreateDbContext())
        {
            Assert.Equal(1, await db.Notifications.CountAsync(n => n.DedupKey == $"gw-review:attempt:{attempt.Id}"));
            Assert.Equal(0, await db.GatewayPayments.CountAsync());
            Assert.Equal(0m, (await db.SalesInvoices.SingleAsync(i => i.Id == invoiceId)).PaidAmount);
        }

        // a person can start over: a new QR is allowed while the old one waits for review, and the job no longer polls the reviewed one
        world.Fake.Failure = null;
        var readsBefore = world.Fake.Reads(attempt.ProviderQrId!);
        await using (var db = database.CreateDbContext())
        {
            var fresh = await world.Gateway(db).CreateQrAsync(invoiceId, new CreateGatewayQrInput(null, null), world.UserId);
            Assert.Equal(UpiPaymentAttemptStatus.Pending, fresh!.Status);
        }
        world.Clock.Advance(TimeSpan.FromMinutes(5));
        await job.RunOnceAsync(CancellationToken.None);
        Assert.Equal(readsBefore, world.Fake.Reads(attempt.ProviderQrId!));
        await GatewayValidation.AssertCleanAsync(database, "after a QR needed review");
    }

    [Fact]
    public async Task CheckAttempt_GatewayStillFailingJustBeforeTheThirtyMinuteLimit_StaysPendingWithBackoff()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var (_, attempt) = await world.NewQrAsync(1000m);
        world.Fake.Failure = GatewayErrorKind.Timeout;

        world.Clock.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromMinutes(29) + TimeSpan.FromSeconds(59)); // 1 s short of ExpiresAt + 30 min
        await using (var db = database.CreateDbContext()) Assert.False(await world.Gateway(db).CheckAttemptAsync(attempt.Id));

        var row = await ReloadAsync(database, attempt.Id);
        Assert.Equal(UpiPaymentAttemptStatus.Pending, row.Status);
        Assert.Equal((1, Micro(world.Clock.GetUtcNow().AddSeconds(60))), (row.CheckFailures, row.NextCheckAt));

        world.Clock.Advance(TimeSpan.FromSeconds(1));
        await using (var db = database.CreateDbContext()) Assert.True(await world.Gateway(db).CheckAttemptAsync(attempt.Id));
        Assert.Equal(UpiPaymentAttemptStatus.NeedsReview, (await ReloadAsync(database, attempt.Id)).Status);
    }

    [Fact]
    public async Task CheckAttempt_GatewayRecoversInsideTheRetryWindowAndReportsAPayment_BooksItViaFinalCheckAndConfirms()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var (invoiceId, attempt) = await world.NewQrAsync(1000m);
        world.Pay(attempt, 1000m, "pay_late_1"); // the customer paid inside the QR's validity; Sellora just could not ask the gateway
        world.Fake.Failure = GatewayErrorKind.Unreachable;
        world.Clock.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromMinutes(10));
        await using (var db = database.CreateDbContext()) Assert.False(await world.Gateway(db).CheckAttemptAsync(attempt.Id));
        Assert.Equal(UpiPaymentAttemptStatus.Pending, (await ReloadAsync(database, attempt.Id)).Status);

        world.Fake.Failure = null;
        world.Clock.Advance(TimeSpan.FromMinutes(1));
        await using (var db = database.CreateDbContext()) Assert.True(await world.Gateway(db).CheckAttemptAsync(attempt.Id));

        await using var check = database.CreateDbContext();
        var gp = await check.GatewayPayments.SingleAsync(g => g.SalesInvoiceId == invoiceId);
        Assert.Equal((GatewayCapturedVia.FinalCheck, 1000m), (gp.CapturedVia, gp.AppliedAmount));
        var saved = await ReloadAsync(database, attempt.Id);
        Assert.Equal(UpiPaymentAttemptStatus.Confirmed, saved.Status);
        Assert.NotNull(saved.GatewayClosedAt);
        Assert.Equal(1000m, (await check.SalesInvoices.SingleAsync(i => i.Id == invoiceId)).PaidAmount);
        await GatewayValidation.AssertCleanAsync(database, "after a final check booked a late report");
    }

    [Fact]
    public async Task CheckAttempt_ExpiredWithAHealthyGatewayAndNoPayment_ClosesTheQrAtTheGatewayThenExpires()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var (_, attempt) = await world.NewQrAsync(1000m);
        world.Clock.Advance(TimeSpan.FromMinutes(15));

        await using (var db = database.CreateDbContext()) Assert.True(await world.Gateway(db).CheckAttemptAsync(attempt.Id));

        var row = await ReloadAsync(database, attempt.Id);
        Assert.Equal((UpiPaymentAttemptStatus.Expired, "Expired"), (row.Status, row.CloseReason));
        Assert.NotNull(row.GatewayClosedAt);
        Assert.Null(row.NextCheckAt);
        Assert.Equal(1, world.Fake.CallCount("CloseQr")); // closed first, then read: nothing can be paid after the final check
    }

    [Fact]
    public async Task ApplyGatewayPayment_MoneyArrivesOnAQrThatNeedsReview_ConfirmsTheAttemptAndBooksThePayment()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);
        var (invoiceId, attempt) = await world.NewQrAsync(1000m);
        world.Fake.Failure = GatewayErrorKind.Unreachable;
        world.Clock.Advance(TimeSpan.FromMinutes(45));
        await using (var db = database.CreateDbContext()) Assert.True(await world.Gateway(db).CheckAttemptAsync(attempt.Id));
        Assert.Equal(UpiPaymentAttemptStatus.NeedsReview, (await ReloadAsync(database, attempt.Id)).Status);
        world.Fake.Failure = null;

        var outcome = await world.ApplyAsync(attempt, world.Pay(attempt, 1000m, "pay_review_1"));

        Assert.Equal(ApplyOutcomeKind.Applied, outcome.Kind);
        Assert.Equal(UpiPaymentAttemptStatus.Confirmed, (await ReloadAsync(database, attempt.Id)).Status);
        await using var check = database.CreateDbContext();
        Assert.Equal(1000m, (await check.SalesInvoices.SingleAsync(i => i.Id == invoiceId)).PaidAmount);
        await GatewayValidation.AssertCleanAsync(database, "after money arrived on a reviewed QR");
    }
}
