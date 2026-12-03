using Microsoft.EntityFrameworkCore;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Migrations;

/// <summary>
/// <c>AddUpiQrPayments</c> (docs/features/upi-qr-payments.md, "Database design", AC20): payments and accounts that exist before the deploy survive untouched with the new
/// columns empty, the new tables / indexes / CHECKs exist with the documented definitions, the shipped validation script
/// (<c>V__upi-qr-payments-validation.sql</c>) returns no rows on the carried-forward data and on a fresh database, and Down restores the previous schema.
/// </summary>
[Collection(PostgresCollection.Name)]
public class AddUpiQrPaymentsMigrationTests(PostgresFixture postgres)
{
    private const string Previous = "20261202095606_AddPushSubscriptions";
    private const string This = "20261203082315_AddUpiQrPayments";
    private const string ValidationFile = "upi-qr-payments-validation.sql";

    private static string G(int n) => $"00000000-0000-0000-0000-{n:x12}";

    /// <summary>Legacy payments written at the previous schema: a Cash one and a UPI one (a UPI payment before the feature has no UTR, no provider, no VPA).</summary>
    private static string LegacyPayment(int id, string method, string kind = "Payment", string? reverses = null) => $"""
        INSERT INTO "SalesPayments" ("Id", "SalesInvoiceId", "Kind", "ReversesPaymentId", "PaymentDate", "Amount", "ExchangeRateToBase", "BaseAmount", "PaymentMethod", "CreatedByUserId", "CreatedAt")
        VALUES ('{G(id)}', (SELECT "Id" FROM "SalesInvoices" ORDER BY "InvoiceNo" LIMIT 1), '{kind}', {(reverses is null ? "NULL" : $"'{reverses}'")}, DATE '2026-11-20', 25, 1, 25, '{method}', (SELECT "Id" FROM "Users" LIMIT 1), now());
        """;

    private async Task<TestDatabase> CreateWithLegacyPaymentsAtPreviousAsync()
    {
        var database = await AtPreviousAsync();
        await ExecuteAsync(database, LegacyPayment(9101, "Cash") + LegacyPayment(9102, "Upi") + LegacyPayment(9103, "Upi", "Reversal", G(9102)));
        return database;
    }

    // CreateAtAsync(previous) migrates without the AddTaxProfiles country preflight, which this later migration's baseline needs: go through MigrateToAsync.
    private async Task<TestDatabase> AtPreviousAsync() => await AtAsync(Previous);

    private async Task<TestDatabase> AtThisAsync() => await AtAsync(This);

    private async Task<TestDatabase> AtAsync(string target)
    {
        var database = await CreateAtAsync(postgres);
        await MigrateToAsync(database, target);
        return database;
    }

    private static readonly string[] Tables = ["PaymentReferenceClaims", "UpiPaymentAttempts"];

    private static readonly string[] Checks =
    [
        "CK_SalesPayments_UpiUtr", "CK_SalesPayments_UpiSnapshot", "CK_FinancialAccounts_Upi",
        "CK_UpiPaymentAttempts_Amount_Positive", "CK_UpiPaymentAttempts_Closed", "CK_UpiPaymentAttempts_Confirmed",
    ];

    // The claim index is 66 characters in the migration; PostgreSQL stores it cut at 63 (see UpiConstraintTests for the consequence).
    private static readonly string[] Indexes =
    [
        "IX_PaymentReferenceClaims_Active", "IX_PaymentReferenceClaims_SalesPaymentId", "IX_PaymentReferenceClaims_ReleasedBySalesPaymentId",
        "IX_UpiPaymentAttempts_SalesInvoiceId_Pending", "IX_UpiPaymentAttempts_ConfirmedSalesPaymentId", "IX_UpiPaymentAttempts_CompanyId_SalesInvoiceId_CreatedAt",
        "IX_FinancialAccounts_CompanyId_UpiVpa", "IX_SalesPayments_Reference",
    ];

    [Fact]
    public async Task Up_LegacyPaymentsAndAccountsSurviveUntouched_NewColumnsAreEmpty_AndValidationIsClean()
    {
        await using var database = await CreateWithLegacyPaymentsAtPreviousAsync();
        var before = await QueryAsync(database, """SELECT "Id"::text || "Kind" || "PaymentMethod" || "Amount" || "BaseAmount" FROM "SalesPayments" ORDER BY 1""", r => r.GetString(0));
        var counts = await RowCountsAsync(database, "SalesPayments", "FinancialAccounts", "FinancialTransactions");
        Assert.Equal(3, before.Count);

        await MigrateToAsync(database, This);

        Assert.Equal(before, await QueryAsync(database, """SELECT "Id"::text || "Kind" || "PaymentMethod" || "Amount" || "BaseAmount" FROM "SalesPayments" ORDER BY 1""", r => r.GetString(0)));
        Assert.Equal(counts, await RowCountsAsync(database, "SalesPayments", "FinancialAccounts", "FinancialTransactions"));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "SalesPayments" WHERE "Provider" IS NOT NULL OR "Reference" IS NOT NULL OR "UpiVpa" IS NOT NULL OR "UpiPayeeName" IS NOT NULL"""));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "FinancialAccounts" WHERE "UpiVpa" IS NOT NULL OR "UpiPayeeName" IS NOT NULL"""));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "PaymentReferenceClaims" """) + await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "UpiPaymentAttempts" """));
        Assert.Contains(This, await AppliedAsync(database));
        // AC20: a UPI payment without a UTR from before the deploy is history, not a violation.
        await ValidationScripts.AssertZeroRowsAsync(database, ValidationFile, minimumStatements: 6, "after migrating legacy data");
    }

    [Fact]
    public async Task Up_CreatesTheTablesChecksAndIndexes_WithTheDocumentedDefinitions()
    {
        await using var database = await AtPreviousAsync();
        Assert.Equal(0L, await ScalarAsync<long>(database, $"""SELECT COUNT(*) FROM information_schema.tables WHERE table_name IN ({In(Tables)})"""));

        await MigrateToAsync(database, This);

        Assert.Equal(Tables.Length, await ScalarAsync<long>(database, $"""SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name IN ({In(Tables)})"""));
        var checks = await QueryAsync(database, $"""SELECT conname FROM pg_constraint WHERE contype = 'c' AND conname IN ({In(Checks)}) ORDER BY 1""", r => r.GetString(0));
        Assert.Equal(Checks.Order().ToList(), checks);
        var indexes = await QueryAsync(database, $"""SELECT indexname || ' :: ' || indexdef FROM pg_indexes WHERE schemaname = 'public' AND indexname IN ({In(Indexes)}) ORDER BY 1""", r => r.GetString(0));
        Assert.Equal(Indexes.Length, indexes.Count);
        Assert.Contains(indexes, d => d.StartsWith("IX_PaymentReferenceClaims_Active") && d.Contains("UNIQUE") && d.Contains("\"ReleasedAt\" IS NULL"));
        Assert.Contains(indexes, d => d.StartsWith("IX_UpiPaymentAttempts_SalesInvoiceId_Pending") && d.Contains("UNIQUE") && d.Contains("'Pending'"));
        Assert.Contains(indexes, d => d.StartsWith("IX_FinancialAccounts_CompanyId_UpiVpa") && d.Contains("UNIQUE") && d.Contains("\"UpiVpa\" IS NOT NULL"));
        Assert.Contains(indexes, d => d.StartsWith("IX_PaymentReferenceClaims_SalesPaymentId") && d.Contains("UNIQUE"));
        Assert.Contains(indexes, d => d.StartsWith("IX_UpiPaymentAttempts_ConfirmedSalesPaymentId") && d.Contains("UNIQUE"));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT COUNT(*) FROM pg_index WHERE NOT indisvalid"));
    }

    [Fact]
    public async Task MigrateAsync_FreshDatabase_AppliesTheUpiMigrationAndValidationReturnsNoRowsOnCleanData()
    {
        await using var database = await postgres.CreateDatabaseAsync(migrate: false);
        await using (var db = database.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }

        Assert.Contains(This, await AppliedAsync(database));
        Assert.Equal(Tables.Length, await ScalarAsync<long>(database, $"""SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name IN ({In(Tables)})"""));
        await ValidationScripts.AssertZeroRowsAsync(database, ValidationFile, minimumStatements: 6, "on a fresh database");
    }

    [Fact]
    public async Task Down_RestoresThePreviousSchemaExactly_ForgettingOnlyTheUpiObjects()
    {
        await using var reference = await AtPreviousAsync();
        var expected = await SchemaSignatureAsync(reference);
        await using var database = await AtThisAsync();
        Assert.Contains(This, await AppliedAsync(database));

        await MigrateToAsync(database, Previous);

        Assert.DoesNotContain(This, await AppliedAsync(database));
        Assert.Equal(0L, await ScalarAsync<long>(database, $"""SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name IN ({In(Tables)})"""));
        Assert.Equal(expected, await SchemaSignatureAsync(database));
    }

    private static string In(IEnumerable<string> names) => string.Join(", ", names.Select(n => $"'{n}'"));
}
