using Npgsql;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Migrations;

/// <summary>
/// R3b <c>AddPriceLevels</c>: additive; every existing price becomes the company Retail price (AC-20), every customer Retail, three level labels per company, no branch rows,
/// no invoice backfill (DQ7); the pre-check refuses two open prices for a unit and negative prices; the validation SQL file returns zero rows on the migrated database;
/// Down restores the previous schema and keeps exactly one open company Retail price per unit.
/// </summary>
[Collection(PostgresCollection.Name)]
public class AddPriceLevelsMigrationTests(PostgresFixture postgres)
{
    private const string Previous = "20261216043324_AddMrp";
    private const string This = "20261216094740_AddPriceLevels";

    private static readonly string[] CountedBefore = ["SellingPrices", "Customers", "SalesInvoices", "SalesInvoiceLines"];

    private static string G(int n) => "00000000-0000-0000-0000-" + n.ToString("x12");
    private static readonly string User = G(12), Pen = G(30), BoxOfPens = G(31), Rice = G(32);

    /// <summary>Two companies (so the seed is proved per company) carried to <see cref="Previous"/> like a release, plus prices and an extra customer.</summary>
    private async Task<TestDatabase> PricedAtPreviousAsync(params string[] extraSql)
    {
        var database = await CreateWithSecondCompanyAtAsync(postgres, Previous);
        await DefaultRawInsertsToDefaultCompanyAsync(database);
        await ExecuteAsync(database, $"""
            INSERT INTO "SellingPrices" ("Id", "ProductUnitId", "Price", "EffectiveFrom", "EffectiveTo", "CreatedByUserId", "CreatedAt") VALUES
              ('{G(5001)}', '{Pen}', 8, now() - interval '30 days', now() - interval '10 days', '{User}', now()),
              ('{G(5002)}', '{Pen}', 10, now() - interval '10 days', NULL, '{User}', now()),
              ('{G(5003)}', '{BoxOfPens}', 95.5, now() - interval '5 days', NULL, '{User}', now()),
              ('{G(5004)}', '{Rice}', 60, now() - interval '5 days', NULL, '{User}', now());
            INSERT INTO "Customers" ("Id", "Name", "IsActive", "IsWalkIn") VALUES ('{G(5010)}', 'Asha Stores', true, false);
            """);
        foreach (var sql in extraSql) await ExecuteAsync(database, sql);
        return database;
    }

    private async Task<TestDatabase> CreatedAtAsync(string target)
    {
        var database = await CreateAtAsync(postgres);
        await MigrateToAsync(database, target);
        return database;
    }

    private static string ValidationSql()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "backend", "src", "Sellora.Infrastructure", "Data", "Migrations", "Sql", This + ".validation.sql");
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }
        throw new FileNotFoundException(This + ".validation.sql not found above " + AppContext.BaseDirectory);
    }

    private static async Task<List<(string Unit, string Price)>> OpenPricesAsync(TestDatabase d, string extraWhere = "") =>
        await QueryAsync(d, $"""SELECT "ProductUnitId"::text, "Price"::text FROM "SellingPrices" WHERE "EffectiveTo" IS NULL {extraWhere} ORDER BY 1""", r => (r.GetString(0), r.GetString(1)));

    [Fact]
    public async Task Up_KeepsEveryRow_MakesEveryPriceCompanyRetail_EveryCustomerRetail_AndSeedsThreeLevelsPerCompany()
    {
        await using var database = await PricedAtPreviousAsync();
        var rowsBefore = await RowCountsAsync(database, CountedBefore);
        var pricesBefore = await OpenPricesAsync(database);   // AC-20: what the till charged
        var companies = await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "Companies" """);
        Assert.True(companies >= 2, "the fixture must hold two companies");
        Assert.Equal(3, pricesBefore.Count);

        await MigrateToAsync(database, This);

        Assert.Equal(rowsBefore, await RowCountsAsync(database, CountedBefore));
        Assert.Equal(4L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "SellingPrices" WHERE "PriceLevel" = 'Retail' AND "BranchId" IS NULL"""));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "SellingPrices" WHERE "PriceLevel" <> 'Retail' OR "BranchId" IS NOT NULL"""));
        Assert.Equal(pricesBefore, await OpenPricesAsync(database, """AND "PriceLevel" = 'Retail' AND "BranchId" IS NULL"""));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "Customers" WHERE "DefaultPriceLevel" <> 'Retail'"""));
        Assert.True(await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "Customers" WHERE "IsWalkIn" AND "DefaultPriceLevel" = 'Retail'""") >= 1);

        Assert.Equal(companies * 3, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "PriceLevels" """));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM (SELECT c."Id" FROM "Companies" c LEFT JOIN "PriceLevels" l ON l."CompanyId" = c."Id" GROUP BY c."Id" HAVING COUNT(l."Code") <> 3) x"""));
        Assert.Equal(["Retail:1", "Wholesale:2", "Special:3"], await QueryAsync(database,
            $"""SELECT "Code" || ':' || "SortOrder" FROM "PriceLevels" WHERE "CompanyId" = '{DefaultCompany}' ORDER BY "SortOrder" """, r => r.GetString(0)));

        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "ProductBranchSettings" """));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "SalesInvoices" WHERE "PriceLevel" IS NOT NULL"""));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "SalesInvoiceLines" WHERE "PriceLevel" IS NOT NULL OR "PriceScope" IS NOT NULL"""));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "PrintSettings" WHERE "ShowPriceLevel" IS NOT NULL"""));
        Assert.Contains(This, await AppliedAsync(database));
    }

    [Fact]
    public async Task Up_ThenTheNewIndexes_AllowABranchRowBesideTheCompanyRow_ButNotASecondOpenCompanyRow()
    {
        await using var database = await PricedAtPreviousAsync();
        await MigrateToAsync(database, This);

        // One branch price beside the company price is the point of R3b; a second company price for the same unit and level is what the index forbids.
        await ExecuteAsync(database, $"""
            INSERT INTO "SellingPrices" ("Id", "ProductUnitId", "Price", "EffectiveFrom", "CreatedByUserId", "CreatedAt", "PriceLevel", "BranchId")
            VALUES ('{G(5101)}', '{Pen}', 12, now(), '{User}', now(), 'Retail', '{DefaultBranch}')
            """);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(database, $"""
            INSERT INTO "SellingPrices" ("Id", "ProductUnitId", "Price", "EffectiveFrom", "CreatedByUserId", "CreatedAt", "PriceLevel", "BranchId")
            VALUES ('{G(5102)}', '{Pen}', 11, now(), '{User}', now(), 'Retail', NULL)
            """));
        Assert.Equal(("23505", "UX_SellingPrices_Open_Company"), (ex.SqlState, ex.ConstraintName));
    }

    [Fact]
    public async Task PreCheck_AProductUnitWithTwoOpenPrices_RefusesTheMigrationAndChangesNothing()
    {
        await using var database = await PricedAtPreviousAsync($"""
            INSERT INTO "SellingPrices" ("Id", "ProductUnitId", "Price", "EffectiveFrom", "CreatedByUserId", "CreatedAt") VALUES ('{G(5099)}', '{Pen}', 11, now(), '{User}', now())
            """);
        var before = await RowCountsAsync(database, CountedBefore);

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => MigrateExactlyAsync(database, This));

        var pg = Assert.IsType<PostgresException>(ex is PostgresException ? ex : ex.InnerException);
        Assert.Equal("P0001", pg.SqlState);
        Assert.Contains("more than one open selling price", pg.MessageText);
        Assert.Contains(Pen, pg.MessageText);
        Assert.DoesNotContain(This, await AppliedAsync(database));
        Assert.Equal(before, await RowCountsAsync(database, CountedBefore));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'SellingPrices' AND column_name = 'PriceLevel'"""));
    }

    [Fact]
    public async Task PreCheck_ANegativePrice_RefusesTheMigration()
    {
        await using var database = await PricedAtPreviousAsync($"""UPDATE "SellingPrices" SET "Price" = -1 WHERE "Id" = '{G(5001)}'""");

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => MigrateExactlyAsync(database, This));

        var pg = Assert.IsType<PostgresException>(ex is PostgresException ? ex : ex.InnerException);
        Assert.Equal("P0001", pg.SqlState);
        Assert.Contains("negative price", pg.MessageText);
        Assert.DoesNotContain(This, await AppliedAsync(database));
    }

    [Fact]
    public async Task PreCheck_ManyClosedRowsAndOneOpenRowPerUnit_PassesAndKeepsTheHistory()
    {
        await using var database = await PricedAtPreviousAsync($"""
            INSERT INTO "SellingPrices" ("Id", "ProductUnitId", "Price", "EffectiveFrom", "EffectiveTo", "CreatedByUserId", "CreatedAt") VALUES
              ('{G(5090)}', '{Pen}', 6, now() - interval '90 days', now() - interval '60 days', '{User}', now()),
              ('{G(5091)}', '{Pen}', 7, now() - interval '60 days', now() - interval '30 days', '{User}', now())
            """);

        await MigrateToAsync(database, This);

        Assert.Equal(6L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "SellingPrices" WHERE "PriceLevel" = 'Retail' AND "BranchId" IS NULL"""));
        Assert.Equal(3L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "SellingPrices" WHERE "EffectiveTo" IS NULL"""));
    }

    [Fact]
    public async Task ValidationSql_OnTheMigratedDatabase_ReturnsZeroRowsForEveryStatement()
    {
        await using var database = await PricedAtPreviousAsync();
        await MigrateToAsync(database, This);
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();

        // Commented lines are skipped: that includes the two-step AC-20 capture block, which is run by hand around a release (Up_... proves the same equality).
        var statements = string.Join("\n", ValidationSql().Split('\n').Where(l => !l.TrimStart().StartsWith("--")))
            .Split(';').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        Assert.True(statements.Count >= 10, $"only {statements.Count} validation statements parsed");
        foreach (var sql in statements)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = 0;
            while (await reader.ReadAsync()) rows++;
            Assert.True(rows == 0, $"validation returned {rows} row(s): {sql}");
        }
    }

    [Fact]
    public async Task ValidationSql_CatchesABrokenMigration_AMissingLabelAndANonRetailExistingPrice()
    {
        await using var database = await PricedAtPreviousAsync();
        await MigrateToAsync(database, This);
        await ExecuteAsync(database, $"""
            DELETE FROM "PriceLevels" WHERE "CompanyId" = '{DefaultCompany}' AND "Code" = 'Special';
            UPDATE "SellingPrices" SET "PriceLevel" = 'Wholesale' WHERE "Id" = '{G(5003)}';
            """);
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();

        var failing = 0;
        foreach (var sql in string.Join("\n", ValidationSql().Split('\n').Where(l => !l.TrimStart().StartsWith("--"))).Split(';').Select(x => x.Trim()).Where(x => x.Length > 0))
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            if (await reader.ReadAsync()) failing++;
        }

        Assert.True(failing >= 2, $"expected at least the label and the non-Retail checks to return rows, {failing} did");
    }

    [Fact]
    public async Task Down_RestoresThePreviousSchemaExactly()
    {
        await using var reference = await CreatedAtAsync(Previous);
        var expected = await SchemaSignatureAsync(reference);
        await using var database = await CreatedAtAsync(This);

        await MigrateToAsync(database, Previous);

        Assert.Equal(expected, await SchemaSignatureAsync(database));
        Assert.DoesNotContain(This, await AppliedAsync(database));
    }

    [Fact]
    public async Task Down_DropsBranchAndNonRetailPrices_SoOneOpenCompanyRetailRowPerUnitRemains()
    {
        await using var database = await PricedAtPreviousAsync();
        await MigrateToAsync(database, This);
        await ExecuteAsync(database, $"""
            INSERT INTO "SellingPrices" ("Id", "ProductUnitId", "Price", "EffectiveFrom", "CreatedByUserId", "CreatedAt", "PriceLevel", "BranchId") VALUES
              ('{G(5201)}', '{Pen}', 9, now(), '{User}', now(), 'Wholesale', NULL),
              ('{G(5202)}', '{Pen}', 12, now(), '{User}', now(), 'Retail', '{DefaultBranch}');
            """);
        var pricesBefore = await OpenPricesAsync(database, """AND "PriceLevel" = 'Retail' AND "BranchId" IS NULL""");

        await MigrateToAsync(database, Previous);

        Assert.Equal(pricesBefore, await OpenPricesAsync(database));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM (SELECT "ProductUnitId" FROM "SellingPrices" WHERE "EffectiveTo" IS NULL GROUP BY 1 HAVING COUNT(*) > 1) x"""));
        Assert.Equal(4L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "SellingPrices" """));
    }
}
