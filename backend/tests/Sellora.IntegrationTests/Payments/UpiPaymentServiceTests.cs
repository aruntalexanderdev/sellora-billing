using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Accounts;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Domain.Sales;
using Sellora.Infrastructure.Services;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;

namespace Sellora.IntegrationTests.Payments;

/// <summary>
/// UPI QR payments on real PostgreSQL, one request at a time (docs/features/upi-qr-payments.md: AC8, AC9, UPI-D3, UPI-D7..D9, UPI-D17, the validation script).
/// The concurrent versions are in <c>UpiPaymentConcurrencyTests</c>.
/// </summary>
[Collection(PostgresCollection.Name)]
public class UpiPaymentServiceTests(PostgresFixture postgres)
{
    // ---- AC9: reversing a UPI payment frees its UTR -------------------------------------------------------------------

    [Fact]
    public async Task ReversePayment_UpiPayment_ReleasesTheClaimAndTheUtrCanBeUsedAgain()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var (invoice1, invoice2) = (await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database));
        var paymentId = await world.PayAsync(database, invoice1, 400m, UpiWorld.Utr1);

        // While the payment stands, the UTR is taken (the plain, non-racing path of AC8).
        var attempt2 = await world.CreateAttemptAsync(database, invoice2, 400m);
        var duplicate = await Assert.ThrowsAsync<DomainValidationException>(() => world.ConfirmAsync(database, invoice2, attempt2.Id, UpiWorld.Utr1));
        Assert.Equal("Utr", duplicate.Field);

        Guid reversalId;
        await using (var db = database.CreateDbContext())
        {
            await new SalesService(db).ReversePaymentAsync(invoice1, paymentId, new ReversePaymentInput("Customer's bank bounced it"), world.UserId);
        }
        await using (var check = database.CreateDbContext())
        {
            reversalId = await check.SalesPayments.Where(p => p.ReversesPaymentId == paymentId).Select(p => p.Id).SingleAsync();
            var released = await check.PaymentReferenceClaims.SingleAsync(c => c.SalesPaymentId == paymentId);
            Assert.NotNull(released.ReleasedAt);
            Assert.Equal(reversalId, released.ReleasedBySalesPaymentId);
            Assert.Equal(0m, (await check.SalesInvoices.SingleAsync(i => i.Id == invoice1)).PaidAmount);
        }

        // The released UTR can now be confirmed on another invoice; the old claim keeps its history, the new one is the only active claim.
        await world.ConfirmAsync(database, invoice2, attempt2.Id, UpiWorld.Utr1);
        await using var final = database.CreateDbContext();
        var claims = await final.PaymentReferenceClaims.Where(c => c.Reference == UpiWorld.Utr1).ToListAsync();
        Assert.Equal(2, claims.Count);
        var active = Assert.Single(claims, c => c.ReleasedAt == null);
        Assert.Equal(invoice2, (await final.SalesPayments.SingleAsync(p => p.Id == active.SalesPaymentId)).SalesInvoiceId);
        Assert.Equal(400m, (await final.SalesInvoices.SingleAsync(i => i.Id == invoice2)).PaidAmount);
    }

    [Fact]
    public async Task AddPayment_ManualUpiPayment_ClaimsTheUtrAndRefusesADuplicateWithUtrFieldError()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var (invoice1, invoice2) = (await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database));
        await using (var db = database.CreateDbContext())
        {
            await new SalesService(db).AddPaymentAsync(invoice1, new AddSalePaymentInput(250m, PaymentMethod.Upi, 1000m, world.BankId, UpiWorld.Utr1), world.UserId);
        }

        await using (var db = database.CreateDbContext())
        {
            var duplicate = await Assert.ThrowsAsync<DomainValidationException>(() => new SalesService(db).AddPaymentAsync(invoice2,
                new AddSalePaymentInput(250m, PaymentMethod.Upi, 1000m, world.BankId, UpiWorld.Utr1), world.UserId));
            Assert.Equal("Utr", duplicate.Field);
        }

        await using var check = database.CreateDbContext();
        Assert.Equal(1, await check.PaymentReferenceClaims.CountAsync(c => c.Reference == UpiWorld.Utr1 && c.ReleasedAt == null));
        Assert.Equal(0, await check.SalesPayments.CountAsync(p => p.SalesInvoiceId == invoice2));
    }

    // ---- UPI-D8 / UPI-D9: Pending, Cancelled, Expired -----------------------------------------------------------------

    [Fact]
    public async Task CreateAttempt_WhileAnotherIsPending_ClosesItAsCancelledOrExpiredAndOnlyTheNewOneStaysPending()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var invoiceId = await world.AddInvoiceAsync(database);
        var clock = new ManualClock(DateTimeOffset.UtcNow);

        var first = await world.CreateAttemptAsync(database, invoiceId, 100m, clock);
        clock.Advance(TimeSpan.FromMinutes(1));
        var second = await world.CreateAttemptAsync(database, invoiceId, 200m, clock);   // first is still valid: a cashier replaced it
        clock.Advance(UpiPaymentService.Validity + TimeSpan.FromMinutes(1));
        var third = await world.CreateAttemptAsync(database, invoiceId, 300m, clock);    // second ran out of time on its own

        await using var check = database.CreateDbContext();
        var attempts = await check.UpiPaymentAttempts.Where(a => a.SalesInvoiceId == invoiceId).ToDictionaryAsync(a => a.Id);
        Assert.Equal(UpiPaymentAttemptStatus.Cancelled, attempts[first.Id].Status);
        Assert.Equal(world.UserId, attempts[first.Id].ClosedByUserId);
        Assert.NotNull(attempts[first.Id].ClosedAt);
        Assert.Equal(UpiPaymentAttemptStatus.Expired, attempts[second.Id].Status);
        Assert.Null(attempts[second.Id].ClosedByUserId);
        Assert.NotNull(attempts[second.Id].ClosedAt);
        Assert.Equal(UpiPaymentAttemptStatus.Pending, attempts[third.Id].Status);
        Assert.Equal(1, attempts.Values.Count(a => a.Status == UpiPaymentAttemptStatus.Pending));
        Assert.True(Math.Abs((attempts[third.Id].ExpiresAt - (third.CreatedAt + UpiPaymentService.Validity)).TotalMilliseconds) < 1);   // PostgreSQL keeps microseconds
    }

    [Fact]
    public async Task ConfirmAttempt_AfterItsExpiry_PersistsExpiredThenConflictsAndRecordsNoPayment()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var invoiceId = await world.AddInvoiceAsync(database);
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var attempt = await world.CreateAttemptAsync(database, invoiceId, 400m, clock);
        clock.Advance(UpiPaymentService.Validity + TimeSpan.FromSeconds(1));

        var conflict = await Assert.ThrowsAsync<UpiAttemptConflictException>(() => world.ConfirmAsync(database, invoiceId, attempt.Id, UpiWorld.Utr1, clock));
        Assert.Contains("expired", conflict.Message);

        await using var check = database.CreateDbContext();
        var saved = await check.UpiPaymentAttempts.SingleAsync(a => a.Id == attempt.Id);
        Assert.Equal(UpiPaymentAttemptStatus.Expired, saved.Status);   // committed before the 409 was thrown
        Assert.NotNull(saved.ClosedAt);
        Assert.Null(saved.ClosedByUserId);
        Assert.Equal(0, await check.SalesPayments.CountAsync());
        Assert.Equal(0, await check.PaymentReferenceClaims.CountAsync());
        // Asking again is a plain "already expired" conflict.
        var again = await Assert.ThrowsAsync<UpiAttemptConflictException>(() => world.ConfirmAsync(database, invoiceId, attempt.Id, UpiWorld.Utr1, clock));
        Assert.Contains("expired", again.Message);
    }

    [Fact]
    public async Task CancelAttempt_AfterItsExpiry_PersistsExpiredNotCancelled()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var invoiceId = await world.AddInvoiceAsync(database);
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var attempt = await world.CreateAttemptAsync(database, invoiceId, 400m, clock);
        clock.Advance(UpiPaymentService.Validity);   // the boundary counts as expired (now >= ExpiresAt)

        await using (var db = database.CreateDbContext())
        {
            await Assert.ThrowsAsync<UpiAttemptConflictException>(() => new UpiPaymentService(db, clock).CancelAttemptAsync(invoiceId, attempt.Id, world.UserId));
        }

        await using var check = database.CreateDbContext();
        var saved = await check.UpiPaymentAttempts.SingleAsync(a => a.Id == attempt.Id);
        Assert.Equal(UpiPaymentAttemptStatus.Expired, saved.Status);
        Assert.Null(saved.ClosedByUserId);
        Assert.NotNull(saved.ClosedAt);
    }

    [Fact]
    public async Task CancelAttempt_StillValid_PersistsCancelledByTheCashier_AndTheInvoiceCanGetANewQr()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var invoiceId = await world.AddInvoiceAsync(database);
        var attempt = await world.CreateAttemptAsync(database, invoiceId, 400m);

        await using (var db = database.CreateDbContext())
        {
            await new UpiPaymentService(db).CancelAttemptAsync(invoiceId, attempt.Id, world.UserId);
        }
        var next = await world.CreateAttemptAsync(database, invoiceId, 400m);

        await using var check = database.CreateDbContext();
        var cancelled = await check.UpiPaymentAttempts.SingleAsync(a => a.Id == attempt.Id);
        Assert.Equal((UpiPaymentAttemptStatus.Cancelled, world.UserId), (cancelled.Status, cancelled.ClosedByUserId));
        Assert.Equal(UpiPaymentAttemptStatus.Pending, (await check.UpiPaymentAttempts.SingleAsync(a => a.Id == next.Id)).Status);
    }

    // ---- UPI-D17: one VPA per company ---------------------------------------------------------------------------------

    [Theory]
    [InlineData(UpiWorld.BankVpa)]
    [InlineData("  STORE@OkHdfc ")]   // trimmed and lower-cased before the comparison
    public async Task CreateAccount_VpaAlreadyOnAnotherAccount_IsRefusedWithUpiVpaFieldError(string vpa)
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);

        await using var db = database.CreateDbContext();
        var refused = await Assert.ThrowsAsync<DomainValidationException>(() => new FinancialAccountService(db).CreateAsync(
            new CreateAccountInput("Second bank", FinancialAccountKind.Bank, null, 0m, new DateOnly(2026, 1, 1)) { UpiVpa = vpa, UpiPayeeName = "Someone" }, world.UserId));

        Assert.Equal("UpiVpa", refused.Field);
        await using var check = database.CreateDbContext();
        Assert.False(await check.FinancialAccounts.AnyAsync(a => a.Name == "Second bank"));
    }

    [Fact]
    public async Task UpdateAccount_MovingTheVpaOntoAnotherAccountsVpa_IsRefusedAndClearingItFreesTheVpa()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        Guid secondId;
        await using (var db = database.CreateDbContext())
        {
            secondId = (await new FinancialAccountService(db).CreateAsync(
                new CreateAccountInput("Second bank", FinancialAccountKind.Bank, null, 0m, new DateOnly(2026, 1, 1)) { UpiVpa = "second@oksbi", UpiPayeeName = "Second" }, world.UserId)).Id;
        }

        await using (var db = database.CreateDbContext())
        {
            var refused = await Assert.ThrowsAsync<DomainValidationException>(() => new FinancialAccountService(db).UpdateAsync(secondId,
                new UpdateAccountInput("Second bank", null) { UpiVpa = UpiWorld.BankVpa, UpiPayeeName = "Second" }));
            Assert.Equal("UpiVpa", refused.Field);
        }
        await using (var db = database.CreateDbContext())
        {
            await new FinancialAccountService(db).UpdateAsync(world.BankId, new UpdateAccountInput("HDFC Current", null));   // clears VPA and payee
        }
        await using (var db = database.CreateDbContext())
        {
            await new FinancialAccountService(db).UpdateAsync(secondId, new UpdateAccountInput("Second bank", null) { UpiVpa = UpiWorld.BankVpa, UpiPayeeName = "Second" });
        }

        await using var check = database.CreateDbContext();
        Assert.Equal(secondId, (await check.FinancialAccounts.SingleAsync(a => a.UpiVpa == UpiWorld.BankVpa)).Id);
    }

    // ---- the shipped validation script -------------------------------------------------------------------------------

    private const string ValidationFile = "upi-qr-payments-validation.sql";

    /// <summary>Confirmed, reversed (UTR released and reused), cancelled and manual UPI payments, plus a cash payment: the realistic mix.</summary>
    private async Task<(TestDatabase Database, UpiWorld World, Guid[] Invoices)> SeedRealisticAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var invoices = new[] { await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database) };
        var reversed = await world.PayAsync(database, invoices[0], 400m, UpiWorld.Utr1);
        await using (var db = database.CreateDbContext())
        {
            await new SalesService(db).ReversePaymentAsync(invoices[0], reversed, new ReversePaymentInput("wrong customer"), world.UserId);
        }
        await world.PayAsync(database, invoices[1], 400m, UpiWorld.Utr1);   // reuse of the released UTR
        var cancelled = await world.CreateAttemptAsync(database, invoices[2], 100m);
        await using (var db = database.CreateDbContext())
        {
            await new UpiPaymentService(db).CancelAttemptAsync(invoices[2], cancelled.Id, world.UserId);
        }
        await using (var db = database.CreateDbContext())
        {
            await new SalesService(db).AddPaymentAsync(invoices[2], new AddSalePaymentInput(150m, PaymentMethod.Upi, 1000m, world.BankId, UpiWorld.Utr2), world.UserId);
        }
        await using (var db = database.CreateDbContext())
        {
            await new SalesService(db).AddPaymentAsync(invoices[2], new AddSalePaymentInput(50m, PaymentMethod.Cash, 850m, world.CashId), world.UserId);
        }
        await world.CreateAttemptAsync(database, invoices[2], 100m);   // a Pending QR left open
        return (database, world, invoices);
    }

    [Fact]
    public async Task ValidationScript_AfterRealisticFlows_ReturnsNoRows()
    {
        var (database, _, _) = await SeedRealisticAsync();
        await using var _ = database;

        await ValidationScripts.AssertZeroRowsAsync(database, ValidationFile, minimumStatements: 6, "after confirm / reverse / cancel / manual UPI / cash flows");
    }

    [Theory]
    [InlineData("U3", """UPDATE "PaymentReferenceClaims" SET "Reference" = '999999999999' WHERE "ReleasedAt" IS NULL AND "Reference" = '400000000001'""")]   // claim no longer matches its payment
    [InlineData("U4", """DELETE FROM "PaymentReferenceClaims" WHERE "Reference" = '400000000002'""")]                                                            // new UPI payment without a claim
    [InlineData("U5", """UPDATE "UpiPaymentAttempts" SET "Amount" = "Amount" + 1 WHERE "Status" = 'Confirmed'""")]                                               // attempt and payment disagree
    [InlineData("U6", """UPDATE "UpiPaymentAttempts" SET "SalesInvoiceId" = (SELECT "Id" FROM "SalesInvoices" WHERE "InvoiceNo" = 'SAL-UPI-0003') WHERE "Status" = 'Confirmed'""")]   // confirmed attempt on another invoice than its payment
    public async Task ValidationScript_TamperedRow_IsReportedByThatCheck(string check, string tamper)
    {
        var (database, _, _) = await SeedRealisticAsync();
        await using var _ = database;
        await CompanyMigrations.ExecuteAsync(database, tamper);

        var flagged = new List<string>();
        foreach (var (id, sql) in ValidationScripts.Statements(ValidationFile).Where(s => s.Id == check))
        {
            flagged.AddRange(await CompanyMigrations.QueryAsync(database, sql, r => r.GetString(0)));
        }

        Assert.NotEmpty(flagged);
    }
}
