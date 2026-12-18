using Npgsql;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Migrations;

/// <summary>
/// R4 <c>AddUserDashboardLayouts</c>: purely additive. The table is created empty (AC-26, no backfill), (CompanyId, UserId) is unique,
/// the Version / shape / size CHECKs reject bad rows, both FKs are Restrict, existing rows are untouched, and Down drops the table
/// and restores the previous schema.
/// </summary>
[Collection(PostgresCollection.Name)]
public class AddUserDashboardLayoutsMigrationTests(PostgresFixture postgres)
{
    private const string Previous = "20261218082211_AddSaleCancellationVarianceSource";
    private const string This = "20261218095635_AddUserDashboardLayouts";

    private static readonly string[] Counted = ["Users", "Companies", "PurchaseOrders", "SalesInvoices"];
    private static string G(int n) => "00000000-0000-0000-0000-" + n.ToString("x12");
    private static readonly string User = G(12);

    private async Task<TestDatabase> AtPreviousAsync()
    {
        var database = await CreateWithSecondCompanyAtAsync(postgres, Previous);
        await DefaultRawInsertsToDefaultCompanyAsync(database);
        return database;
    }

    private static Task InsertAsync(TestDatabase d, int id, string company, string json = """{"widgets":[]}""", int version = 1) =>
        ExecuteAsync(d, $"""
            INSERT INTO "UserDashboardLayouts" ("Id", "CompanyId", "UserId", "LayoutJson", "Version", "CreatedAt", "UpdatedAt")
            VALUES ('{G(id)}', '{company}', '{User}', '{json}'::jsonb, {version}, now(), now())
            """);

    [Fact]
    public async Task Up_CreatesAnEmptyTable_AndKeepsEveryExistingRow()
    {
        await using var database = await AtPreviousAsync();
        var before = await RowCountsAsync(database, Counted);

        await MigrateToAsync(database, This);

        Assert.Equal(before, await RowCountsAsync(database, Counted));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "UserDashboardLayouts" """));
        Assert.Contains(This, await AppliedAsync(database));
    }

    [Fact]
    public async Task Up_DefaultsVersionToOne_AndStoresJsonbAndKeepsHiddenEntries()
    {
        await using var database = await AtPreviousAsync();
        await MigrateToAsync(database, This);

        await ExecuteAsync(database, $$"""
            INSERT INTO "UserDashboardLayouts" ("Id", "CompanyId", "UserId", "LayoutJson", "CreatedAt", "UpdatedAt")
            VALUES ('{{G(1)}}', '{{DefaultCompany}}', '{{User}}', '{"widgets":[{"key":"today-sales","size":"S","settings":null}]}', now(), now())
            """);

        Assert.Equal(1, await ScalarAsync<int>(database, $"""SELECT "Version" FROM "UserDashboardLayouts" WHERE "Id" = '{G(1)}' """));
        Assert.Equal("jsonb", await ScalarAsync<string>(database, """SELECT data_type FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'UserDashboardLayouts' AND column_name = 'LayoutJson'"""));
    }

    [Fact]
    public async Task Unique_OneLayoutPerCompanyAndUser_ButTheSameUserMayHaveOneInEachCompany()
    {
        await using var database = await AtPreviousAsync();
        await MigrateToAsync(database, This);
        await InsertAsync(database, 1, DefaultCompany);
        await InsertAsync(database, 2, OtherCompany);

        var ex = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(database, 3, DefaultCompany));

        Assert.Equal(("23505", "UX_UserDashboardLayouts_CompanyId_UserId"), (ex.SqlState, ex.ConstraintName));
    }

    [Theory]
    [InlineData("""{"widgets":[]}""", 0, "CK_UserDashboardLayouts_Version_Positive")]
    [InlineData("""{"widgets":[]}""", -1, "CK_UserDashboardLayouts_Version_Positive")]
    [InlineData("""{"other":[]}""", 1, "CK_UserDashboardLayouts_LayoutJson_Shape")]
    [InlineData("""{"widgets":{}}""", 1, "CK_UserDashboardLayouts_LayoutJson_Shape")]
    [InlineData("""{"widgets":"x"}""", 1, "CK_UserDashboardLayouts_LayoutJson_Shape")]
    [InlineData("""[]""", 1, "CK_UserDashboardLayouts_LayoutJson_Shape")]
    public async Task Check_RejectsBadVersionAndBadShape(string json, int version, string constraint)
    {
        await using var database = await AtPreviousAsync();
        await MigrateToAsync(database, This);

        var ex = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(database, 1, DefaultCompany, json, version));

        Assert.Equal(("23514", constraint), (ex.SqlState, ex.ConstraintName));
    }

    [Fact]
    public async Task Check_Size_AcceptsTheLimitAndRejectsOneByteMore()
    {
        await using var database = await AtPreviousAsync();
        await MigrateToAsync(database, This);
        // jsonb::text renders {"widgets": [..]} with a space after the colon; build a padded string until the text form is exactly 16384 bytes.
        var overhead = await ScalarAsync<int>(database, """SELECT octet_length('{"widgets":[{"k":""}]}'::jsonb::text)""");
        var fill = new string('a', 16384 - overhead);
        await InsertAsync(database, 1, DefaultCompany, $$"""{"widgets":[{"k":"{{fill}}"}]}""");
        Assert.Equal(16384, await ScalarAsync<int>(database, $"""SELECT octet_length("LayoutJson"::text) FROM "UserDashboardLayouts" WHERE "Id" = '{G(1)}' """));

        var ex = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(database, 2, OtherCompany, $$"""{"widgets":[{"k":"{{fill}}a"}]}"""));

        Assert.Equal(("23514", "CK_UserDashboardLayouts_LayoutJson_Size"), (ex.SqlState, ex.ConstraintName));
    }

    [Fact]
    public async Task ForeignKeys_AreRestrict_AndRejectUnknownUserOrCompany()
    {
        await using var database = await AtPreviousAsync();
        await MigrateToAsync(database, This);

        Assert.Equal(["FK_UserDashboardLayouts_Companies_CompanyId:r", "FK_UserDashboardLayouts_Users_UserId:r"], await QueryAsync(database,
            """SELECT conname || ':' || confdeltype::text FROM pg_constraint WHERE contype = 'f' AND conrelid = '"UserDashboardLayouts"'::regclass ORDER BY 1""", r => r.GetString(0)));

        await InsertAsync(database, 1, DefaultCompany);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(database, $"""DELETE FROM "Users" WHERE "Id" = '{User}' """));
        Assert.Equal("23503", ex.SqlState);
        var unknown = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(database, $$"""
            INSERT INTO "UserDashboardLayouts" ("Id", "CompanyId", "UserId", "LayoutJson", "CreatedAt", "UpdatedAt")
            VALUES ('{{G(2)}}', '{{DefaultCompany}}', '{{G(999)}}', '{"widgets":[]}', now(), now())
            """));
        Assert.Equal(("23503", "FK_UserDashboardLayouts_Users_UserId"), (unknown.SqlState, unknown.ConstraintName));
    }

    [Fact]
    public async Task ValidationSql_ReturnsZeroOnAFreshlyMigratedDatabase()
    {
        await using var database = await AtPreviousAsync();
        await MigrateToAsync(database, This);

        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "UserDashboardLayouts" """));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM (SELECT "CompanyId", "UserId" FROM "UserDashboardLayouts" GROUP BY 1, 2 HAVING COUNT(*) > 1) x"""));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "UserDashboardLayouts" WHERE jsonb_typeof("LayoutJson"->'widgets') <> 'array' """));
    }

    [Fact]
    public async Task Down_DropsTheTable_KeepsExistingRows_AndRestoresThePreviousSchemaExactly()
    {
        await using var database = await AtPreviousAsync();
        var before = await RowCountsAsync(database, Counted);
        var expected = await SchemaSignatureAsync(database);
        await MigrateToAsync(database, This);
        await InsertAsync(database, 1, DefaultCompany);

        await MigrateToAsync(database, Previous);

        Assert.DoesNotContain(This, await AppliedAsync(database));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'UserDashboardLayouts'"""));
        Assert.Equal(before, await RowCountsAsync(database, Counted));
        Assert.Equal(expected, await SchemaSignatureAsync(database));
    }
}
