using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;

namespace Sellora.IntegrationTests.Payments;

/// <summary>
/// The shipped validation script (G2..G10 of <c>20261215083037_AddPaymentGateway.validation.sql</c>) on a realistic gateway day, produced only through the services:
/// a webhook-applied payment, an excess with a part refund, a reversal, and a payment matched to a manual UTR (docs/features/payment-gateway.md, Database design; PG-D19).
/// </summary>
[Collection(PostgresCollection.Name)]
public class GatewayValidationScenarioTests(PostgresFixture postgres)
{
    [Fact]
    public async Task ValidationScript_AfterAppliedExcessRefundReversalAndMatchedPayments_ReturnsNoRowsAndTheMoneyAddsUp()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var world = await GatewayPgWorld.CreateAsync(database);

        // applied: delivered by webhook, then delivered again
        var (appliedInvoice, appliedAttempt) = await world.NewQrAsync(1000m);
        world.Pay(appliedAttempt, 1000m, "pay_day_applied", "400000000011");
        var (body, signature) = world.Signed(PgPayloads.QrCredited(appliedAttempt.ProviderQrId!, "pay_day_applied", 1000m, "400000000011"));
        await using (var db = database.CreateDbContext()) Assert.Equal(WebhookResultKind.Applied, (await world.Webhooks(db).HandleAsync("razorpay", world.ConnectionId, body, signature, "evt_day_1")).Kind);
        await using (var db = database.CreateDbContext()) Assert.Equal(WebhookResultKind.Duplicate, (await world.Webhooks(db).HandleAsync("razorpay", world.ConnectionId, body, signature, "evt_day_2")).Kind);

        // excess: 1500 paid on a 1000 sale, 200 of the 500 excess refunded
        var (excessInvoice, excessAttempt) = await world.NewQrAsync(1000m);
        var excess = await world.ApplyAsync(excessAttempt, world.Pay(excessAttempt, 1500m, "pay_day_excess", "400000000012"));
        Assert.Equal((ApplyOutcomeKind.Applied, 500m), (excess.Kind, excess.Excess)); // Excess kind means NOTHING was applied; 1000 booked + 500 left over is Applied with Excess = 500
        await using (var db = database.CreateDbContext())
        {
            var refund = await world.Refunds(db).RequestAsync(excessInvoice, new RequestGatewayRefundInput(excess.GatewayPaymentId!.Value, 200m, GatewayRefundPurpose.Excess, null, "customer overpaid", null, null), world.UserId);
            Assert.Equal(GatewayRefundStatus.Processed, refund!.Status);
        }

        // refund: a paid sale reversed
        var (reversedInvoice, reversedAttempt) = await world.NewQrAsync(1000m);
        var reversed = await world.ApplyAsync(reversedAttempt, world.Pay(reversedAttempt, 1000m, "pay_day_reversed", "400000000013"));
        await using (var db = database.CreateDbContext())
        {
            var reversal = await world.Refunds(db).RequestAsync(reversedInvoice, new RequestGatewayRefundInput(reversed.GatewayPaymentId!.Value, 1000m, GatewayRefundPurpose.PaymentReversal, null, "wrong sale", null, null), world.UserId);
            Assert.Equal(GatewayRefundStatus.Processed, reversal!.Status);
        }

        // matched: the cashier typed the UTR on the shop QR first, the gateway then reports the same money
        var (matchedInvoice, matchedAttempt) = await world.NewQrAsync(1000m);
        var matchedPayment = world.Pay(matchedAttempt, 1000m, "pay_day_matched", "400000000014");
        var manual = await world.Upi.CreateAttemptAsync(database, matchedInvoice, 1000m, world.Clock);
        await world.Upi.ConfirmAsync(database, matchedInvoice, manual.Id, "400000000014", world.Clock);
        var matched = await world.ApplyAsync(matchedAttempt, matchedPayment);
        Assert.Equal(ApplyOutcomeKind.Matched, matched.Kind);

        await GatewayValidation.AssertCleanAsync(database, "after a realistic gateway day");
        // The deploy-time copy (backend/db/validation, run by Sellora.DbMigrator on every deploy) must agree.
        await ValidationScripts.AssertZeroRowsAsync(database, "payment-gateway-validation.sql", minimumStatements: 10, "after a realistic gateway day (V__ script)");

        await using var check = database.CreateDbContext();
        var byId = await check.GatewayPayments.ToDictionaryAsync(g => g.ProviderPaymentId);
        Assert.Equal(4, byId.Count);
        Assert.Equal((1000m, GatewayReviewStatus.None), (byId["pay_day_applied"].AppliedAmount, byId["pay_day_applied"].ReviewStatus));
        Assert.Equal((1000m, 200m, 200m, GatewayReviewStatus.Open), (byId["pay_day_excess"].AppliedAmount, byId["pay_day_excess"].RefundedAmount, byId["pay_day_excess"].ExcessRefundedAmount, byId["pay_day_excess"].ReviewStatus));
        Assert.Equal((1000m, 1000m), (byId["pay_day_reversed"].AppliedAmount, byId["pay_day_reversed"].RefundedAmount));
        Assert.Equal((0m, GatewayReviewStatus.Resolved), (byId["pay_day_matched"].AppliedAmount, byId["pay_day_matched"].ReviewStatus));
        Assert.NotNull(byId["pay_day_matched"].MatchedSalesPaymentId);
        Assert.Equal(1000m, (await check.SalesInvoices.SingleAsync(i => i.Id == appliedInvoice)).PaidAmount);
        Assert.Equal(1000m, (await check.SalesInvoices.SingleAsync(i => i.Id == matchedInvoice)).PaidAmount);
        Assert.Equal(0m, (await check.SalesInvoices.SingleAsync(i => i.Id == reversedInvoice)).PaidAmount);
        Assert.Equal(1, await check.GatewayWebhookEvents.CountAsync(e => e.GatewayPaymentId == byId["pay_day_applied"].Id && e.Outcome == GatewayWebhookOutcome.Applied));
    }

    [Fact]
    public async Task ValidationScript_OnADatabaseWithNoGatewayActivity_ReturnsNoRows()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await GatewayValidation.AssertCleanAsync(database, "on a fresh database");
        await ValidationScripts.AssertZeroRowsAsync(database, "payment-gateway-validation.sql", minimumStatements: 10, "on a fresh database (V__ script)");
    }
}
