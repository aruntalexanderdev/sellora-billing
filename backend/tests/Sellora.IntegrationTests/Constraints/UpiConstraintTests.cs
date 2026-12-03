using Npgsql;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Constraints;

/// <summary>
/// Database backstops of the UPI QR payments feature, exercised with raw INSERTs so they do not depend on the services: the CHECKs on sales payments
/// (UTR format, VPA snapshot), UPI payment attempts (Confirmed / Closed consistency, positive amount), financial accounts (VPA only on Bank, VPA and payee together)
/// and the partial unique indexes (one active claim per UTR, one Pending attempt per invoice, one VPA per company). Good rows are accepted, bad ones rejected by name.
/// </summary>
[Collection(PostgresCollection.Name)]
public class UpiConstraintTests(PostgresFixture postgres)
{
    private static string G(int n) => $"00000000-0000-0000-0000-{n:x12}";

    private sealed record Seed(TestDatabase Database, UpiWorld World, string Invoice, string Invoice2, string Bank, string Cash, string User);

    /// <summary>Invoice 1 carries a confirmed attempt (+ payment + claim UTR1) and a Pending attempt; invoice 2 is untouched (for the raw inserts).</summary>
    private async Task<Seed> SeedAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var world = await UpiWorld.SeedAsync(database);
        var (invoice, invoice2) = (await world.AddInvoiceAsync(database), await world.AddInvoiceAsync(database));
        await world.PayAsync(database, invoice, 400m, UpiWorld.Utr1);
        await world.CreateAttemptAsync(database, invoice, 100m);
        return new Seed(database, world, invoice.ToString(), invoice2.ToString(), world.BankId.ToString(), world.CashId.ToString(), world.UserId.ToString());
    }

    private static string Payment(Seed s, int id, string method, string kind, string? reference, string? vpa = null, string? payee = null, string? reverses = null) => $"""
        INSERT INTO "SalesPayments" ("Id", "SalesInvoiceId", "Kind", "ReversesPaymentId", "PaymentDate", "Amount", "ExchangeRateToBase", "BaseAmount", "PaymentMethod", "Reference", "Provider", "UpiVpa", "UpiPayeeName", "CreatedByUserId", "CreatedAt")
        VALUES ('{G(id)}', '{s.Invoice2}', '{kind}', {Q(reverses)}, DATE '2026-11-03', 10, 1, 10, '{method}', {Q(reference)}, NULL, {Q(vpa)}, {Q(payee)}, '{s.User}', now());
        """;

    private static string Account(Seed s, int id, string kind, string? vpa, string? payee) => $"""
        INSERT INTO "FinancialAccounts" ("Id", "CompanyId", "Name", "Kind", "IsActive", "OverdraftLimit", "CreatedByUserId", "CreatedAt", "UpiVpa", "UpiPayeeName")
        VALUES ('{G(id)}', '{DefaultCompany}', 'Raw account {id}', '{kind}', true, 0, '{s.User}', now(), {Q(vpa)}, {Q(payee)});
        """;

    /// <summary>An attempt on invoice 2 (which has none): the extra columns decide which constraint it breaks.</summary>
    private static string Attempt(Seed s, int id, string status, string? confirmedPayment = null, string? closedAt = null, string amount = "10") => $"""
        INSERT INTO "UpiPaymentAttempts" ("Id", "CompanyId", "SalesInvoiceId", "AccountId", "Provider", "Status", "Amount", "PayeeVpa", "PayeeName", "ExpiresAt", "ConfirmedSalesPaymentId", "ConfirmedAt", "ClosedAt", "CreatedAt", "CreatedByUserId")
        VALUES ('{G(id)}', '{DefaultCompany}', '{s.Invoice2}', '{s.Bank}', 'Manual', '{status}', {amount}, 'store@okhdfc', 'Sellora Mart', now() + interval '15 minutes',
                {Q(confirmedPayment)}, {(confirmedPayment is null ? "NULL" : "now()")}, {(closedAt is null ? "NULL" : closedAt)}, now(), '{s.User}');
        """;

    private static string Q(string? value) => value is null ? "NULL" : $"'{value}'";

    private static async Task AssertViolatesAsync(TestDatabase database, string sql, string sqlState, string? constraint)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(sqlState, ex.SqlState);
        if (constraint is not null) Assert.Equal(constraint, ex.ConstraintName);
    }

    private static Task AssertCheckAsync(TestDatabase database, string sql, string constraint) => AssertViolatesAsync(database, sql, PostgresErrorCodes.CheckViolation, constraint);

    // ---- CK_SalesPayments_UpiUtr -------------------------------------------------------------------------------------

    [Theory]
    [InlineData("12345")]
    [InlineData("1234567890123")]    // 13 digits
    [InlineData("ABCDEFGHIJKL")]
    [InlineData("12345678901A")]
    [InlineData(" 12345678901")]     // not trimmed by the database
    [InlineData("")]
    public async Task Insert_UpiPaymentWithABadUtr_RejectedByUpiUtrCheck(string reference)
    {
        var s = await SeedAsync();
        await using var _ = s.Database;

        await AssertCheckAsync(s.Database, Payment(s, 1, "Upi", "Payment", reference), "CK_SalesPayments_UpiUtr");
    }

    [Fact]
    public async Task Insert_PaymentsThatTheUtrCheckAllows_Accepted()
    {
        var s = await SeedAsync();
        await using var _ = s.Database;

        await ExecuteAsync(s.Database, Payment(s, 1, "Upi", "Payment", "123456789012"));        // a valid UTR
        await ExecuteAsync(s.Database, Payment(s, 2, "Upi", "Payment", null));                  // history: payments that predate the feature have no reference (AC20)
        await ExecuteAsync(s.Database, Payment(s, 3, "Cash", "Payment", "any text, not a UTR")); // the rule is for UPI only
        await ExecuteAsync(s.Database, Payment(s, 4, "Upi", "Refund", "bank ref 77"));          // a refund's reference is free text (UPI-D10)
        await ExecuteAsync(s.Database, Payment(s, 5, "Upi", "Reversal", "x", reverses: G(1)));  // so is a reversal's
    }

    // ---- CK_SalesPayments_UpiSnapshot --------------------------------------------------------------------------------

    [Theory]
    [InlineData("Upi", "a@okhdfc", null)]        // VPA without payee
    [InlineData("Upi", null, "Sellora Mart")]    // payee without VPA
    [InlineData("Cash", "a@okhdfc", "Sellora Mart")]   // a QR snapshot on a non-UPI payment
    public async Task Insert_PaymentWithAnIncompleteOrMisplacedQrSnapshot_RejectedByUpiSnapshotCheck(string method, string? vpa, string? payee)
    {
        var s = await SeedAsync();
        await using var _ = s.Database;

        await AssertCheckAsync(s.Database, Payment(s, 1, method, "Payment", method == "Upi" ? "123456789012" : null, vpa, payee), "CK_SalesPayments_UpiSnapshot");
    }

    [Fact]
    public async Task Insert_UpiPaymentWithTheFullSnapshot_Accepted()
    {
        var s = await SeedAsync();
        await using var _ = s.Database;

        await ExecuteAsync(s.Database, Payment(s, 1, "Upi", "Payment", "123456789012", "a@okhdfc", "Sellora Mart"));
    }

    // ---- CK_UpiPaymentAttempts_* -------------------------------------------------------------------------------------

    [Fact]
    public async Task Insert_AttemptsInEveryConsistentState_Accepted()
    {
        var s = await SeedAsync();
        await using var _ = s.Database;

        await ExecuteAsync(s.Database, Attempt(s, 1, "Pending"));
        await ExecuteAsync(s.Database, Attempt(s, 2, "Cancelled", closedAt: "now()"));
        await ExecuteAsync(s.Database, Attempt(s, 3, "Expired", closedAt: "now()"));
        // a Confirmed attempt needs its payment, and each payment confirms at most one attempt: the seeded payment is taken, so use a fresh one
        await ExecuteAsync(s.Database, Payment(s, 9, "Upi", "Payment", "123456789012"));
        await ExecuteAsync(s.Database, Attempt(s, 4, "Confirmed", confirmedPayment: G(9)));
    }

    [Theory]
    [InlineData("Confirmed", false, null, "CK_UpiPaymentAttempts_Confirmed")]      // Confirmed without its payment
    [InlineData("Pending", true, null, "CK_UpiPaymentAttempts_Confirmed")]         // a payment on a Pending attempt
    [InlineData("Cancelled", true, "now()", "CK_UpiPaymentAttempts_Confirmed")]    // a payment on a Cancelled attempt
    [InlineData("Cancelled", false, null, "CK_UpiPaymentAttempts_Closed")]         // closed without a close time
    [InlineData("Expired", false, null, "CK_UpiPaymentAttempts_Closed")]
    [InlineData("Pending", false, "now()", "CK_UpiPaymentAttempts_Closed")]       // a close time on a Pending attempt
    public async Task Insert_InconsistentAttempt_RejectedByTheMatchingCheck(string status, bool withPayment, string? closedAt, string constraint)
    {
        var s = await SeedAsync();
        await using var _ = s.Database;
        await ExecuteAsync(s.Database, Payment(s, 9, "Upi", "Payment", "123456789012"));

        await AssertCheckAsync(s.Database, Attempt(s, 1, status, withPayment ? G(9) : null, closedAt), constraint);
    }

    [Fact]
    public async Task Insert_ConfirmedAttemptWithClosedAt_RejectedByClosedCheck()
    {
        var s = await SeedAsync();
        await using var _ = s.Database;
        await ExecuteAsync(s.Database, Payment(s, 9, "Upi", "Payment", "123456789012"));

        await AssertCheckAsync(s.Database, Attempt(s, 1, "Confirmed", G(9), "now()"), "CK_UpiPaymentAttempts_Closed");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    public async Task Insert_AttemptWithoutAPositiveAmount_RejectedByAmountCheck(string amount)
    {
        var s = await SeedAsync();
        await using var _ = s.Database;

        await AssertCheckAsync(s.Database, Attempt(s, 1, "Pending", amount: amount), "CK_UpiPaymentAttempts_Amount_Positive");
    }

    // ---- CK_FinancialAccounts_Upi ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Bank", "a@okhdfc", null)]
    [InlineData("Bank", null, "Sellora Mart")]
    [InlineData("Cash", "a@okhdfc", "Sellora Mart")]
    [InlineData("Cash", "a@okhdfc", null)]
    public async Task Insert_AccountWithAnIncompleteVpaOrOnACashAccount_RejectedByUpiCheck(string kind, string? vpa, string? payee)
    {
        var s = await SeedAsync();
        await using var _ = s.Database;

        await AssertCheckAsync(s.Database, Account(s, 1, kind, vpa, payee), "CK_FinancialAccounts_Upi");
    }

    [Fact]
    public async Task Insert_AccountsThatTheUpiCheckAllows_Accepted()
    {
        var s = await SeedAsync();
        await using var _ = s.Database;

        await ExecuteAsync(s.Database, Account(s, 1, "Bank", "new@okaxis", "New Payee"));
        await ExecuteAsync(s.Database, Account(s, 2, "Bank", null, null));
        await ExecuteAsync(s.Database, Account(s, 3, "Cash", null, null));
    }

    [Fact]
    public async Task Update_BankAccountToCash_WhileItHasAVpa_RejectedByUpiCheck()
    {
        var s = await SeedAsync();
        await using var _ = s.Database;

        await AssertCheckAsync(s.Database, $"""UPDATE "FinancialAccounts" SET "Kind" = 'Cash' WHERE "Id" = '{s.Bank}'""", "CK_FinancialAccounts_Upi");
    }

    // ---- CK_PaymentReferenceClaims_Released (UPI-D28) ------------------------------------------------------------------

    private static string RawClaim(int id, int paymentId, string reference, string? releasedAt, string? releasedBy) => $"""
        INSERT INTO "PaymentReferenceClaims" ("Id", "CompanyId", "PaymentMethod", "Reference", "SalesPaymentId", "ReleasedAt", "ReleasedBySalesPaymentId", "CreatedAt")
        VALUES ('{G(id)}', '{DefaultCompany}', 'Upi', '{reference}', '{G(paymentId)}', {releasedAt ?? "NULL"}, {Q(releasedBy)}, now());
        """;

    [Theory]
    [InlineData(true, false)]    // released without the reversal entry
    [InlineData(false, true)]    // a reversal entry without the release time
    public async Task Insert_ClaimReleasedHalf_RejectedByReleasedCheck(bool withReleasedAt, bool withReleasedBy)
    {
        var s = await SeedAsync();
        await using var _ = s.Database;
        await ExecuteAsync(s.Database, Payment(s, 1, "Upi", "Payment", "111111111111"));
        await ExecuteAsync(s.Database, Payment(s, 2, "Upi", "Reversal", "x", reverses: G(1)));

        await AssertCheckAsync(s.Database, RawClaim(50, 1, "111111111111", withReleasedAt ? "now()" : null, withReleasedBy ? G(2) : null), "CK_PaymentReferenceClaims_Released");
    }

    [Fact]
    public async Task Insert_ClaimsWithBothOrNeitherReleaseColumn_Accepted()
    {
        var s = await SeedAsync();
        await using var _ = s.Database;
        await ExecuteAsync(s.Database, Payment(s, 1, "Upi", "Payment", "111111111111"));
        await ExecuteAsync(s.Database, Payment(s, 2, "Upi", "Reversal", "x", reverses: G(1)));
        await ExecuteAsync(s.Database, Payment(s, 3, "Upi", "Payment", "222222222222"));

        await ExecuteAsync(s.Database, RawClaim(50, 1, "111111111111", "now()", G(2)));   // released with its reversal
        await ExecuteAsync(s.Database, RawClaim(51, 3, "222222222222", null, null));     // active
    }

    [Fact]
    public async Task Update_ReleasingAClaimHalf_RejectedByReleasedCheck()
    {
        var s = await SeedAsync();
        await using var _ = s.Database;

        await AssertCheckAsync(s.Database, """UPDATE "PaymentReferenceClaims" SET "ReleasedAt" = now()""", "CK_PaymentReferenceClaims_Released");
    }

    // ---- unique indexes ------------------------------------------------------------------------------------------------

    /// <summary>The active-claim index name; under PostgreSQL's 63-byte identifier limit, so a violation reports it unchanged.</summary>
    private const string ActiveClaimIndexAsPostgresStoresIt = "IX_PaymentReferenceClaims_Active";

    [Fact]
    public async Task ActiveClaimIndex_IsStoredUnderTheFullNameTheServiceMapsItsViolationOn()
    {
        var s = await SeedAsync();
        await using var _ = s.Database;

        // PaymentReferences.ClaimUniqueIndex (the constraint name UpiPaymentService/SalesService turn into 400 Utr) must be a name PostgreSQL can report.
        var names = await QueryAsync(s.Database, """SELECT indexname FROM pg_indexes WHERE tablename = 'PaymentReferenceClaims' AND indexdef LIKE '%UNIQUE%' AND indexdef LIKE '%"ReleasedAt" IS NULL%'""", r => r.GetString(0));
        Assert.Equal(["IX_PaymentReferenceClaims_Active"], names);
    }

    [Fact]
    public async Task Insert_SecondActiveClaimForTheSameUtr_RejectedByTheActiveClaimIndex_UntilTheFirstIsReleased()
    {
        var s = await SeedAsync();
        await using var _ = s.Database;
        await ExecuteAsync(s.Database, Payment(s, 1, "Upi", "Payment", UpiWorld.Utr1));
        string Claim(int id) => $"""
            INSERT INTO "PaymentReferenceClaims" ("Id", "CompanyId", "PaymentMethod", "Reference", "SalesPaymentId", "CreatedAt")
            VALUES ('{G(id)}', '{DefaultCompany}', 'Upi', '{UpiWorld.Utr1}', '{G(1)}', now());
            """;

        await AssertViolatesAsync(s.Database, Claim(50), PostgresErrorCodes.UniqueViolation, ActiveClaimIndexAsPostgresStoresIt);

        // releasing the seeded claim (what a reversal does) frees the UTR for the raw insert
        await ExecuteAsync(s.Database, $"""UPDATE "PaymentReferenceClaims" SET "ReleasedAt" = now(), "ReleasedBySalesPaymentId" = '{G(1)}' WHERE "Reference" = '{UpiWorld.Utr1}'""");
        await ExecuteAsync(s.Database, Claim(50));
        Assert.Equal(1L, await ScalarAsync<long>(s.Database, """SELECT COUNT(*) FROM "PaymentReferenceClaims" WHERE "ReleasedAt" IS NULL"""));
    }

    [Fact]
    public async Task Insert_TwoClaimsOnOnePayment_RejectedByTheSalesPaymentIndex()
    {
        var s = await SeedAsync();
        await using var _ = s.Database;

        await AssertViolatesAsync(s.Database, $"""
            INSERT INTO "PaymentReferenceClaims" ("Id", "CompanyId", "PaymentMethod", "Reference", "SalesPaymentId", "CreatedAt")
            SELECT '{G(60)}', "CompanyId", "PaymentMethod", '555555555555', "SalesPaymentId", now() FROM "PaymentReferenceClaims" LIMIT 1
            """, PostgresErrorCodes.UniqueViolation, "IX_PaymentReferenceClaims_SalesPaymentId");
    }

    [Fact]
    public async Task Insert_SecondPendingAttemptOnOneInvoice_RejectedByThePendingIndex_ButClosedOnesMayPile()
    {
        var s = await SeedAsync();   // invoice 1 already has a Pending attempt
        await using var _ = s.Database;
        string Clone(int id, string status, string closedAt) => $"""
            INSERT INTO "UpiPaymentAttempts" ("Id", "CompanyId", "SalesInvoiceId", "AccountId", "Provider", "Status", "Amount", "PayeeVpa", "PayeeName", "ExpiresAt", "ClosedAt", "CreatedAt", "CreatedByUserId")
            SELECT '{G(id)}', "CompanyId", "SalesInvoiceId", "AccountId", "Provider", '{status}', "Amount", "PayeeVpa", "PayeeName", "ExpiresAt", {closedAt}, now(), "CreatedByUserId"
            FROM "UpiPaymentAttempts" WHERE "SalesInvoiceId" = '{s.Invoice}' AND "Status" = 'Pending'
            """;

        await AssertViolatesAsync(s.Database, Clone(70, "Pending", "NULL"), PostgresErrorCodes.UniqueViolation, "IX_UpiPaymentAttempts_SalesInvoiceId_Pending");

        await ExecuteAsync(s.Database, Clone(71, "Cancelled", "now()"));
        await ExecuteAsync(s.Database, Clone(72, "Expired", "now()"));
        Assert.Equal(1L, await ScalarAsync<long>(s.Database, $"""SELECT COUNT(*) FROM "UpiPaymentAttempts" WHERE "SalesInvoiceId" = '{s.Invoice}' AND "Status" = 'Pending'"""));
    }

    [Fact]
    public async Task Insert_SecondAccountWithTheSameVpa_RejectedByTheVpaIndex_ButManyAccountsMayHaveNone()
    {
        var s = await SeedAsync();
        await using var _ = s.Database;

        await AssertViolatesAsync(s.Database, Account(s, 1, "Bank", UpiWorld.BankVpa, "Dup"), PostgresErrorCodes.UniqueViolation, "IX_FinancialAccounts_CompanyId_UpiVpa");
        await ExecuteAsync(s.Database, Account(s, 2, "Bank", null, null));
        await ExecuteAsync(s.Database, Account(s, 3, "Bank", null, null));
    }

    [Fact]
    public async Task Delete_PaymentThatHoldsAClaim_RestrictedByAForeignKey()
    {
        var s = await SeedAsync();
        await using var _ = s.Database;

        await AssertViolatesAsync(s.Database, """DELETE FROM "SalesPayments" WHERE "Id" IN (SELECT "SalesPaymentId" FROM "PaymentReferenceClaims")""",
            PostgresErrorCodes.ForeignKeyViolation, constraint: null);   // the payment is referenced by its claim, attempt and money transaction: which FK reports first is not specified
    }
}
