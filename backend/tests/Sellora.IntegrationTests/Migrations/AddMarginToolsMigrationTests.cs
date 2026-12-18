using Npgsql;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Migrations;

/// <summary>
/// R3c <c>AddMarginTools</c>: additive. Existing rows are kept (selling prices, purchases, purchase lines, batches), every company gets exactly the four charge types (Other the only system type),
/// nothing is backfilled (E11: old purchases keep their single BillCharges number and get no charge rows; batch costs are untouched), the three new SellingPrices columns are NULL,
/// every other new table is empty, the validation SQL file returns zero rows (its commented two-step capture block is skipped), the constraints and the NULLS NOT DISTINCT index exist,
/// and Down restores the previous schema.
/// </summary>
[Collection(PostgresCollection.Name)]
public class AddMarginToolsMigrationTests(PostgresFixture postgres)
{
    private const string Previous = "20261216094740_AddPriceLevels";
    private const string This = "20261217042119_AddMarginTools";

    private static readonly string[] CountedBefore = ["SellingPrices", "PurchaseOrders", "PurchaseOrderLines", "PurchaseBatches"];
    private static readonly string[] NewTables =
        ["PurchaseCharges", "PurchaseChargeAllocations", "PurchaseCostAdjustments", "PurchaseCostAdjustmentLines", "CostVariances", "MarkupRules", "PriceChangeBatches", "PriceChangeBatchLines"];

    private static string G(int n) => "00000000-0000-0000-0000-" + n.ToString("x12");
    private static readonly string User = G(12), Pen = G(30);

    /// <summary>Two companies carried to <see cref="Previous"/> like a release, with a purchase history (the legacy fixture) and prices (one closed, one open).</summary>
    private async Task<TestDatabase> AtPreviousAsync()
    {
        var database = await CreateWithSecondCompanyAtAsync(postgres, Previous);
        await DefaultRawInsertsToDefaultCompanyAsync(database);
        await ExecuteAsync(database, $"""
            INSERT INTO "SellingPrices" ("Id", "ProductUnitId", "Price", "EffectiveFrom", "EffectiveTo", "CreatedByUserId", "CreatedAt") VALUES
              ('{G(5001)}', '{Pen}', 8, now() - interval '30 days', now() - interval '10 days', '{User}', now()),
              ('{G(5002)}', '{Pen}', 10, now() - interval '10 days', NULL, '{User}', now());
            """);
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

    /// <summary>The executable statements of the validation file: comment lines (including the commented capture block) are dropped before splitting on ';'.</summary>
    private static List<string> ValidationStatements() =>
        string.Join("\n", ValidationSql().Split('\n').Where(l => !l.TrimStart().StartsWith("--"))).Split(';').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();

    private static async Task<List<(string Sql, int Rows)>> RunValidationAsync(TestDatabase database)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        var results = new List<(string, int)>();
        foreach (var sql in ValidationStatements())
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = 0;
            while (await reader.ReadAsync()) rows++;
            results.Add((sql, rows));
        }
        return results;
    }

    private static Task<List<string>> BatchCostSumsAsync(TestDatabase d) =>
        QueryAsync(d, """SELECT "CompanyId"::text || ':' || SUM("UnitCost")::text || ':' || COUNT(*) FROM "PurchaseBatches" GROUP BY "CompanyId" ORDER BY 1""", r => r.GetString(0));

    [Fact]
    public async Task Up_KeepsEveryRow_LeavesBatchCostsAlone_AndTheThreeNewPriceColumnsAreNull()
    {
        await using var database = await AtPreviousAsync();
        var rowsBefore = await RowCountsAsync(database, CountedBefore);
        var costsBefore = await BatchCostSumsAsync(database);
        Assert.True(rowsBefore.Count == 4 && costsBefore.Count >= 1);
        Assert.True(await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "PurchaseOrders" """) >= 2, "the fixture must hold purchases");

        await MigrateToAsync(database, This);

        Assert.Equal(rowsBefore, await RowCountsAsync(database, CountedBefore));
        Assert.Equal(costsBefore, await BatchCostSumsAsync(database));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "SellingPrices" WHERE "ChangeSource" IS NOT NULL OR "PriceChangeBatchId" IS NOT NULL OR "ClosedByUserId" IS NOT NULL"""));
        Assert.Contains(This, await AppliedAsync(database));
    }

    [Fact]
    public async Task Up_SeedsExactlyTheFourChargeTypesPerCompany_AndOnlyOtherIsSystem()
    {
        await using var database = await AtPreviousAsync();
        var companies = await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "Companies" """);
        Assert.True(companies >= 2, "the fixture must hold two companies");

        await MigrateToAsync(database, This);

        Assert.Equal(companies * 4, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "PurchaseChargeTypes" """));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM (SELECT c."Id" FROM "Companies" c LEFT JOIN "PurchaseChargeTypes" t ON t."CompanyId" = c."Id" GROUP BY c."Id" HAVING COUNT(t."Id") <> 4) x"""));
        Assert.Equal(["Freight:1:false", "LoadingUnloading:2:false", "Packing:3:false", "Other:4:true"], await QueryAsync(database,
            $"""SELECT "Code" || ':' || "SortOrder" || ':' || "IsSystem" FROM "PurchaseChargeTypes" WHERE "CompanyId" = '{DefaultCompany}' ORDER BY "SortOrder" """, r => r.GetString(0)));
        Assert.Equal(companies, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "PurchaseChargeTypes" WHERE "Code" = 'Other' AND "IsSystem" AND "IsActive" """));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "PurchaseChargeTypes" WHERE NOT "IsActive" """));
    }

    [Fact]
    public async Task Up_BackfillsNothing_OldPurchasesGetNoChargeRows_AndEveryOtherNewTableIsEmpty()
    {
        await using var database = await AtPreviousAsync();
        // The legacy fixture's purchases may carry a single BillCharges number; it must stay exactly as it was (E11, AC-35).
        await ExecuteAsync(database, $"""UPDATE "PurchaseOrders" SET "BillCharges" = 12.5 WHERE "Id" = '{G(40)}'""");

        await MigrateToAsync(database, This);

        foreach (var table in NewTables) Assert.Equal(0L, await ScalarAsync<long>(database, $"""SELECT COUNT(*) FROM "{table}" """));
        Assert.Equal(12.5m, await ScalarAsync<decimal>(database, $"""SELECT "BillCharges" FROM "PurchaseOrders" WHERE "Id" = '{G(40)}'"""));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM "DocumentSequences" WHERE "Series" = 'LCA'"""));
    }

    [Fact]
    public async Task Up_CreatesTheNullsNotDistinctMarkupRuleIndex_AndTheOpenPriceIndexesAreUntouched()
    {
        await using var database = await AtPreviousAsync();
        await MigrateToAsync(database, This);

        var def = await ScalarAsync<string>(database, """SELECT indexdef FROM pg_indexes WHERE indexname = 'UX_MarkupRules_ActiveKey' """);
        Assert.Contains("NULLS NOT DISTINCT", def);
        Assert.Contains("IsActive", def); // active rows only
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(database, $"""
            INSERT INTO "SellingPrices" ("Id", "ProductUnitId", "Price", "EffectiveFrom", "CreatedByUserId", "CreatedAt", "PriceLevel", "BranchId")
            VALUES ('{G(5102)}', '{Pen}', 11, now(), '{User}', now(), 'Retail', NULL)
            """));
        Assert.Equal(("23505", "UX_SellingPrices_Open_Company"), (ex.SqlState, ex.ConstraintName));
    }

    [Fact]
    public async Task ValidationSql_OnTheMigratedDatabase_ReturnsZeroRowsForEveryStatement_SkippingTheCommentedCaptureBlock()
    {
        await using var database = await AtPreviousAsync();
        await MigrateToAsync(database, This);

        var statements = ValidationStatements();
        Assert.True(statements.Count >= 14, $"only {statements.Count} validation statements parsed");
        Assert.DoesNotContain(statements, s => s.Contains("r3c_batch_cost_capture"));
        var results = await RunValidationAsync(database);

        Assert.All(results, r => Assert.True(r.Rows == 0, $"validation returned {r.Rows} row(s): {r.Sql}"));
    }

    [Fact]
    public async Task ValidationSql_CatchesABrokenMigration_AMissingChargeTypeAndANonEmptyTableAndAChangedPriceColumn()
    {
        await using var database = await AtPreviousAsync();
        await MigrateToAsync(database, This);
        await ExecuteAsync(database, $"""
            DELETE FROM "PurchaseChargeTypes" WHERE "CompanyId" = '{DefaultCompany}' AND "Code" = 'Packing';
            UPDATE "SellingPrices" SET "ChangeSource" = 'Manual' WHERE "Id" = '{G(5002)}';
            """);

        var failing = (await RunValidationAsync(database)).Count(r => r.Rows > 0);

        Assert.True(failing >= 2, $"expected at least the charge-type count and the price-column check to return rows, {failing} did");
    }

    [Fact]
    public async Task ValidationSql_CatchesAnIndexThatTreatsNullsAsDistinct()
    {
        await using var database = await AtPreviousAsync();
        await MigrateToAsync(database, This);
        await ExecuteAsync(database, """
            DROP INDEX "UX_MarkupRules_ActiveKey";
            CREATE UNIQUE INDEX "UX_MarkupRules_ActiveKey" ON "MarkupRules" ("CompanyId", "CategoryId", "SubcategoryId", "PriceLevel") WHERE "IsActive";
            """);

        var failing = (await RunValidationAsync(database)).Where(r => r.Rows > 0).ToList();

        Assert.Contains(failing, r => r.Sql.Contains("NULLS NOT DISTINCT"));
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
    public async Task Down_KeepsPricesPurchasesAndBatchCosts_AndDropsTheNewObjects()
    {
        await using var database = await AtPreviousAsync();
        await MigrateToAsync(database, This);
        var rows = await RowCountsAsync(database, CountedBefore);
        var costs = await BatchCostSumsAsync(database);

        await MigrateToAsync(database, Previous);

        Assert.DoesNotContain(This, await AppliedAsync(database));
        Assert.Equal(rows, await RowCountsAsync(database, CountedBefore));
        Assert.Equal(costs, await BatchCostSumsAsync(database));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name IN ('PurchaseChargeTypes', 'PurchaseCharges', 'MarkupRules', 'PriceChangeBatches', 'CostVariances')"""));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'SellingPrices' AND column_name IN ('ChangeSource', 'PriceChangeBatchId', 'ClosedByUserId')"""));
    }
}
