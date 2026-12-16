using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Security;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Migrations;

/// <summary>
/// <c>AddPaymentGateway</c> (docs/features/payment-gateway.md, "Database design", checkpoint CP1T), exercised with raw SQL so nothing depends on the services:
/// Level 1 data (manual UPI attempts with a payee, a UPI payment with its UTR claim) survives Up and satisfies every new CHECK; the shipped validation script returns
/// no rows; every new CHECK / unique index accepts the good row and rejects the bad one by name; the seed is present and idempotent; Down restores the previous
/// schema on Level 1 data and refuses once gateway data exists.
/// The CHECK / index tests share one database (built once, at this migration) and run each case in a transaction that is always rolled back.
/// </summary>
[Collection(PostgresCollection.Name)]
public class PaymentGatewayMigrationTests(PostgresFixture postgres)
{
    private const string Previous = "20261211080829_AddPrintSettingsShowPoweredBy";
    private const string This = "20261215083037_AddPaymentGateway";

    private static string G(int n) => $"00000000-0000-0000-0000-{n:x12}";
    private static string U(int n) => $"'{G(n)}'";
    private static string S(string v) => $"'{v}'";

    // ---- the Level 1 world (written at the previous schema; invoices 80/81/82 and user 12 come from CompanyMigrations.FixtureSql) ----
    private const int Bank = 7001, Settle = 7002, LegacyPaid = 7101, LegacyPaidNoRef = 7102, LegacyConfirmed = 7201, LegacyPending = 7202, LegacyClaim = 7301;
    private const int InvPaid = 80, InvPending = 81, InvClean = 82;
    private static readonly string User = U(12);
    private static readonly string Co = $"'{DefaultCompany}'";
    private const string LegacyUtr = "400000000001";

    private static readonly string Level1Sql = $"""
        INSERT INTO "FinancialAccounts" ("Id", "CompanyId", "Name", "Kind", "IsActive", "OverdraftLimit", "CreatedByUserId", "CreatedAt", "UpiVpa", "UpiPayeeName")
        VALUES ({U(Bank)}, {Co}, 'HDFC Current', 'Bank', true, 0, {User}, now(), 'store@okhdfc', 'Sellora Mart'),
               ({U(Settle)}, {Co}, 'ICICI Settlement', 'Bank', true, 0, {User}, now(), NULL, NULL);
        INSERT INTO "SalesPayments" ("Id", "SalesInvoiceId", "Kind", "PaymentDate", "Amount", "ExchangeRateToBase", "BaseAmount", "PaymentMethod", "Reference", "Provider", "UpiVpa", "UpiPayeeName", "CreatedByUserId", "CreatedAt")
        VALUES ({U(LegacyPaid)}, {U(InvPaid)}, 'Payment', DATE '2026-11-20', 25, 1, 25, 'Upi', '{LegacyUtr}', 'Manual', 'store@okhdfc', 'Sellora Mart', {User}, now()),
               ({U(LegacyPaidNoRef)}, {U(InvPaid)}, 'Payment', DATE '2026-11-21', 5, 1, 5, 'Upi', NULL, NULL, NULL, NULL, {User}, now());
        INSERT INTO "UpiPaymentAttempts" ("Id", "CompanyId", "SalesInvoiceId", "AccountId", "Provider", "Status", "Amount", "PayeeVpa", "PayeeName", "ExpiresAt", "ConfirmedSalesPaymentId", "ConfirmedAt", "CreatedAt", "CreatedByUserId")
        VALUES ({U(LegacyConfirmed)}, {Co}, {U(InvPaid)}, {U(Bank)}, 'Manual', 'Confirmed', 25, 'store@okhdfc', 'Sellora Mart', now() + interval '15 minutes', {U(LegacyPaid)}, now(), now(), {User}),
               ({U(LegacyPending)}, {Co}, {U(InvPending)}, {U(Bank)}, 'Manual', 'Pending', 10, 'store@okhdfc', 'Sellora Mart', now() + interval '15 minutes', NULL, NULL, now(), {User});
        INSERT INTO "PaymentReferenceClaims" ("Id", "CompanyId", "PaymentMethod", "Reference", "SalesPaymentId", "CreatedAt")
        VALUES ({U(LegacyClaim)}, {Co}, 'Upi', '{LegacyUtr}', {U(LegacyPaid)}, now());
        """;

    private async Task<TestDatabase> CreateLevel1Async(bool migrateToThis)
    {
        var database = await CreateAtAsync(postgres);
        await MigrateToAsync(database, Previous);
        await ExecuteAsync(database, Level1Sql);
        if (migrateToThis) await MigrateToAsync(database, This);
        return database;
    }

    private static readonly SemaphoreSlim SharedGate = new(1, 1);
    private static TestDatabase? _shared;

    /// <summary>One database at this migration holding the Level 1 world; never modified (every case runs in a rolled-back transaction).</summary>
    private async Task<TestDatabase> SharedAsync()
    {
        await SharedGate.WaitAsync();
        try { return _shared ??= await CreateLevel1Async(migrateToThis: true); }
        finally { SharedGate.Release(); }
    }

    // ---- statement builders (raw values; a null override removes the column so its default / NULL applies) ----

    private static string Ins(string table, (string C, string V)[] cols, params (string C, string? V)[] over)
    {
        var d = new List<(string C, string V)>(cols);
        foreach (var (c, v) in over)
        {
            d.RemoveAll(x => x.C == c);
            if (v is not null) d.Add((c, v));
        }
        return $"INSERT INTO \"{table}\" ({string.Join(", ", d.Select(x => $"\"{x.C}\""))}) VALUES ({string.Join(", ", d.Select(x => x.V))});";
    }

    private const int C1 = 8001, A1 = 8101, P1 = 8201;

    private static readonly (string, string?)[] EnabledColumns =
    [
        ("Status", S("Enabled")), ("Mode", S("Live")), ("LastTestResult", S("Success")), ("SettlementAccountId", U(Settle)),
        ("KeyIdProtected", S("k")), ("KeySecretProtected", S("s")), ("WebhookSecretProtected", S("w")),
    ];

    private static string Conn(int id = C1, params (string C, string? V)[] over) => Ins("PaymentGatewayConnections",
        [("Id", U(id)), ("CompanyId", Co), ("Provider", S("Razorpay")), ("CreatedAt", "now()"), ("CreatedByUserId", User)], over);

    private static string EnabledConn(params (string C, string? V)[] over) => Conn(C1, [.. EnabledColumns, .. over]);

    /// <summary>A gateway attempt (Pending, with a QR) on <paramref name="invoice"/> of connection C1.</summary>
    private static string Attempt(int id, int invoice, params (string C, string? V)[] over) => Ins("UpiPaymentAttempts",
        [("Id", U(id)), ("CompanyId", Co), ("SalesInvoiceId", U(invoice)), ("AccountId", U(Bank)), ("Provider", S("Razorpay")), ("Status", S("Pending")), ("Amount", "10"),
         ("ExpiresAt", "now() + interval '15 minutes'"), ("CreatedAt", "now()"), ("CreatedByUserId", User), ("ConnectionId", U(C1)), ("ProviderQrId", S($"qr_{id}"))], over);

    private static string ManualAttempt(int id, int invoice, params (string C, string? V)[] over) => Attempt(id, invoice,
        [("Provider", S("Manual")), ("ConnectionId", null), ("ProviderQrId", null), ("PayeeVpa", S("store@okhdfc")), ("PayeeName", S("Sellora Mart")), .. over]);

    private static readonly (string, string?)[] Closed = [("Status", S("Cancelled")), ("ClosedAt", "now()")];

    private static string Gp(int id, params (string C, string? V)[] over) => Ins("GatewayPayments",
        [("Id", U(id)), ("CompanyId", Co), ("ConnectionId", U(C1)), ("SalesInvoiceId", U(InvClean)), ("Provider", S("Razorpay")), ("ProviderPaymentId", S($"pay_{id}")),
         ("UpiPaymentAttemptId", U(A1)), ("Method", S("Upi")), ("Amount", "100"), ("PaidAt", "now()"), ("CapturedVia", S("Webhook")), ("CreatedAt", "now()")], over);

    private static string Payment(int id, params (string C, string? V)[] over) => Ins("SalesPayments",
        [("Id", U(id)), ("SalesInvoiceId", U(InvClean)), ("Kind", S("Payment")), ("PaymentDate", "DATE '2026-12-01'"), ("Amount", "10"), ("ExchangeRateToBase", "1"), ("BaseAmount", "10"),
         ("PaymentMethod", S("Upi")), ("CreatedByUserId", User), ("CreatedAt", "now()")], over);

    private static string Claim(int id, string reference, params (string C, string? V)[] over) => Ins("PaymentReferenceClaims",
        [("Id", U(id)), ("CompanyId", Co), ("PaymentMethod", S("Upi")), ("Reference", S(reference)), ("CreatedAt", "now()")], over);

    private static string Link(int id, params (string C, string? V)[] over) => Ins("PaymentLinks",
        [("Id", U(id)), ("CompanyId", Co), ("SalesInvoiceId", U(InvClean)), ("ConnectionId", U(C1)), ("Provider", S("Razorpay")), ("Status", S("Active")), ("Amount", "10"),
         ("AllowedMethods", S("Upi")), ("ExpiresAt", "now() + interval '7 days'"), ("CheckFailures", "0"), ("CreatedAt", "now()"), ("CreatedByUserId", User)], over);

    private static string Refund(int id, params (string C, string? V)[] over) => Ins("GatewayRefunds",
        [("Id", U(id)), ("CompanyId", Co), ("GatewayPaymentId", U(P1)), ("SalesInvoiceId", U(InvClean)), ("ConnectionId", U(C1)), ("Purpose", S("SaleRefund")), ("Amount", "10"),
         ("Status", S("Requested")), ("Reason", S("r")), ("RequestedAt", "now()"), ("CheckFailures", "0"), ("CreatedAt", "now()"), ("CreatedByUserId", User)], over);

    private static string Webhook(int id, params (string C, string? V)[] over) => Ins("GatewayWebhookEvents",
        [("Id", U(id)), ("CompanyId", Co), ("ConnectionId", U(C1)), ("Provider", S("Razorpay")), ("ProviderEventId", S($"evt_{id}")), ("EventType", S("payment.captured")),
         ("PayloadSha256", "repeat('a', 64)"), ("Outcome", S("Received")), ("ReceivedAt", "now()"), ("Attempts", "0")], over);

    /// <summary>Connection C1, a gateway attempt A1 on the clean invoice and the gateway payment P1 it produced.</summary>
    private static string[] Chain(params (string C, string? V)[] gpOver) => [Conn(), Attempt(A1, InvClean), Gp(P1, gpOver)];

    // ---- execution ----

    /// <summary>Runs the statements in one transaction that is always rolled back; returns the error of the first failing statement (null = all accepted).</summary>
    private static async Task<PostgresException?> TryAsync(TestDatabase database, params string[] statements)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        try
        {
            foreach (var sql in statements)
            {
                await using var command = new NpgsqlCommand(sql, connection, tx);
                await command.ExecuteNonQueryAsync();
            }
            return null;
        }
        catch (PostgresException ex)
        {
            return ex;
        }
        finally
        {
            await tx.RollbackAsync();
        }
    }

    private static async Task AssertAcceptedAsync(TestDatabase database, params string[] statements)
    {
        var ex = await TryAsync(database, statements);
        Assert.True(ex is null, ex is null ? "" : $"Expected the rows to be accepted but got {ex.SqlState} {ex.ConstraintName}: {ex.MessageText}");
    }

    private static async Task AssertRejectedAsync(TestDatabase database, string sqlState, string constraint, params string[] statements)
    {
        var ex = await TryAsync(database, statements);
        Assert.True(ex is not null, $"Expected {constraint} to reject the row, but every statement was accepted.");
        Assert.Equal(sqlState, ex!.SqlState);
        Assert.Equal(constraint, ex.ConstraintName);
    }

    private static Task AssertCheckAsync(TestDatabase database, string constraint, params string[] statements) =>
        AssertRejectedAsync(database, PostgresErrorCodes.CheckViolation, constraint, statements);

    private static Task AssertUniqueAsync(TestDatabase database, string index, params string[] statements) =>
        AssertRejectedAsync(database, PostgresErrorCodes.UniqueViolation, index, statements);

    private static readonly string[] NewTables = ["PaymentGatewayCatalogItems", "PaymentGatewayConnections", "GatewayPayments", "GatewayRefunds", "PaymentLinks", "GatewayWebhookEvents"];

    private static readonly string[] NewChecks =
    [
        "CK_PaymentGatewayCatalogItems_Provider",
        "CK_PaymentGatewayConnections_Enabled", "CK_PaymentGatewayConnections_LastTestResult", "CK_PaymentGatewayConnections_Mode", "CK_PaymentGatewayConnections_Provider",
        "CK_PaymentGatewayConnections_QrValidity", "CK_PaymentGatewayConnections_Status",
        "CK_GatewayPayments_Amount_Positive", "CK_GatewayPayments_Applied", "CK_GatewayPayments_CapturedVia", "CK_GatewayPayments_CardDetails", "CK_GatewayPayments_CardLast4",
        "CK_GatewayPayments_CardNetwork", "CK_GatewayPayments_Method", "CK_GatewayPayments_Provider", "CK_GatewayPayments_Refunded", "CK_GatewayPayments_ReviewStatus",
        "CK_GatewayPayments_Source", "CK_GatewayPayments_Split",
        "CK_GatewayRefunds_Amount_Positive", "CK_GatewayRefunds_LocalEntry", "CK_GatewayRefunds_ManualNote", "CK_GatewayRefunds_Purpose", "CK_GatewayRefunds_Status",
        "CK_PaymentLinks_Amount_Positive", "CK_PaymentLinks_Cancelled", "CK_PaymentLinks_Paid", "CK_PaymentLinks_Provider", "CK_PaymentLinks_Status",
        "CK_GatewayWebhookEvents_Outcome", "CK_GatewayWebhookEvents_Provider",
        "CK_UpiPaymentAttempts_Connection", "CK_UpiPaymentAttempts_Payee", "CK_SalesPayments_GatewayProvider", "CK_PaymentReferenceClaims_Owner",
    ];

    private static readonly string[] NewUniqueIndexes =
    [
        "IX_GatewayPayments_Provider_ProviderPaymentId", "IX_GatewayWebhookEvents_ConnectionId_ProviderEventId", "IX_UpiPaymentAttempts_ConnectionId_ProviderQrId",
        "IX_PaymentGatewayConnections_CompanyId_Unique", "IX_PaymentLinks_PaidGatewayPaymentId", "IX_PaymentLinks_ConnectionId_ProviderLinkId",
        "IX_GatewayRefunds_RefundSalesPaymentId", "IX_GatewayRefunds_ConnectionId_ProviderRefundId", "IX_PaymentReferenceClaims_GatewayPaymentId",
    ];

    private static string In(IEnumerable<string> names) => string.Join(", ", names.Select(n => $"'{n}'"));

    // ================================================================ 1. Up from Level 1 data + validation SQL

    [Fact]
    public async Task Up_Level1AttemptsPaymentsAndClaimsSurviveUntouched_EveryNewCheckValidated_AndValidationReturnsNoRows()
    {
        await using var database = await CreateLevel1Async(migrateToThis: false);
        const string Snapshot = """
            SELECT 'A:' || "Id" || "Provider" || "Status" || "Amount" || "PayeeVpa" || "PayeeName" || COALESCE("ConfirmedSalesPaymentId"::text, '-') FROM "UpiPaymentAttempts"
            UNION ALL SELECT 'P:' || "Id" || "Kind" || "PaymentMethod" || "Amount" || COALESCE("Reference", '-') || COALESCE("Provider", '-') FROM "SalesPayments"
            UNION ALL SELECT 'C:' || "Id" || "Reference" || "SalesPaymentId" FROM "PaymentReferenceClaims"
            ORDER BY 1
            """;
        var before = await QueryAsync(database, Snapshot, r => r.GetString(0));
        var counts = await RowCountsAsync(database, "SalesPayments", "UpiPaymentAttempts", "PaymentReferenceClaims", "FinancialTransactions", "FinancialAccounts");
        Assert.Equal(5, before.Count);   // 2 attempts + 2 payments + 1 claim

        await MigrateToAsync(database, This);

        Assert.Contains(This, await AppliedAsync(database));
        Assert.Equal(before, await QueryAsync(database, Snapshot, r => r.GetString(0)));
        Assert.Equal(counts, await RowCountsAsync(database, "SalesPayments", "UpiPaymentAttempts", "PaymentReferenceClaims", "FinancialTransactions", "FinancialAccounts"));
        // the new columns are empty / defaulted on the carried rows
        Assert.Equal(0L, await ScalarAsync<long>(database, """
            SELECT COUNT(*) FROM "UpiPaymentAttempts" WHERE "ConnectionId" IS NOT NULL OR "ProviderQrId" IS NOT NULL OR "QrImageUrl" IS NOT NULL OR "QrPayload" IS NOT NULL OR "NextCheckAt" IS NOT NULL
              OR "LastCheckedAt" IS NOT NULL OR "LastCheckError" IS NOT NULL OR "GatewayClosedAt" IS NOT NULL OR "CloseReason" IS NOT NULL OR "CheckFailures" <> 0
            """));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "SalesPayments" WHERE "GatewayPaymentId" IS NOT NULL"""));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "PaymentReferenceClaims" WHERE "GatewayPaymentId" IS NOT NULL"""));
        // every new CHECK exists and was validated against the existing rows (no NOT VALID escape hatch)
        var checks = await QueryAsync(database, $"""SELECT conname FROM pg_constraint WHERE contype = 'c' AND convalidated AND conname IN ({In(NewChecks)}) ORDER BY 1""", r => r.GetString(0));
        Assert.Equal(NewChecks.Order(StringComparer.Ordinal).ToList(), checks);
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT COUNT(*) FROM pg_index WHERE NOT indisvalid"));

        await AssertValidationScriptAsync(database, "after migrating Level 1 data");
    }

    [Fact]
    public async Task Up_CreatesTheSixTablesAndTheDocumentedUniqueIndexes_AndRelaxesTheThreeNotNullColumns()
    {
        var database = await SharedAsync();

        Assert.Equal(NewTables.Length, await ScalarAsync<long>(database, $"""SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name IN ({In(NewTables)})"""));
        var indexes = await QueryAsync(database, $"""SELECT indexname || ' :: ' || indexdef FROM pg_indexes WHERE schemaname = 'public' AND indexname IN ({In(NewUniqueIndexes)})""", r => r.GetString(0));
        Assert.Equal(NewUniqueIndexes.Length, indexes.Count);
        Assert.All(indexes, d => Assert.Contains("UNIQUE", d));
        Assert.Contains(indexes, d => d.StartsWith("IX_GatewayPayments_Provider_ProviderPaymentId") && d.Contains("(\"CompanyId\", \"Provider\", \"ProviderPaymentId\")"));
        Assert.Contains(indexes, d => d.StartsWith("IX_GatewayWebhookEvents_ConnectionId_ProviderEventId") && d.Contains("(\"ConnectionId\", \"ProviderEventId\")"));
        Assert.Contains(indexes, d => d.StartsWith("IX_UpiPaymentAttempts_ConnectionId_ProviderQrId") && d.Contains("\"ProviderQrId\" IS NOT NULL"));
        var nullable = await QueryAsync(database, """
            SELECT table_name || '.' || column_name FROM information_schema.columns
            WHERE table_schema = 'public' AND is_nullable = 'YES'
              AND ((table_name = 'UpiPaymentAttempts' AND column_name IN ('PayeeVpa', 'PayeeName')) OR (table_name = 'PaymentReferenceClaims' AND column_name = 'SalesPaymentId'))
            ORDER BY 1
            """, r => r.GetString(0));
        Assert.Equal(["PaymentReferenceClaims.SalesPaymentId", "UpiPaymentAttempts.PayeeName", "UpiPaymentAttempts.PayeeVpa"], nullable);
    }

    [Fact]
    public async Task MigrateAsync_FreshDatabase_AppliesThePaymentGatewayMigrationAndValidationReturnsNoRows()
    {
        await using var database = await postgres.CreateDatabaseAsync(migrate: false);
        await using (var db = database.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }

        Assert.Contains(This, await AppliedAsync(database));
        await AssertValidationScriptAsync(database, "on a fresh database");
    }

    [Fact]
    public async Task ValidationScript_SmokeTestOfTheUniqueIndexes_RaisesOkNotice()
    {
        // The script ships a DO block that proves both unique indexes and rolls back; run it as the release engineer would and require its 'ok' notice.
        var database = await SharedAsync();
        var block = ValidationBlock("DO $$", "END $$;");
        var notices = new List<string>();
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        connection.Notice += (_, e) => notices.Add(e.Notice.MessageText);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        try
        {
            await using var command = new NpgsqlCommand(block, connection, tx);
            await command.ExecuteNonQueryAsync();
        }
        finally
        {
            await tx.RollbackAsync();
        }
        Assert.Contains(notices, n => n.StartsWith("ok: both unique indexes enforced"));
    }

    // ---- validation script helpers (the V-file of this migration lives next to it; G1 reports counts, G1b..G10 must return no rows) ----

    private static string ValidationText() => File.ReadAllText(BackfillScript.RepoPath("backend", "src", "Sellora.Infrastructure", "Data", "Migrations", "Sql", This + ".validation.sql"));

    private static string ValidationBlock(string from, string to)
    {
        var text = ValidationText();
        var start = text.IndexOf(from, StringComparison.Ordinal);
        var end = text.IndexOf(to, start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"{from} ... {to} not found in the validation script.");
        return text[start..(end + to.Length)];
    }

    /// <summary>Statements before the BEGIN; smoke block, comments removed; a statement ends at a line ending in ';'.</summary>
    private static List<string> ValidationStatements()
    {
        var statements = new List<string>();
        var current = new List<string>();
        foreach (var raw in ValidationText().Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.TrimStart().StartsWith("--")) continue;
            if (line.Trim() == "BEGIN;") break;
            if (string.IsNullOrWhiteSpace(line) && current.Count == 0) continue;
            current.Add(line);
            if (!line.TrimEnd().EndsWith(';')) continue;
            statements.Add(string.Join('\n', current));
            current.Clear();
        }
        Assert.Empty(current);
        return statements;
    }

    private static async Task AssertValidationScriptAsync(TestDatabase database, string when)
    {
        var statements = ValidationStatements();
        Assert.True(statements.Count >= 12, $"Only {statements.Count} validation statements parsed (expected G1, G1b x2, G2..G10 = 12).");
        for (var i = 0; i < statements.Count; i++)
        {
            var rows = await QueryAsync(database, statements[i], r => string.Join(",", Enumerable.Range(0, r.FieldCount).Select(c => Convert.ToString(r.GetValue(c)))));
            if (i == 0)
            {
                // G1: counts. The new tables are empty and the catalog holds its three seed rows.
                Assert.Contains("GatewayPayments,0", rows);
                Assert.Contains("PaymentGatewayConnections,0", rows);
                Assert.Contains(rows, r => r.EndsWith(",3") && r.StartsWith("PaymentGatewayCatalogItems"));
            }
            else
            {
                Assert.True(rows.Count == 0, $"{when}: validation statement #{i + 1} returned {rows.Count} row(s): {string.Join(" | ", rows.Take(5))}");
            }
        }
    }

    // ================================================================ 2a. PaymentGatewayConnections

    [Fact]
    public async Task Insert_DraftAndDisabledConnectionInTestModeWithoutSecrets_Accepted()
    {
        var database = await SharedAsync();

        await AssertAcceptedAsync(database, Conn());
        await AssertAcceptedAsync(database, Conn(C1, ("Status", S("Disabled")), ("Mode", S("Test"))));
    }

    [Fact]
    public async Task Insert_EnabledConnectionInLiveModeWithKeysTestResultAndSettlementAccount_Accepted()
    {
        var database = await SharedAsync();

        await AssertAcceptedAsync(database, EnabledConn());
    }

    [Theory]
    [InlineData("Mode", "Test")]
    [InlineData("LastTestResult", "Failed")]
    // A NULL LastTestResult is deliberately not here: at AddPaymentGateway the check accepts it (known defect D1, `LastTestResult = 'Success'` is UNKNOWN for NULL);
    // FixPaymentGatewayEnabledCheck rejects it, covered by GatewayEnabledCheckMigrationTests.
    [InlineData("SettlementAccountId", null)]
    [InlineData("KeyIdProtected", null)]
    [InlineData("KeySecretProtected", null)]
    [InlineData("WebhookSecretProtected", null)]
    public async Task Insert_EnabledConnectionInTestModeOrMissingASecretOrTheSettlementAccountOrASuccessfulTest_RejectedByEnabledCheck(string column, string? value)
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_PaymentGatewayConnections_Enabled", EnabledConn((column, value is null ? null : S(value))));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(15)]
    [InlineData(20)]
    [InlineData(30)]
    public async Task Insert_QrValidityMinutesInTheAllowedSet_Accepted(int minutes)
    {
        var database = await SharedAsync();

        await AssertAcceptedAsync(database, Conn(C1, ("QrValidityMinutes", minutes.ToString())));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(25)]
    [InlineData(60)]
    public async Task Insert_QrValidityMinutesOutsideTheSet_RejectedByQrValidityCheck(int minutes)
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_PaymentGatewayConnections_QrValidity", Conn(C1, ("QrValidityMinutes", minutes.ToString())));
    }

    [Theory]
    [InlineData("Mode", "Sandbox", "CK_PaymentGatewayConnections_Mode")]
    [InlineData("Status", "Paused", "CK_PaymentGatewayConnections_Status")]
    [InlineData("Provider", "Stripe", "CK_PaymentGatewayConnections_Provider")]
    [InlineData("LastTestResult", "Maybe", "CK_PaymentGatewayConnections_LastTestResult")]
    public async Task Insert_ConnectionWithAnUnknownEnumValue_RejectedByItsCheck(string column, string value, string constraint)
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, constraint, Conn(C1, (column, S(value))));
    }

    [Fact]
    public async Task Insert_CatalogRowWithAnUnknownProvider_RejectedByProviderCheck()
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_PaymentGatewayCatalogItems_Provider", """INSERT INTO "PaymentGatewayCatalogItems" ("Provider", "IsOffered") VALUES ('Stripe', false);""");
    }

    // ================================================================ 2b. UpiPaymentAttempts: payee and connection pairing

    [Fact]
    public async Task Insert_ManualAttemptWithoutPayeeVpaOrName_RejectedByPayeeCheck()
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_UpiPaymentAttempts_Payee", ManualAttempt(8101, InvClean, ("PayeeVpa", null)));
        await AssertCheckAsync(database, "CK_UpiPaymentAttempts_Payee", ManualAttempt(8101, InvClean, ("PayeeName", null)));
        await AssertCheckAsync(database, "CK_UpiPaymentAttempts_Payee", ManualAttempt(8101, InvClean, ("PayeeVpa", null), ("PayeeName", null)));
    }

    [Fact]
    public async Task Insert_ManualAttemptWithPayee_AndGatewayAttemptWithoutPayee_Accepted()
    {
        var database = await SharedAsync();

        await AssertAcceptedAsync(database, ManualAttempt(8101, InvClean));
        await AssertAcceptedAsync(database, Conn(), Attempt(A1, InvClean));
        await AssertAcceptedAsync(database, Conn(), Attempt(A1, InvClean, ("QrPayload", S("upi://pay?pa=x")), ("QrImageUrl", S("https://q/x.png")), ("NextCheckAt", "now()")));
    }

    [Fact]
    public async Task Insert_AttemptWithAGatewayProviderButNoConnection_RejectedByConnectionCheck()
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_UpiPaymentAttempts_Connection", Attempt(A1, InvClean, ("ConnectionId", null)));
    }

    [Fact]
    public async Task Insert_ManualAttemptWithAConnection_RejectedByConnectionCheck()
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_UpiPaymentAttempts_Connection", Conn(), ManualAttempt(A1, InvClean, ("ConnectionId", U(C1))));
    }

    [Fact]
    public async Task Insert_NeedsReviewGatewayAttemptNextToAPendingOne_Accepted()
    {
        // PG-D21: NeedsReview has no ClosedAt and sits outside the Pending unique index, so a fresh QR is allowed.
        var database = await SharedAsync();

        await AssertAcceptedAsync(database, Conn(), Attempt(A1, InvClean, ("Status", S("NeedsReview"))), Attempt(A1 + 1, InvClean));
    }

    // ================================================================ 2c. PaymentReferenceClaims and SalesPayments

    [Fact]
    public async Task Insert_ClaimOwnedByASalesPayment_OrByAGatewayPayment_Accepted()
    {
        var database = await SharedAsync();

        await AssertAcceptedAsync(database, Payment(7401, ("Reference", S("400000000777"))), Claim(7402, "400000000777", ("SalesPaymentId", U(7401))));
        await AssertAcceptedAsync(database, [.. Chain(), Claim(7403, "400000000778", ("GatewayPaymentId", U(P1)))]);
    }

    [Fact]
    public async Task Insert_ClaimWithBothOwners_RejectedByOwnerCheck()
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_PaymentReferenceClaims_Owner", Claim(7403, "400000000778", ("SalesPaymentId", U(LegacyPaid)), ("GatewayPaymentId", U(P1))));
    }

    [Fact]
    public async Task Insert_ClaimWithNoOwner_RejectedByOwnerCheck()
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_PaymentReferenceClaims_Owner", Claim(7403, "400000000778"));
    }

    [Fact]
    public async Task Insert_SecondClaimOfTheSameGatewayPayment_RejectedByTheUniqueIndex()
    {
        var database = await SharedAsync();

        await AssertUniqueAsync(database, "IX_PaymentReferenceClaims_GatewayPaymentId",
            [.. Chain(), Claim(7403, "400000000778", ("GatewayPaymentId", U(P1))), Claim(7404, "400000000779", ("GatewayPaymentId", U(P1)))]);
    }

    [Fact]
    public async Task Insert_GatewayProviderPaymentCarryingItsGatewayPayment_Accepted()
    {
        var database = await SharedAsync();

        await AssertAcceptedAsync(database, [.. Chain(), Payment(7501, ("Provider", S("Razorpay")), ("GatewayPaymentId", U(P1)))]);
        await AssertAcceptedAsync(database, Payment(7502, ("Provider", S("Manual"))));
        await AssertAcceptedAsync(database, Payment(7503));
    }

    [Fact]
    public async Task Insert_GatewayProviderPaymentWithoutGatewayPaymentId_RejectedByGatewayProviderCheck()
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_SalesPayments_GatewayProvider", Payment(7501, ("Provider", S("Razorpay"))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Manual")]
    public async Task Insert_ManualOrProviderlessPaymentWithAGatewayPaymentId_RejectedByGatewayProviderCheck(string? provider)
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_SalesPayments_GatewayProvider", [.. Chain(), Payment(7501, ("Provider", provider is null ? null : S(provider)), ("GatewayPaymentId", U(P1)))]);
    }

    // ================================================================ 2d. GatewayPayments

    [Fact]
    public async Task Insert_GatewayPaymentFromAnAttempt_OrFromAPaymentLink_Accepted()
    {
        var database = await SharedAsync();

        await AssertAcceptedAsync(database, Chain());
        await AssertAcceptedAsync(database, Conn(), Link(8301), Gp(P1, ("UpiPaymentAttemptId", null), ("PaymentLinkId", U(8301)), ("Method", S("Card")), ("CardNetwork", S("Visa")), ("CardLast4", S("4242"))));
    }

    [Fact]
    public async Task Insert_GatewayPaymentWithNeitherOrBothSources_RejectedBySourceCheck()
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_GatewayPayments_Source", Conn(), Attempt(A1, InvClean), Gp(P1, ("UpiPaymentAttemptId", null)));
        await AssertCheckAsync(database, "CK_GatewayPayments_Source", Conn(), Attempt(A1, InvClean), Link(8301), Gp(P1, ("PaymentLinkId", U(8301))));
    }

    [Theory]
    [InlineData("60", "40", "0", true)]    // applied + excess refunded = amount
    [InlineData("100", "0", "100", true)]  // fully applied and fully refunded
    [InlineData("0", "0", "0", true)]      // unapplied (open for review)
    [InlineData("60", "41", "0", false)]   // applied + excess refunded > amount
    [InlineData("101", "0", "0", false)]
    [InlineData("0", "101", "0", false)]
    public async Task Insert_GatewayPaymentAmountSplit_AcceptedOrRejectedBySplitCheck(string applied, string excessRefunded, string refunded, bool accepted)
    {
        var database = await SharedAsync();
        var statements = Chain(("AppliedAmount", applied), ("ExcessRefundedAmount", excessRefunded), ("RefundedAmount", refunded));

        if (accepted) await AssertAcceptedAsync(database, statements);
        else await AssertCheckAsync(database, "CK_GatewayPayments_Split", statements);
    }

    [Fact]
    public async Task Insert_GatewayPaymentRefundedMoreThanPaid_RejectedByRefundedCheck()
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_GatewayPayments_Refunded", Chain(("RefundedAmount", "100.01")));
        await AssertAcceptedAsync(database, Chain(("RefundedAmount", "100.00")));
    }

    [Theory]
    [InlineData("Amount", "0", "CK_GatewayPayments_Amount_Positive")]
    [InlineData("Amount", "-5", "CK_GatewayPayments_Amount_Positive")]
    [InlineData("AppliedAmount", "-1", "CK_GatewayPayments_Applied")]
    [InlineData("RefundedAmount", "-1", "CK_GatewayPayments_Applied")]
    [InlineData("Method", "'Cash'", "CK_GatewayPayments_Method")]
    [InlineData("CapturedVia", "'Manual'", "CK_GatewayPayments_CapturedVia")]
    [InlineData("ReviewStatus", "'Pending'", "CK_GatewayPayments_ReviewStatus")]
    [InlineData("CardLast4", "'12ab'", "CK_GatewayPayments_CardLast4")]
    [InlineData("CardNetwork", "'Discover'", "CK_GatewayPayments_CardNetwork")]
    public async Task Insert_GatewayPaymentWithABadValue_RejectedByItsCheck(string column, string value, string constraint)
    {
        var database = await SharedAsync();
        // card columns are only legal on a Card payment, so the Card-specific cases state it; the others keep Upi
        (string C, string? V)[] over = column is "CardLast4" or "CardNetwork" ? [("Method", S("Card")), (column, value)] : [(column, value)];

        await AssertCheckAsync(database, constraint, Chain(over));
    }

    [Fact]
    public async Task Insert_CardDetailsOnAUpiPayment_RejectedByCardDetailsCheck()
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_GatewayPayments_CardDetails", Chain(("CardLast4", S("4242"))));
    }

    [Fact]
    public async Task Insert_SecondGatewayPaymentWithTheSameProviderPaymentId_RejectedByTheUniqueIndex()
    {
        var database = await SharedAsync();

        await AssertUniqueAsync(database, "IX_GatewayPayments_Provider_ProviderPaymentId",
            [.. Chain(("ProviderPaymentId", S("pay_dup"))), Gp(P1 + 1, ("ProviderPaymentId", S("pay_dup")))]);
        await AssertAcceptedAsync(database, [.. Chain(), Gp(P1 + 1)]);   // a different provider payment id is fine
    }

    // ================================================================ 2e. GatewayRefunds, PaymentLinks, webhook events

    [Theory]
    [InlineData("Pending")]
    [InlineData("Processed")]
    public async Task Insert_PendingOrProcessedNonExcessRefundWithoutALocalRefundEntry_RejectedByLocalEntryCheck(string status)
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_GatewayRefunds_LocalEntry", [.. Chain(), Refund(8401, ("Status", S(status)))]);
    }

    [Fact]
    public async Task Insert_RefundsThatTheLocalEntryCheckAllows_Accepted()
    {
        var database = await SharedAsync();
        var refundPayment = Payment(7601, ("Kind", S("Refund")));

        await AssertAcceptedAsync(database, [.. Chain(), refundPayment, Refund(8401, ("Status", S("Processed")), ("RefundSalesPaymentId", U(7601)))]);
        await AssertAcceptedAsync(database, [.. Chain(), Refund(8401, ("Status", S("Requested")))]);
        await AssertAcceptedAsync(database, [.. Chain(), Refund(8401, ("Status", S("Failed")))]);
        await AssertAcceptedAsync(database, [.. Chain(), Refund(8401, ("Status", S("Processed")), ("Purpose", S("Excess")))]);
    }

    [Fact]
    public async Task Insert_RecordedManuallyRefundWithoutANote_RejectedByManualNoteCheck()
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_GatewayRefunds_ManualNote", [.. Chain(), Refund(8401, ("Status", S("RecordedManually")))]);
        await AssertCheckAsync(database, "CK_GatewayRefunds_ManualNote", [.. Chain(), Refund(8401, ("Status", S("RecordedManually")), ("ManualNote", S("   ")))]);
        await AssertAcceptedAsync(database, [.. Chain(), Refund(8401, ("Status", S("RecordedManually")), ("ManualNote", S("handed back in cash")))]);
    }

    [Theory]
    [InlineData("Amount", "0", "CK_GatewayRefunds_Amount_Positive")]
    [InlineData("Purpose", "'Chargeback'", "CK_GatewayRefunds_Purpose")]
    [InlineData("Status", "'Done'", "CK_GatewayRefunds_Status")]
    public async Task Insert_RefundWithABadValue_RejectedByItsCheck(string column, string value, string constraint)
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, constraint, [.. Chain(), Refund(8401, (column, value))]);
    }

    [Fact]
    public async Task Insert_PaidPaymentLinkWithoutItsPayment_AndActiveLinkWithOne_RejectedByPaidCheck()
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_PaymentLinks_Paid", Conn(), Link(8301, ("Status", S("Paid"))));
        await AssertCheckAsync(database, "CK_PaymentLinks_Paid", [.. Chain(), Link(8301, ("PaidGatewayPaymentId", U(P1)))]);
    }

    [Fact]
    public async Task Insert_PaidPaymentLinkWithItsPayment_Accepted_AndASecondLinkPointingAtTheSamePaymentRejected()
    {
        var database = await SharedAsync();

        await AssertAcceptedAsync(database, [.. Chain(), Link(8301, ("Status", S("Paid")), ("PaidGatewayPaymentId", U(P1)))]);
        await AssertUniqueAsync(database, "IX_PaymentLinks_PaidGatewayPaymentId",
            [.. Chain(), Link(8301, ("Status", S("Paid")), ("PaidGatewayPaymentId", U(P1))), Link(8302, ("Status", S("Paid")), ("PaidGatewayPaymentId", U(P1)))]);
    }

    [Fact]
    public async Task Insert_CancelledPaymentLinkWithoutCancelledAt_RejectedByCancelledCheck()
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_PaymentLinks_Cancelled", Conn(), Link(8301, ("Status", S("Cancelled"))));
        await AssertAcceptedAsync(database, Conn(), Link(8301, ("Status", S("Cancelled")), ("CancelledAt", "now()")));
    }

    [Fact]
    public async Task Insert_SeveralOpenPaymentLinksForTheSameSale_Accepted()
    {
        var database = await SharedAsync();

        await AssertAcceptedAsync(database, Conn(), Link(8301), Link(8302), Link(8303));
    }

    [Theory]
    [InlineData("Received")]
    [InlineData("Applied")]
    [InlineData("Duplicate")]
    [InlineData("Matched")]
    [InlineData("Unmatched")]
    [InlineData("Ignored")]
    [InlineData("TestIgnored")]
    [InlineData("Failed")]
    public async Task Insert_WebhookEventWithAnAllowedOutcome_Accepted(string outcome)
    {
        var database = await SharedAsync();

        await AssertAcceptedAsync(database, Conn(), Webhook(8501, ("Outcome", S(outcome))));
    }

    [Theory]
    [InlineData("Processed")]
    [InlineData("received")]
    [InlineData("")]
    public async Task Insert_WebhookEventWithAnUnknownOutcome_RejectedByOutcomeCheck(string outcome)
    {
        var database = await SharedAsync();

        await AssertCheckAsync(database, "CK_GatewayWebhookEvents_Outcome", Conn(), Webhook(8501, ("Outcome", S(outcome))));
    }

    // ================================================================ 3. Unique indexes

    [Fact]
    public async Task Insert_SecondWebhookEventWithTheSameProviderEventIdOnTheConnection_RejectedByTheUniqueIndex()
    {
        var database = await SharedAsync();

        await AssertUniqueAsync(database, "IX_GatewayWebhookEvents_ConnectionId_ProviderEventId",
            Conn(), Webhook(8501, ("ProviderEventId", S("evt_same"))), Webhook(8502, ("ProviderEventId", S("evt_same"))));
        await AssertAcceptedAsync(database, Conn(), Webhook(8501), Webhook(8502));
    }

    [Fact]
    public async Task Insert_SecondAttemptWithTheSameProviderQrIdOnTheConnection_RejectedByTheUniqueIndex_NullQrIdsRepeat()
    {
        var database = await SharedAsync();

        await AssertUniqueAsync(database, "IX_UpiPaymentAttempts_ConnectionId_ProviderQrId", Conn(),
            Attempt(A1, InvClean, [.. Closed, ("ProviderQrId", S("qr_same"))]), Attempt(A1 + 1, InvClean, [.. Closed, ("ProviderQrId", S("qr_same"))]));
        await AssertAcceptedAsync(database, Conn(), Attempt(A1, InvClean, [.. Closed, ("ProviderQrId", null)]), Attempt(A1 + 1, InvClean, [.. Closed, ("ProviderQrId", null)]));
    }

    [Fact]
    public async Task Insert_SecondConnectionForTheSameCompany_RejectedByTheUniqueIndex()
    {
        var database = await SharedAsync();

        await AssertUniqueAsync(database, "IX_PaymentGatewayConnections_CompanyId_Unique", Conn(C1), Conn(C1 + 1));
    }

    [Fact]
    public async Task Insert_GatewayPendingAttemptOnASaleWithAManualPendingAttempt_RejectedByTheOnePendingIndex()
    {
        // the legacy world holds a Pending manual attempt on invoice 81
        var database = await SharedAsync();

        await AssertUniqueAsync(database, "IX_UpiPaymentAttempts_SalesInvoiceId_Pending", Conn(), Attempt(A1, InvPending));
    }

    [Fact]
    public async Task Insert_ManualPendingAttemptOnASaleWithAGatewayPendingAttempt_RejectedByTheOnePendingIndex()
    {
        var database = await SharedAsync();

        await AssertUniqueAsync(database, "IX_UpiPaymentAttempts_SalesInvoiceId_Pending", Conn(), Attempt(A1, InvClean), ManualAttempt(A1 + 1, InvClean));
    }

    [Fact]
    public async Task Insert_TwoGatewayPendingAttemptsOnOneSale_RejectedByTheOnePendingIndex()
    {
        var database = await SharedAsync();

        await AssertUniqueAsync(database, "IX_UpiPaymentAttempts_SalesInvoiceId_Pending", Conn(), Attempt(A1, InvClean), Attempt(A1 + 1, InvClean));
    }

    // ================================================================ 4. Seed

    [Fact]
    public async Task Up_SeedsTheThreeCatalogRowsWithRazorpayOffered_AndThePaymentsGatewayManagePermission()
    {
        var database = await SharedAsync();

        var catalog = await QueryAsync(database, """SELECT "Provider" || ':' || "IsOffered"::text FROM "PaymentGatewayCatalogItems" ORDER BY 1""", r => r.GetString(0));
        Assert.Equal(["Cashfree:false", "PhonePe:false", "Razorpay:true"], catalog);
        var permission = await QueryAsync(database, """SELECT "Id"::text || '|' || "Module" || '|' || "Action" FROM "Permissions" WHERE "Code" = 'Payments.GatewayManage'""", r => r.GetString(0));
        Assert.Equal([$"{Md5Guid("perm:Payments.GatewayManage")}|Accounts|Manage gateway"], permission);
    }

    [Fact]
    public async Task SeedAsync_RunTwiceAfterTheMigration_KeepsOneCatalogRowPerProviderAndOnePermissionWithTheSameId()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var hasher = new PasswordHasher();
        const string State = """
            SELECT (SELECT string_agg("Provider" || ':' || "IsOffered"::text, ',' ORDER BY "Provider") FROM "PaymentGatewayCatalogItems"),
                   (SELECT string_agg("Id"::text, ',') FROM "Permissions" WHERE "Code" = 'Payments.GatewayManage'),
                   (SELECT COUNT(*) FROM "Permissions")
            """;

        var afterMigration = await QueryAsync(database, State, r => (r.GetString(0), r.GetString(1), r.GetInt64(2)));
        for (var run = 0; run < 2; run++)
        {
            await using var db = database.CreateDbContext();
            await DbSeeder.SeedAsync(db, hasher);
        }
        var afterSeed = await QueryAsync(database, State, r => (r.GetString(0), r.GetString(1), r.GetInt64(2)));

        var (catalog, permissionId, _) = Assert.Single(afterSeed);
        Assert.Equal("Cashfree:false,PhonePe:false,Razorpay:true", catalog);
        Assert.Equal(Assert.Single(afterMigration).Item2, permissionId);   // the seeder keeps the migration's id (ON CONFLICT)
        Assert.DoesNotContain(',', permissionId);                          // exactly one row
    }

    private static Guid Md5Guid(string text) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(text)).AsSpan(), bigEndian: true);

    // ================================================================ 5. Down

    [Fact]
    public async Task Down_OnLevel1DataOnly_RestoresThePreviousSchemaAndNotNullColumns_AndKeepsTheLevel1Rows()
    {
        await using var reference = await postgres.CreateDatabaseAsync(migrate: false);
        await MigrateToAsync(reference, Previous);
        var expected = await SchemaSignatureAsync(reference);
        await using var database = await CreateLevel1Async(migrateToThis: true);
        Assert.Contains(This, await AppliedAsync(database));

        await MigrateToAsync(database, Previous);

        Assert.DoesNotContain(This, await AppliedAsync(database));
        Assert.Equal(0L, await ScalarAsync<long>(database, $"""SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name IN ({In(NewTables)})"""));
        var notNull = await QueryAsync(database, """
            SELECT table_name || '.' || column_name FROM information_schema.columns
            WHERE table_schema = 'public' AND is_nullable = 'NO'
              AND ((table_name = 'UpiPaymentAttempts' AND column_name IN ('PayeeVpa', 'PayeeName')) OR (table_name = 'PaymentReferenceClaims' AND column_name = 'SalesPaymentId'))
            ORDER BY 1
            """, r => r.GetString(0));
        Assert.Equal(["PaymentReferenceClaims.SalesPaymentId", "UpiPaymentAttempts.PayeeName", "UpiPaymentAttempts.PayeeVpa"], notNull);
        var actual = await SchemaSignatureAsync(database);
        // Two empty-set assertions (not one HashSet equality) so a failure names the exact columns / constraints / indexes that differ.
        Assert.Empty(expected.Except(actual).Order().ToList());   // in the previous schema, missing after Down
        Assert.Empty(actual.Except(expected).Order().ToList());   // left behind by Down (e.g. a DEFAULT kept by AlterColumn on PayeeVpa / PayeeName / SalesPaymentId)
        // Level 1 rows are intact, with their payees and owners
        Assert.Equal(2L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "UpiPaymentAttempts" WHERE "PayeeVpa" = 'store@okhdfc' AND "PayeeName" = 'Sellora Mart'"""));
        Assert.Equal(1L, await ScalarAsync<long>(database, $"""SELECT COUNT(*) FROM "PaymentReferenceClaims" WHERE "SalesPaymentId" = '{G(LegacyPaid)}' AND "Reference" = '{LegacyUtr}'"""));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "Permissions" WHERE "Code" = 'Payments.GatewayManage'"""));
    }

    [Fact]
    public async Task Down_AfterAnyGatewayDataExists_Refuses_AndLeavesTheSchemaAtThisMigration()
    {
        await using var database = await CreateLevel1Async(migrateToThis: true);
        var scenarios = new (string Name, string[] Setup, string[] Cleanup)[]
        {
            ("a NeedsReview attempt", [ManualAttempt(8101, InvClean, ("Status", S("NeedsReview")))], [$"""DELETE FROM "UpiPaymentAttempts" WHERE "Id" = {U(8101)};"""]),
            ("a connection", [Conn()], [$"""DELETE FROM "PaymentGatewayConnections" WHERE "Id" = {U(C1)};"""]),
            ("a connection with a gateway attempt, payment, applied sales payment and claim",
                [.. Chain(), Payment(7501, ("Provider", S("Razorpay")), ("GatewayPaymentId", U(P1))), Claim(7403, "400000000778", ("GatewayPaymentId", U(P1)))],
                [$"""DELETE FROM "PaymentReferenceClaims" WHERE "Id" = {U(7403)};""", $"""DELETE FROM "SalesPayments" WHERE "Id" = {U(7501)};""",
                 $"""DELETE FROM "GatewayPayments" WHERE "Id" = {U(P1)};""", $"""DELETE FROM "UpiPaymentAttempts" WHERE "Id" = {U(A1)};""",
                 $"""DELETE FROM "PaymentGatewayConnections" WHERE "Id" = {U(C1)};"""]),
        };

        foreach (var (name, setup, cleanup) in scenarios)
        {
            foreach (var sql in setup) await ExecuteAsync(database, sql);
            var ex = await Assert.ThrowsAnyAsync<Exception>(() => MigrateToAsync(database, Previous));
            Assert.True(Flatten(ex).Contains("AddPaymentGateway Down"), $"Down did not refuse with the guard message when {name} exists: {Flatten(ex)}");
            Assert.Contains(This, await AppliedAsync(database));
            Assert.Equal(1L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "Permissions" WHERE "Code" = 'Payments.GatewayManage'"""));   // the refusal rolled the permission delete back too
            foreach (var sql in cleanup) await ExecuteAsync(database, sql);
        }

        // with the gateway rows gone Down goes through again
        await MigrateToAsync(database, Previous);
        Assert.DoesNotContain(This, await AppliedAsync(database));
    }

    private static string Flatten(Exception ex) => string.Join(" | ", ExceptionChain(ex).Select(e => e.Message));

    private static IEnumerable<Exception> ExceptionChain(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException) yield return ex;
    }
}
