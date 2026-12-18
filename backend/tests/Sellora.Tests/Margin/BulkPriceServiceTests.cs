using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Domain.Pricing;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;
using static Sellora.Tests.Margin.MarginFixture;

namespace Sellora.Tests.Margin;

/// <summary>
/// R3c bulk price runs (AC-7..AC-19): the preview stores a run and writes no price; apply is per product, stale-checked, MRP-capped, below-cost acknowledged, audited with source and batch id,
/// idempotent and resumable, and sends one notification per run. Tax is 18% exclusive (the world default), cost is the newest batch cost.
/// </summary>
public class BulkPriceServiceTests
{
    private sealed class RecordingPublisher : INotificationPublisher
    {
        public List<NotificationEvent> Events { get; } = [];
        public Task PublishAsync(NotificationEvent e, CancellationToken ct = default) { Events.Add(e); return Task.CompletedTask; }
        public Task CloseActionsAsync(Guid subjectId, IReadOnlyCollection<string> actionTypes, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed record Bulk(MarginFixture F, BulkPriceService Service, PricingService Pricing, RecordingPublisher Notifications, ProductCategory Grocery);

    private static async Task<Bulk> SetupAsync(params string[] permissions)
    {
        var f = await MarginFixture.CreateAsync();
        var perms = new FakeEffectivePermissions(permissions.Length == 0 ? ["Inventory.Price"] : permissions);
        var notifications = new RecordingPublisher();
        var pricing = new PricingService(f.Db, notifications, perms, f.W.Resolver);
        return new Bulk(f, new BulkPriceService(f.Db, pricing, perms, f.W.Resolver, notifications), pricing, notifications, await f.W.AddCategoryAsync("GRO", "Grocery"));
    }

    /// <summary>A grocery product bought at <paramref name="cost"/> per piece (tax-exclusive landed cost) and, optionally, already priced.</summary>
    private static async Task<(Product Product, ProductUnit Unit)> StockedAsync(Bulk b, decimal cost, decimal? price = null, decimal? mrp = null)
    {
        var p = await b.F.ProductAsync(b.Grocery.Id);
        await b.F.BuyAsync([Line(p, 10, cost)]);
        if (mrp is not null)
        {
            var unit = await b.F.Db.ProductUnits.SingleAsync(u => u.Id == p.Unit.Id);
            unit.Mrp = mrp;
            await b.F.Db.SaveChangesAsync();
        }
        if (price is not null) await b.Pricing.SetPriceAsync(p.Unit.Id, price.Value, b.F.UserId);
        return p;
    }

    private static BulkPreviewInput Over(decimal percent, BulkFilters? filters = null, PriceLevel level = PriceLevel.Retail, Guid? branch = null, PriceChangeMethod method = PriceChangeMethod.OverCost,
        MarkupRoundingMode? rounding = null, RoundingDirection? direction = null) =>
        new(level, branch, method, percent, rounding, direction, filters ?? new BulkFilters(), "Season change");

    private static Task<PriceChangeBatchLine> LineOfAsync(Bulk b, PriceChangeBatch batch, ProductUnit unit) =>
        b.F.Db.PriceChangeBatchLines.AsNoTracking().SingleAsync(l => l.BatchId == batch.Id && l.ProductUnitId == unit.Id);

    [Fact]
    public async Task Preview_ShowsOldNewCostMarginAndFlags_AndWritesNoPrice_AC7()
    {
        var b = await SetupAsync();
        var p = await StockedAsync(b, cost: 80m, price: 90m);

        var batch = await b.Service.PreviewAsync(Over(25m, rounding: MarkupRoundingMode.Nearest1), b.F.UserId);

        var line = await LineOfAsync(b, batch, p.Unit);
        Assert.Equal((90m, 100m, 80m, 20.00m, PriceChangeLineStatus.Pending), (line.OldPrice, line.NewPrice, line.CostPerUnit, line.MarginPercent, line.Status));
        Assert.Equal((PriceChangeBatchStatus.Previewed, 1, 1, 0, 0), (batch.Status, batch.TotalCount, batch.ChangedCount, batch.UnchangedCount, batch.SkippedCount));
        Assert.True(batch.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(29));
        Assert.Equal([90m], await b.F.Db.SellingPrices.Where(x => x.ProductUnitId == p.Unit.Id && x.EffectiveTo == null).Select(x => x.Price).ToListAsync());
        Assert.Single(b.F.Db.SellingPrices); // no row was added or closed
    }

    [Fact]
    public async Task Apply_WritesAboveMrpPricesAtTheMrp_AndFlagsThem_AC8()
    {
        var b = await SetupAsync();
        var p = await StockedAsync(b, cost: 80m, price: 90m, mrp: 110m); // 25% over cost = 100 excl = 118 incl > 110

        var batch = await b.Service.PreviewAsync(Over(25m), b.F.UserId);
        var line = await LineOfAsync(b, batch, p.Unit);
        await b.Service.ApplyAsync(batch.Id, false, b.F.UserId);

        Assert.True(line.CappedAtMrp);
        Assert.Equal(93.22m, line.NewPrice); // 110 / 1.18, truncated
        var open = await b.F.Db.SellingPrices.AsNoTracking().SingleAsync(x => x.ProductUnitId == p.Unit.Id && x.EffectiveTo == null);
        Assert.Equal(93.22m, open.Price);
        Assert.True(open.Price * 1.18m <= 110m);
    }

    [Fact]
    public async Task Preview_BelowMrpWithoutAnMrp_AndNoCost_AreSkippedWithAReason_AndNeverWritten_AC9_AC10()
    {
        var b = await SetupAsync();
        var noMrp = await StockedAsync(b, cost: 80m, price: 90m);
        var noCost = await b.F.ProductAsync(b.Grocery.Id);

        var below = await b.Service.PreviewAsync(Over(10m, method: PriceChangeMethod.BelowMrp), b.F.UserId);
        var over = await b.Service.PreviewAsync(Over(10m), b.F.UserId);
        await b.Service.ApplyAsync(below.Id, false, b.F.UserId);
        await b.Service.ApplyAsync(over.Id, false, b.F.UserId);

        Assert.Equal((PriceChangeLineStatus.Skipped, PriceSkipReasons.NoMrp), ((await LineOfAsync(b, below, noMrp.Unit)).Status, (await LineOfAsync(b, below, noMrp.Unit)).Reason));
        Assert.Equal((PriceChangeLineStatus.Skipped, PriceSkipReasons.NoCost), ((await LineOfAsync(b, over, noCost.Unit)).Status, (await LineOfAsync(b, over, noCost.Unit)).Reason));
        Assert.Empty(b.F.Db.SellingPrices.Where(x => x.ProductUnitId == noCost.Unit.Id));
    }

    [Fact]
    public async Task Apply_ARowChangedSincePreview_IsStale_TheRestIsWritten_AndBothCountsAreReported_AC11()
    {
        var b = await SetupAsync();
        var a = await StockedAsync(b, cost: 80m, price: 90m);
        var c = await StockedAsync(b, cost: 40m, price: 45m);
        var batch = await b.Service.PreviewAsync(Over(25m), b.F.UserId);
        await b.Pricing.SetPriceAsync(a.Unit.Id, 95m, b.F.UserId); // someone else changed A after the preview

        var result = (await b.Service.ApplyAsync(batch.Id, false, b.F.UserId))!;

        Assert.Equal((1, 1), (result.Applied, result.Stale));
        Assert.Equal(95m, (await b.F.Db.SellingPrices.AsNoTracking().SingleAsync(x => x.ProductUnitId == a.Unit.Id && x.EffectiveTo == null)).Price);
        Assert.Equal(50m, (await b.F.Db.SellingPrices.AsNoTracking().SingleAsync(x => x.ProductUnitId == c.Unit.Id && x.EffectiveTo == null)).Price);
        Assert.Equal(PriceChangeLineStatus.Stale, (await LineOfAsync(b, batch, a.Unit)).Status);
    }

    [Fact]
    public async Task Apply_WritesHistoryAndAuditWithSourceAndBatchId_AC12()
    {
        var b = await SetupAsync();
        var a = await StockedAsync(b, cost: 80m, price: 90m);
        var c = await StockedAsync(b, cost: 40m, price: 45m);
        var batch = await b.Service.PreviewAsync(Over(25m), b.F.UserId);

        var result = (await b.Service.ApplyAsync(batch.Id, false, b.F.UserId))!;

        Assert.Equal(2, result.Applied);
        var bulkRows = await b.F.Db.SellingPrices.AsNoTracking().Where(x => x.PriceChangeBatchId == batch.Id).ToListAsync();
        Assert.Equal(2, bulkRows.Count);
        Assert.All(bulkRows, r => { Assert.Equal(PriceChangeSource.Bulk, r.ChangeSource); Assert.Null(r.EffectiveTo); });
        foreach (var unit in new[] { a.Unit, c.Unit })
        {
            var rows = await b.F.Db.SellingPrices.AsNoTracking().Where(x => x.ProductUnitId == unit.Id).OrderBy(x => x.EffectiveFrom).ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.NotNull(rows[0].EffectiveTo); // the old row is closed, its price unchanged
            Assert.Equal(rows[0].EffectiveTo, rows[1].EffectiveFrom);
        }
        var audits = b.F.Db.AuditEvents.Where(e => e.Action == PriceAuditActions.Changed).AsEnumerable().Where(e => e.After!.Contains(batch.Id.ToString())).ToList();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, e => { Assert.Contains("\"source\":\"Bulk\"", e.After); Assert.Equal(batch.Reason, e.Reason); });
        Assert.Single(b.F.Db.AuditEvents, e => e.Action == MarginAuditActions.PriceChangeBatchApplied);
    }

    [Fact]
    public async Task Apply_SendsOneNotificationPerRun_NotOnePerPrice_DQ6()
    {
        var b = await SetupAsync();
        await StockedAsync(b, cost: 80m, price: 90m);
        await StockedAsync(b, cost: 40m, price: 45m);
        var batch = await b.Service.PreviewAsync(Over(25m), b.F.UserId);
        b.Notifications.Events.Clear(); // the two set-up prices notified on their own

        await b.Service.ApplyAsync(batch.Id, false, b.F.UserId);
        await b.Service.ApplyAsync(batch.Id, false, b.F.UserId);

        var sent = Assert.Single(b.Notifications.Events);
        Assert.Equal(NotificationTypes.PriceBulkChanged, sent.Type);
        Assert.Contains("\"count\":2", JsonSerializer.Serialize(sent.Payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public async Task Apply_Again_ReturnsTheStoredResult_AndWritesNothingMore()
    {
        var b = await SetupAsync();
        await StockedAsync(b, cost: 80m, price: 90m);
        var batch = await b.Service.PreviewAsync(Over(25m), b.F.UserId);

        var first = (await b.Service.ApplyAsync(batch.Id, false, b.F.UserId))!;
        var rows = await b.F.Db.SellingPrices.CountAsync();
        var second = (await b.Service.ApplyAsync(batch.Id, false, b.F.UserId))!;

        Assert.Equal(first, second with { Failed = first.Failed });
        Assert.Equal(rows, await b.F.Db.SellingPrices.CountAsync());
        Assert.Equal(PriceChangeBatchStatus.Applied, (await b.F.Db.PriceChangeBatches.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Apply_ARunLeftApplying_ResumesItsPendingLines_EvenAfterThePreviewExpired()
    {
        var b = await SetupAsync();
        var a = await StockedAsync(b, cost: 80m, price: 90m);
        var batch = await b.Service.PreviewAsync(Over(25m), b.F.UserId);
        var stored = await b.F.Db.PriceChangeBatches.SingleAsync();
        stored.Status = PriceChangeBatchStatus.Applying; // a crash after the run was started
        stored.ExpiresAt = DateTimeOffset.UtcNow.AddHours(-1);
        await b.F.Db.SaveChangesAsync();

        var result = (await b.Service.ApplyAsync(batch.Id, false, b.F.UserId))!;

        Assert.Equal(1, result.Applied);
        Assert.Equal(100m, (await b.F.Db.SellingPrices.AsNoTracking().SingleAsync(x => x.ProductUnitId == a.Unit.Id && x.EffectiveTo == null)).Price);
    }

    [Fact]
    public async Task Apply_AnExpiredPreview_IsRefusedOnBatchId_AndMarkedExpired()
    {
        var b = await SetupAsync();
        await StockedAsync(b, cost: 80m, price: 90m);
        var batch = await b.Service.PreviewAsync(Over(25m), b.F.UserId);
        (await b.F.Db.PriceChangeBatches.SingleAsync()).ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await b.F.Db.SaveChangesAsync();

        var ex = await RejectedAsync(() => b.Service.ApplyAsync(batch.Id, false, b.F.UserId));

        Assert.Equal("batchId", ex.Field);
        Assert.Equal(PriceChangeBatchStatus.Expired, (await b.F.Db.PriceChangeBatches.AsNoTracking().SingleAsync()).Status);
        Assert.Single(b.F.Db.SellingPrices);
    }

    [Fact]
    public async Task Apply_ByAnotherUser_FindsNothing()
    {
        var b = await SetupAsync();
        await StockedAsync(b, cost: 80m, price: 90m);
        var batch = await b.Service.PreviewAsync(Over(25m), b.F.UserId);

        Assert.Null(await b.Service.ApplyAsync(batch.Id, false, Guid.NewGuid()));
        Assert.Null(await b.Service.ApplyAsync(Guid.NewGuid(), false, b.F.UserId));
    }

    [Fact]
    public async Task Apply_BelowCostRows_NeedTheAcknowledgement_AC16()
    {
        var b = await SetupAsync();
        var p = await StockedAsync(b, cost: 60m, price: 70m, mrp: 100m);
        var batch = await b.Service.PreviewAsync(Over(50m, method: PriceChangeMethod.BelowMrp), b.F.UserId); // 50 off 100 incl = 42.37 excl, under the cost of 60
        var again = await b.Service.PreviewAsync(Over(50m, method: PriceChangeMethod.BelowMrp), b.F.UserId);

        var refused = (await b.Service.ApplyAsync(batch.Id, false, b.F.UserId))!;
        var acknowledged = (await b.Service.ApplyAsync(again.Id, true, b.F.UserId))!;

        Assert.True((await LineOfAsync(b, batch, p.Unit)).BelowCost);
        Assert.Equal((0, 1), (refused.Applied, refused.Skipped));
        Assert.Equal(PriceBelowCostReason, (await LineOfAsync(b, batch, p.Unit)).Reason);
        Assert.Equal(1, acknowledged.Applied);
        Assert.Equal(42.37m, (await b.F.Db.SellingPrices.AsNoTracking().SingleAsync(x => x.ProductUnitId == p.Unit.Id && x.EffectiveTo == null)).Price);
    }

    private const string PriceBelowCostReason = PriceSkipReasons.BelowCostNotAcknowledged;

    [Fact]
    public async Task Apply_WhenTheMrpDroppedSinceThePreview_SkipsTheRow()
    {
        var b = await SetupAsync();
        var p = await StockedAsync(b, cost: 80m, price: 90m, mrp: 200m);
        var batch = await b.Service.PreviewAsync(Over(25m), b.F.UserId); // 100 excl = 118 incl, under 200
        var unit = await b.F.Db.ProductUnits.SingleAsync(u => u.Id == p.Unit.Id);
        unit.Mrp = 110m;
        await b.F.Db.SaveChangesAsync();

        var result = (await b.Service.ApplyAsync(batch.Id, false, b.F.UserId))!;

        Assert.Equal((0, 1), (result.Applied, result.Skipped));
        Assert.Equal(PriceSkipReasons.MrpChanged, (await LineOfAsync(b, batch, p.Unit)).Reason);
    }

    [Fact]
    public async Task Preview_UsesTheLowestMrpOfBatchesWithStock_WhenTheUnitHasNone_Q13()
    {
        var b = await SetupAsync();
        var p = await b.F.ProductAsync(b.Grocery.Id);
        await b.F.BuyAsync([Line(p, 10, 80m, mrp: 150m)]);
        await b.F.BuyAsync([Line(p, 10, 80m, mrp: 110m)]);
        await b.Pricing.SetPriceAsync(p.Unit.Id, 90m, b.F.UserId);

        var batch = await b.Service.PreviewAsync(Over(25m), b.F.UserId);

        var line = await LineOfAsync(b, batch, p.Unit);
        Assert.Equal(110m, line.Mrp);
        Assert.True(line.CappedAtMrp);
        Assert.Equal(93.22m, line.NewPrice);
    }

    [Fact]
    public async Task Preview_CostIsTheNewestBatchWithACost_SkippingCancelledPurchases_DQ5()
    {
        var b = await SetupAsync();
        var p = await b.F.ProductAsync(b.Grocery.Id);
        await b.F.BuyAsync([Line(p, 10, 50m)]);
        var newest = await b.F.BuyAsync([Line(p, 10, 70m)]);
        await b.F.Purchases.CancelPurchaseAsync(newest.Id, b.F.UserId);

        var batch = await b.Service.PreviewAsync(Over(10m), b.F.UserId);

        Assert.Equal(50m, (await LineOfAsync(b, batch, p.Unit)).CostPerUnit);
        Assert.Equal(55m, (await LineOfAsync(b, batch, p.Unit)).NewPrice);
    }

    [Fact]
    public async Task Preview_AdjustByPercent_NeedsACurrentPriceInTheTargetScope_AC14_E7()
    {
        var b = await SetupAsync();
        var branch = BranchBuilder.Extra("B2");
        b.F.Db.Branches.Add(branch);
        b.F.Db.StockLocations.Add(BranchBuilder.Store(branch));
        await b.F.Db.SaveChangesAsync();
        var p = await StockedAsync(b, cost: 80m, price: 100m); // a company price only

        var batch = await b.Service.PreviewAsync(Over(-5m, method: PriceChangeMethod.AdjustPercent, branch: branch.Id), b.F.UserId);
        await b.Service.ApplyAsync(batch.Id, false, b.F.UserId);

        Assert.Equal(PriceSkipReasons.NoCurrentPrice, (await LineOfAsync(b, batch, p.Unit)).Reason);
        Assert.Single(b.F.Db.SellingPrices); // no branch row was created
    }

    [Fact]
    public async Task Preview_OverCostOnABranch_CreatesTheBranchRowOnly_AndLeavesTheCompanyPriceAlone_AC13()
    {
        var b = await SetupAsync();
        var branch = BranchBuilder.Extra("B2");
        b.F.Db.Branches.Add(branch);
        b.F.Db.StockLocations.Add(BranchBuilder.Store(branch));
        await b.F.Db.SaveChangesAsync();
        var p = await StockedAsync(b, cost: 80m, price: 90m);

        var batch = await b.Service.PreviewAsync(Over(25m, branch: branch.Id, level: PriceLevel.Wholesale), b.F.UserId);
        await b.Service.ApplyAsync(batch.Id, false, b.F.UserId);

        var open = await b.F.Db.SellingPrices.AsNoTracking().Where(x => x.ProductUnitId == p.Unit.Id && x.EffectiveTo == null).ToListAsync();
        Assert.Contains(open, x => x.BranchId == null && x.PriceLevel == PriceLevel.Retail && x.Price == 90m);
        Assert.Contains(open, x => x.BranchId == branch.Id && x.PriceLevel == PriceLevel.Wholesale && x.Price == 100m);
    }

    [Fact]
    public async Task Preview_ResultOfZeroOrLess_IsSkipped_AC15()
    {
        var b = await SetupAsync();
        var p = await StockedAsync(b, cost: 80m, price: 0.01m);

        var batch = await b.Service.PreviewAsync(Over(-99m, method: PriceChangeMethod.AdjustPercent), b.F.UserId); // 0.01 less 99% = 0.0001, which rounds to 0.00
        await b.Service.ApplyAsync(batch.Id, false, b.F.UserId);

        Assert.Equal(PriceSkipReasons.NonPositive, (await LineOfAsync(b, batch, p.Unit)).Reason);
        Assert.Equal(0.01m, (await b.F.Db.SellingPrices.AsNoTracking().SingleAsync(x => x.ProductUnitId == p.Unit.Id && x.EffectiveTo == null)).Price);
    }

    [Fact]
    public async Task Preview_MarkupRuleMethod_UsesTheMostSpecificRule_AndSkipsAProductWithoutOne_AC2()
    {
        var b = await SetupAsync();
        var rice = await b.F.W.AddSubcategoryAsync(b.Grocery, "RICE", "Rice");
        var plain = await StockedAsync(b, cost: 100m, price: 150m);
        var ricePack = await b.F.ProductAsync(b.Grocery.Id, rice.Id);
        await b.F.BuyAsync([Line(ricePack, 10, 100m)]);
        var uncategorised = await b.F.ProductAsync();
        await b.F.BuyAsync([Line(uncategorised, 10, 100m)]);
        var rules = new MarkupRuleService(b.F.Db, new FakeEffectivePermissions("Inventory.Price"));
        await rules.CreateAsync(new MarkupRuleInput(b.Grocery.Id, null, null, 10m, MarkupRoundingMode.None), b.F.UserId);
        await rules.CreateAsync(new MarkupRuleInput(b.Grocery.Id, rice.Id, null, 30m, MarkupRoundingMode.Nearest1), b.F.UserId);

        var batch = await b.Service.PreviewAsync(Over(0m, method: PriceChangeMethod.MarkupRule), b.F.UserId);

        Assert.Equal(110m, (await LineOfAsync(b, batch, plain.Unit)).NewPrice);
        Assert.Equal(130m, (await LineOfAsync(b, batch, ricePack.Unit)).NewPrice);
        Assert.Equal(PriceSkipReasons.NoRule, (await LineOfAsync(b, batch, uncategorised.Unit)).Reason);
    }

    [Fact]
    public async Task Preview_Filters_SelectByCategoryProductsAndSupplier()
    {
        var b = await SetupAsync();
        var other = await b.F.W.AddCategoryAsync("DAI", "Dairy");
        var inCategory = await StockedAsync(b, cost: 10m, price: 12m);
        var outside = await b.F.ProductAsync(other.Id);
        await b.F.BuyAsync([Line(outside, 1, 10m)]);
        var second = new Supplier { Id = Guid.NewGuid(), Name = "Other Traders", CurrencyId = b.F.Supplier.CurrencyId, StateId = b.F.Supplier.StateId };
        b.F.Db.Suppliers.Add(second);
        await b.F.Db.SaveChangesAsync();
        var fromSecond = await b.F.ProductAsync(b.Grocery.Id);
        await b.F.BuyAsync([Line(fromSecond, 1, 10m)], supplier: second);

        var byCategory = await b.Service.PreviewAsync(Over(10m, new BulkFilters(CategoryId: b.Grocery.Id)), b.F.UserId);
        var byProducts = await b.Service.PreviewAsync(Over(10m, new BulkFilters(ProductIds: [outside.Product.Id])), b.F.UserId);
        var bySupplier = await b.Service.PreviewAsync(Over(10m, new BulkFilters(SupplierId: second.Id)), b.F.UserId);
        var uncategorised = await b.F.ProductAsync();
        var byNone = await b.Service.PreviewAsync(Over(10m, new BulkFilters(Uncategorised: true)), b.F.UserId);

        Assert.Equal(2, byCategory.TotalCount);
        Assert.Equal(outside.Unit.Id, (await b.F.Db.PriceChangeBatchLines.AsNoTracking().SingleAsync(l => l.BatchId == byProducts.Id)).ProductUnitId);
        Assert.Equal(fromSecond.Unit.Id, (await b.F.Db.PriceChangeBatchLines.AsNoTracking().SingleAsync(l => l.BatchId == bySupplier.Id)).ProductUnitId);
        Assert.Equal(uncategorised.Unit.Id, (await b.F.Db.PriceChangeBatchLines.AsNoTracking().SingleAsync(l => l.BatchId == byNone.Id)).ProductUnitId);
        Assert.NotNull(inCategory);
    }

    [Fact]
    public async Task Preview_NothingMatching_IsRefusedOnFilters_AndStoresNothing()
    {
        var b = await SetupAsync();

        var ex = await RejectedAsync(() => b.Service.PreviewAsync(Over(10m, new BulkFilters(ProductIds: [Guid.NewGuid()])), b.F.UserId));

        Assert.Equal("filters", ex.Field);
        Assert.Empty(b.F.Db.PriceChangeBatches);
    }

    [Fact]
    public async Task Preview_MoreThanFiveThousandUnits_IsRefusedOnFilters_AndNothingIsStored_AC17()
    {
        var b = await SetupAsync();
        var tax = (await b.F.W.MirrorAsync(await b.F.W.ProfileAsync("GST-18"))).Id;
        for (var i = 0; i < BulkPriceService.MaxUnits + 1; i++)
        {
            var product = new Product { Id = Guid.NewGuid(), Sku = $"B{i}", Name = $"Bulk {i}", BaseUnitId = b.F.W.Piece.Id, TaxId = tax, CategoryId = b.Grocery.Id };
            b.F.Db.Products.Add(product);
            b.F.Db.ProductUnits.Add(new ProductUnit { Id = Guid.NewGuid(), ProductId = product.Id, UnitId = b.F.W.Piece.Id, IsBaseUnit = true, ConversionFactorToBase = 1m, IsPurchasable = true, IsSellable = true });
        }
        await b.F.Db.SaveChangesAsync();

        var ex = await RejectedAsync(() => b.Service.PreviewAsync(Over(10m), b.F.UserId));

        Assert.Equal("filters", ex.Field);
        Assert.Contains("5000", ex.Message);
        Assert.Empty(b.F.Db.PriceChangeBatches);
        Assert.Empty(b.F.Db.PriceChangeBatchLines);
    }

    [Theory]
    [InlineData(null, "percent")]
    [InlineData(-1.0, "percent")]
    [InlineData(1000.5, "percent")]
    public async Task Preview_PercentOutOfRange_IsRejectedOnPercent(double? percent, string field)
    {
        var b = await SetupAsync();
        await StockedAsync(b, cost: 80m, price: 90m);

        var ex = await RejectedAsync(() => b.Service.PreviewAsync(Over(0m) with { Percent = (decimal?)percent }, b.F.UserId));

        Assert.Equal(field, ex.Field);
    }

    [Fact]
    public async Task Preview_WithoutAReason_IsRejectedOnReason()
    {
        var b = await SetupAsync();
        await StockedAsync(b, cost: 80m, price: 90m);

        Assert.Equal("reason", (await RejectedAsync(() => b.Service.PreviewAsync(Over(10m) with { Reason = " " }, b.F.UserId))).Field);
    }

    [Fact]
    public async Task Preview_CompanyScopeWithoutCompanyWidePriceAccess_IsForbidden_AC13()
    {
        var none = await SetupAsync("Purchase.View");

        await Assert.ThrowsAsync<PriceAccessForbiddenException>(() => none.Service.PreviewAsync(Over(10m), none.F.UserId));
        Assert.Empty(none.F.Db.PriceChangeBatches);
    }

    [Fact]
    public async Task Preview_CompanyScopeByAMemberLimitedToSomeBranches_IsForbidden_ButAnAllowedBranchRunWorks_AC13()
    {
        var b = await SetupAsync();
        var branch = BranchBuilder.Extra("B2");
        b.F.Db.Branches.Add(branch);
        b.F.Db.StockLocations.Add(BranchBuilder.Store(branch));
        await b.F.Db.SaveChangesAsync();
        await StockedAsync(b, cost: 80m, price: 90m);
        var limited = new BranchContext();
        limited.Set(branch.Id, new HashSet<Guid> { branch.Id, TestCompany.MainBranchId }, TestCompany.MainBranchId);
        await using var db = new SelloraDbContext(b.F.W.Options, TestCompany.Context, limited);
        var perms = new FakeEffectivePermissions("Inventory.Price");
        var service = new BulkPriceService(db, new PricingService(db, null, perms, b.F.W.Resolver), perms, b.F.W.Resolver);

        await Assert.ThrowsAsync<PriceAccessForbiddenException>(() => service.PreviewAsync(Over(25m), b.F.UserId));
        var run = await service.PreviewAsync(Over(25m, branch: branch.Id), b.F.UserId);

        Assert.Equal(branch.Id, run.BranchId);
    }

    [Fact]
    public async Task Apply_AProductThatFails_IsReportedFailed_AndTheOthersAreWritten_AC19()
    {
        var b = await SetupAsync();
        var broken = await StockedAsync(b, cost: 80m, price: 90m);
        var fine = await StockedAsync(b, cost: 40m, price: 45m);
        var batch = await b.Service.PreviewAsync(Over(25m), b.F.UserId);
        var line = await b.F.Db.PriceChangeBatchLines.SingleAsync(l => l.BatchId == batch.Id && l.ProductUnitId == broken.Unit.Id);
        line.ProductUnitId = Guid.NewGuid(); // the unit the line names is gone by the time it is applied
        await b.F.Db.SaveChangesAsync();

        var result = (await b.Service.ApplyAsync(batch.Id, false, b.F.UserId))!;

        Assert.Equal(1, result.Applied);
        Assert.Equal(line.ProductUnitId, Assert.Single(result.Failed).ProductUnitId);
        Assert.Equal(PriceChangeLineStatus.Failed, (await b.F.Db.PriceChangeBatchLines.AsNoTracking().SingleAsync(l => l.Id == line.Id)).Status);
        Assert.Equal(50m, (await b.F.Db.SellingPrices.AsNoTracking().SingleAsync(x => x.ProductUnitId == fine.Unit.Id && x.EffectiveTo == null)).Price);
        Assert.Equal(90m, (await b.F.Db.SellingPrices.AsNoTracking().SingleAsync(x => x.ProductUnitId == broken.Unit.Id && x.EffectiveTo == null)).Price);
    }

    [Fact]
    public async Task SinglePriceChange_LabelledRule_IsStoredAsRule_BulkIsRefused_AndPlainChangesAreManual_DQ8()
    {
        var b = await SetupAsync();
        var p = await StockedAsync(b, cost: 80m);

        await b.Pricing.SetPriceAsync(p.Unit.Id, 100m, PriceLevel.Retail, null, PriceChangeSource.Rule, b.F.UserId);
        var ex = await RejectedAsync(() => b.Pricing.SetPriceAsync(p.Unit.Id, 101m, PriceLevel.Retail, null, PriceChangeSource.Bulk, b.F.UserId));
        await b.Pricing.SetPriceAsync(p.Unit.Id, 102m, PriceLevel.Retail, null, b.F.UserId);

        Assert.Equal("source", ex.Field);
        Assert.Equal([PriceChangeSource.Rule, PriceChangeSource.Manual], (await b.F.Db.SellingPrices.AsNoTracking().OrderBy(x => x.EffectiveFrom).ToListAsync()).Select(x => x.ChangeSource!.Value));
        Assert.All(b.F.Db.AuditEvents.Where(e => e.Action == PriceAuditActions.Changed).AsEnumerable(), e => Assert.Contains("\"source\":", e.After));
    }

    [Fact]
    public async Task PricingGrid_ShowsTheLatestCostAndTheRuleSuggestion_WithoutChangingAPrice_AC6()
    {
        var b = await SetupAsync("Inventory.Price", "Inventory.View");
        var p = await StockedAsync(b, cost: 80m, price: 90m, mrp: 100m);
        var rule = await new MarkupRuleService(b.F.Db, new FakeEffectivePermissions("Inventory.Price")).CreateAsync(new MarkupRuleInput(b.Grocery.Id, null, null, 50m), b.F.UserId);
        var perms = new FakeEffectivePermissions("Inventory.Price", "Inventory.View");
        var controller = new PricingController(b.F.Db, b.Pricing, perms, b.F.W.Resolver);

        var result = (await controller.List(null, default)).Result as Microsoft.AspNetCore.Mvc.OkObjectResult;

        var row = Assert.Single((IReadOnlyList<PricingRowDto>)result!.Value!);
        Assert.Equal((80m, rule.Id, true), (row.LatestCostPerUnit, row.RuleId, row.RuleCappedAtMrp)); // 120 excl = 141.6 incl, capped at the MRP of 100
        Assert.Equal(84.74m, row.RulePrice);
        Assert.Equal(90m, row.CurrentPrice);
        Assert.Single(b.F.Db.SellingPrices);
        Assert.Equal(p.Unit.Id, row.ProductUnitId);
    }
}
