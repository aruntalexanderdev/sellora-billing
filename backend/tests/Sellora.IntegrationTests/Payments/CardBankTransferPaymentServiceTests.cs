using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Accounts;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Sales;
using Sellora.Infrastructure.Services;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;

namespace Sellora.IntegrationTests.Payments;

/// <summary>
/// Card and bank transfer payments on real PostgreSQL, one request at a time (docs/features/card-bank-transfer-payments.md: AC1, AC4-AC7, AC9, AC10, AC13).
/// What the services write must satisfy the new CHECK constraints and the shipped validation script; the concurrent versions are in
/// <c>BankTransferPaymentConcurrencyTests</c>.
/// </summary>
[Collection(PostgresCollection.Name)]
public class CardBankTransferPaymentServiceTests(PostgresFixture postgres)
{
    private const string ValidationFile = "card-bank-transfer-payments-validation.sql";
    private const string BankUtr = "SBIN123456789012";

    private static async Task PayAsync(TestDatabase database, UpiWorld world, Guid invoiceId, PaymentMethod method, decimal amount, string? utr = null, string? reference = null,
        string? last4 = null, CardNetwork? network = null, DateOnly? receivedOn = null, Guid? account = null)
    {
        await using var db = database.CreateDbContext();
        await new SalesService(db).AddPaymentAsync(invoiceId, new AddSalePaymentInput(amount, method, 1000m - await PaidAsync(database, invoiceId), account ?? world.BankId, utr, reference, last4, network, receivedOn), world.UserId);
    }

    private static async Task<decimal> PaidAsync(TestDatabase database, Guid invoiceId)
    {
        await using var db = database.CreateDbContext();
        return (await db.SalesInvoices.SingleAsync(i => i.Id == invoiceId)).PaidAmount;
    }

    // ---- AC1, AC4: what is stored -------------------------------------------------------------------------------------

    [Fact]
    public async Task AddPayment_CardAndBankTransfer_StoreTheirDetails_AcceptedByEveryCheck_AndValidationIsClean()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var (card, transfer) = (await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database));

        await PayAsync(database, world, card, PaymentMethod.Card, 200m, reference: "a1b2c3", last4: "0042", network: CardNetwork.RuPay);
        await PayAsync(database, world, transfer, PaymentMethod.BankTransfer, 300m, utr: "sbin123456789012", receivedOn: new DateOnly(2026, 11, 3));

        await using var check = database.CreateDbContext();
        var cardPayment = await check.SalesPayments.AsNoTracking().SingleAsync(p => p.SalesInvoiceId == card);
        Assert.Equal(("A1B2C3", "0042", CardNetwork.RuPay, PaymentProvider.Manual, (DateOnly?)null), (cardPayment.Reference, cardPayment.CardLast4, cardPayment.CardNetwork, cardPayment.Provider, cardPayment.ReceivedOn));
        var transferPayment = await check.SalesPayments.AsNoTracking().SingleAsync(p => p.SalesInvoiceId == transfer);
        Assert.Equal((BankUtr, new DateOnly(2026, 11, 3), (string?)null, (CardNetwork?)null), (transferPayment.Reference, transferPayment.ReceivedOn, transferPayment.CardLast4, transferPayment.CardNetwork));
        // The statement shows the reference (AC1), into the Bank account.
        var money = await check.FinancialTransactions.AsNoTracking().Where(t => t.SalesPaymentId != null).ToListAsync();
        Assert.All(money, t => Assert.Equal(world.BankId, t.AccountId));
        Assert.Equal(["A1B2C3", BankUtr], money.Select(t => t.SourceReference).Order());
        // Only the bank transfer holds a claim; card references are not unique (CB-D6).
        var claim = await check.PaymentReferenceClaims.SingleAsync();
        Assert.Equal((PaymentMethod.BankTransfer, BankUtr, transferPayment.Id), (claim.PaymentMethod, claim.Reference, claim.SalesPaymentId));

        await ValidationScripts.AssertZeroRowsAsync(database, ValidationFile, minimumStatements: 6, "after card and bank transfer payments through the service");
    }

    [Fact]
    public async Task AddPayment_CardApprovalCodeRepeatsAcrossInvoices_NoClaimIsTaken()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var (one, two) = (await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database));

        await PayAsync(database, world, one, PaymentMethod.Card, 100m, reference: "ABC123");
        await PayAsync(database, world, two, PaymentMethod.Card, 100m, reference: "ABC123");

        await using var check = database.CreateDbContext();
        Assert.Equal(2, await check.SalesPayments.CountAsync(p => p.Reference == "ABC123"));
        Assert.Equal(0, await check.PaymentReferenceClaims.CountAsync());
    }

    // ---- AC5, AC6, AC7 ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task BankTransferUtr_IsUniqueAmongActivePayments_ReversalFreesIt_AndItCanBeUsedAgain()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var (invoice1, invoice2) = (await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database));
        await PayAsync(database, world, invoice1, PaymentMethod.BankTransfer, 400m, utr: BankUtr);

        var duplicate = await Assert.ThrowsAsync<DomainValidationException>(() => PayAsync(database, world, invoice2, PaymentMethod.BankTransfer, 400m, utr: BankUtr)); // AC5
        Assert.Equal("Utr", duplicate.Field);
        Assert.Contains("bank transfer", duplicate.Message);

        Guid paymentId;
        await using (var check = database.CreateDbContext()) paymentId = await check.SalesPayments.Where(p => p.SalesInvoiceId == invoice1).Select(p => p.Id).SingleAsync();
        await using (var db = database.CreateDbContext())
        {
            await new SalesService(db).ReversePaymentAsync(invoice1, paymentId, new ReversePaymentInput("Wrong invoice"), world.UserId); // AC6
        }
        await using (var check = database.CreateDbContext())
        {
            var released = await check.PaymentReferenceClaims.SingleAsync(c => c.SalesPaymentId == paymentId);
            Assert.NotNull(released.ReleasedAt);
            Assert.NotNull(released.ReleasedBySalesPaymentId);
        }

        await PayAsync(database, world, invoice2, PaymentMethod.BankTransfer, 400m, utr: BankUtr);

        await using var final = database.CreateDbContext();
        var claims = await final.PaymentReferenceClaims.Where(c => c.Reference == BankUtr).ToListAsync();
        Assert.Equal(2, claims.Count);
        var active = Assert.Single(claims, c => c.ReleasedAt == null);
        Assert.Equal(invoice2, (await final.SalesPayments.SingleAsync(p => p.Id == active.SalesPaymentId)).SalesInvoiceId);
        await ValidationScripts.AssertZeroRowsAsync(database, ValidationFile, minimumStatements: 6, "after reversing and reusing a bank transfer UTR");
    }

    [Fact]
    public async Task UpiUtrAndBankTransferUtrWithTheSameDigits_DoNotClash()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var (invoice1, invoice2) = (await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database));
        const string digits = "123456789012";

        await world.PayAsync(database, invoice1, 400m, digits);                                           // UPI (QR flow)
        await PayAsync(database, world, invoice2, PaymentMethod.BankTransfer, 400m, utr: digits);         // AC7

        await using var check = database.CreateDbContext();
        var claims = await check.PaymentReferenceClaims.Where(c => c.Reference == digits && c.ReleasedAt == null).ToListAsync();
        Assert.Equal([PaymentMethod.BankTransfer, PaymentMethod.Upi], claims.Select(c => c.PaymentMethod).Order());
        // Each method still refuses its own duplicate.
        var upiAgain = await Assert.ThrowsAsync<DomainValidationException>(() => PayAsync(database, world, invoice1, PaymentMethod.Upi, 100m, utr: digits));
        Assert.Contains("UPI", upiAgain.Message);
    }

    // ---- AC9: refunds -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(PaymentMethod.Card)]
    [InlineData(PaymentMethod.BankTransfer)]
    public async Task Refund_ByCardOrBankTransfer_NeedsABankAccount_AndKeepsTheFreeTextReference(PaymentMethod method)
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var invoice = await world.AddInvoiceAsync(database);
        await using (var db = database.CreateDbContext())
        {
            await new SalesService(db).AddPaymentAsync(invoice, new AddSalePaymentInput(500m, PaymentMethod.Cash, 1000m, world.CashId), world.UserId);
            await new SalesService(db).CancelSaleAsync(invoice, world.UserId);
        }
        // fund the Bank account so the refund does not overdraw it
        await using (var db = database.CreateDbContext())
        {
            await new FinancialAccountService(db).CreateAsync(new CreateAccountInput("Funded bank", FinancialAccountKind.Bank, null, 5000m, new DateOnly(2026, 1, 1)), world.UserId);
        }
        Guid funded;
        await using (var db = database.CreateDbContext()) funded = await db.FinancialAccounts.Where(a => a.Name == "Funded bank").Select(a => a.Id).SingleAsync();

        foreach (var account in new Guid?[] { null, world.CashId })
        {
            await using var db = database.CreateDbContext();
            var ex = await Assert.ThrowsAsync<DomainValidationException>(() => new SalesService(db).AddRefundAsync(invoice, new AddSaleRefundInput(100m, method, 500m, account), world.UserId));
            Assert.Equal("AccountId", ex.Field);
        }
        await using (var db = database.CreateDbContext())
        {
            await new SalesService(db).AddRefundAsync(invoice, new AddSaleRefundInput(100m, method, 500m, funded, Reference: "rrn 778-x"), world.UserId);
        }

        await using var check = database.CreateDbContext();
        var refund = await check.SalesPayments.SingleAsync(p => p.Kind == PaymentEntryKind.Refund);
        Assert.Equal(("rrn 778-x", method, (string?)null), (refund.Reference, refund.PaymentMethod, refund.CardLast4));
        Assert.Equal(0, await check.PaymentReferenceClaims.CountAsync());
    }

    // ---- AC10: supplier payments --------------------------------------------------------------------------------------

    [Fact]
    public async Task PurchasePayments_ByCardAndBankTransfer_KeepTheReference_AndOtherMethodsDropIt()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        StockScenario scenario;
        Guid purchaseId;
        await using (var db = database.CreateDbContext())
        {
            scenario = await StockScenario.SeedAsync(db);
            purchaseId = (await scenario.PurchaseBagsAsync(db, 10m)).Id; // 10 x 580 + 5% GST
        }
        foreach (var (method, reference) in new[] { (PaymentMethod.BankTransfer, "NEFT-778"), (PaymentMethod.Card, "slip 42"), (PaymentMethod.Cash, "ignored"), (PaymentMethod.Upi, "ignored") })
        {
            await using var db = database.CreateDbContext();
            var purchase = await db.PurchaseOrders.SingleAsync(p => p.Id == purchaseId);
            await new PurchaseService(db, new ExchangeRateService(db)).AddPaymentAsync(purchaseId, new AddPurchasePaymentInput(100m, method, purchase.OriginalDueAmount, null, reference), scenario.UserId);
        }

        await using var check = database.CreateDbContext();
        var payments = await check.PurchasePayments.AsNoTracking().OrderBy(p => p.CreatedAt).ToListAsync();
        Assert.Equal(["NEFT-778", "slip 42", null, null], payments.Select(p => p.Reference));
        var money = await check.FinancialTransactions.AsNoTracking().Where(t => t.PurchasePaymentId != null).ToListAsync();
        Assert.Equal(["NEFT-778", "slip 42", null, null], payments.Select(p => money.Single(t => t.PurchasePaymentId == p.Id).SourceReference));
        await ValidationScripts.AssertZeroRowsAsync(database, ValidationFile, minimumStatements: 6, "after supplier payments with references");
    }
}
