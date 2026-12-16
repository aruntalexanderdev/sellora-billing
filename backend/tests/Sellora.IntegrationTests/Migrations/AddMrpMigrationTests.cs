using Npgsql;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Migrations;

/// <summary>
/// R3a <c>AddMrp</c>: additive columns only, nothing backfilled (E9), every existing row keeps NULL MRPs and a false flag; the validation SQL file returns zero rows on the migrated
/// database; Down restores the previous schema exactly.
/// </summary>
[Collection(PostgresCollection.Name)]
public class AddMrpMigrationTests(PostgresFixture postgres)
{
    private const string Previous = "20261215092350_FixPaymentGatewayEnabledCheck";
    private const string This = "20261216043324_AddMrp";

    private static readonly string[] Tables = ["ProductUnits", "PurchaseBatches", "PurchaseOrderLines", "SalesInvoiceLines", "SalesReturnLines", "BusinessSettings", "PrintSettings"];

    /// <summary>A legacy fixture database migrated like a release (<see cref="MigrateToAsync"/> prepares it for the AddTaxProfiles preflight).</summary>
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

    private static async Task<int> ColumnCountAsync(TestDatabase d) =>
        (int)await ScalarAsync<long>(d, """
            SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = current_schema() AND
              ((table_name, column_name) IN (('ProductUnits','Mrp'),('PurchaseBatches','Mrp'),('PurchaseBatches','MrpUnitFactor'),('PurchaseOrderLines','Mrp'),
               ('SalesInvoiceLines','Mrp'),('SalesInvoiceLines','MrpCheckUnitPrice'),('SalesInvoiceLines','AboveMrp'),('SalesInvoiceLines','AboveMrpReason'),
               ('SalesInvoiceLines','PriceSource'),('SalesReturnLines','Mrp'),('BusinessSettings','BlockSalesAboveMrp'),('PrintSettings','ShowMrp')))
            """);

    [Fact]
    public async Task Up_AddsTheColumns_KeepsEveryRow_AndBackfillsNothing()
    {
        await using var database = await CreatedAtAsync(Previous);
        var before = await RowCountsAsync(database, Tables);
        Assert.Equal(0, await ColumnCountAsync(database));

        await MigrateToAsync(database, This);

        Assert.Equal(12, await ColumnCountAsync(database));
        Assert.Equal(before, await RowCountsAsync(database, Tables));
        Assert.Equal(0L, await ScalarAsync<long>(database, """
            SELECT (SELECT COUNT(*) FROM "ProductUnits" WHERE "Mrp" IS NOT NULL) + (SELECT COUNT(*) FROM "PurchaseBatches" WHERE "Mrp" IS NOT NULL OR "MrpUnitFactor" IS NOT NULL)
                 + (SELECT COUNT(*) FROM "SalesInvoiceLines" WHERE "Mrp" IS NOT NULL OR "AboveMrp" OR "AboveMrpReason" IS NOT NULL OR "PriceSource" IS NOT NULL)
                 + (SELECT COUNT(*) FROM "BusinessSettings" WHERE "BlockSalesAboveMrp")
            """));
    }

    [Fact]
    public async Task ValidationSql_OnTheMigratedDatabase_ReturnsZeroRowsForEveryStatement()
    {
        await using var database = await CreatedAtAsync(This);
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();

        var statements = string.Join("\n", ValidationSql().Split('\n').Where(l => !l.TrimStart().StartsWith("--")))
            .Split(';').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        Assert.True(statements.Count >= 8, $"only {statements.Count} validation statements parsed");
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
    public async Task Down_RestoresThePreviousSchemaExactly()
    {
        await using var reference = await CreatedAtAsync(Previous);
        var expected = await SchemaSignatureAsync(reference);
        await using var database = await CreatedAtAsync(This);
        Assert.Equal(12, await ColumnCountAsync(database));

        await MigrateToAsync(database, Previous);

        Assert.Equal(0, await ColumnCountAsync(database));
        Assert.Equal(expected, await SchemaSignatureAsync(database));
    }
}
