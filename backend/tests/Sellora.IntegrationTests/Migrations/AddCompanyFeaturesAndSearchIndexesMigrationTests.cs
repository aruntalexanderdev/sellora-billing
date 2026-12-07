using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Sellora.DbMigrator;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Migrations;

/// <summary>
/// Global search (GS-D14, GS-D16, GS-D18, spike S1): <c>AddCompanyFeatures</c> and <c>EnablePgTrgmExtension</c> apply on a clean database; the 13 GIN trigram
/// indexes are DbMigrator "transaction: none" scripts (fallback path, because CREATE INDEX CONCURRENTLY cannot live in an idempotent EF script) and are proven
/// here through the real runner plus the validation script.
/// </summary>
[Collection(PostgresCollection.Name)]
public class AddCompanyFeaturesAndSearchIndexesMigrationTests(PostgresFixture postgres)
{
    private const string BeforeFeatures = "20261204050610_AddPrintSnapshotsP3";
    private static readonly string[] ExpectedDateIndexes =
    [
        "IX_SalesInvoices_CompanyId_InvoiceDate_Search", "IX_SalesReturns_CompanyId_ReturnDate_Search", "IX_PurchaseOrders_CompanyId_PurchaseDate_Search",
        "IX_PurchaseReturns_CompanyId_ReturnDate_Search", "IX_StockTransfers_CompanyId_CreatedAt_Search", "IX_Shipments_CompanyId_CreatedAt_Search",
        "IX_Consignments_CompanyId_CreatedAt_Search",
    ];

    private const string AddCompanyFeatures = "20261207042136_AddCompanyFeatures";
    private const string EnablePgTrgm = "20261207042157_EnablePgTrgmExtension";

    private static readonly string[] ExpectedIndexes =
    [
        "IX_Customers_Name_Trgm", "IX_Suppliers_Name_Trgm", "IX_Products_Name_Trgm", "IX_Products_Sku_Trgm",
        "IX_SalesInvoices_InvoiceNo_Trgm", "IX_SalesReturns_ReturnNo_Trgm", "IX_PurchaseOrders_PurchaseNo_Trgm",
        "IX_PurchaseOrders_SupplierInvoiceNumber_Trgm", "IX_PurchaseReturns_ReturnNo_Trgm", "IX_StockTransfers_TransferNo_Trgm",
        "IX_Shipments_ShipmentNo_Trgm", "IX_Consignments_ConsignmentNo_Trgm", "IX_Expenses_ExpenseNo_Trgm",
        // GS-D31: categories (scripts 2026.12.07.021..022, own validation file).
        "IX_ProductCategories_Name_Trgm", "IX_ProductSubcategories_Name_Trgm",
    ];

    private static async Task<long> TableCountAsync(TestDatabase database) =>
        await ScalarAsync<long>(database, """SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'CompanyFeatures'""");

    private static async Task<long> ExtensionCountAsync(TestDatabase database) =>
        await ScalarAsync<long>(database, """SELECT COUNT(*) FROM pg_extension WHERE extname = 'pg_trgm'""");

    private static string RepoDbRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "backend", "db");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("backend/db not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public async Task Up_CleanDatabase_AppliesBothMigrations_CreatesCompanyFeatures_AndInstallsPgTrgm()
    {
        await using var database = await postgres.CreateDatabaseAsync(migrate: false);
        await using (var db = database.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }

        var applied = await AppliedAsync(database);
        Assert.Contains(AddCompanyFeatures, applied);
        Assert.Contains(EnablePgTrgm, applied);
        Assert.Equal(1L, await TableCountAsync(database));
        Assert.Equal(1L, await ExtensionCountAsync(database));
    }

    [Fact]
    public async Task CompanyFeatures_UniquePerCompanyAndCode_AndRejectsBlankCode()
    {
        await using var database = await postgres.CreateDatabaseAsync(migrate: true);
        var company = await ScalarAsync<Guid>(database, """SELECT "Id" FROM "Companies" ORDER BY "Id" LIMIT 1""");
        string Insert(Guid id, string code) =>
            $"""INSERT INTO "CompanyFeatures" ("Id","CompanyId","FeatureCode","IsEnabled","CreatedAt","UpdatedAt") VALUES ('{id}','{company}','{code}',true,now(),now())""";

        await ExecuteAsync(database, Insert(Guid.NewGuid(), "GlobalSearch"));
        await AssertRaisesAsync(() => ExecuteAsync(database, Insert(Guid.NewGuid(), "GlobalSearch")), "IX_CompanyFeatures_CompanyId_FeatureCode");
        await AssertRaisesAsync(() => ExecuteAsync(database, Insert(Guid.NewGuid(), "  ")), "CK_CompanyFeatures_FeatureCode_NotEmpty");
    }

    [Fact]
    public async Task CompanyFeatures_DefaultIsDisabled_WhenIsEnabledOmitted()
    {
        await using var database = await postgres.CreateDatabaseAsync(migrate: true);
        var company = await ScalarAsync<Guid>(database, """SELECT "Id" FROM "Companies" ORDER BY "Id" LIMIT 1""");
        await ExecuteAsync(database, $"""INSERT INTO "CompanyFeatures" ("Id","CompanyId","FeatureCode","CreatedAt","UpdatedAt") VALUES ('{Guid.NewGuid()}','{company}','GlobalSearch',now(),now())""");

        Assert.False(await ScalarAsync<bool>(database, """SELECT "IsEnabled" FROM "CompanyFeatures" """));
    }

    [Fact]
    public async Task Down_RemovesCompanyFeatures_AndKeepsPgTrgm()
    {
        await using var database = await postgres.CreateDatabaseAsync(migrate: true);
        Assert.Equal(1L, await TableCountAsync(database));

        await using (var db = database.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(BeforeFeatures);
        }

        Assert.Equal(0L, await TableCountAsync(database));
        Assert.Equal(1L, await ExtensionCountAsync(database)); // ops-owned: Down never removes the extension
        Assert.DoesNotContain(AddCompanyFeatures, await AppliedAsync(database));
        Assert.DoesNotContain(EnablePgTrgm, await AppliedAsync(database));

        await using (var db = database.CreateDbContext()) await db.Database.MigrateAsync(); // and forward again
        Assert.Equal(1L, await TableCountAsync(database));
    }

    /// <summary>
    /// Spike S1 (fallback proven): the real runner applies the 13 "transaction: none" scripts after the EF migrations, the indexes are valid GIN
    /// trigram indexes, the validation scripts pass, and a second run executes nothing.
    /// </summary>
    [Fact]
    public async Task ReleasePackage_CreatesThirteenValidTrigramIndexes_ValidationPasses_AndRerunIsIdempotent()
    {
        await using var database = await postgres.CreateDatabaseAsync(migrate: true);
        MigratorOptions Options() => new(database.ConnectionString, RepoDbRoot(),
            new RunInfo("test", null, null, "Deploy", "integration-test", null, null),
            ViolationMode.Block, TimeSpan.FromSeconds(30), EfBundlePath: null, PlanOnly: false);

        var first = new MigrationRunner(Options(), new StringWriter());
        Assert.Equal(ExitCode.Succeeded, await first.RunAsync(CancellationToken.None));
        Assert.Equal(13, first.Outcomes.Count(o => o.Name.Contains("__search-trgm-") && o.Status == "Succeeded"));
        Assert.Contains(first.Outcomes, o => o.Name == "V__search-trigram-indexes.sql" && o.Status == "Passed");
        Assert.Equal(7, first.Outcomes.Count(o => o.Name.Contains("__search-company-date-") && o.Status == "Succeeded"));
        Assert.Contains(first.Outcomes, o => o.Name == "V__search-company-date-indexes.sql" && o.Status == "Passed");
        Assert.Contains(first.Outcomes, o => o.Name == "V__company-features.sql" && o.Status == "Passed");
        Assert.Equal(2, first.Outcomes.Count(o => o.Name.Contains("__search-category-trgm-") && o.Status == "Succeeded"));
        Assert.Contains(first.Outcomes, o => o.Name == "V__search-category-indexes.sql" && o.Status == "Passed");

        var indexes = await QueryAsync(database,
            """
            SELECT c.relname, i.indisvalid, am.amname, pg_get_indexdef(i.indexrelid)
            FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid JOIN pg_am am ON am.oid = c.relam
            WHERE c.relname LIKE 'IX\_%\_Trgm' ORDER BY c.relname
            """,
            r => (Name: r.GetString(0), Valid: r.GetBoolean(1), Method: r.GetString(2), Def: r.GetString(3)));
        Assert.Equal(ExpectedIndexes.Order(StringComparer.Ordinal), indexes.Select(i => i.Name).Order(StringComparer.Ordinal));
        Assert.All(indexes, i =>
        {
            Assert.True(i.Valid);
            Assert.Equal("gin", i.Method);
            Assert.Contains("gin_trgm_ops", i.Def);
        });

        var dateIndexes = await QueryAsync(database,
            """
            SELECT c.relname, i.indisvalid, am.amname, pg_get_indexdef(i.indexrelid)
            FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid JOIN pg_am am ON am.oid = c.relam
            WHERE c.relname LIKE 'IX\_%\_CompanyId\_%\_Search' ORDER BY c.relname
            """,
            r => (Name: r.GetString(0), Valid: r.GetBoolean(1), Method: r.GetString(2), Def: r.GetString(3)));
        Assert.Equal(ExpectedDateIndexes.Order(StringComparer.Ordinal), dateIndexes.Select(i => i.Name).Order(StringComparer.Ordinal));
        Assert.All(dateIndexes, i =>
        {
            Assert.True(i.Valid);
            Assert.Equal("btree", i.Method);
            Assert.Contains("DESC, \"Id\"", i.Def);
        });

        var second = new MigrationRunner(Options(), new StringWriter());
        Assert.Equal(ExitCode.Succeeded, await second.RunAsync(CancellationToken.None));
        Assert.All(second.Outcomes.Where(o => o.Kind is ScriptKind.Data or ScriptKind.Repeatable), o => Assert.Equal("Skipped", o.Status));
    }

    [Fact]
    public async Task DateIndexValidationScript_ReportsMissingIndexes()
    {
        await using var database = await postgres.CreateDatabaseAsync(migrate: true); // EF only: no company-date index exists yet
        var sql = File.ReadAllText(Path.Combine(RepoDbRoot(), "validation", "V__search-company-date-indexes.sql")).Trim().TrimEnd(';');

        var missing = await QueryAsync(database, sql, r => r.GetString(0));
        Assert.Equal(7, missing.Count(m => m.StartsWith("expected company-date search index missing")));
    }

    [Fact]
    public async Task ValidationScript_ReportsMissingAndInvalidTrigramIndexes()
    {
        await using var database = await postgres.CreateDatabaseAsync(migrate: true); // EF only: no trigram index exists yet
        var sql = File.ReadAllText(Path.Combine(RepoDbRoot(), "validation", "V__search-trigram-indexes.sql")).Trim().TrimEnd(';');

        var missing = await QueryAsync(database, sql, r => r.GetString(0));
        Assert.Equal(13, missing.Count(m => m.StartsWith("expected trigram index missing")));
        Assert.DoesNotContain(missing, m => m.StartsWith("extension"));
    }
}
