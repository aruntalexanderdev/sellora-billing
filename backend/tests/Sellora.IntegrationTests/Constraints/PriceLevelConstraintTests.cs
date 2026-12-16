using System.Net.Http.Json;
using Npgsql;
using Sellora.Api.Contracts;
using Sellora.IntegrationTests.Api;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.Api.BranchApiWorld;

namespace Sellora.IntegrationTests.Constraints;

/// <summary>
/// R3b database backstops, written as raw SQL on rows the API created: the two partial unique "one open price" indexes (company and branch), the level and
/// price checks, the walk-in Retail check, the invoice-line level/scope pairing and scope-implies-List checks, and ProductBranchSettings (unique, non-negative).
/// Every case runs in a transaction that is always rolled back, so the shared world is never changed.
/// </summary>
[Collection(PostgresCollection.Name)]
public class PriceLevelConstraintTests(PostgresFixture postgres)
{
    private const string AnyLine = """WHERE "Id" = (SELECT "Id" FROM "SalesInvoiceLines" WHERE "PriceSource" = 'List' AND "PriceScope" IS NOT NULL LIMIT 1)""";
    private const string AnyInvoice = """WHERE "Id" = (SELECT "Id" FROM "SalesInvoices" LIMIT 1)""";

    private static string OpenCompanyRetail(BranchApiWorld w) =>
        $"""WHERE "ProductUnitId" = '{w.ProductUnitId}' AND "EffectiveTo" IS NULL AND "BranchId" IS NULL AND "PriceLevel" = 'Retail'""";

    /// <summary>Copies the first row matching <paramref name="where"/> (a temp table, so every column is carried over) under a new Id with <paramref name="set"/> applied.</summary>
    private static string Clone(string table, string where, string set = "") =>
        $"""
        CREATE TEMP TABLE _clone AS SELECT * FROM "{table}" {where} LIMIT 1;
        UPDATE _clone SET "Id" = gen_random_uuid(){(set.Length == 0 ? "" : ", " + set)};
        INSERT INTO "{table}" SELECT * FROM _clone;
        DROP TABLE _clone;
        """;

    private static string PriceClone(BranchApiWorld w, string set) => Clone("SellingPrices", OpenCompanyRetail(w), set);

    private async Task<BranchApiWorld> WorldWithASaleAsync()
    {
        var w = await GetAsync(postgres);
        Check(await w.SaleAsync(null), "a sale for the line checks");
        return w;
    }

    /// <summary>Runs <paramref name="statements"/> in one transaction (always rolled back). When <paramref name="expected"/> is set the LAST statement must fail with it.</summary>
    private static async Task RunAsync(BranchApiWorld w, (string SqlState, string? Constraint)? expected, params string[] statements)
    {
        await using var connection = new NpgsqlConnection(w.Host.Database.ConnectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        try
        {
            for (var i = 0; i < statements.Length; i++)
            {
                await using var command = new NpgsqlCommand(statements[i], connection, tx);
                if (expected is { } e && i == statements.Length - 1)
                {
                    var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
                    Assert.Equal((e.SqlState, e.Constraint), (ex.SqlState, e.Constraint is null ? null : ex.ConstraintName));
                }
                else
                {
                    await command.ExecuteNonQueryAsync();
                }
            }
        }
        finally { await tx.RollbackAsync(); }
    }

    private static Task ViolatesAsync(BranchApiWorld w, string constraint, params string[] statements) => RunAsync(w, (PostgresErrorCodes.CheckViolation, constraint), statements);
    private static Task UniqueAsync(BranchApiWorld w, string index, params string[] statements) => RunAsync(w, (PostgresErrorCodes.UniqueViolation, index), statements);

    // ---- SellingPrices: the partial unique open-price indexes -----------------------------------------------------------------

    [Fact]
    public async Task Insert_SecondOpenCompanyPriceForTheSameUnitAndLevel_RejectedByTheCompanyIndex()
    {
        var w = await GetAsync(postgres);

        await UniqueAsync(w, "UX_SellingPrices_Open_Company", PriceClone(w, "\"Price\" = 33"));
    }

    [Fact]
    public async Task Insert_SecondOpenBranchPriceForTheSameUnitLevelAndBranch_RejectedByTheBranchIndex()
    {
        var w = await GetAsync(postgres);
        var branchPrice = PriceClone(w, $"\"BranchId\" = '{w.MainId}'");

        await UniqueAsync(w, "UX_SellingPrices_Open_Branch", branchPrice, branchPrice);
    }

    [Fact]
    public async Task Insert_OpenPricesOfOtherLevelsBranchesOrClosedRows_Accepted()
    {
        var w = await GetAsync(postgres);
        var (other, _) = await w.NewBranchAsync();

        await RunAsync(w, null,
            PriceClone(w, "\"PriceLevel\" = 'Wholesale'"),                                          // another level, company scope
            PriceClone(w, "\"PriceLevel\" = 'Special'"),
            PriceClone(w, $"\"BranchId\" = '{w.MainId}'"),                                              // a branch price beside the company price of the same level
            PriceClone(w, $"\"BranchId\" = '{w.MainId}', \"PriceLevel\" = 'Wholesale'"),
            PriceClone(w, $"\"BranchId\" = '{other}'"),                                                 // the same level at another branch
            PriceClone(w, "\"EffectiveTo\" = now()"),                                                // closed history rows are unlimited
            PriceClone(w, "\"EffectiveTo\" = now()"),
            $"""SELECT 1 FROM "SellingPrices" WHERE "ProductUnitId" = '{w.ProductUnitId}' AND "EffectiveTo" IS NULL""");
    }

    [Theory]
    [InlineData("""SET "PriceLevel" = 'Bogus'""", "CK_SellingPrices_PriceLevel_Valid")]
    [InlineData("""SET "PriceLevel" = 'retail'""", "CK_SellingPrices_PriceLevel_Valid")]   // case matters
    [InlineData("""SET "Price" = -0.01""", "CK_SellingPrices_Price_NonNegative")]
    public async Task Update_SellingPriceViolatingACheck_RejectedByThatConstraint(string set, string constraint)
    {
        var w = await GetAsync(postgres);

        await ViolatesAsync(w, constraint, $"""UPDATE "SellingPrices" {set} {OpenCompanyRetail(w)}""");
    }

    [Fact]
    public async Task Insert_BranchPriceForAnUnknownBranch_RejectedByTheForeignKey()
    {
        var w = await GetAsync(postgres);

        await RunAsync(w, (PostgresErrorCodes.ForeignKeyViolation, null), PriceClone(w, $"\"BranchId\" = '{Guid.NewGuid()}'"));
    }

    [Fact]
    public async Task Update_ZeroPrice_Accepted()
    {
        var w = await GetAsync(postgres);

        await RunAsync(w, null, $"""UPDATE "SellingPrices" SET "Price" = 0 {OpenCompanyRetail(w)}""");
    }

    // ---- PriceLevels ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Insert_PriceLevelWithAnUnknownCode_RejectedByThatConstraint()
    {
        var w = await GetAsync(postgres);

        await ViolatesAsync(w, "CK_PriceLevels_Code_Valid", $"""INSERT INTO "PriceLevels" ("CompanyId", "Code", "Name", "SortOrder") VALUES ('{w.CompanyId}', 'Bogus', 'x', 9)""");
    }

    [Fact]
    public async Task Insert_SecondLabelForTheSameCompanyAndCode_RejectedByThePrimaryKey()
    {
        var w = await GetAsync(postgres);

        await UniqueAsync(w, "PK_PriceLevels", $"""INSERT INTO "PriceLevels" ("CompanyId", "Code", "Name", "SortOrder") VALUES ('{w.CompanyId}', 'Retail', 'Again', 9)""");
    }

    [Fact]
    public async Task Seed_EveryCompanyHasTheThreeLevelLabels()
    {
        var w = await GetAsync(postgres);

        Assert.Equal(3L, await CompanyMigrationsScalarAsync(w, $"""SELECT COUNT(*) FROM "PriceLevels" WHERE "CompanyId" = '{w.CompanyId}' AND "Code" IN ('Retail','Wholesale','Special')"""));
    }

    private static Task<long> CompanyMigrationsScalarAsync(BranchApiWorld w, string sql) => TestData.CompanyMigrations.ScalarAsync<long>(w.Host.Database, sql);

    // ---- Customers: level check and the walk-in Retail check ------------------------------------------------------------------

    private static async Task<(Guid Trade, Guid WalkIn)> CustomersAsync(BranchApiWorld w)
    {
        var created = await w.Admin.PostAsJsonAsync("/api/v1/customers", new UpsertCustomerRequest("Level Trade " + Guid.NewGuid().ToString("N")[..6], null, null), ApiHost.Json);
        Check(created, "create a customer");
        var walkIn = await TestData.CompanyMigrations.QueryAsync(w.Host.Database, """SELECT "Id" FROM "Customers" WHERE "IsWalkIn" LIMIT 1""", r => r.GetGuid(0));
        Assert.Single(walkIn);
        return ((await JsonAsync(created)).GetProperty("id").GetGuid(), walkIn[0]);
    }

    [Fact]
    public async Task Update_CustomerWithAnUnknownLevel_RejectedByThatConstraint()
    {
        var w = await GetAsync(postgres);
        var (trade, _) = await CustomersAsync(w);

        await ViolatesAsync(w, "CK_Customers_DefaultPriceLevel_Valid", $"""UPDATE "Customers" SET "DefaultPriceLevel" = 'Bogus' WHERE "Id" = '{trade}'""");
    }

    [Theory]
    [InlineData("Wholesale")]
    [InlineData("Special")]
    public async Task Update_WalkInCustomerToANonRetailLevel_RejectedByTheWalkInCheck(string level)
    {
        var w = await GetAsync(postgres);
        var (_, walkIn) = await CustomersAsync(w);

        await ViolatesAsync(w, "CK_Customers_WalkIn_Retail", $"""UPDATE "Customers" SET "DefaultPriceLevel" = '{level}' WHERE "Id" = '{walkIn}'""");
    }

    [Fact]
    public async Task Update_TradeCustomerToAnyLevel_AndWalkInToRetail_Accepted()
    {
        var w = await GetAsync(postgres);
        var (trade, walkIn) = await CustomersAsync(w);

        await RunAsync(w, null,
            $"""UPDATE "Customers" SET "DefaultPriceLevel" = 'Wholesale' WHERE "Id" = '{trade}'""",
            $"""UPDATE "Customers" SET "DefaultPriceLevel" = 'Special' WHERE "Id" = '{trade}'""",
            $"""UPDATE "Customers" SET "DefaultPriceLevel" = 'Retail' WHERE "Id" = '{walkIn}'""");
    }

    // ---- SalesInvoices / SalesInvoiceLines -----------------------------------------------------------------------------------

    [Fact]
    public async Task Update_InvoiceWithAnUnknownLevel_RejectedByThatConstraint()
    {
        var w = await WorldWithASaleAsync();

        await ViolatesAsync(w, "CK_SalesInvoices_PriceLevel_Valid", $"""UPDATE "SalesInvoices" SET "PriceLevel" = 'Bogus' {AnyInvoice}""");
    }

    [Fact]
    public async Task Update_InvoiceLevelNullOrAnyValidLevel_Accepted()
    {
        var w = await WorldWithASaleAsync();

        await RunAsync(w, null,
            $"""UPDATE "SalesInvoices" SET "PriceLevel" = NULL {AnyInvoice}""",           // a pre-R3b invoice
            $"""UPDATE "SalesInvoices" SET "PriceLevel" = 'Wholesale' {AnyInvoice}""");
    }

    [Theory]
    [InlineData("""SET "PriceLevel" = 'Bogus', "PriceScope" = 'Company'""", "CK_SalesInvoiceLines_PriceLevel_Valid")]
    [InlineData("""SET "PriceLevel" = 'Retail', "PriceScope" = 'Region'""", "CK_SalesInvoiceLines_PriceScope_Valid")]
    [InlineData("""SET "PriceLevel" = 'Retail', "PriceScope" = 'company'""", "CK_SalesInvoiceLines_PriceScope_Valid")]          // case matters
    [InlineData("""SET "PriceLevel" = NULL, "PriceScope" = 'Company'""", "CK_SalesInvoiceLines_PriceLevel_PairsScope")]          // scope without level
    [InlineData("""SET "PriceLevel" = 'Retail', "PriceScope" = NULL""", "CK_SalesInvoiceLines_PriceLevel_PairsScope")]           // level without scope
    [InlineData("""SET "PriceLevel" = 'Retail', "PriceScope" = 'Branch', "PriceSource" = 'Manual'""", "CK_SalesInvoiceLines_PriceScope_IsList")]
    [InlineData("""SET "PriceLevel" = 'Retail', "PriceScope" = 'Branch', "PriceSource" = 'Mrp'""", "CK_SalesInvoiceLines_PriceScope_IsList")]
    public async Task Update_SalesLineViolatingAPriceLevelCheck_RejectedByThatConstraint(string set, string constraint)
    {
        var w = await WorldWithASaleAsync();

        await ViolatesAsync(w, constraint, $"""UPDATE "SalesInvoiceLines" {set} {AnyLine}""");
    }

    [Fact]
    public async Task Update_SalesLineValidLevelScopeShapes_Accepted()
    {
        var w = await WorldWithASaleAsync();

        await RunAsync(w, null,
            $"""UPDATE "SalesInvoiceLines" SET "PriceLevel" = 'Wholesale', "PriceScope" = 'Branch' {AnyLine}""",
            $"""UPDATE "SalesInvoiceLines" SET "PriceLevel" = 'Retail', "PriceScope" = 'Company' {AnyLine}""",
            $"""UPDATE "SalesInvoiceLines" SET "PriceLevel" = NULL, "PriceScope" = NULL {AnyLine}""",                            // a pre-R3b line
            $"""UPDATE "SalesInvoiceLines" SET "PriceLevel" = NULL, "PriceScope" = NULL, "PriceSource" = 'Manual' {AnyLine}""");  // manual and MRP lines carry neither
    }

    // ---- ProductBranchSettings ------------------------------------------------------------------------------------------------

    private static string Setting(BranchApiWorld w, Guid branch, string reorder) =>
        $"""INSERT INTO "ProductBranchSettings" ("Id", "CompanyId", "ProductId", "BranchId", "ReorderLevel", "UpdatedAt", "UpdatedByUserId") VALUES (gen_random_uuid(), '{w.CompanyId}', '{w.ProductId}', '{branch}', {reorder}, now(), '{w.AdminId}')""";

    [Fact]
    public async Task Insert_SecondSettingForTheSameProductAndBranch_RejectedByTheUniqueIndex()
    {
        var w = await GetAsync(postgres);

        await UniqueAsync(w, "UX_ProductBranchSettings_Company_Product_Branch", Setting(w, w.MainId, "5"), Setting(w, w.MainId, "6"));
    }

    [Fact]
    public async Task Insert_NegativeReorderLevel_RejectedByThatConstraint()
    {
        var w = await GetAsync(postgres);

        await ViolatesAsync(w, "CK_ProductBranchSettings_ReorderLevel_NonNegative", Setting(w, w.MainId, "-0.001"));
    }

    [Fact]
    public async Task Insert_SettingForAnUnknownBranch_RejectedByTheCompanyBranchForeignKey()
    {
        var w = await GetAsync(postgres);

        await RunAsync(w, (PostgresErrorCodes.ForeignKeyViolation, "FK_ProductBranchSettings_Branches_CompanyId_BranchId"), Setting(w, Guid.NewGuid(), "5"));
    }

    [Fact]
    public async Task Insert_ZeroNullAndPositiveReorderLevelsAtDifferentBranches_Accepted()
    {
        var w = await GetAsync(postgres);
        var (b2, _) = await w.NewBranchAsync();
        var (b3, _) = await w.NewBranchAsync();

        await RunAsync(w, null, Setting(w, w.MainId, "0"), Setting(w, b2, "NULL"), Setting(w, b3, "12.345"));
    }
}
