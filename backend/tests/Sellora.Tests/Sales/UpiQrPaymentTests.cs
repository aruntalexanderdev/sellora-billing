using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Accounts;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Sales;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Sales;

/// <summary>UPI QR payments (docs/features/upi-qr-payments.md): VPA rules, attempts, UTR claims, UPI sale rules, 2-decimal amounts. InMemory: the advisory
/// lock and the unique indexes are not exercised here (Postgres integration tests).</summary>
public class UpiQrPaymentTests
{
    private const string Utr = "123456789012";
    private static readonly DateOnly Day = new(2026, 9, 18);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record Fixture(
        SelloraDbContext Db, ISalesService Sales, UpiPaymentService Upi, FinancialAccountService Accounts, PurchaseService Purchases, Clock Clock,
        Supplier Supplier, Customer Customer, Product Product, ProductUnit LooseKg, Currency Inr, FinancialAccount Bank, FinancialAccount Cash, Guid UserId);

    private static async Task<Fixture> SeedAsync()
    {
        var db = TestCompany.NewDb(new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

        var role = new Role { Id = Guid.NewGuid(), Name = "Administrator", IsSystem = true };
        var user = new User
        {
            Id = Guid.NewGuid(), FirstName = "Ravi", LastName = "Krishnan", Username = "admin",
            Email = "admin@selloramart.in", PasswordHash = "x", RoleId = role.Id, Role = role,
        };
        var unit = new Unit { Id = Guid.NewGuid(), Name = "Kilogram", ShortCode = "kg", MeasurementCategory = MeasurementCategory.Weight, DecimalPlaces = 3, StandardFactor = 1m };
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST 5%", RatePercent = 5m };
        var inr = new Currency { Id = Guid.NewGuid(), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        var supplier = new Supplier { Id = Guid.NewGuid(), Name = "Annapoorna Traders", CurrencyId = inr.Id };
        var customer = new Customer { Id = Guid.NewGuid(), Name = "Walk-in Customer", IsWalkIn = true };
        var settings = new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "Sellora Mart", InvoicePrefix = "INV", BaseCurrencyId = inr.Id };
        var product = new Product
        {
            Id = Guid.NewGuid(), Sku = "RICE-BP10", Name = "Ponni Rice", BaseUnitId = unit.Id, BaseUnit = unit,
            TaxId = tax.Id, Tax = tax, ReorderLevel = 100,
        };
        var looseKg = TestProductUnits.Base(product, "Loose kg");
        var bag = TestProductUnits.Pack(product, TestUnits.Bag(), looseKg, 10m, "10 kg bag");
        db.AddRange(role, user, unit, tax, inr, supplier, customer, settings, product);
        await db.SaveChangesAsync();
        await TaxFixtures.EnablePurchasesAsync(db);

        var accounts = new FinancialAccountService(db);
        var bank = await accounts.CreateAsync(new CreateAccountInput("SBI Current", FinancialAccountKind.Bank, null, 0m, Day) { UpiVpa = "Shop@OkSBI", UpiPayeeName = "Sellora Mart" }, user.Id);
        var cash = await accounts.CreateAsync(new CreateAccountInput("Main Cash", FinancialAccountKind.Cash, null, 0m, Day), user.Id);

        var purchases = new PurchaseService(db, new ExchangeRateService(db));
        await purchases.CreatePurchaseAsync(new CreatePurchaseInput(supplier.Id, new DateOnly(2026, 9, 1), null, null, PaymentMethod.Cash, 0,
            [new PurchaseLineInput(product.Id, bag.Id, 30, 580, 0, 0)]), user.Id);

        var clock = new Clock();
        return new Fixture(db, ListPricedSales.For(db), new UpiPaymentService(db, clock), accounts, purchases, clock, supplier, customer, product, looseKg, inr, bank, cash, user.Id);
    }

    // 20 kg @ 65 = 1300 + 5% GST = 1365.
    private static Task<SalesInvoice> SaleAsync(Fixture f, decimal paid = 0m, PaymentMethod method = PaymentMethod.Upi, Guid? account = null, string? utr = null) =>
        f.Sales.CreateSaleAsync(new CreateSaleInput(f.Customer.Id, Day, method, paid, [new SaleLineInput(f.Product.Id, f.LooseKg.Id, 20, 65, 0)], account, Utr: utr), f.UserId);

    private static Task<UpiPaymentAttempt?> NewQrAsync(Fixture f, SalesInvoice sale, decimal amount = 500m, Guid? account = null, decimal? expectedDue = null, string? key = null) =>
        f.Upi.CreateAttemptAsync(sale.Id, new CreateUpiAttemptInput(account ?? f.Bank.Id, amount, expectedDue, key), f.UserId);

    private static async Task<string> FailsAsync(Func<Task> act, string field)
    {
        var ex = await Assert.ThrowsAsync<DomainValidationException>(act);
        Assert.Equal(field, ex.Field);
        return ex.Message;
    }

    // ---------------------------------------------------------------- financial account VPA (AC1, AC2)

    [Fact]
    public async Task Account_Vpa_IsTrimmedAndLowercased_AndSaved()
    {
        var f = await SeedAsync();

        var account = await f.Accounts.CreateAsync(new CreateAccountInput("HDFC", FinancialAccountKind.Bank, null, 0m, Day) { UpiVpa = "  Counter.1@OkHDFCBank ", UpiPayeeName = " Sellora Mart " }, f.UserId);

        Assert.Equal("counter.1@okhdfcbank", account.UpiVpa);
        Assert.Equal("Sellora Mart", account.UpiPayeeName);
        Assert.Equal("shop@oksbi", f.Bank.UpiVpa);
    }

    [Fact]
    public async Task Account_Vpa_OnACashAccount_IsRefusedAndNothingSaved()
    {
        var f = await SeedAsync();

        await FailsAsync(() => f.Accounts.CreateAsync(new CreateAccountInput("Drawer 2", FinancialAccountKind.Cash, null, 0m, Day) { UpiVpa = "drawer@oksbi", UpiPayeeName = "Mart" }, f.UserId), "UpiVpa");
        await FailsAsync(() => f.Accounts.UpdateAsync(f.Cash.Id, new UpdateAccountInput("Main Cash", null) { UpiVpa = "drawer@oksbi", UpiPayeeName = "Mart" }), "UpiVpa");

        Assert.Null((await f.Db.FinancialAccounts.AsNoTracking().SingleAsync(a => a.Id == f.Cash.Id)).UpiVpa);
        Assert.False(await f.Db.FinancialAccounts.AnyAsync(a => a.Name == "Drawer 2"));
    }

    [Theory]
    [InlineData("noatsign")]
    [InlineData("a@b")]
    [InlineData("x y@oksbi")]
    [InlineData("name@1bank")]
    [InlineData("@oksbi")]
    public async Task Account_Vpa_BadFormat_IsRefused(string vpa)
    {
        var f = await SeedAsync();

        await FailsAsync(() => f.Accounts.CreateAsync(new CreateAccountInput("HDFC", FinancialAccountKind.Bank, null, 0m, Day) { UpiVpa = vpa, UpiPayeeName = "Mart" }, f.UserId), "UpiVpa");
    }

    [Fact]
    public async Task Account_Vpa_AndPayeeName_AreBothOrNeither_PayeeAtMost100()
    {
        var f = await SeedAsync();

        await FailsAsync(() => f.Accounts.CreateAsync(new CreateAccountInput("A1", FinancialAccountKind.Bank, null, 0m, Day) { UpiVpa = "a1@oksbi" }, f.UserId), "UpiPayeeName");
        await FailsAsync(() => f.Accounts.CreateAsync(new CreateAccountInput("A2", FinancialAccountKind.Bank, null, 0m, Day) { UpiPayeeName = "Mart" }, f.UserId), "UpiVpa");
        await FailsAsync(() => f.Accounts.CreateAsync(new CreateAccountInput("A3", FinancialAccountKind.Bank, null, 0m, Day) { UpiVpa = "a3@oksbi", UpiPayeeName = new string('x', 101) }, f.UserId), "UpiPayeeName");
        Assert.True((await f.Accounts.CreateAsync(new CreateAccountInput("A4", FinancialAccountKind.Bank, null, 0m, Day) { UpiVpa = "a4@oksbi", UpiPayeeName = new string('x', 100) }, f.UserId)).Id != Guid.Empty);
    }

    [Fact]
    public async Task Account_Vpa_DuplicateInCompany_IsRefused_AndNullOnUpdateClearsBoth()
    {
        var f = await SeedAsync();

        await FailsAsync(() => f.Accounts.CreateAsync(new CreateAccountInput("Other", FinancialAccountKind.Bank, null, 0m, Day) { UpiVpa = "SHOP@oksbi", UpiPayeeName = "Mart" }, f.UserId), "UpiVpa");

        // Saving the account's own VPA again is not a duplicate; null for both clears them.
        await f.Accounts.UpdateAsync(f.Bank.Id, new UpdateAccountInput("SBI Current", null) { UpiVpa = "shop@oksbi", UpiPayeeName = "Sellora Mart Ltd" });
        Assert.Equal("Sellora Mart Ltd", (await f.Db.FinancialAccounts.SingleAsync(a => a.Id == f.Bank.Id)).UpiPayeeName);
        await f.Accounts.UpdateAsync(f.Bank.Id, new UpdateAccountInput("SBI Current", null));
        var cleared = await f.Db.FinancialAccounts.AsNoTracking().SingleAsync(a => a.Id == f.Bank.Id);
        Assert.Null(cleared.UpiVpa);
        Assert.Null(cleared.UpiPayeeName);
    }

    // ---------------------------------------------------------------- QR attempts (AC4, AC5, AC13, AC14, AC18)

    [Fact]
    public async Task CreateAttempt_ShowsAPendingQr_WithSnapshotAndFifteenMinuteExpiry()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);

        var attempt = await NewQrAsync(f, sale, 500m, expectedDue: 1365m);

        Assert.Equal(UpiPaymentAttemptStatus.Pending, attempt!.Status);
        Assert.Equal(PaymentProvider.Manual, attempt.Provider);
        Assert.Equal(500m, attempt.Amount);
        Assert.Equal("shop@oksbi", attempt.PayeeVpa);
        Assert.Equal("Sellora Mart", attempt.PayeeName);
        Assert.Equal(f.Clock.Now.AddMinutes(15), attempt.ExpiresAt);
        Assert.Equal(0m, (await f.Db.SalesInvoices.SingleAsync(i => i.Id == sale.Id)).PaidAmount); // an abandoned QR creates no payment
        Assert.Empty(await f.Db.SalesPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateAttempt_RulesAreRefusedWithTheRequestField()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);
        var noVpa = await f.Accounts.CreateAsync(new CreateAccountInput("Plain bank", FinancialAccountKind.Bank, null, 0m, Day), f.UserId);

        await FailsAsync(() => NewQrAsync(f, sale, 0m), "Amount");
        await FailsAsync(() => NewQrAsync(f, sale, -5m), "Amount");
        await FailsAsync(() => NewQrAsync(f, sale, 1365.01m), "Amount");
        await FailsAsync(() => NewQrAsync(f, sale, 10.005m), "Amount"); // > 2 dp, never rounded
        await FailsAsync(() => NewQrAsync(f, sale, 100m, expectedDue: 1000m), "ExpectedDue");
        await FailsAsync(() => NewQrAsync(f, sale, 100m, account: noVpa.Id), "AccountId"); // AC18: no VPA
        await FailsAsync(() => NewQrAsync(f, sale, 100m, account: f.Cash.Id), "AccountId");
        await FailsAsync(() => NewQrAsync(f, sale, 100m, account: Guid.NewGuid()), "AccountId");
        Assert.Empty(await f.Db.UpiPaymentAttempts.ToListAsync());
        Assert.Null(await NewQrAsync(f, new SalesInvoice { Id = Guid.NewGuid(), InvoiceNo = "X" }, 100m)); // unknown sale
    }

    [Fact]
    public async Task CreateAttempt_OnACancelledOrPaidSale_IsRefusedOnStatus()
    {
        var f = await SeedAsync();
        var cancelled = await SaleAsync(f);
        await f.Sales.CancelSaleAsync(cancelled.Id, f.UserId);
        var paid = await SaleAsync(f, 1365m, PaymentMethod.Cash);

        await FailsAsync(() => NewQrAsync(f, cancelled), "Status");
        await FailsAsync(() => NewQrAsync(f, paid), "Status");
    }

    [Fact]
    public async Task CreateAttempt_RefusedWhenTheBaseCurrencyIsNotInr()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);
        f.Inr.Code = "USD";
        await f.Db.SaveChangesAsync();

        await FailsAsync(() => NewQrAsync(f, sale), "Status");
    }

    [Fact]
    public async Task CreateAttempt_ANewQrClosesThePreviousPending_CancelledOrExpired()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);
        var first = (await NewQrAsync(f, sale, 100m))!;

        var second = (await NewQrAsync(f, sale, 200m))!;
        Assert.Equal(UpiPaymentAttemptStatus.Cancelled, (await f.Db.UpiPaymentAttempts.SingleAsync(a => a.Id == first.Id)).Status);
        Assert.NotNull((await f.Db.UpiPaymentAttempts.SingleAsync(a => a.Id == first.Id)).ClosedAt);

        f.Clock.Now = f.Clock.Now.AddMinutes(16);
        var third = (await NewQrAsync(f, sale, 300m))!;
        Assert.Equal(UpiPaymentAttemptStatus.Expired, (await f.Db.UpiPaymentAttempts.SingleAsync(a => a.Id == second.Id)).Status);
        Assert.Single(await f.Db.UpiPaymentAttempts.Where(a => a.Status == UpiPaymentAttemptStatus.Pending).ToListAsync());
        Assert.Equal(third.Id, (await f.Db.UpiPaymentAttempts.SingleAsync(a => a.Status == UpiPaymentAttemptStatus.Pending)).Id);
    }

    [Fact]
    public async Task CreateAttempt_SameIdempotencyKey_ReturnsTheSameAttempt()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);

        var one = await NewQrAsync(f, sale, 100m, key: "qr-1");
        var again = await NewQrAsync(f, sale, 100m, key: "qr-1");

        Assert.Equal(one!.Id, again!.Id);
        Assert.Single(await f.Db.UpiPaymentAttempts.ToListAsync());
    }

    [Fact]
    public async Task CancelAttempt_ClosesItWithoutAPayment_AndOnlyOnce()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);
        var attempt = (await NewQrAsync(f, sale))!;

        var cancelled = await f.Upi.CancelAttemptAsync(sale.Id, attempt.Id, f.UserId);

        Assert.Equal(UpiPaymentAttemptStatus.Cancelled, cancelled!.Status);
        Assert.Equal(f.UserId, cancelled.ClosedByUserId);
        Assert.Empty(await f.Db.SalesPayments.ToListAsync());
        await Assert.ThrowsAsync<UpiAttemptConflictException>(() => f.Upi.CancelAttemptAsync(sale.Id, attempt.Id, f.UserId));
        await Assert.ThrowsAsync<UpiAttemptConflictException>(() => f.Upi.ConfirmAttemptAsync(sale.Id, attempt.Id, new ConfirmUpiAttemptInput(Utr), f.UserId));
        Assert.Null(await f.Upi.CancelAttemptAsync(sale.Id, Guid.NewGuid(), f.UserId));
    }

    // ---------------------------------------------------------------- confirm (AC6, AC7, AC13)

    [Fact]
    public async Task ConfirmAttempt_RecordsTheUpiPayment_WithUtrProviderSnapshotAndClaim()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);
        var attempt = (await NewQrAsync(f, sale, 500m))!;
        f.Clock.Now = f.Clock.Now.AddMinutes(3);

        var invoice = await f.Upi.ConfirmAttemptAsync(sale.Id, attempt.Id, new ConfirmUpiAttemptInput($" {Utr} "), f.UserId);

        Assert.Equal(500m, invoice!.PaidAmount);
        Assert.Equal(865m, invoice.DueAmount);
        var payment = await f.Db.SalesPayments.AsNoTracking().SingleAsync();
        Assert.Equal((PaymentMethod.Upi, 500m, Utr, PaymentProvider.Manual), (payment.PaymentMethod, payment.Amount, payment.Reference, payment.Provider));
        Assert.Equal(("shop@oksbi", "Sellora Mart"), (payment.UpiVpa, payment.UpiPayeeName));
        var txn = await f.Db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.SalesPaymentId == payment.Id);
        Assert.Equal(f.Bank.Id, txn.AccountId);
        Assert.Equal(Utr, txn.SourceReference);
        Assert.Equal(MoneyDirection.In, txn.Direction);
        var claim = await f.Db.PaymentReferenceClaims.AsNoTracking().SingleAsync();
        Assert.Equal((PaymentMethod.Upi, Utr, payment.Id, null), (claim.PaymentMethod, claim.Reference, claim.SalesPaymentId, claim.ReleasedAt));
        var confirmed = await f.Db.UpiPaymentAttempts.AsNoTracking().SingleAsync();
        Assert.Equal((UpiPaymentAttemptStatus.Confirmed, payment.Id, f.UserId), (confirmed.Status, confirmed.ConfirmedSalesPaymentId, confirmed.ConfirmedByUserId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345678901")]
    [InlineData("1234567890123")]
    [InlineData("12345678901a")]
    [InlineData("1234 5678 9012")]
    public async Task ConfirmAttempt_BadUtr_IsRefused_AndTheAttemptStaysPending(string utr)
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);
        var attempt = (await NewQrAsync(f, sale))!;

        await FailsAsync(() => f.Upi.ConfirmAttemptAsync(sale.Id, attempt.Id, new ConfirmUpiAttemptInput(utr), f.UserId), "Utr");

        Assert.Equal(UpiPaymentAttemptStatus.Pending, (await f.Db.UpiPaymentAttempts.AsNoTracking().SingleAsync()).Status);
        Assert.Empty(await f.Db.SalesPayments.ToListAsync());
    }

    [Fact]
    public async Task ConfirmAttempt_DuplicateUtr_IsRefused_AndAReversalFreesIt()
    {
        var f = await SeedAsync();
        var one = await SaleAsync(f);
        var two = await SaleAsync(f);
        await f.Upi.ConfirmAttemptAsync(one.Id, (await NewQrAsync(f, one, 100m))!.Id, new ConfirmUpiAttemptInput(Utr), f.UserId);
        var second = (await NewQrAsync(f, two, 100m))!;

        await FailsAsync(() => f.Upi.ConfirmAttemptAsync(two.Id, second.Id, new ConfirmUpiAttemptInput(Utr), f.UserId), "Utr");
        Assert.Single(await f.Db.SalesPayments.ToListAsync());

        // AC9: reversing the payment releases the claim (both stamps together) and the same UTR is accepted again.
        var payment = await f.Db.SalesPayments.AsNoTracking().SingleAsync();
        await f.Sales.ReversePaymentAsync(one.Id, payment.Id, new ReversePaymentInput("wrong sale"), f.UserId);
        var reversal = await f.Db.SalesPayments.AsNoTracking().SingleAsync(p => p.Kind == PaymentEntryKind.Reversal);
        var released = await f.Db.PaymentReferenceClaims.AsNoTracking().SingleAsync();
        Assert.NotNull(released.ReleasedAt);
        Assert.Equal(reversal.Id, released.ReleasedBySalesPaymentId);

        await f.Upi.ConfirmAttemptAsync(two.Id, second.Id, new ConfirmUpiAttemptInput(Utr), f.UserId);
        Assert.Equal(2, await f.Db.PaymentReferenceClaims.CountAsync());
        Assert.Single(await f.Db.PaymentReferenceClaims.Where(c => c.ReleasedAt == null).ToListAsync());
    }

    [Fact]
    public async Task ConfirmAttempt_Expired_PersistsExpired_AndConflicts()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);
        var attempt = (await NewQrAsync(f, sale))!;
        f.Clock.Now = f.Clock.Now.AddMinutes(15);

        await Assert.ThrowsAsync<UpiAttemptConflictException>(() => f.Upi.ConfirmAttemptAsync(sale.Id, attempt.Id, new ConfirmUpiAttemptInput(Utr), f.UserId));

        var saved = await f.Db.UpiPaymentAttempts.AsNoTracking().SingleAsync();
        Assert.Equal(UpiPaymentAttemptStatus.Expired, saved.Status);
        Assert.NotNull(saved.ClosedAt);
        Assert.Empty(await f.Db.SalesPayments.ToListAsync());
        // a new QR can be shown afterwards
        Assert.NotNull(await NewQrAsync(f, sale));
    }

    [Fact]
    public async Task ConfirmAttempt_Twice_SecondGetsAConflict_AndNoSecondPayment()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);
        var attempt = (await NewQrAsync(f, sale, 100m))!;
        await f.Upi.ConfirmAttemptAsync(sale.Id, attempt.Id, new ConfirmUpiAttemptInput(Utr), f.UserId);

        await Assert.ThrowsAsync<UpiAttemptConflictException>(() => f.Upi.ConfirmAttemptAsync(sale.Id, attempt.Id, new ConfirmUpiAttemptInput("999999999999"), f.UserId));

        Assert.Single(await f.Db.SalesPayments.ToListAsync());
    }

    [Fact]
    public async Task ConfirmAttempt_RechecksDueStatusAndAccount()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);
        var big = (await NewQrAsync(f, sale, 1000m))!;
        await f.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(800m, PaymentMethod.Cash, 1365m), f.UserId); // due is now 565

        await FailsAsync(() => f.Upi.ConfirmAttemptAsync(sale.Id, big.Id, new ConfirmUpiAttemptInput(Utr), f.UserId), "Amount");
        Assert.Equal(UpiPaymentAttemptStatus.Pending, (await f.Db.UpiPaymentAttempts.AsNoTracking().SingleAsync()).Status); // stays Pending, can be cancelled

        // The account deactivated between QR and confirm.
        var small = (await NewQrAsync(f, sale, 100m))!;
        (await f.Db.FinancialAccounts.SingleAsync(a => a.Id == f.Bank.Id)).IsActive = false;
        await f.Db.SaveChangesAsync();
        await FailsAsync(() => f.Upi.ConfirmAttemptAsync(sale.Id, small.Id, new ConfirmUpiAttemptInput(Utr), f.UserId), "AccountId");

        // A cancelled sale can no longer be confirmed.
        (await f.Db.FinancialAccounts.SingleAsync(a => a.Id == f.Bank.Id)).IsActive = true;
        await f.Db.SaveChangesAsync();
        await f.Sales.CancelSaleAsync(sale.Id, f.UserId);
        await FailsAsync(() => f.Upi.ConfirmAttemptAsync(sale.Id, small.Id, new ConfirmUpiAttemptInput(Utr), f.UserId), "Status");
    }

    [Fact]
    public async Task ConfirmAttempt_AfterTheVpaIsChanged_StillPostsTheSnapshot()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);
        var attempt = (await NewQrAsync(f, sale, 100m))!;
        await f.Accounts.UpdateAsync(f.Bank.Id, new UpdateAccountInput("SBI Current", null) { UpiVpa = "new@oksbi", UpiPayeeName = "New Name" });

        await f.Upi.ConfirmAttemptAsync(sale.Id, attempt.Id, new ConfirmUpiAttemptInput(Utr), f.UserId);

        var payment = await f.Db.SalesPayments.AsNoTracking().SingleAsync();
        Assert.Equal(("shop@oksbi", "Sellora Mart"), (payment.UpiVpa, payment.UpiPayeeName)); // AC15
    }

    [Fact]
    public async Task ConfirmAttempt_SameIdempotencyKey_ReplaysWithoutASecondPayment()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);
        var attempt = (await NewQrAsync(f, sale, 100m))!;

        await f.Upi.ConfirmAttemptAsync(sale.Id, attempt.Id, new ConfirmUpiAttemptInput(Utr, "confirm-1"), f.UserId);
        var replay = await f.Upi.ConfirmAttemptAsync(sale.Id, attempt.Id, new ConfirmUpiAttemptInput(Utr, "confirm-1"), f.UserId);

        Assert.Equal(100m, replay!.PaidAmount);
        Assert.Single(await f.Db.SalesPayments.ToListAsync());
        await FailsAsync(() => f.Upi.ConfirmAttemptAsync(sale.Id, Guid.NewGuid(), new ConfirmUpiAttemptInput(Utr, "confirm-1"), f.UserId), "IdempotencyKey");
    }

    [Fact]
    public void IntentUri_CarriesPayeeAmountAndInvoice_UrlEncoded()
    {
        var uri = UpiIntentUri.Build("shop@oksbi", "Sellora Mart & Co", 500m, "INV/2026 0001");

        Assert.Equal("upi://pay?pa=shop@oksbi&pn=Sellora%20Mart%20%26%20Co&am=500.00&cu=INR&tr=INV%2F2026%200001&tn=INV%2F2026%200001", uri);
    }

    // ---------------------------------------------------------------- UPI on create-sale and add-payment (AC21)

    [Fact]
    public async Task CreateSale_Upi_NeedsABankAccountAndAValidUnusedUtr()
    {
        var f = await SeedAsync();

        await FailsAsync(() => SaleAsync(f, 500m), "AccountId");                                  // no account
        await FailsAsync(() => SaleAsync(f, 500m, account: f.Cash.Id, utr: Utr), "AccountId");    // cash account
        await FailsAsync(() => SaleAsync(f, 500m, account: f.Bank.Id), "Utr");                    // no UTR
        await FailsAsync(() => SaleAsync(f, 500m, account: f.Bank.Id, utr: "12345"), "Utr");      // bad UTR
        await FailsAsync(() => SaleAsync(f, 1400m, account: f.Bank.Id, utr: Utr), "PaidAmount");  // no change to hand back for UPI
        Assert.Empty(await f.Db.SalesPayments.ToListAsync());

        var sale = await SaleAsync(f, 500m, account: f.Bank.Id, utr: Utr); // a Bank account without a QR attempt, no snapshot (UPI-D14)
        var payment = await f.Db.SalesPayments.AsNoTracking().SingleAsync();
        Assert.Equal((Utr, PaymentProvider.Manual, null, null), (payment.Reference, payment.Provider, payment.UpiVpa, payment.UpiPayeeName));
        Assert.Equal(Utr, (await f.Db.FinancialTransactions.AsNoTracking().SingleAsync()).SourceReference);
        Assert.Single(await f.Db.PaymentReferenceClaims.ToListAsync());
        Assert.Equal(865m, sale.DueAmount);

        await FailsAsync(() => SaleAsync(f, 500m, account: f.Bank.Id, utr: Utr), "Utr"); // duplicate
        Assert.Single(await f.Db.SalesInvoices.Where(i => i.PaidAmount > 0).ToListAsync());
    }

    [Fact]
    public async Task CreateSale_Upi_WithNothingPaid_NeedsNoAccountOrUtr_AndOtherMethodsAreUnchanged()
    {
        var f = await SeedAsync();

        var due = await SaleAsync(f); // POS flow: bill first, then the QR (UPI-D4)
        var cash = await SaleAsync(f, 2000m, PaymentMethod.Cash); // change is still capped for cash

        Assert.Equal(1365m, due.DueAmount);
        Assert.Equal(1365m, cash.PaidAmount);
        Assert.Empty(await f.Db.PaymentReferenceClaims.ToListAsync());
    }

    [Fact]
    public async Task AddPayment_Upi_NeedsABankAccountAndAValidUnusedUtr()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);

        await FailsAsync(() => f.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(100m, PaymentMethod.Upi, 1365m, null, Utr), f.UserId), "AccountId");
        await FailsAsync(() => f.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(100m, PaymentMethod.Upi, 1365m, f.Cash.Id, Utr), f.UserId), "AccountId");
        await FailsAsync(() => f.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(100m, PaymentMethod.Upi, 1365m, f.Bank.Id), f.UserId), "Utr");
        await FailsAsync(() => f.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(100m, PaymentMethod.Upi, 1365m, f.Bank.Id, "abc"), f.UserId), "Utr");
        Assert.Empty(await f.Db.SalesPayments.ToListAsync());

        await f.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(100m, PaymentMethod.Upi, 1365m, f.Bank.Id, Utr), f.UserId);
        await FailsAsync(() => f.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(100m, PaymentMethod.Upi, 1265m, f.Bank.Id, Utr), f.UserId), "Utr");
        Assert.Single(await f.Db.SalesPayments.ToListAsync());
    }

    // ---------------------------------------------------------------- 2 decimals (UPI-D19) and refund reference (UPI-D10)

    [Fact]
    public async Task PaymentAmounts_WithMoreThanTwoDecimals_AreRefused_ForEveryMethod()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f, 0m, PaymentMethod.Cash);

        await FailsAsync(() => f.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(100.005m, PaymentMethod.Cash, 1365m), f.UserId), "Amount");
        await FailsAsync(() => f.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(100.001m, PaymentMethod.Card, 1365m, f.Bank.Id, Reference: "A1B2C3"), f.UserId), "Amount");
        await FailsAsync(() => f.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(100.123m, PaymentMethod.Upi, 1365m, f.Bank.Id, Utr), f.UserId), "Amount");
        await FailsAsync(() => SaleAsync(f, 10.001m, PaymentMethod.Cash), "PaidAmount");
        Assert.Empty(await f.Db.SalesPayments.ToListAsync());

        await f.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(100.05m, PaymentMethod.Cash, 1365m), f.UserId);
        await FailsAsync(() => f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(10.005m, PaymentMethod.Cash, 100.05m), f.UserId), "Amount");

        var purchase = await f.Purchases.CreatePurchaseAsync(new CreatePurchaseInput(f.Supplier.Id, new DateOnly(2026, 9, 2), null, null, PaymentMethod.Cash, 0,
            [new PurchaseLineInput(f.Product.Id, f.LooseKg.Id, 10, 50, 0, 0)]), f.UserId);
        await FailsAsync(() => f.Purchases.AddPaymentAsync(purchase.Id, new AddPurchasePaymentInput(10.005m, PaymentMethod.Cash, purchase.DueAmount), f.UserId), "Amount");
    }

    [Fact]
    public async Task Refund_AcceptsAnOptionalReference_NotUnique_AtMost50()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f, 1365m, PaymentMethod.Cash);
        await f.Sales.CancelSaleAsync(sale.Id, f.UserId); // everything paid on a cancelled sale is refundable
        var funded = await f.Accounts.CreateAsync(new CreateAccountInput("Funded bank", FinancialAccountKind.Bank, null, 5000m, Day), f.UserId);

        await FailsAsync(() => f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, PaymentMethod.Upi, 1365m, funded.Id, null, null, new string('9', 51)), f.UserId), "Reference");
        await f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, PaymentMethod.Upi, 1365m, funded.Id, null, null, " 998877665544 "), f.UserId);
        await f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, PaymentMethod.Upi, 1265m, funded.Id, null, null, "998877665544"), f.UserId); // same reference may repeat
        await f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, PaymentMethod.Cash, 1165m), f.UserId);

        var refunds = await f.Db.SalesPayments.AsNoTracking().Where(p => p.Kind == PaymentEntryKind.Refund).OrderBy(p => p.CreatedAt).ToListAsync();
        Assert.Equal(["998877665544", "998877665544", null], refunds.Select(r => r.Reference));
        Assert.Empty(await f.Db.PaymentReferenceClaims.ToListAsync()); // refunds never claim
    }

    // ---------------------------------------------------------------- UPI-D27: UPI refunds leave from a Bank account

    [Fact]
    public async Task SaleRefund_ByUpi_NeedsABankAccount()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f, 1365m, PaymentMethod.Cash);
        await f.Sales.CancelSaleAsync(sale.Id, f.UserId);
        var till = await f.Accounts.CreateAsync(new CreateAccountInput("Till", FinancialAccountKind.Cash, null, 5000m, Day), f.UserId);

        await FailsAsync(() => f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, PaymentMethod.Upi, 1365m), f.UserId), "AccountId");
        var message = await FailsAsync(() => f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, PaymentMethod.Upi, 1365m, till.Id), f.UserId), "AccountId");
        Assert.Contains("not a bank account", message);
        Assert.Empty(await f.Db.SalesPayments.Where(p => p.Kind == PaymentEntryKind.Refund).ToListAsync());

        var funded = await f.Accounts.CreateAsync(new CreateAccountInput("Funded bank", FinancialAccountKind.Bank, null, 5000m, Day), f.UserId);
        await f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, PaymentMethod.Upi, 1365m, funded.Id), f.UserId);
        await f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, PaymentMethod.Cash, 1265m, till.Id), f.UserId); // other methods unchanged
    }

    [Fact]
    public async Task SaleReturn_WithAUpiRefund_NeedsABankAccount_AndNothingIsSaved()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f, 1365m, PaymentMethod.Cash);
        var till = await f.Accounts.CreateAsync(new CreateAccountInput("Till", FinancialAccountKind.Cash, null, 5000m, Day), f.UserId);
        Task<SalesReturn> Return(Guid? account) => f.Sales.CreateReturnAsync(new CreateSaleReturnInput(sale.Id, Day, "damaged",
            [new SaleReturnLineInput(sale.Lines.Single().Id, null, 2)], new RefundDetails(100m, PaymentMethod.Upi, account)), f.UserId);

        await FailsAsync(() => Return(null), "AccountId");
        await FailsAsync(() => Return(till.Id), "AccountId");
        Assert.Empty(await f.Db.SalesReturns.ToListAsync());

        var funded = await f.Accounts.CreateAsync(new CreateAccountInput("Funded bank", FinancialAccountKind.Bank, null, 5000m, Day), f.UserId);
        await Return(funded.Id);
        Assert.Single(await f.Db.SalesPayments.Where(p => p.Kind == PaymentEntryKind.Refund).ToListAsync());
    }

    // ---------------------------------------------------------------- replay after losing branch access

    /// <summary>A second context over the same in-memory store whose branch scope sees no branch (the caller lost access since the first call).</summary>
    private static SelloraDbContext OutsideBranches(Fixture f)
    {
        var store = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptions>(f.Db)
            .FindExtension<Microsoft.EntityFrameworkCore.InMemory.Infrastructure.Internal.InMemoryOptionsExtension>()!.StoreName;
        return new SelloraDbContext(new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(store).Options, TestCompany.Context, BranchContext.None);
    }

    [Fact]
    public async Task CreateAttempt_ReplayAfterLosingBranchAccess_IsNotFound()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);
        var first = await NewQrAsync(f, sale, 100m, key: "qr-1");
        Assert.NotNull(first);
        await using var outsider = OutsideBranches(f);

        var replay = await new UpiPaymentService(outsider, f.Clock).CreateAttemptAsync(sale.Id, new CreateUpiAttemptInput(f.Bank.Id, 100m, null, "qr-1"), f.UserId);

        Assert.Null(replay);
    }

    [Fact]
    public async Task ConfirmAttempt_ReplayAfterLosingBranchAccess_IsNotFound()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f);
        var attempt = (await NewQrAsync(f, sale, 100m))!;
        await f.Upi.ConfirmAttemptAsync(sale.Id, attempt.Id, new ConfirmUpiAttemptInput(Utr, "confirm-1"), f.UserId);
        await using var outsider = OutsideBranches(f);

        var replay = await new UpiPaymentService(outsider, f.Clock).ConfirmAttemptAsync(sale.Id, attempt.Id, new ConfirmUpiAttemptInput(Utr, "confirm-1"), f.UserId);

        Assert.Null(replay);
    }
}
