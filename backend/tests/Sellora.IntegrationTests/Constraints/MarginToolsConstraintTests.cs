using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Domain.Pricing;
using Sellora.Domain.Purchasing;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;

namespace Sellora.IntegrationTests.Constraints;

/// <summary>
/// R3c database backstops (AC-39) as raw SQL on rows the services created: charge basis and non-negative amount, one allocation per (charge, line), adjustment Kind and Reverses pairing and the
/// one-reversal-per-document index, Total = Capitalised + Variance, markup percent range, the NULLS NOT DISTINCT active-rule key (and that inactive rules do not count), the composite
/// subcategory key, charge-type codes, batch lines unique per unit, status/method checks and the SetNull of a price's run. Each case runs in a transaction that is always rolled back.
/// </summary>
[Collection(PostgresCollection.Name)]
public class MarginToolsConstraintTests(PostgresFixture postgres)
{
    private static readonly DateOnly Day = new(2026, 9, 1);

    private sealed class Perms(params string[] codes) : IEffectivePermissionService
    {
        private readonly EffectivePermissionSet set = new(false, codes.ToHashSet(StringComparer.Ordinal), new Dictionary<Guid, IReadOnlyDictionary<Guid, IReadOnlySet<string>>>().ToDictionary(x => x.Key, x => (IReadOnlySet<string>)new HashSet<string>()));
        public Task<EffectivePermissionSet> GetAsync(Guid membershipId, long accessVersion, CancellationToken ct = default) => Task.FromResult(set);
        public Task<EffectivePermissionSet> GetCurrentAsync(CancellationToken ct = default) => Task.FromResult(set);
    }

    /// <summary>Ids of the rows the cases copy or point at.</summary>
    private sealed record World(TestDatabase Database, PenScenario Pen, Guid PurchaseId, Guid ChargeAdj, Guid ReversedAdj, Guid Reversal, Guid CategoryId, Guid OtherCategoryId, Guid OtherSubcategoryId, Guid BatchRun, Guid RunUnitId);

    private async Task<World> WorldAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var db = database.CreateDbContext();
        var pen = await PenScenario.SeedAsync(db);
        var inr = await db.Currencies.SingleAsync(c => c.Code == "INR");
        var supplier = new Supplier { Id = Guid.NewGuid(), Name = "Annapoorna Traders", CurrencyId = inr.Id };
        db.Add(supplier);
        await db.SaveChangesAsync();
        await PurchaseChargeTypeSeeder.EnsureAsync(db, db.CompanyContext.RequireCompanyId(), default);
        var piece = await PenScenario.ActiveRowAsync(db, pen.PenId, pen.Pc);
        var freight = await db.PurchaseChargeTypes.Where(t => t.Code == "Freight").Select(t => t.Id).SingleAsync();
        var purchase = await new PurchaseService(db, new ExchangeRateService(db)).CreatePurchaseAsync(new CreatePurchaseInput(supplier.Id, Day, null, null, PaymentMethod.Cash, 0,
            [new PurchaseLineInput(pen.PenId, piece.Id, 100m, 10m, 0, 0)], Charges: [new PurchaseChargeInput(freight, 40m)]), pen.UserId);

        var service = new PurchaseCostAdjustmentService(db);
        var first = (await service.CreateAsync(purchase.Id, new CostAdjustmentInput(Day, "Late freight", [new CostAdjustmentChargeInput(freight, 50m)], null), pen.UserId))!;
        var second = (await service.CreateAsync(purchase.Id, new CostAdjustmentInput(Day, "Late loading", [new CostAdjustmentChargeInput(freight, 25m)], null), pen.UserId))!;
        var reversal = (await service.ReverseAsync(second.Id, "Wrong bill", pen.UserId))!;

        var category = new ProductCategory { Id = Guid.NewGuid(), Code = "GRO", Name = "Grocery", CreatedAt = DateTime.UtcNow };
        var other = new ProductCategory { Id = Guid.NewGuid(), Code = "STA", Name = "Stationery", CreatedAt = DateTime.UtcNow };
        var sub = new ProductSubcategory { Id = Guid.NewGuid(), CategoryId = other.Id, Code = "PEN", Name = "Pens", CreatedAt = DateTime.UtcNow };
        db.AddRange(category, other, sub);
        await db.SaveChangesAsync();
        await new MarkupRuleService(db, new Perms("Inventory.Price")).CreateAsync(new MarkupRuleInput(category.Id, null, null, 10m), pen.UserId);

        var run = new PriceChangeBatch { Id = Guid.NewGuid(), Method = PriceChangeMethod.OverCost, Percent = 10m, PriceLevel = PriceLevel.Retail, Reason = "Season", CreatedByUserId = pen.UserId, ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30) };
        db.PriceChangeBatches.Add(run);
        db.PriceChangeBatchLines.Add(new PriceChangeBatchLine { Id = Guid.NewGuid(), BatchId = run.Id, ProductId = pen.PenId, ProductUnitId = piece.Id, NewPrice = 12m });
        await db.SaveChangesAsync();
        return new World(database, pen, purchase.Id, first.Id, second.Id, reversal.Id, category.Id, other.Id, sub.Id, run.Id, piece.Id);
    }

    /// <summary>Copies the first row matching <paramref name="where"/> under a new Id with <paramref name="set"/> applied (a temp table carries every column over).</summary>
    private static string Clone(string table, string where, string set = "") =>
        $"""
        CREATE TEMP TABLE _clone AS SELECT * FROM "{table}" {where} LIMIT 1;
        UPDATE _clone SET "Id" = gen_random_uuid(){(set.Length == 0 ? "" : ", " + set)};
        INSERT INTO "{table}" SELECT * FROM _clone;
        DROP TABLE _clone;
        """;

    /// <summary>Runs <paramref name="statements"/> in one transaction that is always rolled back. When <paramref name="expected"/> is set the LAST statement must fail with it.</summary>
    private static async Task RunAsync(World w, (string SqlState, string? Constraint)? expected, params string[] statements)
    {
        await using var connection = new NpgsqlConnection(w.Database.ConnectionString);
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
                    Assert.Equal(e.SqlState, ex.SqlState);
                    if (e.Constraint is not null) Assert.Equal(e.Constraint, ex.ConstraintName);
                }
                else
                {
                    await command.ExecuteNonQueryAsync();
                }
            }
        }
        finally { await tx.RollbackAsync(); }
    }

    private static Task ViolatesAsync(World w, string constraint, params string[] statements) => RunAsync(w, (PostgresErrorCodes.CheckViolation, constraint), statements);
    private static Task UniqueAsync(World w, string index, params string[] statements) => RunAsync(w, (PostgresErrorCodes.UniqueViolation, index), statements);
    private static Task AcceptsAsync(World w, params string[] statements) => RunAsync(w, null, statements);

    // ---- charges and allocations ----------------------------------------------------------------------------------------

    [Fact]
    public async Task PurchaseCharges_TheBasisIsValueOrQuantity_NothingElse()
    {
        var world = await WorldAsync();
        await using var _ = world.Database;

        await ViolatesAsync(world, "CK_PurchaseCharges_AllocationBasis_Valid", """UPDATE "PurchaseCharges" SET "AllocationBasis" = 'Weight'""");
        await ViolatesAsync(world, "CK_PurchaseCharges_AllocationBasis_Valid", """UPDATE "PurchaseCharges" SET "AllocationBasis" = 'value'""");
        await AcceptsAsync(world, """UPDATE "PurchaseCharges" SET "AllocationBasis" = 'Quantity'""");
    }

    [Fact]
    public async Task PurchaseCharges_AChargeEnteredAtCreateCannotBeNegative_ButAReversalDocumentsChargeIs()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;

        await ViolatesAsync(w, "CK_PurchaseCharges_Amount_NonNegative", """UPDATE "PurchaseCharges" SET "Amount" = -0.0001 WHERE "CostAdjustmentId" IS NULL""");
        await AcceptsAsync(w, """UPDATE "PurchaseCharges" SET "Amount" = 0 WHERE "CostAdjustmentId" IS NULL""");
        Assert.True(await ScalarAsync<long>(w, $"""SELECT COUNT(*) FROM "PurchaseCharges" WHERE "CostAdjustmentId" = '{w.Reversal}' AND "Amount" < 0""") >= 1, "the reversal document carries a negative charge");
    }

    [Fact]
    public async Task PurchaseChargeAllocations_OneRowPerChargeAndLine()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;

        await UniqueAsync(w, "UX_PurchaseChargeAllocations_Charge_Line", Clone("PurchaseChargeAllocations", ""));
    }

    [Fact]
    public async Task PurchaseChargeAllocations_PointAtARealLine_AndGoWithTheirCharge()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;

        // An allocation row cannot point at a line that does not exist (Restrict FK), and a charge's allocations go with the charge (Cascade).
        await RunAsync(w, (PostgresErrorCodes.ForeignKeyViolation, null),
            Clone("PurchaseChargeAllocations", "", "\"PurchaseOrderLineId\" = gen_random_uuid()"));
        await AcceptsAsync(w,
            """DELETE FROM "PurchaseCharges" WHERE "CostAdjustmentId" IS NULL""",
            """SELECT 1 / CASE WHEN (SELECT COUNT(*) FROM "PurchaseChargeAllocations" a JOIN "PurchaseCharges" c ON c."Id" = a."PurchaseChargeId" WHERE c."CostAdjustmentId" IS NULL) = 0 THEN 1 ELSE 0 END""");
    }

    [Fact]
    public async Task PurchaseChargeTypes_TheCodeIsUniquePerCompany()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;

        await UniqueAsync(w, "UX_PurchaseChargeTypes_CompanyId_Code", Clone("PurchaseChargeTypes", """WHERE "Code" = 'Freight'"""));
        await AcceptsAsync(w, Clone("PurchaseChargeTypes", """WHERE "Code" = 'Freight'""", "\"Code\" = 'Insurance'"));
    }

    // ---- cost adjustments --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PurchaseCostAdjustments_AReversalNamesItsOriginal_AndOnlyAReversalDoes()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;

        await ViolatesAsync(w, "CK_PurchaseCostAdjustments_Kind_Reverses", $"""UPDATE "PurchaseCostAdjustments" SET "Kind" = 'Reversal' WHERE "Id" = '{w.ChargeAdj}'""");
        await ViolatesAsync(w, "CK_PurchaseCostAdjustments_Kind_Reverses", $"""UPDATE "PurchaseCostAdjustments" SET "ReversesAdjustmentId" = NULL WHERE "Id" = '{w.Reversal}'""");
        await ViolatesAsync(w, "CK_PurchaseCostAdjustments_Kind_Reverses", $"""UPDATE "PurchaseCostAdjustments" SET "ReversesAdjustmentId" = '{w.ReversedAdj}' WHERE "Id" = '{w.ChargeAdj}'""");
        await ViolatesAsync(w, "CK_PurchaseCostAdjustments_Kind_Valid", $"""UPDATE "PurchaseCostAdjustments" SET "Kind" = 'Correction' WHERE "Id" = '{w.ChargeAdj}'""");
    }

    [Fact]
    public async Task PurchaseCostAdjustments_ADocumentIsReversedAtMostOnce_AndTheNumberIsUniquePerCompany()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;

        await UniqueAsync(w, "UX_PurchaseCostAdjustments_ReversesAdjustmentId", Clone("PurchaseCostAdjustments", $"""WHERE "Id" = '{w.Reversal}'""", "\"AdjustmentNo\" = 'LCA-9999'"));
        await UniqueAsync(w, "UX_PurchaseCostAdjustments_CompanyId_AdjustmentNo", Clone("PurchaseCostAdjustments", $"""WHERE "Id" = '{w.ChargeAdj}'"""));
    }

    [Fact]
    public async Task PurchaseCostAdjustments_TotalIsCapitalisedPlusVariance_ForEveryDocument()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;

        await ViolatesAsync(w, "CK_PurchaseCostAdjustments_Total_Split", $"""UPDATE "PurchaseCostAdjustments" SET "TotalAmount" = "TotalAmount" + 0.0001 WHERE "Id" = '{w.ChargeAdj}'""");
        await ViolatesAsync(w, "CK_PurchaseCostAdjustments_Total_Split", $"""UPDATE "PurchaseCostAdjustments" SET "VarianceAmount" = "VarianceAmount" - 1 WHERE "Id" = '{w.Reversal}'""");
        await AcceptsAsync(w, $"""UPDATE "PurchaseCostAdjustments" SET "CapitalisedAmount" = "CapitalisedAmount" + 1, "VarianceAmount" = "VarianceAmount" - 1 WHERE "Id" = '{w.ChargeAdj}'""");
        Assert.Equal(0L, await ScalarAsync<long>(w, """SELECT COUNT(*) FROM "PurchaseCostAdjustments" WHERE "TotalAmount" <> "CapitalisedAmount" + "VarianceAmount" """));
    }

    [Fact]
    public async Task PurchaseCostAdjustmentLines_BaseQtyIsNeverNegative()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;

        await ViolatesAsync(w, "CK_PurchaseCostAdjustmentLines_BaseQty_NonNegative", Clone("PurchaseCostAdjustmentLines", "", "\"BaseQty\" = -0.001"));
    }

    [Fact]
    public async Task CostVariances_TheSourceTypeIsOneOfTheFiveKnown_AndItIsSignedSoNegativeAmountsAreAllowed()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;
        string Insert(string type, string amount) => $"""
            INSERT INTO "CostVariances" ("Id", "CompanyId", "BranchId", "ProductId", "PurchaseBatchId", "SourceType", "SourceId", "SourceNo", "BaseQty", "Amount", "OccurredAt", "UserId")
            SELECT gen_random_uuid(), b."CompanyId", po."BranchId", b."ProductId", b."Id", '{type}', gen_random_uuid(), 'X-1', 1, {amount}, now(), '{w.Pen.UserId}'
            FROM "PurchaseBatches" b JOIN "PurchaseOrderLines" l ON l."Id" = b."PurchaseOrderLineId" JOIN "PurchaseOrders" po ON po."Id" = l."PurchaseOrderId" LIMIT 1
            """;

        await AcceptsAsync(w, Insert("SalesReturn", "-20.5"), Insert("LandedCost", "20"), Insert("LandedCostReversal", "-20"), Insert("PurchaseReturn", "1"), Insert("SaleCancellation", "-20"));
        await ViolatesAsync(w, "CK_CostVariances_SourceType_Valid", Insert("Unknown", "-20"));
    }

    // ---- markup rules ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MarkupRules_PercentIsBetweenZeroAndAThousand_Inclusive()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;
        string Rule(string set) => Clone("MarkupRules", "", $"\"PriceLevel\" = 'Wholesale', {set}");

        await ViolatesAsync(w, "CK_MarkupRules_MarkupPercent_Range", Rule("\"MarkupPercent\" = -0.0001"));
        await ViolatesAsync(w, "CK_MarkupRules_MarkupPercent_Range", Rule("\"MarkupPercent\" = 1000.0001"));
        await AcceptsAsync(w, Rule("\"MarkupPercent\" = 0"));
        await AcceptsAsync(w, Rule("\"MarkupPercent\" = 1000"));
    }

    [Fact]
    public async Task MarkupRules_LevelBasisAndRoundingAreCheckedValues()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;

        await ViolatesAsync(w, "CK_MarkupRules_PriceLevel_Valid", Clone("MarkupRules", "", "\"PriceLevel\" = 'Platinum'"));
        await ViolatesAsync(w, "CK_MarkupRules_CostBasis_Valid", Clone("MarkupRules", "", "\"PriceLevel\" = 'Special', \"CostBasis\" = 'AverageCost'"));
        await ViolatesAsync(w, "CK_MarkupRules_RoundingMode_Valid", Clone("MarkupRules", "", "\"PriceLevel\" = 'Special', \"RoundingMode\" = 'Nearest10'"));
        await ViolatesAsync(w, "CK_MarkupRules_RoundingDirection_Valid", Clone("MarkupRules", "", "\"PriceLevel\" = 'Special', \"RoundingDirection\" = 'Down'"));
    }

    [Fact]
    public async Task MarkupRules_TheActiveKeyTreatsNullSubcategoryAndNullLevelAsEqual_ButInactiveRulesAndOtherKeysAreFree()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;

        await UniqueAsync(w, "UX_MarkupRules_ActiveKey", Clone("MarkupRules", ""));                                       // (company, category, NULL, NULL) twice
        await AcceptsAsync(w, Clone("MarkupRules", "", "\"IsActive\" = false"), Clone("MarkupRules", "", "\"IsActive\" = false")); // inactive rows never collide
        await AcceptsAsync(w, Clone("MarkupRules", "", "\"PriceLevel\" = 'Retail'"), Clone("MarkupRules", "", "\"PriceLevel\" = 'Wholesale'")); // another level is another key
        await UniqueAsync(w, "UX_MarkupRules_ActiveKey", Clone("MarkupRules", "", "\"PriceLevel\" = 'Retail'"), Clone("MarkupRules", "", "\"PriceLevel\" = 'Retail'"));
        // Reactivating an inactive duplicate hits the same key.
        await UniqueAsync(w, "UX_MarkupRules_ActiveKey", Clone("MarkupRules", "", "\"IsActive\" = false"), """UPDATE "MarkupRules" SET "IsActive" = true""");
    }

    [Fact]
    public async Task MarkupRules_TheSubcategoryMustBelongToTheRulesCategory_AndTheCategoryMustExist()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;

        // Grocery rule + a subcategory of Stationery: the composite (company, category, subcategory) key refuses it.
        await RunAsync(w, (PostgresErrorCodes.ForeignKeyViolation, null), Clone("MarkupRules", "", $"\"SubcategoryId\" = '{w.OtherSubcategoryId}'"));
        await AcceptsAsync(w, Clone("MarkupRules", "", $"\"CategoryId\" = '{w.OtherCategoryId}', \"SubcategoryId\" = '{w.OtherSubcategoryId}'"));
        await RunAsync(w, (PostgresErrorCodes.ForeignKeyViolation, null), Clone("MarkupRules", "", "\"CategoryId\" = gen_random_uuid()"));
    }

    // ---- price runs ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PriceChangeBatchLines_OneLinePerUnitInARun_AndStatusIsAKnownValue()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;

        await UniqueAsync(w, "UX_PriceChangeBatchLines_Batch_ProductUnit", Clone("PriceChangeBatchLines", ""));
        await ViolatesAsync(w, "CK_PriceChangeBatchLines_Status_Valid", """UPDATE "PriceChangeBatchLines" SET "Status" = 'Done'""");
        foreach (var status in new[] { "Pending", "Unchanged", "Skipped", "Applied", "Stale", "Failed" })
        {
            await AcceptsAsync(w, $"""UPDATE "PriceChangeBatchLines" SET "Status" = '{status}'""");
        }
        // The same unit in ANOTHER run is fine.
        await AcceptsAsync(w, Clone("PriceChangeBatches", $"""WHERE "Id" = '{w.BatchRun}'"""),
            Clone("PriceChangeBatchLines", "", $"\"BatchId\" = (SELECT \"Id\" FROM \"PriceChangeBatches\" WHERE \"Id\" <> '{w.BatchRun}' LIMIT 1)"));
    }

    [Fact]
    public async Task PriceChangeBatches_StatusMethodLevelAndCountsAreChecked()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;

        await ViolatesAsync(w, "CK_PriceChangeBatches_Status_Valid", """UPDATE "PriceChangeBatches" SET "Status" = 'Cancelled'""");
        await ViolatesAsync(w, "CK_PriceChangeBatches_Method_Valid", """UPDATE "PriceChangeBatches" SET "Method" = 'Random'""");
        await ViolatesAsync(w, "CK_PriceChangeBatches_PriceLevel_Valid", """UPDATE "PriceChangeBatches" SET "PriceLevel" = 'Gold'""");
        await ViolatesAsync(w, "CK_PriceChangeBatches_Counts_NonNegative", """UPDATE "PriceChangeBatches" SET "StaleCount" = -1""");
        await ViolatesAsync(w, "CK_PriceChangeBatches_RoundingMode_Valid", """UPDATE "PriceChangeBatches" SET "RoundingMode" = 'Nearest7'""");
        await AcceptsAsync(w, """UPDATE "PriceChangeBatches" SET "Status" = 'Applying'""", """UPDATE "PriceChangeBatches" SET "Status" = 'Expired'""");
    }

    [Fact]
    public async Task SellingPrices_ChangeSourceIsManualBulkOrRuleOrNull_AndDeletingARunKeepsThePriceRows()
    {
        var w = await WorldAsync();
        await using var _ = w.Database;
        await using (var db = w.Database.CreateDbContext())
        {
            db.SellingPrices.Add(new SellingPrice { Id = Guid.NewGuid(), ProductUnitId = w.RunUnitId, Price = 11m, EffectiveFrom = DateTimeOffset.UtcNow.AddMinutes(-5), CreatedByUserId = w.Pen.UserId });
            await db.SaveChangesAsync();
        }

        await ViolatesAsync(w, "CK_SellingPrices_ChangeSource_Valid", """UPDATE "SellingPrices" SET "ChangeSource" = 'Import'""");
        foreach (var source in new[] { "Manual", "Bulk", "Rule" }) await AcceptsAsync(w, $"""UPDATE "SellingPrices" SET "ChangeSource" = '{source}'""");
        await AcceptsAsync(w, """UPDATE "SellingPrices" SET "ChangeSource" = NULL""");

        await AcceptsAsync(w,
            $"""UPDATE "SellingPrices" SET "ChangeSource" = 'Bulk', "PriceChangeBatchId" = '{w.BatchRun}'""",
            $"""DELETE FROM "PriceChangeBatches" WHERE "Id" = '{w.BatchRun}'""",
            """SELECT 1 / CASE WHEN (SELECT COUNT(*) FROM "SellingPrices" WHERE "PriceChangeBatchId" IS NOT NULL) = 0 AND (SELECT COUNT(*) FROM "SellingPrices") >= 1 THEN 1 ELSE 0 END""");
    }

    private static async Task<T> ScalarAsync<T>(World w, string sql)
    {
        await using var connection = new NpgsqlConnection(w.Database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }
}
