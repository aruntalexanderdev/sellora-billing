using Npgsql;
using Sellora.IntegrationTests.Api;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.Api.BranchApiWorld;

namespace Sellora.IntegrationTests.Constraints;

/// <summary>
/// R3a database backstops, written as raw SQL on rows the API created so they do not depend on the services: the MRP checks on product units, batches,
/// purchase lines and sales lines. Since R3b a list-priced line carries a price level and scope, so a test that changes "PriceSource" clears them too
/// (CK_SalesInvoiceLines_PriceScope_IsList would fire first otherwise).
/// A rejected UPDATE changes nothing, and the accepted shapes run in a transaction that is always rolled back.
/// </summary>
[Collection(PostgresCollection.Name)]
public class MrpConstraintTests(PostgresFixture postgres)
{
    private const string AnyLine = """WHERE "Id" = (SELECT "Id" FROM "SalesInvoiceLines" LIMIT 1)""";
    private const string AnyBatch = """WHERE "Id" = (SELECT "Id" FROM "PurchaseBatches" LIMIT 1)""";
    private const string AnyUnit = """WHERE "Id" = (SELECT "Id" FROM "ProductUnits" LIMIT 1)""";
    private const string AnyPurchaseLine = """WHERE "Id" = (SELECT "Id" FROM "PurchaseOrderLines" LIMIT 1)""";

    private async Task<BranchApiWorld> WorldWithASaleAsync()
    {
        var w = await GetAsync(postgres);
        Check(await w.SaleAsync(null), "a sale for the line checks");
        return w;
    }

    private static async Task AssertViolatesAsync(BranchApiWorld w, string sql, string constraint)
    {
        await using var connection = new NpgsqlConnection(w.Host.Database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal((PostgresErrorCodes.CheckViolation, constraint), (ex.SqlState, ex.ConstraintName));
    }

    [Theory]
    [InlineData("""SET "AboveMrp" = true""", "CK_SalesInvoiceLines_AboveMrp_NeedsMrpAndReason")]                                  // flag without MRP and reason
    [InlineData("""SET "Mrp" = 10, "AboveMrp" = true""", "CK_SalesInvoiceLines_AboveMrp_NeedsMrpAndReason")]                      // flag without reason
    [InlineData("""SET "AboveMrpReason" = 'old stock'""", "CK_SalesInvoiceLines_AboveMrpReason_NeedsFlag")]                       // reason without flag
    [InlineData("""SET "PriceLevel" = NULL, "PriceScope" = NULL, "PriceSource" = 'Bogus'""", "CK_SalesInvoiceLines_PriceSource_Valid")]
    [InlineData("""SET "PriceLevel" = NULL, "PriceScope" = NULL, "PriceSource" = 'list'""", "CK_SalesInvoiceLines_PriceSource_Valid")]                                      // case matters
    [InlineData("""SET "Mrp" = 0""", "CK_SalesInvoiceLines_Mrp_Positive")]
    [InlineData("""SET "Mrp" = -1""", "CK_SalesInvoiceLines_Mrp_Positive")]
    [InlineData("""SET "MrpCheckUnitPrice" = 5""", "CK_SalesInvoiceLines_MrpCheckUnitPrice_HasMrp")]                              // checked price without MRP
    public async Task Update_SalesLineViolatingAnMrpCheck_RejectedByThatConstraint(string set, string constraint)
    {
        var w = await WorldWithASaleAsync();

        await AssertViolatesAsync(w, $"""UPDATE "SalesInvoiceLines" {set} {AnyLine}""", constraint);
    }

    [Theory]
    [InlineData("""UPDATE "PurchaseBatches" SET "Mrp" = 100""", "CK_PurchaseBatches_Mrp_BothOrNeither")]                          // MRP without its factor
    [InlineData("""UPDATE "PurchaseBatches" SET "MrpUnitFactor" = 10""", "CK_PurchaseBatches_Mrp_BothOrNeither")]                 // factor without its MRP
    [InlineData("""UPDATE "PurchaseBatches" SET "Mrp" = 0, "MrpUnitFactor" = 1""", "CK_PurchaseBatches_Mrp_Positive")]
    [InlineData("""UPDATE "PurchaseBatches" SET "Mrp" = 5, "MrpUnitFactor" = 0""", "CK_PurchaseBatches_MrpUnitFactor_Positive")]
    public async Task Update_BatchViolatingAnMrpCheck_RejectedByThatConstraint(string update, string constraint)
    {
        var w = await WorldWithASaleAsync();

        await AssertViolatesAsync(w, $"{update} {AnyBatch}", constraint);
    }

    [Theory]
    [InlineData("""UPDATE "ProductUnits" SET "Mrp" = 0""", AnyUnit, "CK_ProductUnits_Mrp_Positive")]
    [InlineData("""UPDATE "ProductUnits" SET "Mrp" = -5""", AnyUnit, "CK_ProductUnits_Mrp_Positive")]
    [InlineData("""UPDATE "PurchaseOrderLines" SET "Mrp" = 0""", AnyPurchaseLine, "CK_PurchaseOrderLines_Mrp_Positive")]
    public async Task Update_UnitOrPurchaseLineWithNonPositiveMrp_RejectedByThatConstraint(string update, string where, string constraint)
    {
        var w = await WorldWithASaleAsync();

        await AssertViolatesAsync(w, $"{update} {where}", constraint);
    }

    [Fact]
    public async Task Update_ValidMrpShapes_Accepted()
    {
        var w = await WorldWithASaleAsync();
        await using var connection = new NpgsqlConnection(w.Host.Database.ConnectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();

        foreach (var sql in new[]
        {
            $"""UPDATE "SalesInvoiceLines" SET "Mrp" = 10, "MrpCheckUnitPrice" = 23.6, "AboveMrp" = true, "AboveMrpReason" = 'old stock', "PriceLevel" = NULL, "PriceScope" = NULL, "PriceSource" = 'Manual' {AnyLine}""",
            $"""UPDATE "SalesInvoiceLines" SET "Mrp" = 10, "AboveMrp" = false, "AboveMrpReason" = NULL, "PriceLevel" = NULL, "PriceScope" = NULL, "PriceSource" = 'Mrp' {AnyLine}""",
            $"""UPDATE "PurchaseBatches" SET "Mrp" = 500, "MrpUnitFactor" = 10 {AnyBatch}""",
            $"""UPDATE "PurchaseBatches" SET "Mrp" = NULL, "MrpUnitFactor" = NULL {AnyBatch}""",
            $"""UPDATE "ProductUnits" SET "Mrp" = 120.5 {AnyUnit}""",
            $"""UPDATE "PurchaseOrderLines" SET "Mrp" = 120 {AnyPurchaseLine}""",
        })
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }
        await tx.RollbackAsync();
    }
}
