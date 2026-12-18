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

namespace Sellora.IntegrationTests.Margin;

/// <summary>
/// R3c on real PostgreSQL (AC-39): allocation sums and the charge constraint, the lock order of a late landed-cost document (purchase row, then StockItems), adjustment against cancel,
/// two concurrent applies of one bulk run (one open price per key), and the NULLS NOT DISTINCT markup-rule key. Races use <see cref="LockRace"/> gates.
/// </summary>
[Collection(PostgresCollection.Name)]
public class MarginToolsPostgresTests(PostgresFixture postgres)
{
    private static readonly DateOnly Day = new(2026, 9, 1);

    private sealed class Perms(params string[] codes) : IEffectivePermissionService
    {
        private readonly EffectivePermissionSet set = new(false, codes.ToHashSet(StringComparer.Ordinal), new Dictionary<Guid, IReadOnlySet<string>>());
        public Task<EffectivePermissionSet> GetAsync(Guid membershipId, long accessVersion, CancellationToken ct = default) => Task.FromResult(set);
        public Task<EffectivePermissionSet> GetCurrentAsync(CancellationToken ct = default) => Task.FromResult(set);
    }

    private sealed record Seed(PenScenario Pen, Guid SupplierId, Guid PurchaseId, Guid LineId, Guid PieceRowId, Guid FreightId);

    /// <summary>Pen with 100 pieces bought at 10.00 (landed cost 10), the four charge types and a supplier.</summary>
    private async Task<(TestDatabase Database, Seed Seed)> SeedAsync()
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
        var purchase = await new PurchaseService(db, new ExchangeRateService(db)).CreatePurchaseAsync(
            new CreatePurchaseInput(supplier.Id, Day, null, null, PaymentMethod.Cash, 0, [new PurchaseLineInput(pen.PenId, piece.Id, 100m, 10m, 0, 0)]), pen.UserId);
        var freight = await db.PurchaseChargeTypes.Where(t => t.Code == "Freight").Select(t => t.Id).SingleAsync();
        return (database, new Seed(pen, supplier.Id, purchase.Id, purchase.Lines.Single().Id, piece.Id, freight));
    }

    private static CostAdjustmentInput Charge(Seed s, decimal amount, string? key = null) =>
        new(Day, "Late freight bill", [new CostAdjustmentChargeInput(s.FreightId, amount)], key);

    private static Task<PurchaseCostAdjustment?> AdjustAsync(SelloraDbContext db, Seed s, decimal amount, string? key = null) =>
        new PurchaseCostAdjustmentService(db).CreateAsync(s.PurchaseId, Charge(s, amount, key), s.Pen.UserId);

    private static async Task<T> ScalarAsync<T>(TestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    // ------------------------------------------------------------------ allocation sums and constraints

    [Fact]
    public async Task TypedCharges_AllocationsAddUpExactlyPerChargeAndPerLine_AndTheDatabaseKeepsChargesNonNegative()
    {
        var (database, s) = await SeedAsync();
        await using var _ = database;
        await using (var db = database.CreateDbContext())
        {
            var box = await PenScenario.ActiveRowAsync(db, s.Pen.PenId, s.Pen.Box);
            var types = await db.PurchaseChargeTypes.ToDictionaryAsync(t => t.Code, t => t.Id);
            await new PurchaseService(db, new ExchangeRateService(db)).CreatePurchaseAsync(new CreatePurchaseInput(s.SupplierId, Day, null, null, PaymentMethod.Cash, 0,
                [new PurchaseLineInput(s.Pen.PenId, s.PieceRowId, 7m, 3.33m, 0, 0), new PurchaseLineInput(s.Pen.PenId, box.Id, 3m, 11.11m, 0, 0)],
                Charges:
                [
                    new PurchaseChargeInput(types["Freight"], 100.01m), new PurchaseChargeInput(types["LoadingUnloading"], 30m, AllocationBasis.Quantity), new PurchaseChargeInput(types["Other"], 0.07m),
                ]), s.Pen.UserId);
        }

        Assert.Equal(0L, await ScalarAsync<long>(database, """
            SELECT COUNT(*) FROM "PurchaseCharges" c WHERE c."Amount" <> (SELECT COALESCE(SUM(a."Amount"), 0) FROM "PurchaseChargeAllocations" a WHERE a."PurchaseChargeId" = c."Id")
            """));
        Assert.Equal(0L, await ScalarAsync<long>(database, """
            SELECT COUNT(*) FROM "PurchaseOrderLines" l WHERE l."BillChargeShare" <> (SELECT COALESCE(SUM(a."Amount"), 0) FROM "PurchaseChargeAllocations" a WHERE a."PurchaseOrderLineId" = l."Id")
              AND EXISTS (SELECT 1 FROM "PurchaseChargeAllocations" a2 WHERE a2."PurchaseOrderLineId" = l."Id")
            """));
        await using var check = database.CreateDbContext();
        var negative = await Assert.ThrowsAnyAsync<DbUpdateException>(async () =>
        {
            check.PurchaseCharges.Add(new PurchaseCharge { Id = Guid.NewGuid(), PurchaseOrderId = s.PurchaseId, ChargeTypeId = s.FreightId, ChargeTypeName = "Freight", Amount = -1m });
            await check.SaveChangesAsync();
        });
        Assert.Equal("CK_PurchaseCharges_Amount_NonNegative", Assert.IsType<PostgresException>(negative.InnerException).ConstraintName);
        await StockInvariants.AssertHoldAsync(check);
    }

    // ------------------------------------------------------------------ late landed cost: lock order

    [Fact]
    public async Task LateCharge_QueuesBehindThePurchaseRowLock_AndTwoChargesPostInOrderWithoutLosingAnIncrement()
    {
        var (database, s) = await SeedAsync();
        await using var _ = database;
        await using (var race = await LockRace.BeginAsync(database, LockRace.LockRow("PurchaseOrders", "Id", s.PurchaseId)))
        {
            var first = await race.StartAsync("charge 1", db => AdjustAsync(db, s, 50m));
            await race.WaitBlockedAsync(first, """%"PurchaseOrders"%FOR UPDATE%""");
            var second = await race.StartAsync("charge 2", db => AdjustAsync(db, s, 25m));
            await race.WaitBlockedAsync(second, """%"PurchaseOrders"%FOR UPDATE%""");
            var outcomes = await race.ReleaseAsync();
            Assert.All(outcomes, o => Assert.Null(o));
        }

        await using var check = database.CreateDbContext();
        Assert.Equal(10.75m, (await check.PurchaseBatches.AsNoTracking().SingleAsync()).UnitCost); // + 0.50 and + 0.25: neither increment was lost
        Assert.Equal(["LCA-0001", "LCA-0002"], await check.PurchaseCostAdjustments.AsNoTracking().OrderBy(a => a.AdjustmentNo).Select(a => a.AdjustmentNo).ToListAsync());
        Assert.Equal(10.75m, (await check.StockItems.AsNoTracking().SingleAsync(x => x.ProductId == s.Pen.PenId && x.QuantityOnHand > 0)).AverageCost);
        await StockInvariants.AssertHoldAsync(check);
    }

    [Fact]
    public async Task LateCharge_WaitsForAConcurrentStockPostingOnTheSameStockItem_AndRecostsWhatIsLeft()
    {
        var (database, s) = await SeedAsync();
        await using var _ = database;
        // The gate stands for a sale in flight: it holds the product's StockItems row; the adjustment must wait on it (after taking the purchase row) and only then re-cost.
        await using var race = await LockRace.BeginAsync(database, async gate =>
        {
            await gate.Database.ExecuteSqlRawAsync("""SELECT 1 FROM "StockItems" WHERE "ProductId" = {0} AND "QuantityOnHand" > 0 FOR UPDATE""", s.Pen.PenId);
            // ... and sells 40 of the 100 before it commits.
            await gate.Database.ExecuteSqlRawAsync("""UPDATE "StockItems" SET "QuantityOnHand" = "QuantityOnHand" - 40 WHERE "ProductId" = {0} AND "QuantityOnHand" > 0""", s.Pen.PenId);
            await gate.Database.ExecuteSqlRawAsync("""UPDATE "BatchLocationBalances" SET "RemainingBaseQty" = "RemainingBaseQty" - 40 WHERE "ProductId" = {0}""", s.Pen.PenId);
            await gate.Database.ExecuteSqlRawAsync("""UPDATE "PurchaseBatches" SET "RemainingBaseQty" = "RemainingBaseQty" - 40 WHERE "ProductId" = {0}""", s.Pen.PenId);
        });
        var charge = await race.StartAsync("charge", db => AdjustAsync(db, s, 50m));
        await race.WaitBlockedAsync(charge, """%"StockItems"%FOR UPDATE%""");
        var outcomes = await race.ReleaseAsync(commit: true);

        Assert.Null(outcomes[0]);
        await using var check = database.CreateDbContext();
        var adjustment = await check.PurchaseCostAdjustments.AsNoTracking().SingleAsync();
        Assert.Equal((50m, 30m, 20m), (adjustment.TotalAmount, adjustment.CapitalisedAmount, adjustment.VarianceAmount)); // 60 left x 0.50 capitalised, 40 x 0.50 variance
        Assert.Equal(10.5m, (await check.PurchaseBatches.AsNoTracking().SingleAsync()).UnitCost);
    }

    [Fact]
    public async Task LateCharge_AndCancel_AreSerialisedByThePurchaseRow_TheFirstInTheQueueWins()
    {
        var (database, s) = await SeedAsync();
        await using var _ = database;
        await using var race = await LockRace.BeginAsync(database, LockRace.LockRow("PurchaseOrders", "Id", s.PurchaseId));
        var charge = await race.StartAsync("charge", db => AdjustAsync(db, s, 50m));
        await race.WaitBlockedAsync(charge, """%"PurchaseOrders"%FOR UPDATE%""");
        var cancel = await race.StartAsync("cancel", db => new PurchaseService(db, new ExchangeRateService(db)).CancelPurchaseAsync(s.PurchaseId, s.Pen.UserId));
        await race.WaitBlockedAsync(cancel, """%"PurchaseOrders"%FOR UPDATE%""");
        var outcomes = await race.ReleaseAsync();

        Assert.Null(outcomes[0]);
        var refused = Assert.IsType<DomainValidationException>(outcomes[1]);
        Assert.StartsWith("Cannot cancel — reverse landed-cost adjustment LCA-0001 first", refused.Message);
        await using var check = database.CreateDbContext();
        Assert.Equal(PurchaseStatus.Completed, (await check.PurchaseOrders.AsNoTracking().SingleAsync(p => p.Id == s.PurchaseId)).Status);
    }

    [Fact]
    public async Task LateCharge_WithTheSameIdempotencyKeyInTwoRequests_PostsOnce()
    {
        var (database, s) = await SeedAsync();
        await using var _ = database;
        await using var race = await LockRace.BeginAsync(database, LockRace.LockRow("PurchaseOrders", "Id", s.PurchaseId));
        var first = await race.StartAsync("first", db => AdjustAsync(db, s, 50m, "key-1"));
        await race.WaitBlockedAsync(first, """%"PurchaseOrders"%FOR UPDATE%""");
        var second = await race.StartAsync("second", db => AdjustAsync(db, s, 50m, "key-1"));
        await race.WaitBlockedAsync(second); // on the idempotency advisory lock, or the purchase row
        var outcomes = await race.ReleaseAsync();

        Assert.All(outcomes, o => Assert.Null(o));
        await using var check = database.CreateDbContext();
        Assert.Equal(1, await check.PurchaseCostAdjustments.CountAsync());
        Assert.Equal(10.5m, (await check.PurchaseBatches.AsNoTracking().SingleAsync()).UnitCost);
    }

    // ------------------------------------------------------------------ bulk apply

    [Fact]
    public async Task BulkApply_TwoConcurrentAppliesOfOneRun_WriteEachPriceOnce_AndLeaveOneOpenRowPerKey()
    {
        var (database, s) = await SeedAsync();
        await using var _ = database;
        Guid batchId;
        await using (var db = database.CreateDbContext())
        {
            var perms = new Perms("Inventory.Price");
            await new PricingService(db, null, perms).SetPriceAsync(s.PieceRowId, 11m, s.Pen.UserId);
            var bulk = new BulkPriceService(db, new PricingService(db, null, perms), perms);
            var run = await bulk.PreviewAsync(new BulkPreviewInput(PriceLevel.Retail, null, PriceChangeMethod.OverCost, 25m, null, null, new BulkFilters(), "Season change"), s.Pen.UserId);
            batchId = run.Id;
        }

        await using (var race = await LockRace.BeginAsync(database, LockRace.LockRow("Products", "Id", s.Pen.PenId)))
        {
            var one = await race.StartAsync("apply 1", db => ApplyRunAsync(db, batchId, s));
            await race.WaitBlockedAsync(one, """%"Products"%FOR UPDATE%""");
            var two = await race.StartAsync("apply 2", db => ApplyRunAsync(db, batchId, s));
            await race.WaitBlockedAsync(two, """%"Products"%FOR UPDATE%""");
            Assert.All(await race.ReleaseAsync(), o => Assert.Null(o));
        }

        Assert.Equal(0L, await ScalarAsync<long>(database, """
            SELECT COUNT(*) FROM (SELECT "ProductUnitId", "PriceLevel", "BranchId" FROM "SellingPrices" WHERE "EffectiveTo" IS NULL
              GROUP BY 1, 2, 3 HAVING COUNT(*) > 1) x
            """));
        await using var check = database.CreateDbContext();
        var rows = await check.SellingPrices.AsNoTracking().Where(p => p.ProductUnitId == s.PieceRowId).OrderBy(p => p.EffectiveFrom).ToListAsync();
        Assert.Equal([11m, 14m], rows.Select(r => r.Price)); // 10 + 25% = 12.50, plus the 12% tax of an inclusive-price company
        Assert.Equal(PriceChangeSource.Bulk, rows[1].ChangeSource);
        Assert.Equal(batchId, rows[1].PriceChangeBatchId);
        Assert.Equal(1, await check.AuditEvents.CountAsync(e => e.Action == MarginAuditActions.PriceChangeBatchApplied));
    }

    private static Task ApplyRunAsync(SelloraDbContext db, Guid batchId, Seed s)
    {
        var perms = new Perms("Inventory.Price");
        return new BulkPriceService(db, new PricingService(db, null, perms), perms).ApplyAsync(batchId, false, s.Pen.UserId);
    }

    [Fact]
    public async Task BulkApply_APriceChangedByAnotherUserWhileTheRunWaitsOnTheProductLock_IsStaleNotOverwritten()
    {
        var (database, s) = await SeedAsync();
        await using var _ = database;
        Guid batchId;
        var perms = new Perms("Inventory.Price");
        await using (var db = database.CreateDbContext())
        {
            await new PricingService(db, null, perms).SetPriceAsync(s.PieceRowId, 11m, s.Pen.UserId);
            batchId = (await new BulkPriceService(db, new PricingService(db, null, perms), perms)
                .PreviewAsync(new BulkPreviewInput(PriceLevel.Retail, null, PriceChangeMethod.OverCost, 25m, null, null, new BulkFilters(), "Season change"), s.Pen.UserId)).Id;
        }

        await using (var race = await LockRace.BeginAsync(database, LockRace.LockRow("Products", "Id", s.Pen.PenId)))
        {
            var manual = await race.StartAsync("manual", db => new PricingService(db, null, perms).SetPriceAsync(s.PieceRowId, 13m, PriceLevel.Retail, null, s.Pen.UserId));
            await race.WaitBlockedAsync(manual, """%"Products"%FOR UPDATE%""");
            var apply = await race.StartAsync("apply", db => ApplyRunAsync(db, batchId, s));
            await race.WaitBlockedAsync(apply, """%"Products"%FOR UPDATE%""");
            Assert.All(await race.ReleaseAsync(), o => Assert.Null(o)); // the manual change is first in the queue; the run then finds a different price than it previewed
        }

        await using var check = database.CreateDbContext();
        Assert.Equal([11m, 13m], await check.SellingPrices.AsNoTracking().Where(p => p.ProductUnitId == s.PieceRowId).OrderBy(p => p.EffectiveFrom).Select(p => p.Price).ToListAsync());
        var line = await check.PriceChangeBatchLines.AsNoTracking().SingleAsync(l => l.BatchId == batchId && l.ProductUnitId == s.PieceRowId);
        Assert.Equal(PriceChangeLineStatus.Stale, line.Status);
        Assert.Equal(1, (await check.PriceChangeBatches.AsNoTracking().SingleAsync(b => b.Id == batchId)).StaleCount);
        Assert.Equal(1, await check.SellingPrices.CountAsync(p => p.ProductUnitId == s.PieceRowId && p.EffectiveTo == null));
    }

    // ------------------------------------------------------------------ markup rule key

    [Fact]
    public async Task MarkupRule_TheActiveKeyIsUniqueEvenWithNullSubcategoryAndLevel_AndTheServiceReportsItOnCategoryId()
    {
        var (database, s) = await SeedAsync();
        await using var _ = database;
        await using var db = database.CreateDbContext();
        var category = new ProductCategory { Id = Guid.NewGuid(), Code = "GRO", Name = "Grocery", CreatedAt = DateTime.UtcNow };
        db.ProductCategories.Add(category);
        await db.SaveChangesAsync();
        var service = new MarkupRuleService(db, new Perms("Inventory.Price"));
        await service.CreateAsync(new MarkupRuleInput(category.Id, null, null, 10m), s.Pen.UserId);

        // The service check is a friendly first line; the index is the guarantee: a second insert (a lost race) is a 23505, mapped to the same field.
        var duplicate = await Assert.ThrowsAsync<DomainValidationException>(() => service.CreateAsync(new MarkupRuleInput(category.Id, null, null, 20m), s.Pen.UserId));
        await using var raw = database.CreateDbContext();
        raw.MarkupRules.Add(new MarkupRule { Id = Guid.NewGuid(), CategoryId = category.Id, MarkupPercent = 5m, CreatedByUserId = s.Pen.UserId, UpdatedByUserId = s.Pen.UserId });
        var violation = await Assert.ThrowsAsync<DbUpdateException>(() => raw.SaveChangesAsync());

        Assert.Equal("categoryId", duplicate.Field);
        Assert.Equal("UX_MarkupRules_ActiveKey", Assert.IsType<PostgresException>(violation.InnerException).ConstraintName);
        await using var other = database.CreateDbContext();
        other.MarkupRules.Add(new MarkupRule { Id = Guid.NewGuid(), CategoryId = category.Id, PriceLevel = PriceLevel.Wholesale, MarkupPercent = 5m, CreatedByUserId = s.Pen.UserId, UpdatedByUserId = s.Pen.UserId });
        await other.SaveChangesAsync(); // another level is another key
    }
}
