using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Accounts;
using Sellora.Domain.Companies;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Domain.Sales;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;

namespace Sellora.IntegrationTests.Concurrency;

/// <summary>
/// UPI QR payments under real PostgreSQL locks, made deterministic with <see cref="LockRace"/> (docs/features/upi-qr-payments.md: AC8, AC19, UPI-D8, UPI-D13, UPI-D17).
/// Lock order of the attempt service: invoice row, attempt row, UTR advisory lock; the partial unique indexes are the backstops.
/// </summary>
[Collection(PostgresCollection.Name)]
public class UpiPaymentConcurrencyTests(PostgresFixture postgres)
{
    private const string InvoiceLock = """%FROM "SalesInvoices"%FOR UPDATE%""";
    private const string AttemptLock = """%FROM "UpiPaymentAttempts"%FOR UPDATE%""";
    private const string AdvisoryLock = "%pg_advisory_xact_lock%";

    private static string UtrLockKey(string utr) => $"sellora:payref:{DefaultTenant.CompanyId}:{PaymentMethod.Upi}:{utr}";

    // ---- AC19 -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ConfirmAttempt_TwoConcurrentConfirmsOfTheSameAttempt_OneWinsTheOtherGetsNotPendingConflict()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var invoiceId = await world.AddInvoiceAsync(database);
        var attempt = await world.CreateAttemptAsync(database, invoiceId, 400m);

        // The gate holds the attempt row: the first confirm takes the invoice lock and then waits on the attempt; the second waits on the invoice.
        await using var race = await LockRace.BeginAsync(database, LockRace.LockRow("UpiPaymentAttempts", "Id", attempt.Id));
        var first = await race.StartAsync("confirm-1", db => new UpiPaymentService(db).ConfirmAttemptAsync(invoiceId, attempt.Id, new ConfirmUpiAttemptInput(UpiWorld.Utr1), world.UserId));
        await race.WaitBlockedAsync(first, AttemptLock);
        var second = await race.StartAsync("confirm-2", db => new UpiPaymentService(db).ConfirmAttemptAsync(invoiceId, attempt.Id, new ConfirmUpiAttemptInput(UpiWorld.Utr2), world.UserId));
        await race.WaitBlockedAsync(second, InvoiceLock);

        var outcomes = await race.ReleaseAsync();

        Assert.Null(outcomes[0]);
        var conflict = Assert.IsType<UpiAttemptConflictException>(outcomes[1]);
        Assert.Contains("confirmed", conflict.Message);
        await using var check = database.CreateDbContext();
        var payment = await check.SalesPayments.SingleAsync(p => p.SalesInvoiceId == invoiceId);
        Assert.Equal((UpiWorld.Utr1, 400m, PaymentMethod.Upi), (payment.Reference, payment.Amount, payment.PaymentMethod));
        var claim = await check.PaymentReferenceClaims.SingleAsync();
        Assert.Equal((payment.Id, UpiWorld.Utr1, (DateTimeOffset?)null), (claim.SalesPaymentId, claim.Reference, claim.ReleasedAt));
        Assert.Equal(1, await check.FinancialTransactions.CountAsync(t => t.SalesPaymentId == payment.Id));
        Assert.Equal(400m, (await check.SalesInvoices.SingleAsync(i => i.Id == invoiceId)).PaidAmount);
        var saved = await check.UpiPaymentAttempts.SingleAsync(a => a.Id == attempt.Id);
        Assert.Equal((UpiPaymentAttemptStatus.Confirmed, payment.Id), (saved.Status, saved.ConfirmedSalesPaymentId));
    }

    [Fact]
    public async Task CancelAttempt_ConfirmQueuedBehindIt_GetsNotPendingConflictAndRecordsNoPayment()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var invoiceId = await world.AddInvoiceAsync(database);
        var attempt = await world.CreateAttemptAsync(database, invoiceId, 400m);

        await using var race = await LockRace.BeginAsync(database, LockRace.LockRow("UpiPaymentAttempts", "Id", attempt.Id));
        var cancel = await race.StartAsync("cancel", db => new UpiPaymentService(db).CancelAttemptAsync(invoiceId, attempt.Id, world.UserId));
        await race.WaitBlockedAsync(cancel, AttemptLock);
        var confirm = await race.StartAsync("confirm", db => new UpiPaymentService(db).ConfirmAttemptAsync(invoiceId, attempt.Id, new ConfirmUpiAttemptInput(UpiWorld.Utr1), world.UserId));
        await race.WaitBlockedAsync(confirm, InvoiceLock);

        var outcomes = await race.ReleaseAsync();

        Assert.Null(outcomes[0]);
        var conflict = Assert.IsType<UpiAttemptConflictException>(outcomes[1]);
        Assert.Contains("cancelled", conflict.Message);
        await using var check = database.CreateDbContext();
        Assert.Equal(UpiPaymentAttemptStatus.Cancelled, (await check.UpiPaymentAttempts.SingleAsync(a => a.Id == attempt.Id)).Status);
        Assert.Equal(0, await check.SalesPayments.CountAsync());
        Assert.Equal(0, await check.PaymentReferenceClaims.CountAsync());
        Assert.Equal(0m, (await check.SalesInvoices.SingleAsync(i => i.Id == invoiceId)).PaidAmount);
    }

    // ---- AC8: the same UTR on two invoices --------------------------------------------------------------------------

    [Fact]
    public async Task ConfirmAttempt_SameUtrOnTwoInvoicesConcurrently_OneSucceedsTheOtherGetsUtrFieldError()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var (invoice1, invoice2) = (await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database));
        var (attempt1, attempt2) = (await world.CreateAttemptAsync(database, invoice1, 300m), await world.CreateAttemptAsync(database, invoice2, 300m));

        // The gate holds the UTR's advisory lock: both confirms get as far as claiming the UTR and queue there.
        await using var race = await LockRace.BeginAsync(database, gate => gate.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({UtrLockKey(UpiWorld.Utr1)}))"));
        var a = await race.StartAsync("confirm-invoice-1", db => new UpiPaymentService(db).ConfirmAttemptAsync(invoice1, attempt1.Id, new ConfirmUpiAttemptInput(UpiWorld.Utr1), world.UserId));
        await race.WaitBlockedAsync(a, AdvisoryLock);
        var b = await race.StartAsync("confirm-invoice-2", db => new UpiPaymentService(db).ConfirmAttemptAsync(invoice2, attempt2.Id, new ConfirmUpiAttemptInput(UpiWorld.Utr1), world.UserId));
        await race.WaitBlockedAsync(b, AdvisoryLock);

        var outcomes = await race.ReleaseAsync();

        await AssertOneWonAndOneRefusedAsync(database, outcomes, [invoice1, invoice2], [attempt1.Id, attempt2.Id]);
    }

    [Fact]
    public async Task ConfirmAttemptAndAddPayment_SameUtrConcurrently_OneSucceedsTheOtherGetsUtrFieldError()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var (invoice1, invoice2) = (await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database));
        var attempt1 = await world.CreateAttemptAsync(database, invoice1, 300m);

        await using var race = await LockRace.BeginAsync(database, gate => gate.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({UtrLockKey(UpiWorld.Utr1)}))"));
        var a = await race.StartAsync("qr-confirm", db => new UpiPaymentService(db).ConfirmAttemptAsync(invoice1, attempt1.Id, new ConfirmUpiAttemptInput(UpiWorld.Utr1), world.UserId));
        await race.WaitBlockedAsync(a, AdvisoryLock);
        var b = await race.StartAsync("manual-upi-payment", db => new SalesService(db).AddPaymentAsync(invoice2,
            new AddSalePaymentInput(300m, PaymentMethod.Upi, 1000m, world.BankId, UpiWorld.Utr1), world.UserId));
        await race.WaitBlockedAsync(b, AdvisoryLock);

        var outcomes = await race.ReleaseAsync();

        await AssertOneWonAndOneRefusedAsync(database, outcomes, [invoice1, invoice2], [attempt1.Id]);
    }

    private static async Task AssertOneWonAndOneRefusedAsync(TestDatabase database, Exception?[] outcomes, Guid[] invoices, Guid[] attempts)
    {
        // Which request got the lock first is the database's choice; what must hold is that exactly one of them won.
        Assert.Single(outcomes, o => o is null);
        var refused = Assert.IsType<DomainValidationException>(Assert.Single(outcomes, o => o is not null));
        Assert.Equal("Utr", refused.Field);

        await using var check = database.CreateDbContext();
        var payments = await check.SalesPayments.Where(p => invoices.Contains(p.SalesInvoiceId) && p.Kind == PaymentEntryKind.Payment).ToListAsync();
        var payment = Assert.Single(payments);
        Assert.Equal(UpiWorld.Utr1, payment.Reference);
        var claim = await check.PaymentReferenceClaims.SingleAsync();
        Assert.Equal((payment.Id, (DateTimeOffset?)null), (claim.SalesPaymentId, claim.ReleasedAt));
        // The refused request rolled back completely: its invoice is unpaid and its QR (if it had one) is still Pending.
        var loser = invoices.Single(i => i != payment.SalesInvoiceId);
        Assert.Equal(0m, (await check.SalesInvoices.SingleAsync(i => i.Id == loser)).PaidAmount);
        Assert.Equal(0, await check.SalesPayments.CountAsync(p => p.SalesInvoiceId == loser));
        Assert.DoesNotContain(await check.UpiPaymentAttempts.Where(a => attempts.Contains(a.Id) && a.SalesInvoiceId == loser).ToListAsync(), a => a.Status != UpiPaymentAttemptStatus.Pending);
    }

    [Fact]
    public async Task ConfirmAttempt_ConflictingActiveClaimInvisibleToTheCheck_UniqueIndexViolationIsMappedToUtrFieldError()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var (invoice1, invoice2) = (await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database));
        var attempt = await world.CreateAttemptAsync(database, invoice1, 300m);

        // The gate inserts (uncommitted) an active claim for the same UTR on another invoice and does NOT hold the advisory lock: the service's
        // "is it taken?" read cannot see the row, so only the partial unique index can stop it (the backstop of the advisory lock).
        await using var race = await LockRace.BeginAsync(database, async gate =>
        {
            var payment = new SalesPayment
            {
                Id = Guid.NewGuid(), SalesInvoiceId = invoice2, Kind = PaymentEntryKind.Payment, PaymentDate = new DateOnly(2026, 11, 2), Amount = 100m, BaseAmount = 100m,
                PaymentMethod = PaymentMethod.Upi, Reference = UpiWorld.Utr1, Provider = PaymentProvider.Manual, CreatedByUserId = world.UserId,
            };
            gate.SalesPayments.Add(payment);
            gate.PaymentReferenceClaims.Add(new PaymentReferenceClaim { Id = Guid.NewGuid(), PaymentMethod = PaymentMethod.Upi, Reference = UpiWorld.Utr1, SalesPaymentId = payment.Id });
            await gate.SaveChangesAsync();
        });
        var writer = await race.StartAsync("confirm", db => new UpiPaymentService(db).ConfirmAttemptAsync(invoice1, attempt.Id, new ConfirmUpiAttemptInput(UpiWorld.Utr1), world.UserId));
        await race.WaitBlockedAsync(writer, hint: "(its claim INSERT waits on the gate's uncommitted unique-index entry)");

        var outcomes = await race.ReleaseAsync(commit: true);

        var refused = Assert.IsType<DomainValidationException>(Assert.Single(outcomes));
        Assert.Equal("Utr", refused.Field);
        await using var check = database.CreateDbContext();
        Assert.Equal(invoice2, (await check.SalesPayments.SingleAsync()).SalesInvoiceId);   // only the gate's payment survived
        Assert.Equal(1, await check.PaymentReferenceClaims.CountAsync());
        Assert.Equal(UpiPaymentAttemptStatus.Pending, (await check.UpiPaymentAttempts.SingleAsync(a => a.Id == attempt.Id)).Status);
        Assert.Equal(0m, (await check.SalesInvoices.SingleAsync(i => i.Id == invoice1)).PaidAmount);
    }

    // ---- UPI-D8: one Pending QR per invoice ------------------------------------------------------------------------

    [Fact]
    public async Task CreateAttempt_TwoConcurrentNewQrsOnOneInvoice_BothSucceedAndExactlyOneStaysPending()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var invoiceId = await world.AddInvoiceAsync(database);
        var original = await world.CreateAttemptAsync(database, invoiceId, 100m);

        // Both new QRs serialise on the invoice row; each closes the Pending one it finds before inserting its own, so the index never sees two.
        await using var race = await LockRace.BeginAsync(database, LockRace.LockRow("SalesInvoices", "Id", invoiceId));
        var a = await race.StartAsync("qr-1", db => new UpiPaymentService(db).CreateAttemptAsync(invoiceId, new CreateUpiAttemptInput(world.BankId, 200m), world.UserId));
        await race.WaitBlockedAsync(a, InvoiceLock);
        var b = await race.StartAsync("qr-2", db => new UpiPaymentService(db).CreateAttemptAsync(invoiceId, new CreateUpiAttemptInput(world.BankId, 300m), world.UserId));
        await race.WaitBlockedAsync(b, InvoiceLock);

        var outcomes = await race.ReleaseAsync();

        Assert.All(outcomes, Assert.Null);
        await using var check = database.CreateDbContext();
        var attempts = await check.UpiPaymentAttempts.Where(x => x.SalesInvoiceId == invoiceId).OrderBy(x => x.CreatedAt).ToListAsync();
        Assert.Equal(3, attempts.Count);
        Assert.Equal(attempts[0].Id, original.Id);
        Assert.Equal(new[] { UpiPaymentAttemptStatus.Cancelled, UpiPaymentAttemptStatus.Cancelled, UpiPaymentAttemptStatus.Pending }, attempts.Select(x => x.Status));
        Assert.All(attempts.Take(2), x => Assert.NotNull(x.ClosedAt));
    }

    // ---- UPI-D17: one VPA per company -------------------------------------------------------------------------------

    [Fact]
    public async Task CreateAccount_SameVpaConcurrently_UniqueIndexViolationIsMappedToUpiVpaFieldError()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        const string vpa = "race@okicici";
        CreateAccountInput Input(string name) => new(name, FinancialAccountKind.Bank, null, 0m, new DateOnly(2026, 1, 1)) { UpiVpa = vpa, UpiPayeeName = "Racer" };

        // The gate creates (uncommitted) an account with the VPA; the second request's duplicate check cannot see it, so its INSERT waits on the
        // unique index and, once the gate commits, fails there. The service maps that to 400 UpiVpa instead of a 500.
        await using var race = await LockRace.BeginAsync(database, gate => new FinancialAccountService(gate).CreateAsync(Input("Gate bank"), world.UserId));
        var writer = await race.StartAsync("create-account", db => new FinancialAccountService(db).CreateAsync(Input("Racing bank"), world.UserId));
        await race.WaitBlockedAsync(writer, """%"FinancialAccounts"%""");

        var outcomes = await race.ReleaseAsync(commit: true);

        var refused = Assert.IsType<DomainValidationException>(Assert.Single(outcomes));
        Assert.Equal("UpiVpa", refused.Field);
        await using var check = database.CreateDbContext();
        Assert.Equal("Gate bank", (await check.FinancialAccounts.SingleAsync(a => a.UpiVpa == vpa)).Name);
        Assert.False(await check.FinancialAccounts.AnyAsync(a => a.Name == "Racing bank"));
    }
}
