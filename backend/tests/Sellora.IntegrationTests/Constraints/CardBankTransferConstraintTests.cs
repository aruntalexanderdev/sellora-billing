using Npgsql;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Constraints;

/// <summary>
/// Database backstops of the card and bank transfer payments feature (docs/features/card-bank-transfer-payments.md, "Database design"), exercised with raw INSERTs so they do
/// not depend on the services: the six new CHECKs on sales payments and the one on purchase payments. Good rows are accepted, bad ones rejected by constraint name.
/// </summary>
[Collection(PostgresCollection.Name)]
public class CardBankTransferConstraintTests(PostgresFixture postgres)
{
    private static string G(int n) => $"00000000-0000-0000-0000-{n:x12}";

    private sealed record Seed(TestDatabase Database, string Invoice, string User);

    private async Task<Seed> SeedSalesAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var invoice = await world.AddInvoiceAsync(database);
        return new Seed(database, invoice.ToString(), world.UserId.ToString());
    }

    private static string Q(string? value) => value is null ? "NULL" : $"'{value}'";

    private static string Sales(Seed s, int id, string method, string kind = "Payment", string? reference = null, string? last4 = null, string? network = null, string? receivedOn = null) => $"""
        INSERT INTO "SalesPayments" ("Id", "SalesInvoiceId", "Kind", "PaymentDate", "Amount", "ExchangeRateToBase", "BaseAmount", "PaymentMethod", "Reference", "CardLast4", "CardNetwork", "ReceivedOn", "CreatedByUserId", "CreatedAt")
        VALUES ('{G(id)}', '{s.Invoice}', '{kind}', DATE '2026-11-03', 10, 1, 10, '{method}', {Q(reference)}, {Q(last4)}, {Q(network)}, {(receivedOn is null ? "NULL" : $"DATE '{receivedOn}'")}, '{s.User}', now());
        """;

    private static async Task AssertCheckAsync(TestDatabase database, string sql, string constraint)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal(constraint, ex.ConstraintName);
    }

    // ---- CK_SalesPayments_BankTransferUtr ------------------------------------------------------------------------------

    [Theory]
    [InlineData("ABC12")]                  // 5
    [InlineData("abcdef")]                 // lower-case: the service upper-cases, the database insists
    [InlineData("SBIN-12345")]
    [InlineData("SBIN 12345")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVW")] // 23
    [InlineData(" ABCDEF")]
    [InlineData("")]
    public async Task Insert_BankTransferPaymentWithABadUtr_RejectedByBankTransferUtrCheck(string reference)
    {
        var s = await SeedSalesAsync();
        await using var _ = s.Database;

        await AssertCheckAsync(s.Database, Sales(s, 1, "BankTransfer", reference: reference), "CK_SalesPayments_BankTransferUtr");
    }

    [Fact]
    public async Task Insert_RowsThatTheBankTransferUtrCheckAllows_Accepted()
    {
        var s = await SeedSalesAsync();
        await using var _ = s.Database;

        await ExecuteAsync(s.Database, Sales(s, 1, "BankTransfer", reference: "ABCDEF"));                          // 6
        await ExecuteAsync(s.Database, Sales(s, 2, "BankTransfer", reference: new string('9', 22)));              // 22
        await ExecuteAsync(s.Database, Sales(s, 3, "BankTransfer", reference: null));                              // history (AC13)
        await ExecuteAsync(s.Database, Sales(s, 4, "BankTransfer", "Refund", "rrn 778-x"));                        // a refund's reference is free text
        await ExecuteAsync(s.Database, Sales(s, 5, "Cash", reference: "any text, not a UTR"));
    }

    // ---- CK_SalesPayments_CardReference --------------------------------------------------------------------------------

    [Theory]
    [InlineData("ABC")]
    [InlineData("abcd")]
    [InlineData("ABCDEFGHIJKLM")]          // 13
    [InlineData("AB-CD1")]
    [InlineData("AB CD1")]
    [InlineData("")]
    public async Task Insert_CardPaymentWithABadApprovalCode_RejectedByCardReferenceCheck(string reference)
    {
        var s = await SeedSalesAsync();
        await using var _ = s.Database;

        await AssertCheckAsync(s.Database, Sales(s, 1, "Card", reference: reference), "CK_SalesPayments_CardReference");
    }

    [Fact]
    public async Task Insert_RowsThatTheCardReferenceCheckAllows_Accepted()
    {
        var s = await SeedSalesAsync();
        await using var _ = s.Database;

        await ExecuteAsync(s.Database, Sales(s, 1, "Card", reference: "ABCD"));                    // 4
        await ExecuteAsync(s.Database, Sales(s, 2, "Card", reference: "ABCDEFGHIJKL"));            // 12
        await ExecuteAsync(s.Database, Sales(s, 3, "Card", reference: "A1B2C3"));                  // the same code twice is fine (CB-D6)
        await ExecuteAsync(s.Database, Sales(s, 4, "Card", reference: "A1B2C3"));
        await ExecuteAsync(s.Database, Sales(s, 5, "Card", reference: null));                      // history
        await ExecuteAsync(s.Database, Sales(s, 6, "Card", "Refund", "refund rrn 1"));
    }

    // ---- CK_SalesPayments_CardDetails ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("Cash", "Payment", "1234", null)]
    [InlineData("BankTransfer", "Payment", "1234", null)]
    [InlineData("Upi", "Payment", null, "Visa")]
    [InlineData("Cash", "Payment", null, "Visa")]
    [InlineData("Card", "Refund", "1234", null)]
    [InlineData("Card", "Refund", null, "Visa")]
    public async Task Insert_CardDetailsOnAnythingButACardPayment_RejectedByCardDetailsCheck(string method, string kind, string? last4, string? network)
    {
        var s = await SeedSalesAsync();
        await using var _ = s.Database;

        await AssertCheckAsync(s.Database, Sales(s, 1, method, kind, last4: last4, network: network), "CK_SalesPayments_CardDetails");
    }

    [Fact]
    public async Task Insert_CardDetailsOnACardPayment_AndNoneOnAnyOtherRow_Accepted()
    {
        var s = await SeedSalesAsync();
        await using var _ = s.Database;

        await ExecuteAsync(s.Database, Sales(s, 1, "Card", reference: "A1B2C3", last4: "4242", network: "Visa"));
        await ExecuteAsync(s.Database, Sales(s, 2, "Card", reference: "A1B2C4", last4: "4242"));       // either one alone
        await ExecuteAsync(s.Database, Sales(s, 3, "Card", reference: "A1B2C5", network: "Other"));
        await ExecuteAsync(s.Database, Sales(s, 4, "Card", reference: "A1B2C6"));
        await ExecuteAsync(s.Database, Sales(s, 5, "Cash"));
    }

    // ---- CK_SalesPayments_CardLast4 ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("123a")]
    [InlineData("abcd")]
    [InlineData("12 4")]
    [InlineData("123")]                    // character(4) pads it to "123 "
    [InlineData("")]                       // pads to four spaces
    public async Task Insert_CardPaymentWithBadLast4_RejectedByCardLast4Check(string last4)
    {
        var s = await SeedSalesAsync();
        await using var _ = s.Database;

        await AssertCheckAsync(s.Database, Sales(s, 1, "Card", reference: "A1B2C3", last4: last4), "CK_SalesPayments_CardLast4");
    }

    [Fact]
    public async Task Insert_CardPaymentWithFiveDigitLast4_RejectedByTheColumnLength()
    {
        var s = await SeedSalesAsync();
        await using var _ = s.Database;
        await using var connection = new NpgsqlConnection(s.Database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(Sales(s, 1, "Card", reference: "A1B2C3", last4: "12345"), connection);

        var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());

        Assert.Equal(PostgresErrorCodes.StringDataRightTruncation, ex.SqlState); // never silently truncated to 4 digits
    }

    [Fact]
    public async Task Insert_CardPaymentWithExactlyFourDigits_Accepted()
    {
        var s = await SeedSalesAsync();
        await using var _ = s.Database;

        await ExecuteAsync(s.Database, Sales(s, 1, "Card", reference: "A1B2C3", last4: "0007"));
        Assert.Equal("0007", await ScalarAsync<string>(s.Database, """SELECT "CardLast4" FROM "SalesPayments" WHERE "CardLast4" IS NOT NULL"""));
    }

    // ---- CK_SalesPayments_CardNetwork ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("Maestro")]
    [InlineData("visa")]
    [InlineData("MASTERCARD")]
    [InlineData("")]
    public async Task Insert_CardPaymentWithAnUnknownNetwork_RejectedByCardNetworkCheck(string network)
    {
        var s = await SeedSalesAsync();
        await using var _ = s.Database;

        await AssertCheckAsync(s.Database, Sales(s, 1, "Card", reference: "A1B2C3", network: network), "CK_SalesPayments_CardNetwork");
    }

    [Theory]
    [InlineData("Visa")]
    [InlineData("Mastercard")]
    [InlineData("RuPay")]
    [InlineData("Amex")]
    [InlineData("Diners")]
    [InlineData("Other")]
    public async Task Insert_CardPaymentWithEachKnownNetwork_Accepted(string network)
    {
        var s = await SeedSalesAsync();
        await using var _ = s.Database;

        await ExecuteAsync(s.Database, Sales(s, 1, "Card", reference: "A1B2C3", network: network));
    }

    // ---- CK_SalesPayments_ReceivedOn -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("Card", "Payment")]
    [InlineData("Cash", "Payment")]
    [InlineData("Upi", "Payment")]
    [InlineData("BankTransfer", "Refund")]
    public async Task Insert_ReceivedOnOnAnythingButABankTransferPayment_RejectedByReceivedOnCheck(string method, string kind)
    {
        var s = await SeedSalesAsync();
        await using var _ = s.Database;

        await AssertCheckAsync(s.Database, Sales(s, 1, method, kind, receivedOn: "2026-11-03"), "CK_SalesPayments_ReceivedOn");
    }

    [Fact]
    public async Task Insert_ReceivedOnOnABankTransferPayment_Accepted()
    {
        var s = await SeedSalesAsync();
        await using var _ = s.Database;

        await ExecuteAsync(s.Database, Sales(s, 1, "BankTransfer", reference: "ABCDEF", receivedOn: "2026-11-03"));
        await ExecuteAsync(s.Database, Sales(s, 2, "BankTransfer", reference: "ABCDEG"));
    }

    // ---- CK_PurchasePayments_Reference ---------------------------------------------------------------------------------

    private sealed record PurchaseSeed(TestDatabase Database, string Purchase, string User);

    private async Task<PurchaseSeed> SeedPurchaseAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var db = database.CreateDbContext();
        var scenario = await StockScenario.SeedAsync(db);
        var purchase = await scenario.PurchaseBagsAsync(db, 1m);
        return new PurchaseSeed(database, purchase.Id.ToString(), scenario.UserId.ToString());
    }

    private static string Purchase(PurchaseSeed s, int id, string method, string kind = "Payment", string? reference = null, string? reverses = null) => $"""
        INSERT INTO "PurchasePayments" ("Id", "PurchaseOrderId", "Kind", "ReversesPaymentId", "PaymentDate", "Amount", "ExchangeRateToBase", "BaseAmount", "PaymentMethod", "Reference", "CreatedByUserId", "CreatedAt")
        VALUES ('{G(id)}', '{s.Purchase}', '{kind}', {Q(reverses)}, DATE '2026-11-03', 10, 1, 10, '{method}', {Q(reference)}, '{s.User}', now());
        """;

    [Theory]
    [InlineData("Cash", "Payment")]
    [InlineData("Upi", "Payment")]
    [InlineData("Credit", "Payment")]
    [InlineData("Card", "Refund")]
    [InlineData("BankTransfer", "Refund")]
    public async Task Insert_PurchasePaymentReferenceOnTheWrongMethodOrKind_RejectedByReferenceCheck(string method, string kind)
    {
        var s = await SeedPurchaseAsync();
        await using var _ = s.Database;

        await AssertCheckAsync(s.Database, Purchase(s, 1, method, kind, "NEFT-778"), "CK_PurchasePayments_Reference");
    }

    [Fact]
    public async Task Insert_PurchasePaymentReferenceOnAReversal_RejectedByReferenceCheck()
    {
        var s = await SeedPurchaseAsync();
        await using var _ = s.Database;
        await ExecuteAsync(s.Database, Purchase(s, 1, "Card", reference: "slip 1"));

        await AssertCheckAsync(s.Database, Purchase(s, 2, "Card", "Reversal", "slip 1", reverses: G(1)), "CK_PurchasePayments_Reference");
    }

    [Fact]
    public async Task Insert_PurchasePaymentReferencesThatTheCheckAllows_Accepted_AndTheyAreNotUnique()
    {
        var s = await SeedPurchaseAsync();
        await using var _ = s.Database;

        await ExecuteAsync(s.Database, Purchase(s, 1, "Card", reference: "NEFT-778"));
        await ExecuteAsync(s.Database, Purchase(s, 2, "BankTransfer", reference: "NEFT-778"));
        await ExecuteAsync(s.Database, Purchase(s, 3, "Cash"));
        await ExecuteAsync(s.Database, Purchase(s, 4, "Card"));
        await ExecuteAsync(s.Database, Purchase(s, 5, "Card", "Refund"));
        await ExecuteAsync(s.Database, Purchase(s, 6, "Card", "Reversal", reverses: G(1)));
        Assert.Equal(2L, await ScalarAsync<long>(s.Database, """SELECT COUNT(*) FROM "PurchasePayments" WHERE "Reference" = 'NEFT-778'"""));
    }
}
