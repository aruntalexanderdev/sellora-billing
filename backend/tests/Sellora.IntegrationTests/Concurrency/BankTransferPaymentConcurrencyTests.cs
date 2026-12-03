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
/// Bank transfer UTR claims under real PostgreSQL locks (docs/features/card-bank-transfer-payments.md: AC12, CB-D4). Made deterministic with <see cref="LockRace"/>:
/// a gate holds the UTR's advisory lock (method BankTransfer) so every writer queues on it; the partial unique index is the backstop and maps to 400 <c>Utr</c>.
/// </summary>
[Collection(PostgresCollection.Name)]
public class BankTransferPaymentConcurrencyTests(PostgresFixture postgres)
{
    private const string AdvisoryLock = "%pg_advisory_xact_lock%";
    private const string Utr = "SBIN123456789012";

    private static string UtrLockKey(PaymentMethod method, string utr) => $"sellora:payref:{DefaultTenant.CompanyId}:{method}:{utr}";

    private static Func<SelloraDbContext, Task> HoldUtrLock(PaymentMethod method, string utr) =>
        gate => gate.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({UtrLockKey(method, utr)}))");

    private static Task<SalesInvoice?> PayAsync(SelloraDbContext db, UpiWorld world, Guid invoiceId, string utr, decimal amount = 300m) =>
        new SalesService(db).AddPaymentAsync(invoiceId, new AddSalePaymentInput(amount, PaymentMethod.BankTransfer, 1000m, world.BankId, utr, ReceivedOn: new DateOnly(2026, 11, 3)), world.UserId);

    private static async Task AssertOneWonAndOneRefusedAsync(TestDatabase database, Exception?[] outcomes, Guid[] invoices)
    {
        // Which request got the lock first is the database's choice; what must hold is that exactly one of them won.
        Assert.Single(outcomes, o => o is null);
        var refused = Assert.IsType<DomainValidationException>(Assert.Single(outcomes, o => o is not null));
        Assert.Equal("Utr", refused.Field);
        Assert.Contains("bank transfer", refused.Message);

        await using var check = database.CreateDbContext();
        var payment = Assert.Single(await check.SalesPayments.Where(p => invoices.Contains(p.SalesInvoiceId) && p.Kind == PaymentEntryKind.Payment).ToListAsync());
        Assert.Equal((Utr, PaymentMethod.BankTransfer, PaymentProvider.Manual), (payment.Reference, payment.PaymentMethod, payment.Provider));
        var claim = await check.PaymentReferenceClaims.SingleAsync();
        Assert.Equal((payment.Id, PaymentMethod.BankTransfer, (DateTimeOffset?)null), (claim.SalesPaymentId, claim.PaymentMethod, claim.ReleasedAt));
        // The refused request rolled back completely.
        var loser = invoices.Single(i => i != payment.SalesInvoiceId);
        Assert.Equal(0m, (await check.SalesInvoices.SingleAsync(i => i.Id == loser)).PaidAmount);
        Assert.Equal(0, await check.SalesPayments.CountAsync(p => p.SalesInvoiceId == loser));
        Assert.Equal(0, await check.FinancialTransactions.CountAsync(t => t.SalesPayment != null && t.SalesPayment.SalesInvoiceId == loser));
    }

    // ---- AC12: two AddPayments --------------------------------------------------------------------------------------

    [Fact]
    public async Task AddPayment_SameBankTransferUtrOnTwoInvoicesConcurrently_OneSucceedsTheOtherGetsUtrFieldError()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var (invoice1, invoice2) = (await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database));

        await using var race = await LockRace.BeginAsync(database, HoldUtrLock(PaymentMethod.BankTransfer, Utr));
        var a = await race.StartAsync("pay-invoice-1", db => PayAsync(db, world, invoice1, Utr));
        await race.WaitBlockedAsync(a, AdvisoryLock);
        var b = await race.StartAsync("pay-invoice-2", db => PayAsync(db, world, invoice2, Utr.ToLowerInvariant())); // normalised to the same UTR
        await race.WaitBlockedAsync(b, AdvisoryLock);

        var outcomes = await race.ReleaseAsync();

        await AssertOneWonAndOneRefusedAsync(database, outcomes, [invoice1, invoice2]);
    }

    // ---- AC12: CreateSale against AddPayment ------------------------------------------------------------------------

    [Fact]
    public async Task CreateSaleAndAddPayment_SameBankTransferUtrConcurrently_OneSucceedsTheOtherGetsUtrFieldError()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        StockScenario scenario;
        Guid bankId, invoiceId;
        decimal due;
        await using (var db = database.CreateDbContext())
        {
            scenario = await StockScenario.SeedAsync(db);
            await scenario.PurchaseBagsAsync(db, 10m); // 100 kg
            bankId = (await new FinancialAccountService(db).CreateAsync(new CreateAccountInput("HDFC Current", FinancialAccountKind.Bank, null, 0m, new DateOnly(2026, 1, 1)), scenario.UserId)).Id;
            var unpaid = await scenario.SellLooseKgAsync(db, 10m); // unpaid
            (invoiceId, due) = (unpaid.Id, unpaid.DueAmount);
        }

        await using var race = await LockRace.BeginAsync(database, HoldUtrLock(PaymentMethod.BankTransfer, Utr));
        var create = await race.StartAsync("create-sale", db => new SalesService(db).CreateSaleAsync(
            new CreateSaleInput(scenario.CustomerId, StockScenario.SaleDate, PaymentMethod.BankTransfer, 100m,
                [new SaleLineInput(scenario.ProductId, scenario.LooseKgModeId, 5m, StockScenario.LooseKgPrice, 0)], bankId, Utr: Utr), scenario.UserId));
        await race.WaitBlockedAsync(create, AdvisoryLock);
        var add = await race.StartAsync("add-payment", db => new SalesService(db).AddPaymentAsync(invoiceId,
            new AddSalePaymentInput(100m, PaymentMethod.BankTransfer, due, bankId, Utr), scenario.UserId));
        await race.WaitBlockedAsync(add, AdvisoryLock);

        var outcomes = await race.ReleaseAsync();

        Assert.Single(outcomes, o => o is null);
        var refused = Assert.IsType<DomainValidationException>(Assert.Single(outcomes, o => o is not null));
        Assert.Equal("Utr", refused.Field);
        await using var check = database.CreateDbContext();
        var payment = Assert.Single(await check.SalesPayments.Where(p => p.Kind == PaymentEntryKind.Payment).ToListAsync());
        Assert.Equal(Utr, payment.Reference);
        Assert.Equal(1, await check.PaymentReferenceClaims.CountAsync(c => c.ReleasedAt == null));
        // A refused CreateSale leaves no invoice behind (and no stock taken): exactly the pre-existing unpaid sale, plus the winner's sale if it was the create.
        var createWon = outcomes[0] is null;
        Assert.Equal(createWon ? 2 : 1, await check.SalesInvoices.CountAsync());
        Assert.Equal(createWon ? 0m : 100m, (await check.SalesInvoices.SingleAsync(i => i.Id == invoiceId)).PaidAmount);
    }

    // ---- AC12: the index is the backstop ----------------------------------------------------------------------------

    [Fact]
    public async Task AddPayment_ConflictingActiveBankTransferClaimInvisibleToTheCheck_UniqueIndexViolationIsMappedToUtrFieldError()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var (invoice1, invoice2) = (await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database));

        // The gate inserts (uncommitted) an active claim for the same UTR on another invoice and does NOT hold the advisory lock: the service's
        // "is it taken?" read cannot see the row, so only the partial unique index can stop it.
        await using var race = await LockRace.BeginAsync(database, async gate =>
        {
            var payment = new SalesPayment
            {
                Id = Guid.NewGuid(), SalesInvoiceId = invoice2, Kind = PaymentEntryKind.Payment, PaymentDate = new DateOnly(2026, 11, 2), Amount = 100m, BaseAmount = 100m,
                PaymentMethod = PaymentMethod.BankTransfer, Reference = Utr, Provider = PaymentProvider.Manual, CreatedByUserId = world.UserId,
            };
            gate.SalesPayments.Add(payment);
            gate.PaymentReferenceClaims.Add(new PaymentReferenceClaim { Id = Guid.NewGuid(), PaymentMethod = PaymentMethod.BankTransfer, Reference = Utr, SalesPaymentId = payment.Id });
            await gate.SaveChangesAsync();
        });
        var writer = await race.StartAsync("pay", db => PayAsync(db, world, invoice1, Utr));
        await race.WaitBlockedAsync(writer, hint: "(its claim INSERT waits on the gate's uncommitted unique-index entry)");

        var outcomes = await race.ReleaseAsync(commit: true);

        var refused = Assert.IsType<DomainValidationException>(Assert.Single(outcomes));
        Assert.Equal("Utr", refused.Field);
        Assert.Contains("bank transfer", refused.Message);
        await using var check = database.CreateDbContext();
        Assert.Equal(invoice2, (await check.SalesPayments.SingleAsync()).SalesInvoiceId);   // only the gate's payment survived
        Assert.Equal(1, await check.PaymentReferenceClaims.CountAsync());
        Assert.Equal(0m, (await check.SalesInvoices.SingleAsync(i => i.Id == invoice1)).PaidAmount);
    }

    // ---- AC7 under concurrency --------------------------------------------------------------------------------------

    [Fact]
    public async Task AddPayment_UpiAndBankTransferWithTheSameDigitsConcurrently_BothSucceed()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var (invoice1, invoice2) = (await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database));
        const string digits = "123456789012";

        // The gate holds the UPI lock key only: the bank transfer has its own key and must not queue behind it.
        await using var race = await LockRace.BeginAsync(database, HoldUtrLock(PaymentMethod.Upi, digits));
        var upi = await race.StartAsync("upi", db => new SalesService(db).AddPaymentAsync(invoice1,
            new AddSalePaymentInput(300m, PaymentMethod.Upi, 1000m, world.BankId, digits), world.UserId));
        await race.WaitBlockedAsync(upi, AdvisoryLock);
        var transfer = await race.StartAsync("bank-transfer", db => PayAsync(db, world, invoice2, digits));
        await transfer.Outcome.WaitAsync(LockRace.BlockTimeout); // finishes while the UPI writer is still queued

        Assert.Null(await transfer.Outcome);
        var outcomes = await race.ReleaseAsync();

        Assert.All(outcomes, Assert.Null);
        await using var check = database.CreateDbContext();
        var claims = await check.PaymentReferenceClaims.Where(c => c.Reference == digits).ToListAsync();
        Assert.Equal([PaymentMethod.BankTransfer, PaymentMethod.Upi], claims.Select(c => c.PaymentMethod).OrderBy(m => m.ToString()));
        Assert.All(claims, c => Assert.Null(c.ReleasedAt));
    }
}
