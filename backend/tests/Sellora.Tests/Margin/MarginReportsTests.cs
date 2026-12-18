using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Reports;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Pricing;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;
using static Sellora.Tests.Margin.MarginFixture;

namespace Sellora.Tests.Margin;

/// <summary>R3c reports: the price-change history from SellingPrices rows (AC-20..AC-26, E10) and the cost-variance report with the profit summary field (AC-37).</summary>
public class MarginReportsTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private sealed record R(MarginFixture F, PricingService Pricing, Guid Admin, ProductUnit Unit, Product Product);

    private static async Task<R> SetupAsync()
    {
        var f = await MarginFixture.CreateAsync();
        var perms = new FakeEffectivePermissions("Inventory.Price");
        var p = await f.ProductAsync();
        return new R(f, new PricingService(f.Db, null, perms, f.W.Resolver), f.UserId, p.Unit, p.Product);
    }

    private static PriceChangeReportFilter Filter(DateOnly? from = null, DateOnly? to = null, Guid? product = null, PriceLevel? level = null, Guid? branch = null, string? scope = null,
        Guid? user = null, string? source = null, Guid? batch = null) =>
        new(from ?? Today.AddDays(-1), to ?? Today.AddDays(1), product, null, null, level, branch, scope, user, source, batch);

    private static async Task<IReadOnlyList<PriceChangeRowDto>> RunAsync(R r, PriceChangeReportFilter filter, bool company = true, IReadOnlyList<Guid>? branches = null) =>
        (await new MarginReportQueries(r.F.Db).PriceChangesAsync(filter, company, branches, 1, 100, default)).Items;

    private static async Task SetAsync(R r, decimal price, PriceLevel level = PriceLevel.Retail, Guid? branch = null, PriceChangeSource source = PriceChangeSource.Manual)
    {
        await r.Pricing.SetPriceAsync(r.Unit.Id, price, level, branch, source, r.Admin);
        await Task.Delay(5); // distinct instants: a change closes and opens at the same one
    }

    [Fact]
    public async Task Report_ShowsEachChangeWithOldAndNewPrice_NewestFirst_AC20()
    {
        var r = await SetupAsync();
        await SetAsync(r, 100m);
        await SetAsync(r, 110m);
        await SetAsync(r, 99m, source: PriceChangeSource.Rule);

        var rows = await RunAsync(r, Filter());

        Assert.Equal<(decimal, decimal?, string)>([(99m, 110m, "Rule"), (110m, 100m, "Manual"), (100m, null, "Manual")], rows.Select(x => (x.NewPrice!.Value, x.OldPrice, x.Source)));
        Assert.Equal(-10.00m, rows[0].ChangePercent);
        Assert.All(rows, x => { Assert.Equal(("company", r.F.UserId, r.Product.Id), (x.Scope, x.UserId, x.ProductId)); Assert.NotEmpty(x.UserName); Assert.False(x.Cleared); });
    }

    [Fact]
    public async Task Report_AClearedPrice_IsARowWithTheOldPriceAndNoNewPrice_AC21()
    {
        var r = await SetupAsync();
        await SetAsync(r, 100m);
        await SetAsync(r, 90m, PriceLevel.Wholesale);
        await r.Pricing.ClearPriceAsync(r.Unit.Id, PriceLevel.Wholesale, null, r.Admin);

        var rows = await RunAsync(r, Filter(level: PriceLevel.Wholesale));

        var clear = rows[0];
        Assert.Equal((true, 90m, null, "company"), (clear.Cleared, clear.OldPrice, clear.NewPrice, clear.Scope));
        Assert.Equal(r.F.UserId, clear.UserId);
        Assert.Equal(2, rows.Count); // the set and the clear
        Assert.Single(await RunAsync(r, Filter(level: PriceLevel.Retail)));
    }

    [Fact]
    public async Task Report_ReplacingAPrice_IsNotAlsoAClear()
    {
        var r = await SetupAsync();
        await SetAsync(r, 100m);
        await SetAsync(r, 110m);

        Assert.DoesNotContain(await RunAsync(r, Filter()), x => x.Cleared);
    }

    [Fact]
    public async Task Report_FiltersByLevelAndBranch_AC22()
    {
        var r = await SetupAsync();
        var branch = BranchBuilder.Extra("B1");
        r.F.Db.Branches.Add(branch);
        r.F.Db.StockLocations.Add(BranchBuilder.Store(branch));
        await r.F.Db.SaveChangesAsync();
        await SetAsync(r, 100m);
        await SetAsync(r, 90m, PriceLevel.Wholesale);
        await SetAsync(r, 95m, PriceLevel.Wholesale, branch.Id);
        await SetAsync(r, 105m, PriceLevel.Retail, branch.Id);

        var rows = await RunAsync(r, Filter(level: PriceLevel.Wholesale, branch: branch.Id));

        var row = Assert.Single(rows);
        Assert.Equal((95m, "branch", branch.Id), (row.NewPrice, row.Scope, row.BranchId));
        Assert.Equal(2, (await RunAsync(r, Filter(scope: "branch"))).Count);
        Assert.Equal(2, (await RunAsync(r, Filter(scope: "company"))).Count);
    }

    [Fact]
    public async Task Report_ABranchScopedReader_SeesOnlyItsBranches_AndCompanyRowsOnlyWhenAllowed_AC23()
    {
        var r = await SetupAsync();
        var b1 = BranchBuilder.Extra("B1");
        var b2 = BranchBuilder.Extra("B2");
        r.F.Db.Branches.AddRange(b1, b2);
        r.F.Db.StockLocations.AddRange(BranchBuilder.Store(b1), BranchBuilder.Store(b2));
        await r.F.Db.SaveChangesAsync();
        await SetAsync(r, 100m);
        await SetAsync(r, 95m, PriceLevel.Retail, b1.Id);
        await SetAsync(r, 96m, PriceLevel.Retail, b2.Id);

        var branchOnly = await RunAsync(r, Filter(), company: false, branches: [b1.Id]);
        var withCompany = await RunAsync(r, Filter(), company: true, branches: [b1.Id]);

        Assert.Equal([b1.Id], branchOnly.Select(x => x.BranchId!.Value));
        Assert.Equal(2, withCompany.Count);
        Assert.DoesNotContain(withCompany, x => x.BranchId == b2.Id);
    }

    [Fact]
    public async Task Report_RowsFromBeforeR3c_ShowAsManualEarlier_WithoutAnError_AC24_E10()
    {
        var r = await SetupAsync();
        var old = new SellingPrice { Id = Guid.NewGuid(), ProductUnitId = r.Unit.Id, Price = 50m, CreatedByUserId = r.Admin, EffectiveFrom = DateTimeOffset.UtcNow.AddHours(-2), ChangeSource = null };
        r.F.Db.SellingPrices.Add(old);
        await r.F.Db.SaveChangesAsync();

        var rows = await RunAsync(r, Filter());

        Assert.Equal(("ManualEarlier", null, (decimal?)50m), (rows.Single().Source, rows.Single().OldPrice, rows.Single().NewPrice));
        Assert.Single(await RunAsync(r, Filter(source: "Manual"))); // earlier rows count as manual
        Assert.Empty(await RunAsync(r, Filter(source: "Bulk")));
    }

    [Fact]
    public async Task Report_FiltersByBatchSourceUserAndProduct_AC26()
    {
        var r = await SetupAsync();
        var perms = new FakeEffectivePermissions("Inventory.Price");
        var bulk = new BulkPriceService(r.F.Db, r.Pricing, perms, r.F.W.Resolver);
        await r.F.BuyAsync([Line((r.Product, r.Unit), 10, 80m)]);
        await SetAsync(r, 90m);
        var batch = await bulk.PreviewAsync(new BulkPreviewInput(PriceLevel.Retail, null, PriceChangeMethod.OverCost, 25m, null, null, new BulkFilters(), "Festival"), r.Admin);
        await bulk.ApplyAsync(batch.Id, false, r.Admin);

        var byBatch = await RunAsync(r, Filter(batch: batch.Id));
        var bulkRows = await RunAsync(r, Filter(source: "Bulk"));

        var row = Assert.Single(byBatch);
        Assert.Equal((batch.Id, "Bulk", "Festival", 90m, 100m), (row.BatchId, row.Source, row.Reason, row.OldPrice, row.NewPrice));
        Assert.Single(bulkRows);
        Assert.Equal(2, (await RunAsync(r, Filter(product: r.Product.Id))).Count);
        Assert.Empty(await RunAsync(r, Filter(user: Guid.NewGuid())));
        Assert.Empty(await RunAsync(r, Filter(product: Guid.NewGuid())));
    }

    [Fact]
    public async Task Report_OnlyRowsInTheDateRange_AreShown()
    {
        var r = await SetupAsync();
        await SetAsync(r, 100m);

        Assert.Empty(await RunAsync(r, Filter(Today.AddDays(-10), Today.AddDays(-5))));
        Assert.Single(await RunAsync(r, Filter(Today, Today)));
    }

    [Theory]
    [InlineData(0, 92, true)]
    [InlineData(0, 93, false)]
    public void ValidateRange_AtMost92Days_AC25(int from, int span, bool ok)
    {
        var start = new DateOnly(2026, 1, 1).AddDays(from);
        var end = start.AddDays(span - 1);

        if (ok) MarginReportQueries.ValidateRange(start, end);
        else Assert.Equal("dateTo", Assert.Throws<DomainValidationException>(() => MarginReportQueries.ValidateRange(start, end)).Field);
    }

    [Fact]
    public void ValidateRange_RequiresBothDates_AndAnOrderedRange()
    {
        Assert.Equal("dateFrom", Assert.Throws<DomainValidationException>(() => MarginReportQueries.ValidateRange(null, Today)).Field);
        Assert.Equal("dateTo", Assert.Throws<DomainValidationException>(() => MarginReportQueries.ValidateRange(Today, null)).Field);
        Assert.Equal("dateTo", Assert.Throws<DomainValidationException>(() => MarginReportQueries.ValidateRange(Today, Today.AddDays(-1))).Field);
    }

    [Fact]
    public async Task CostVarianceReport_ListsTheRowsWithATotal_AndFiltersBySourceType()
    {
        var f = await MarginFixture.CreateAsync();
        var p = await f.ProductAsync();
        var purchase = await f.BuyAsync([Line(p, 100, 10m)]);
        await f.SellAsync(p, 40);
        await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId);
        await f.Purchases.CreateReturnAsync(new Sellora.Domain.Purchasing.CreatePurchaseReturnInput(purchase.Id, D, null, [new Sellora.Domain.Purchasing.PurchaseReturnLineInput(purchase.Lines.Single().Id, null, 10m)]), f.UserId);
        var queries = new MarginReportQueries(f.Db);

        var all = await queries.CostVariancesAsync(new CostVarianceReportFilter(null, null, null, null, null), 1, 20, default);
        var landed = await queries.CostVariancesAsync(new CostVarianceReportFilter(null, null, null, null, CostVarianceSourceType.LandedCost), 1, 20, default);

        Assert.Equal(2, all.Page.Total);
        Assert.Equal(20m + 5m, all.TotalAmount); // 20 landed-cost variance, 10 x (10.5 - 10) on the return
        Assert.Equal((1, 20m), (landed.Page.Total, landed.TotalAmount));
        Assert.All(all.Page.Items, row => Assert.Equal(p.Product.Name, row.ProductName));
    }

    [Fact]
    public async Task ProfitSummary_ShowsTheCostVariance_AndLeavesCogsUnchanged_AC37()
    {
        var f = await MarginFixture.CreateAsync();
        var p = await f.ProductAsync();
        var purchase = await f.BuyAsync([Line(p, 100, 10m)]);
        await f.SellAsync(p, 40);
        var queries = new TradeReportQueries(f.Db);
        var before = await queries.ProfitAsync(new ProfitReportFilter(null, null, null), default);

        await f.Adjustments.CreateAsync(purchase.Id, await f.ChargeAsync(50m), f.UserId);
        var after = await queries.ProfitAsync(new ProfitReportFilter(null, null, null), default);

        Assert.Equal((400m, 0m), (before.CostOfGoodsSold, before.CostVariance));
        Assert.Equal((400m, 20m), (after.CostOfGoodsSold, after.CostVariance));
        Assert.Equal(before.GrossProfit, after.GrossProfit);
    }
}
