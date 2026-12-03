using Microsoft.EntityFrameworkCore;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Migrations;

/// <summary>
/// <c>AddCardBankTransferPaymentDetails</c> (docs/features/card-bank-transfer-payments.md, "Database design", AC13): card and bank transfer payments and supplier payments that
/// exist before the deploy survive untouched with the new columns empty, the seven new CHECK constraints and four columns exist with the documented definitions, the shipped
/// validation script (<c>V__card-bank-transfer-payments-validation.sql</c>) returns no rows on the carried-forward data and on a fresh database, and Down restores the previous schema.
/// </summary>
[Collection(PostgresCollection.Name)]
public class AddCardBankTransferPaymentDetailsMigrationTests(PostgresFixture postgres)
{
    private const string Previous = "20261203102609_AddPaymentReferenceClaimReleasedCheck";
    private const string This = "20261203121756_AddCardBankTransferPaymentDetails";
    private const string ValidationFile = "card-bank-transfer-payments-validation.sql";

    private static string G(int n) => $"00000000-0000-0000-0000-{n:x12}";

    /// <summary>A sales payment written at the previous schema: a Card or bank transfer one has no reference and may sit on any account (or none).</summary>
    private static string LegacySales(int id, string method, string kind = "Payment", string? reference = null, string? reverses = null) => $"""
        INSERT INTO "SalesPayments" ("Id", "SalesInvoiceId", "Kind", "ReversesPaymentId", "PaymentDate", "Amount", "ExchangeRateToBase", "BaseAmount", "PaymentMethod", "Reference", "CreatedByUserId", "CreatedAt")
        VALUES ('{G(id)}', (SELECT "Id" FROM "SalesInvoices" ORDER BY "InvoiceNo" LIMIT 1), '{kind}', {(reverses is null ? "NULL" : $"'{reverses}'")}, DATE '2026-11-20', 25, 1, 25, '{method}', {(reference is null ? "NULL" : $"'{reference}'")}, (SELECT "Id" FROM "Users" LIMIT 1), now());
        """;

    private static string LegacyPurchase(int id, string method) => $"""
        INSERT INTO "PurchasePayments" ("Id", "PurchaseOrderId", "Kind", "PaymentDate", "Amount", "ExchangeRateToBase", "BaseAmount", "PaymentMethod", "CreatedByUserId", "CreatedAt")
        VALUES ('{G(id)}', (SELECT "Id" FROM "PurchaseOrders" ORDER BY "PurchaseNo" LIMIT 1), 'Payment', DATE '2026-11-20', 25, 1, 25, '{method}', (SELECT "Id" FROM "Users" LIMIT 1), now());
        """;

    private async Task<TestDatabase> CreateWithLegacyPaymentsAtPreviousAsync()
    {
        var database = await AtAsync(Previous);
        await ExecuteAsync(database,
            LegacySales(9101, "Card") + LegacySales(9102, "BankTransfer") + LegacySales(9103, "Cash") + LegacySales(9104, "Card", "Refund", "refund rrn 77-x")
            + LegacySales(9105, "BankTransfer", "Reversal", "x", G(9102)) + LegacyPurchase(9201, "Card") + LegacyPurchase(9202, "BankTransfer"));
        return database;
    }

    // CreateAtAsync(previous) migrates without the AddTaxProfiles country preflight, which this later migration's baseline needs: go through MigrateToAsync.
    private async Task<TestDatabase> AtAsync(string target)
    {
        var database = await CreateAtAsync(postgres);
        await MigrateToAsync(database, target);
        return database;
    }

    private static readonly string[] SalesChecks =
    [
        "CK_SalesPayments_BankTransferUtr", "CK_SalesPayments_CardReference", "CK_SalesPayments_CardDetails",
        "CK_SalesPayments_CardLast4", "CK_SalesPayments_CardNetwork", "CK_SalesPayments_ReceivedOn",
    ];

    private const string PurchaseCheck = "CK_PurchasePayments_Reference";

    private static readonly string[] AllChecks = [.. SalesChecks, PurchaseCheck];

    private static string In(IEnumerable<string> names) => string.Join(", ", names.Select(n => $"'{n}'"));

    [Fact]
    public async Task Up_LegacyPaymentsSurviveUntouched_NewColumnsAreEmpty_PreMigrationCheckIsClean_AndValidationIsClean()
    {
        await using var database = await CreateWithLegacyPaymentsAtPreviousAsync();
        var before = await QueryAsync(database, """SELECT "Id"::text || "Kind" || "PaymentMethod" || "Amount" || "BaseAmount" || COALESCE("Reference", '-') FROM "SalesPayments" ORDER BY 1""", r => r.GetString(0));
        var counts = await RowCountsAsync(database, "SalesPayments", "PurchasePayments", "PaymentReferenceClaims", "FinancialTransactions");
        Assert.Equal(5, before.Count);
        // The release engineer's pre-migration query (V__ file header): card / bank transfer payments whose reference does not match the new pattern; expected 0.
        Assert.Equal(0L, await ScalarAsync<long>(database, """
            SELECT COUNT(*) FROM "SalesPayments" p WHERE p."Kind" = 'Payment' AND p."Reference" IS NOT NULL
              AND ((p."PaymentMethod" = 'BankTransfer' AND p."Reference" !~ '^[A-Z0-9]{6,22}$') OR (p."PaymentMethod" = 'Card' AND p."Reference" !~ '^[A-Z0-9]{4,12}$'))
            """));

        await MigrateToAsync(database, This);

        Assert.Equal(before, await QueryAsync(database, """SELECT "Id"::text || "Kind" || "PaymentMethod" || "Amount" || "BaseAmount" || COALESCE("Reference", '-') FROM "SalesPayments" ORDER BY 1""", r => r.GetString(0)));
        Assert.Equal(counts, await RowCountsAsync(database, "SalesPayments", "PurchasePayments", "PaymentReferenceClaims", "FinancialTransactions"));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "SalesPayments" WHERE "CardLast4" IS NOT NULL OR "CardNetwork" IS NOT NULL OR "ReceivedOn" IS NOT NULL"""));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "PurchasePayments" WHERE "Reference" IS NOT NULL"""));
        Assert.Contains(This, await AppliedAsync(database));
        // AC13 / rule 13: old card and bank transfer payments (no Provider, no reference, any account) are history, not violations.
        await ValidationScripts.AssertZeroRowsAsync(database, ValidationFile, minimumStatements: 6, "after migrating legacy data");
    }

    [Fact]
    public async Task Up_AddsTheFourColumnsAndSevenChecks_WithTheDocumentedDefinitions_AndNoNewIndex()
    {
        await using var database = await AtAsync(Previous);
        Assert.Equal(0L, await ScalarAsync<long>(database, $"""SELECT COUNT(*) FROM pg_constraint WHERE conname IN ({In(AllChecks)})"""));
        var indexesBefore = await ScalarAsync<long>(database, """SELECT COUNT(*) FROM pg_indexes WHERE schemaname = 'public'""");

        await MigrateToAsync(database, This);

        var columns = await QueryAsync(database, """
            SELECT table_name || '.' || column_name || ' ' || data_type || ' ' || COALESCE(character_maximum_length::text, '-') || ' ' || is_nullable
            FROM information_schema.columns
            WHERE table_schema = 'public' AND ((table_name = 'SalesPayments' AND column_name IN ('CardLast4', 'CardNetwork', 'ReceivedOn')) OR (table_name = 'PurchasePayments' AND column_name = 'Reference'))
            ORDER BY 1
            """, r => r.GetString(0));
        Assert.Equal(
        [
            "PurchasePayments.Reference character varying 50 YES",
            "SalesPayments.CardLast4 character 4 YES",
            "SalesPayments.CardNetwork character varying 20 YES",
            "SalesPayments.ReceivedOn date - YES",
        ], columns);
        var checks = await QueryAsync(database, $"""SELECT conname FROM pg_constraint WHERE contype = 'c' AND conname IN ({In(AllChecks)}) ORDER BY 1""", r => r.GetString(0));
        Assert.Equal(AllChecks.Order().ToList(), checks);
        var definitions = await QueryAsync(database, $"""SELECT conname || ' :: ' || pg_get_constraintdef(oid) FROM pg_constraint WHERE conname IN ({In(SalesChecks)}) ORDER BY 1""", r => r.GetString(0));
        Assert.Contains(definitions, d => d.StartsWith("CK_SalesPayments_BankTransferUtr") && d.Contains("{6,22}"));
        Assert.Contains(definitions, d => d.StartsWith("CK_SalesPayments_CardReference") && d.Contains("{4,12}"));
        Assert.Contains(definitions, d => d.StartsWith("CK_SalesPayments_CardNetwork") && d.Contains("Diners"));
        Assert.Equal(indexesBefore, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM pg_indexes WHERE schemaname = 'public'"""));   // no new index (report search is a LIKE)
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT COUNT(*) FROM pg_index WHERE NOT indisvalid"));
    }

    [Fact]
    public async Task MigrateAsync_FreshDatabase_AppliesTheMigrationAndValidationReturnsNoRowsOnCleanData()
    {
        await using var database = await postgres.CreateDatabaseAsync(migrate: false);
        await using (var db = database.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }

        Assert.Contains(This, await AppliedAsync(database));
        Assert.Equal(7L, await ScalarAsync<long>(database, $"""SELECT COUNT(*) FROM pg_constraint WHERE contype = 'c' AND conname IN ({In(AllChecks)})"""));
        await ValidationScripts.AssertZeroRowsAsync(database, ValidationFile, minimumStatements: 6, "on a fresh database");
    }

    [Fact]
    public async Task Down_RestoresThePreviousSchemaExactly_AndKeepsTheLegacyRows()
    {
        await using var reference = await AtAsync(Previous);
        var expected = await SchemaSignatureAsync(reference);
        await using var database = await CreateWithLegacyPaymentsAtPreviousAsync();
        var legacyCounts = await RowCountsAsync(database, "SalesPayments", "PurchasePayments");
        await MigrateToAsync(database, This);
        Assert.Contains(This, await AppliedAsync(database));

        await MigrateToAsync(database, Previous);

        Assert.DoesNotContain(This, await AppliedAsync(database));
        Assert.Equal(0L, await ScalarAsync<long>(database, $"""SELECT COUNT(*) FROM pg_constraint WHERE conname IN ({In(AllChecks)})"""));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'SalesPayments' AND column_name IN ('CardLast4', 'CardNetwork', 'ReceivedOn')"""));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'PurchasePayments' AND column_name = 'Reference'"""));
        Assert.Equal(expected, await SchemaSignatureAsync(database));
        Assert.Equal(legacyCounts, await RowCountsAsync(database, "SalesPayments", "PurchasePayments"));
    }
}
