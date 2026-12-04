using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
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

/// <summary>Card and bank transfer payments (docs/features/card-bank-transfer-payments.md): Bank-account rule, approval code / UTR formats, UTR claims
/// per method, refunds, supplier payment references, report search. InMemory: the advisory lock and unique indexes are not exercised here
/// (Postgres integration tests).</summary>
public class CardBankTransferPaymentTests
{
    private const string Approval = "A1B2C3";
    private const string BankUtr = "SBIN123456789012";
    private static readonly DateOnly Day = new(2026, 9, 18);

    private sealed record Fixture(
        SelloraDbContext Db, ISalesService Sales, FinancialAccountService Accounts, PurchaseService Purchases, AccountsReportsController Reports,
        Supplier Supplier, Customer Customer, Product Product, ProductUnit LooseKg, FinancialAccount Bank, FinancialAccount Cash, Guid UserId);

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
        var bank = await accounts.CreateAsync(new CreateAccountInput("SBI Current", FinancialAccountKind.Bank, null, 5000m, Day), user.Id);
        var cash = await accounts.CreateAsync(new CreateAccountInput("Main Cash", FinancialAccountKind.Cash, null, 5000m, Day), user.Id);

        var purchases = new PurchaseService(db, new ExchangeRateService(db));
        await purchases.CreatePurchaseAsync(new CreatePurchaseInput(supplier.Id, new DateOnly(2026, 9, 1), null, null, PaymentMethod.Cash, 0,
            [new PurchaseLineInput(product.Id, bag.Id, 30, 580, 0, 0)]), user.Id);

        var reports = new AccountsReportsController(db, new FakeEffectivePermissions("Reports.Accounts"));
        return new Fixture(db, ListPricedSales.For(db), accounts, purchases, reports, supplier, customer, product, looseKg, bank, cash, user.Id);
    }

    // 20 kg @ 65 = 1300 + 5% GST = 1365.
    private static Task<SalesInvoice> SaleAsync(
        Fixture f, decimal paid, PaymentMethod method, Guid? account = null, string? utr = null, string? reference = null,
        string? last4 = null, CardNetwork? network = null, DateOnly? receivedOn = null) =>
        f.Sales.CreateSaleAsync(new CreateSaleInput(f.Customer.Id, Day, method, paid, [new SaleLineInput(f.Product.Id, f.LooseKg.Id, 20, 65, 0)], account,
            Utr: utr, Reference: reference, CardLast4: last4, CardNetwork: network, ReceivedOn: receivedOn), f.UserId);

    private static Task<SalesInvoice?> PayAsync(
        Fixture f, SalesInvoice sale, decimal amount, PaymentMethod method, Guid? account = null, string? utr = null, string? reference = null,
        string? last4 = null, CardNetwork? network = null, DateOnly? receivedOn = null) =>
        f.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(amount, method, sale.DueAmount, account, utr, reference, last4, network, receivedOn), f.UserId);

    private static async Task<string> FailsAsync(Func<Task> act, string field)
    {
        var ex = await Assert.ThrowsAsync<DomainValidationException>(act);
        Assert.Equal(field, ex.Field);
        return ex.Message;
    }

    private static T Value<T>(ActionResult<T> r) => (T)((OkObjectResult)r.Result!).Value!;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    // ---------------------------------------------------------------- card on create-sale (rule 1, AC1, AC2, AC3)

    [Fact]
    public async Task CreateSale_Card_SavesTrimmedUpperCaseReference_ManualProvider_NoClaim_AndStatementReference()
    {
        var f = await SeedAsync();

        var sale = await SaleAsync(f, 500m, PaymentMethod.Card, f.Bank.Id, reference: " a1b2c3 ", last4: " 4242 ", network: CardNetwork.RuPay);

        var payment = await f.Db.SalesPayments.AsNoTracking().SingleAsync();
        Assert.Equal((Approval, PaymentProvider.Manual, "4242", CardNetwork.RuPay, (DateOnly?)null), (payment.Reference, payment.Provider, payment.CardLast4, payment.CardNetwork, payment.ReceivedOn));
        Assert.Equal(PaymentMethod.Card, payment.PaymentMethod);
        var money = await f.Db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.SalesPaymentId == payment.Id);
        Assert.Equal((Approval, f.Bank.Id), (money.SourceReference, money.AccountId));
        Assert.Empty(await f.Db.PaymentReferenceClaims.ToListAsync()); // CB-D6: approval codes are not unique
        Assert.Equal(865m, sale.DueAmount);
    }

    [Fact]
    public async Task CreateSale_Card_NeedsABankAccountAndAnApprovalCode_AndNothingIsSaved()
    {
        var f = await SeedAsync();

        await FailsAsync(() => SaleAsync(f, 500m, PaymentMethod.Card, null, reference: Approval), "AccountId");
        await FailsAsync(() => SaleAsync(f, 500m, PaymentMethod.Card, f.Cash.Id, reference: Approval), "AccountId");
        await FailsAsync(() => SaleAsync(f, 500m, PaymentMethod.Card, f.Bank.Id), "Reference");
        await FailsAsync(() => SaleAsync(f, 500m, PaymentMethod.Card, f.Bank.Id, reference: "   "), "Reference");
        await FailsAsync(() => SaleAsync(f, 500m, PaymentMethod.Card, null), "AccountId"); // validation order: account first

        Assert.Empty(await f.Db.SalesInvoices.ToListAsync());
        Assert.Empty(await f.Db.SalesPayments.ToListAsync());
    }

    [Theory]
    [InlineData("ABC")]            // too short
    [InlineData("ABCDEFGHIJKLM")]  // 13
    [InlineData("A1-B2C3")]        // hyphen: rejected, never stripped (CB-D11)
    [InlineData("A1 B2C3")]        // inner space
    [InlineData("A1B2C3!")]
    public async Task CreateSale_Card_RejectsBadApprovalCodes(string reference)
    {
        var f = await SeedAsync();
        await FailsAsync(() => SaleAsync(f, 500m, PaymentMethod.Card, f.Bank.Id, reference: reference), "Reference");
        Assert.Empty(await f.Db.SalesPayments.ToListAsync());
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("12a4")]
    [InlineData("123")]
    [InlineData("1 23")]
    public async Task CreateSale_Card_RejectsBadLast4(string last4)
    {
        var f = await SeedAsync();
        await FailsAsync(() => SaleAsync(f, 500m, PaymentMethod.Card, f.Bank.Id, reference: Approval, last4: last4), "CardLast4");
        Assert.Empty(await f.Db.SalesPayments.ToListAsync());
    }

    [Fact]
    public async Task CreateSale_Card_AcceptsBoundaryLengths_BlankLast4AsNone_AndRefusesAnUnknownNetwork()
    {
        var f = await SeedAsync();

        await SaleAsync(f, 100m, PaymentMethod.Card, f.Bank.Id, reference: "ABCD", last4: "  ");
        await SaleAsync(f, 100m, PaymentMethod.Card, f.Bank.Id, reference: "ABCDEFGHIJKL", last4: "0007", network: CardNetwork.Amex);
        await FailsAsync(() => SaleAsync(f, 100m, PaymentMethod.Card, f.Bank.Id, reference: Approval, network: (CardNetwork)99), "CardNetwork");

        var rows = await f.Db.SalesPayments.AsNoTracking().OrderBy(p => p.CreatedAt).ToListAsync();
        Assert.Equal(["ABCD", "ABCDEFGHIJKL"], rows.Select(r => r.Reference));
        Assert.Equal([null, "0007"], rows.Select(r => r.CardLast4));
        Assert.Equal([(CardNetwork?)null, CardNetwork.Amex], rows.Select(r => r.CardNetwork));
    }

    [Fact]
    public async Task CreateSale_Card_ApprovalCodeRepeats_AndOverpaymentIsRefused()
    {
        var f = await SeedAsync();

        await SaleAsync(f, 100m, PaymentMethod.Card, f.Bank.Id, reference: Approval);
        await SaleAsync(f, 100m, PaymentMethod.Card, f.Bank.Id, reference: Approval); // CB-D6: not unique
        await FailsAsync(() => SaleAsync(f, 1400m, PaymentMethod.Card, f.Bank.Id, reference: Approval), "PaidAmount"); // rule 6: no change for card

        Assert.Equal(2, await f.Db.SalesPayments.CountAsync());
        Assert.Empty(await f.Db.PaymentReferenceClaims.ToListAsync());
    }

    // ---------------------------------------------------------------- card on add-payment

    [Fact]
    public async Task AddPayment_Card_SameRulesAsCreate()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f, 0m, PaymentMethod.Cash);

        await FailsAsync(() => PayAsync(f, sale, 100m, PaymentMethod.Card, null, reference: Approval), "AccountId");
        await FailsAsync(() => PayAsync(f, sale, 100m, PaymentMethod.Card, f.Cash.Id, reference: Approval), "AccountId");
        await FailsAsync(() => PayAsync(f, sale, 100m, PaymentMethod.Card, f.Bank.Id), "Reference");
        await FailsAsync(() => PayAsync(f, sale, 100m, PaymentMethod.Card, f.Bank.Id, reference: "AB-CD"), "Reference");
        await FailsAsync(() => PayAsync(f, sale, 100m, PaymentMethod.Card, f.Bank.Id, reference: Approval, last4: "12345"), "CardLast4");
        Assert.Empty(await f.Db.SalesPayments.ToListAsync());

        var paid = await PayAsync(f, sale, 100m, PaymentMethod.Card, f.Bank.Id, reference: "x9y8z7", last4: "1111", network: CardNetwork.Visa);
        Assert.Equal(1265m, paid!.DueAmount);
        var payment = await f.Db.SalesPayments.AsNoTracking().SingleAsync();
        Assert.Equal(("X9Y8Z7", "1111", CardNetwork.Visa, PaymentProvider.Manual), (payment.Reference, payment.CardLast4, payment.CardNetwork, payment.Provider));
        Assert.Equal("X9Y8Z7", (await f.Db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.SalesPaymentId == payment.Id)).SourceReference);
    }

    // ---------------------------------------------------------------- bank transfer (rules 4, 5, 6, AC4-AC7)

    [Fact]
    public async Task CreateSale_BankTransfer_SavesUpperCaseUtr_ClaimsItForTheMethod_AndKeepsReceivedOn()
    {
        var f = await SeedAsync();

        await SaleAsync(f, 500m, PaymentMethod.BankTransfer, f.Bank.Id, utr: " " + BankUtr.ToLowerInvariant() + " ", receivedOn: Day.AddDays(1));

        var payment = await f.Db.SalesPayments.AsNoTracking().SingleAsync();
        Assert.Equal((BankUtr, PaymentProvider.Manual, Day.AddDays(1), (string?)null, (CardNetwork?)null),
            (payment.Reference, payment.Provider, payment.ReceivedOn, payment.CardLast4, payment.CardNetwork));
        Assert.Equal(Day, payment.PaymentDate); // CB-D10: received-on is information only
        var claim = await f.Db.PaymentReferenceClaims.AsNoTracking().SingleAsync();
        Assert.Equal((PaymentMethod.BankTransfer, BankUtr, payment.Id, (DateTimeOffset?)null), (claim.PaymentMethod, claim.Reference, claim.SalesPaymentId, claim.ReleasedAt));
        Assert.Equal(BankUtr, (await f.Db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.SalesPaymentId == payment.Id)).SourceReference);
    }

    [Fact]
    public async Task CreateSale_BankTransfer_NeedsABankAccountAndAWellFormedUtr()
    {
        var f = await SeedAsync();

        await FailsAsync(() => SaleAsync(f, 500m, PaymentMethod.BankTransfer, null, utr: BankUtr), "AccountId");
        await FailsAsync(() => SaleAsync(f, 500m, PaymentMethod.BankTransfer, f.Cash.Id, utr: BankUtr), "AccountId");
        await FailsAsync(() => SaleAsync(f, 500m, PaymentMethod.BankTransfer, f.Bank.Id), "Utr");
        await FailsAsync(() => SaleAsync(f, 500m, PaymentMethod.BankTransfer, f.Bank.Id, utr: null, reference: BankUtr), "Utr"); // reference is not the UTR (CB-D8)
        foreach (var bad in new[] { "ABC12", "SBIN 123456", "SBIN-123456", new string('A', 23), "UTR#12345" })
        {
            await FailsAsync(() => SaleAsync(f, 500m, PaymentMethod.BankTransfer, f.Bank.Id, utr: bad), "Utr");
        }
        await FailsAsync(() => SaleAsync(f, 1400m, PaymentMethod.BankTransfer, f.Bank.Id, utr: BankUtr), "PaidAmount");

        Assert.Empty(await f.Db.SalesPayments.ToListAsync());
        Assert.Empty(await f.Db.PaymentReferenceClaims.ToListAsync());

        await SaleAsync(f, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: "ABC123"); // 6
        await SaleAsync(f, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: new string('9', 22)); // 22
        Assert.Equal(2, await f.Db.PaymentReferenceClaims.CountAsync());
    }

    [Fact]
    public async Task BankTransfer_ReceivedOn_MustNotBeFutureOrBeforeTheInvoiceDate()
    {
        var f = await SeedAsync();

        await FailsAsync(() => SaleAsync(f, 500m, PaymentMethod.BankTransfer, f.Bank.Id, utr: BankUtr, receivedOn: Today.AddDays(2)), "ReceivedOn");
        await FailsAsync(() => SaleAsync(f, 500m, PaymentMethod.BankTransfer, f.Bank.Id, utr: BankUtr, receivedOn: Day.AddDays(-1)), "ReceivedOn");
        Assert.Empty(await f.Db.SalesPayments.ToListAsync());

        await SaleAsync(f, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: "TOMORROW1", receivedOn: Today.AddDays(1)); // UTC today + 1 is allowed
        await SaleAsync(f, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: "INVDATE01", receivedOn: Day);              // the invoice date itself
        Assert.Equal(2, await f.Db.SalesPayments.CountAsync());

        var sale = await SaleAsync(f, 0m, PaymentMethod.Cash);
        await FailsAsync(() => PayAsync(f, sale, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: BankUtr, receivedOn: Day.AddDays(-1)), "ReceivedOn");
        await FailsAsync(() => PayAsync(f, sale, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: BankUtr, receivedOn: Today.AddDays(2)), "ReceivedOn");
    }

    [Fact]
    public async Task AddPayment_BankTransfer_NeedsBankAccountAndUtr_RefusesADuplicate_AndTheReversalFreesIt()
    {
        var f = await SeedAsync();
        var one = await SaleAsync(f, 0m, PaymentMethod.Cash);
        var two = await SaleAsync(f, 0m, PaymentMethod.Cash);

        await FailsAsync(() => PayAsync(f, one, 100m, PaymentMethod.BankTransfer, null, utr: BankUtr), "AccountId");
        await FailsAsync(() => PayAsync(f, one, 100m, PaymentMethod.BankTransfer, f.Cash.Id, utr: BankUtr), "AccountId");
        await FailsAsync(() => PayAsync(f, one, 100m, PaymentMethod.BankTransfer, f.Bank.Id), "Utr");
        await FailsAsync(() => PayAsync(f, one, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: "SBIN-1234"), "Utr");

        await PayAsync(f, one, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: BankUtr); // AC4

        var message = await FailsAsync(() => PayAsync(f, two, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: BankUtr.ToLowerInvariant()), "Utr"); // AC5
        Assert.Contains("bank transfer", message);
        Assert.Single(await f.Db.SalesPayments.ToListAsync());

        var payment = await f.Db.SalesPayments.AsNoTracking().SingleAsync();
        await f.Sales.ReversePaymentAsync(one.Id, payment.Id, new ReversePaymentInput("wrong invoice"), f.UserId); // AC6
        var claim = await f.Db.PaymentReferenceClaims.AsNoTracking().SingleAsync();
        Assert.NotNull(claim.ReleasedAt);

        await PayAsync(f, two, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: BankUtr);
        Assert.Equal(2, await f.Db.PaymentReferenceClaims.CountAsync());
        Assert.Single(await f.Db.PaymentReferenceClaims.Where(c => c.ReleasedAt == null).ToListAsync());

        await FailsAsync(() => SaleAsync(f, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: BankUtr), "Utr"); // create path too (last: the in-memory failure leaves tracked rows)
    }

    [Fact]
    public async Task BankTransfer_AndUpiClaimsAreIndependent_PerMethod()
    {
        var f = await SeedAsync();
        const string digits = "123456789012";

        await SaleAsync(f, 100m, PaymentMethod.Upi, f.Bank.Id, utr: digits);
        await SaleAsync(f, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: digits); // AC7: different method

        Assert.Equal([PaymentMethod.Upi, PaymentMethod.BankTransfer], (await f.Db.PaymentReferenceClaims.ToListAsync()).Select(c => c.PaymentMethod).OrderBy(m => m == PaymentMethod.Upi ? 0 : 1));
        var upiMessage = await FailsAsync(() => SaleAsync(f, 100m, PaymentMethod.Upi, f.Bank.Id, utr: digits), "Utr");
        var bankMessage = await FailsAsync(() => SaleAsync(f, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: digits), "Utr");
        Assert.Contains("UPI", upiMessage);
        Assert.Contains("bank transfer", bankMessage);
    }

    // ---------------------------------------------------------------- ignored fields (rule 12, UPI-D22)

    [Fact]
    public async Task FieldsAMethodDoesNotUse_AreIgnored()
    {
        var f = await SeedAsync();

        await SaleAsync(f, 100m, PaymentMethod.Cash, utr: "garbage", reference: "!!", last4: "99", network: (CardNetwork)99, receivedOn: Today.AddDays(30));
        await SaleAsync(f, 100m, PaymentMethod.Upi, f.Bank.Id, utr: "123456789012", reference: "!!", last4: "99", network: CardNetwork.Visa, receivedOn: Today.AddDays(30));
        await SaleAsync(f, 100m, PaymentMethod.Card, f.Bank.Id, utr: "garbage", reference: Approval, receivedOn: Today.AddDays(30));
        await SaleAsync(f, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: BankUtr, reference: "!!", last4: "99", network: CardNetwork.Visa);

        var rows = await f.Db.SalesPayments.AsNoTracking().OrderBy(p => p.CreatedAt).ToListAsync();
        Assert.Equal([null, "123456789012", Approval, BankUtr], rows.Select(r => r.Reference));
        Assert.Equal([null, null, null, null], rows.Select(r => r.CardLast4));
        Assert.Equal([(CardNetwork?)null, null, null, null], rows.Select(r => r.CardNetwork));
        Assert.Equal([(DateOnly?)null, null, null, null], rows.Select(r => r.ReceivedOn));
    }

    [Fact]
    public async Task CreateSale_WithNothingPaid_IgnoresEveryPaymentExtra()
    {
        var f = await SeedAsync();

        var card = await SaleAsync(f, 0m, PaymentMethod.Card, utr: "x", reference: "!!", last4: "99", network: (CardNetwork)99, receivedOn: Today.AddDays(30));
        var transfer = await SaleAsync(f, 0m, PaymentMethod.BankTransfer, f.Cash.Id, utr: "x", receivedOn: Today.AddDays(30));

        Assert.Equal([1365m, 1365m], [card.DueAmount, transfer.DueAmount]);
        Assert.Empty(await f.Db.SalesPayments.ToListAsync());
        Assert.Empty(await f.Db.PaymentReferenceClaims.ToListAsync());
    }

    // ---------------------------------------------------------------- refunds (rule 10, AC9)

    [Theory]
    [InlineData(PaymentMethod.Card)]
    [InlineData(PaymentMethod.BankTransfer)]
    [InlineData(PaymentMethod.Upi)]
    public async Task Refund_ByBankMethods_NeedsABankAccount_AndTakesAnOptionalReference(PaymentMethod method)
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f, 1365m, PaymentMethod.Cash);
        await f.Sales.CancelSaleAsync(sale.Id, f.UserId);

        await FailsAsync(() => f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, method, 1365m), f.UserId), "AccountId");
        await FailsAsync(() => f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, method, 1365m, f.Cash.Id), f.UserId), "AccountId");
        await FailsAsync(() => f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, method, 1365m, f.Bank.Id, Reference: new string('9', 51)), f.UserId), "Reference");

        await f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, method, 1365m, f.Bank.Id, Reference: "rrn 778-x"), f.UserId);
        await f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, method, 1265m, f.Bank.Id), f.UserId); // reference optional

        var refunds = await f.Db.SalesPayments.AsNoTracking().Where(p => p.Kind == PaymentEntryKind.Refund).OrderBy(p => p.CreatedAt).ToListAsync();
        Assert.Equal(["rrn 778-x", null], refunds.Select(r => r.Reference)); // free text, not normalised, not unique
        Assert.All(refunds, r => Assert.Null(r.CardLast4));
        Assert.Empty(await f.Db.PaymentReferenceClaims.ToListAsync());
    }

    [Fact]
    public async Task Refund_ByCash_KeepsThePlainAccountCheck()
    {
        var f = await SeedAsync();
        var sale = await SaleAsync(f, 1365m, PaymentMethod.Cash);
        await f.Sales.CancelSaleAsync(sale.Id, f.UserId);

        await f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, PaymentMethod.Cash, 1365m), f.UserId);
        await f.Sales.AddRefundAsync(sale.Id, new AddSaleRefundInput(100m, PaymentMethod.Cash, 1265m, f.Cash.Id), f.UserId);
        Assert.Equal(2, await f.Db.SalesPayments.CountAsync(p => p.Kind == PaymentEntryKind.Refund));
    }

    // ---------------------------------------------------------------- supplier payments (rule 11, CB-D9, AC10)

    private static Task<PurchaseOrder> BuyAsync(Fixture f, PaymentMethod method, decimal paid, Guid? account = null, string? reference = null) =>
        f.Purchases.CreatePurchaseAsync(new CreatePurchaseInput(f.Supplier.Id, new DateOnly(2026, 9, 2), null, null, method, paid,
            [new PurchaseLineInput(f.Product.Id, f.LooseKg.Id, 10, 50, 0, 0)], account, Reference: reference), f.UserId);

    [Fact]
    public async Task PurchasePayment_ByCardOrBankTransfer_KeepsTheReference_OnCreateAndAddPayment_AndCopiesItToTheStatement()
    {
        var f = await SeedAsync();

        var purchase = await BuyAsync(f, PaymentMethod.BankTransfer, 100m, reference: " NEFT-778 "); // no Bank-account rule on purchases (CB-D9)
        await f.Purchases.AddPaymentAsync(purchase.Id, new AddPurchasePaymentInput(50m, PaymentMethod.Card, purchase.OriginalDueAmount, f.Bank.Id, "slip 42"), f.UserId);

        var payments = await f.Db.PurchasePayments.AsNoTracking().OrderBy(p => p.CreatedAt).ToListAsync();
        Assert.Equal(["NEFT-778", "slip 42"], payments.Select(p => p.Reference));
        var money = await f.Db.FinancialTransactions.AsNoTracking().Where(t => t.PurchasePaymentId != null).ToListAsync();
        Assert.Equal(["NEFT-778", "slip 42"], payments.Select(p => money.Single(t => t.PurchasePaymentId == p.Id).SourceReference));
    }

    [Fact]
    public async Task PurchasePayment_Reference_IsIgnoredForOtherMethods_AndLimitedTo50()
    {
        var f = await SeedAsync();

        var purchase = await BuyAsync(f, PaymentMethod.Cash, 100m, reference: "NEFT-1");
        await f.Purchases.AddPaymentAsync(purchase.Id, new AddPurchasePaymentInput(50m, PaymentMethod.Upi, purchase.OriginalDueAmount, null, "NEFT-2"), f.UserId);
        await FailsAsync(() => f.Purchases.AddPaymentAsync(purchase.Id, new AddPurchasePaymentInput(10m, PaymentMethod.Card, purchase.OriginalDueAmount, null, new string('x', 51)), f.UserId), "Reference");
        await f.Purchases.AddPaymentAsync(purchase.Id, new AddPurchasePaymentInput(10m, PaymentMethod.Card, purchase.OriginalDueAmount, null, "   "), f.UserId);

        Assert.All(await f.Db.PurchasePayments.AsNoTracking().ToListAsync(), p => Assert.Null(p.Reference));
        Assert.All(await f.Db.FinancialTransactions.AsNoTracking().Where(t => t.PurchasePaymentId != null).ToListAsync(), t => Assert.Null(t.SourceReference));
    }

    [Fact]
    public async Task PurchasePaymentsReport_ShowsAndSearchesTheReference()
    {
        var f = await SeedAsync();
        await BuyAsync(f, PaymentMethod.BankTransfer, 100m, reference: "NEFT-778");
        await BuyAsync(f, PaymentMethod.Cash, 100m);

        var all = Value(await f.Reports.PurchasePayments(null, null, null, null, null, null, 1, 50, default));
        Assert.Equal(["NEFT-778", null], all.Items.Select(i => i.Reference).OrderByDescending(r => r));
        var found = Value(await f.Reports.PurchasePayments("neft-7", null, null, null, null, null, 1, 50, default));
        Assert.Equal("NEFT-778", Assert.Single(found.Items).Reference);
    }

    // ---------------------------------------------------------------- reports (AC11) and old rows (AC13)

    [Fact]
    public async Task SalesPaymentsReport_SearchFindsApprovalCodeAndUtr_AndRowsCarryCardAndReceivedOnDetails()
    {
        var f = await SeedAsync();
        await SaleAsync(f, 100m, PaymentMethod.Card, f.Bank.Id, reference: "ZX81AB", last4: "4242", network: CardNetwork.Mastercard);
        await SaleAsync(f, 100m, PaymentMethod.BankTransfer, f.Bank.Id, utr: BankUtr, receivedOn: Day.AddDays(1));

        var card = Assert.Single(Value(await f.Reports.SalesPayments("zx81", null, null, null, null, null, 1, 50, default)).Items);
        Assert.Equal(("ZX81AB", "4242", CardNetwork.Mastercard, (DateOnly?)null), (card.Reference, card.CardLast4, card.CardNetwork, card.ReceivedOn));
        var transfer = Assert.Single(Value(await f.Reports.SalesPayments("sbin1234", null, null, null, null, null, 1, 50, default)).Items);
        Assert.Equal((BankUtr, (string?)null, (CardNetwork?)null, (DateOnly?)Day.AddDays(1)), (transfer.Reference, transfer.CardLast4, transfer.CardNetwork, transfer.ReceivedOn));
    }

    [Fact]
    public async Task OldCardAndBankTransferPayments_WithoutReference_StillListAndReverse()
    {
        var f = await SeedAsync();
        var one = await SaleAsync(f, 200m, PaymentMethod.Cash);
        var two = await SaleAsync(f, 200m, PaymentMethod.Cash);
        var rows = await f.Db.SalesPayments.OrderBy(p => p.CreatedAt).ToListAsync();
        rows[0].PaymentMethod = PaymentMethod.Card;          // as recorded before this feature: no reference, any account
        rows[1].PaymentMethod = PaymentMethod.BankTransfer;
        await f.Db.SaveChangesAsync();

        var report = Value(await f.Reports.SalesPayments(null, null, null, null, null, null, 1, 50, default));
        Assert.Equal(2, report.Total);
        Assert.All(report.Items, i => Assert.Null(i.Reference));

        await f.Sales.ReversePaymentAsync(one.Id, rows[0].Id, new ReversePaymentInput("old"), f.UserId);
        await f.Sales.ReversePaymentAsync(two.Id, rows[1].Id, new ReversePaymentInput("old"), f.UserId);
        Assert.Equal(2, await f.Db.SalesPayments.CountAsync(p => p.Kind == PaymentEntryKind.Reversal));
    }
}
