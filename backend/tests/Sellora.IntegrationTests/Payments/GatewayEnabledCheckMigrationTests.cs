using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Payments;

/// <summary>
/// <c>FixPaymentGatewayEnabledCheck</c> (docs/features/payment-gateway.md, "Database design"): <c>LastTestResult = 'Success'</c> is NULL for a never-tested connection, and a CHECK that
/// evaluates to NULL passes, so the first version of <c>CK_PaymentGatewayConnections_Enabled</c> let an Enabled connection with no test result through. The fix compares
/// <c>COALESCE(LastTestResult, '')</c>. Raw SQL only, so no service can hide the hole.
/// </summary>
[Collection(PostgresCollection.Name)]
public class GatewayEnabledCheckMigrationTests(PostgresFixture postgres)
{
    private const string AddGateway = "20261215083037_AddPaymentGateway";
    private const string FixCheck = "20261215092350_FixPaymentGatewayEnabledCheck";
    private const string Check = "CK_PaymentGatewayConnections_Enabled";
    private const string Account = "00000000-0000-0000-0000-000000007001";

    private static string User => "'00000000-0000-0000-0000-00000000000c'"; // fixture user 12 of CompanyMigrations

    private static readonly string AccountSql = $"""
        INSERT INTO "FinancialAccounts" ("Id", "CompanyId", "Name", "Kind", "IsActive", "OverdraftLimit", "CreatedByUserId", "CreatedAt")
        VALUES ('{Account}', '{DefaultCompany}', 'Razorpay settlement', 'Bank', true, 0, {User}, now());
        """;

    private static string Connection(string? lastTestResult, string status = "Enabled", string mode = "Live") => $"""
        INSERT INTO "PaymentGatewayConnections" ("Id", "CompanyId", "Provider", "Mode", "Status", "LastTestResult", "SettlementAccountId", "KeyIdProtected", "KeySecretProtected", "WebhookSecretProtected", "CreatedAt", "CreatedByUserId")
        VALUES (gen_random_uuid(), '{DefaultCompany}', 'Razorpay', '{mode}', '{status}', {(lastTestResult is null ? "NULL" : $"'{lastTestResult}'")}, '{Account}', 'k', 's', 'w', now(), {User});
        """;

    private const string Wipe = """DELETE FROM "PaymentGatewayConnections";""";

    [Fact]
    public async Task Up_EnabledConnectionWithNullLastTestResult_WasAcceptedBeforeTheFixAndIsRejectedAfterIt()
    {
        await using var database = await CreateAtAsync(postgres);
        await MigrateToAsync(database, AddGateway);
        await ExecuteAsync(database, AccountSql);
        await ExecuteAsync(database, Connection(lastTestResult: null)); // the hole: NULL = 'Success' is NULL, which a CHECK lets through
        await ExecuteAsync(database, Wipe);

        await MigrateToAsync(database, FixCheck);

        await AssertRaisesAsync(() => ExecuteAsync(database, Connection(lastTestResult: null)), Check);
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "PaymentGatewayConnections" """));
    }

    [Theory]
    [InlineData(null, "Enabled", "Live", false)]
    [InlineData("Failed", "Enabled", "Live", false)]
    [InlineData("Success", "Enabled", "Test", false)]
    [InlineData("Success", "Enabled", "Live", true)]
    [InlineData(null, "Draft", "Live", true)]
    [InlineData(null, "Disabled", "Test", true)]
    [InlineData("Failed", "Draft", "Test", true)]
    public async Task EnabledCheck_AfterTheFix_AcceptsOnlyLiveEnabledConnectionsThatPassedTheirTest(string? lastTestResult, string status, string mode, bool accepted)
    {
        await using var database = await CreateAtAsync(postgres); // carries fixture user 12 and the default company (FK targets of the account row)
        await MigrateToAsync(database); // head schema, includes the fix
        await ExecuteAsync(database, AccountSql);

        var insert = () => ExecuteAsync(database, Connection(lastTestResult, status, mode));

        if (accepted) await insert();
        else await AssertRaisesAsync(insert, Check);
    }

    [Fact]
    public async Task Down_GoingBackToTheFirstVersionOfTheCheck_AcceptsTheNullTestResultAgain()
    {
        await using var database = await CreateAtAsync(postgres);
        await MigrateToAsync(database, FixCheck);
        await ExecuteAsync(database, AccountSql);
        await AssertRaisesAsync(() => ExecuteAsync(database, Connection(lastTestResult: null)), Check);

        await using (var db = database.CreateDbContext())
        {
            await Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(db).MigrateAsync(AddGateway);
        }

        await ExecuteAsync(database, Connection(lastTestResult: null)); // the documented hole of the first version is back, proving Down restored it
    }
}
