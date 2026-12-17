using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Controllers;
using Sellora.Api.Reports;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Domain.Payments;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Sales;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Pricing;

/// <summary>R3b: price levels, branch prices, the shared resolver, the cheaper-level check and the per-branch reorder level.</summary>
public class PriceLevelTests
{
    private static readonly DateOnly D = new(2026, 12, 10);
    private static readonly Guid Main = TestCompany.MainBranchId;

    private sealed record F(SelloraDbContext Db, SalesService Sales, PricingService Pricing, Customer Walkin, Customer Trade, Guid UserId, ProductUnit Pc, Product Product, DbContextOptions<SelloraDbContext> Options);

    private static async Task<F> SeedAsync(decimal? retail = 100m, bool stock = true)
    {
        var options = new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = TestCompany.NewDb(options);
        var user = TestUsers.Admin();
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST 0%", RatePercent = 0m };
        var inr = new Currency { Id = Guid.NewGuid(), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        var settings = new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "Sellora Mart", InvoicePrefix = "INV", BaseCurrencyId = inr.Id };
        var supplier = new Supplier { Id = Guid.NewGuid(), Name = "Annapoorna Traders", CurrencyId = inr.Id };
        var walkin = new Customer { Id = Guid.NewGuid(), Name = "Walk-in Customer", IsWalkIn = true };
        var trade = new Customer { Id = Guid.NewGuid(), Name = "Asha Stores", DefaultPriceLevel = PriceLevel.Wholesale };
        var pcUnit = TestUnits.Piece();
        db.AddRange(user.Role, user, tax, inr, settings, supplier, walkin, trade, pcUnit);
        await db.SaveChangesAsync();
        await TaxFixtures.UseAsCompanyDefaultAsync(db, tax);
        await TaxFixtures.EnablePurchasesAsync(db);

        var product = await new ProductService(db).CreateProductAsync(new UpsertProductInput("STN-PEN", "Ball Pen", null, null, pcUnit.Id, 10m,
            [new(null, pcUnit.Id, null, null, null, null, true, true, false, false, true, null)]));
        var pc = await db.ProductUnits.AsNoTracking().SingleAsync(u => u.ProductId == product.Id);
        var pricing = new PricingService(db, null, new FakeEffectivePermissions("Inventory.Price")); // company-level holder; the 3-argument overload used for the seed price is the unchecked one
        if (retail is { } price) await pricing.SetPriceAsync(pc.Id, price, user.Id);
        if (stock)
        {
            await new PurchaseService(db, new ExchangeRateService(db)).CreatePurchaseAsync(new CreatePurchaseInput(supplier.Id, D, null, null, PaymentMethod.Cash, 0,
                [new PurchaseLineInput(product.Id, pc.Id, 100m, 5m, 0, 0, null, null)]), user.Id);
        }
        return new F(db, new SalesService(db), pricing, walkin, trade, user.Id, pc, product, options);
    }

    private static Task<SalesInvoice> SellAsync(F f, Customer customer, decimal price, PriceLevel? level = null, bool canOverride = false, decimal qty = 1m) =>
        f.Sales.CreateSaleAsync(new CreateSaleInput(customer.Id, D, PaymentMethod.Cash, 0,
            [new SaleLineInput(f.Pc.ProductId, f.Pc.Id, qty, price, 0m)], CanOverridePrice: canOverride, PriceLevel: level), f.UserId);

    private static Task SetAsync(F f, decimal price, PriceLevel level, Guid? branch = null) => f.Pricing.SetPriceAsync(f.Pc.Id, price, level, branch, f.UserId);

    private static PricingService WithPermissions(F f, IEffectivePermissionService permissions) => new(f.Db, null, permissions);

    // ---- resolver: the four steps in order ----

    [Fact]
    public void Resolve_FollowsBranchLevel_CompanyLevel_BranchRetail_CompanyRetail_ThenNothing()
    {
        var unit = Guid.NewGuid();
        var other = Guid.NewGuid();
        var rows = new List<PriceResolver.OpenPrice>
        {
            new(unit, PriceLevel.Wholesale, Main, 88m), new(unit, PriceLevel.Wholesale, null, 90m),
            new(unit, PriceLevel.Retail, Main, 105m), new(unit, PriceLevel.Retail, null, 100m),
            new(unit, PriceLevel.Wholesale, other, 1m), // another branch's row is never used
        };

        Assert.Equal(new PriceResolver.Resolved(88m, PriceLevel.Wholesale, PriceScope.Branch), PriceResolver.Resolve(rows, PriceLevel.Wholesale, Main));
        rows.RemoveAt(0);
        Assert.Equal(new PriceResolver.Resolved(90m, PriceLevel.Wholesale, PriceScope.Company), PriceResolver.Resolve(rows, PriceLevel.Wholesale, Main));
        rows.RemoveAt(0);
        Assert.Equal(new PriceResolver.Resolved(105m, PriceLevel.Retail, PriceScope.Branch), PriceResolver.Resolve(rows, PriceLevel.Wholesale, Main));
        rows.RemoveAt(0);
        Assert.Equal(new PriceResolver.Resolved(100m, PriceLevel.Retail, PriceScope.Company), PriceResolver.Resolve(rows, PriceLevel.Wholesale, Main));
        Assert.Equal(new PriceResolver.Resolved(100m, PriceLevel.Retail, PriceScope.Company), PriceResolver.Resolve(rows, PriceLevel.Special, null));
        rows.RemoveAt(0);
        Assert.Null(PriceResolver.Resolve(rows.Where(r => r.BranchId == other), PriceLevel.Wholesale, Main));
    }

    // ---- sales: levels, branch scope, fallback ----

    [Fact]
    public async Task Sale_WholesaleCustomer_UsesTheWholesaleCompanyPrice_AndSnapshotsLevelAndScope()
    {
        var f = await SeedAsync();
        await SetAsync(f, 90m, PriceLevel.Wholesale);

        var invoice = await SellAsync(f, f.Trade, 90m);

        var line = Assert.Single(invoice.Lines);
        Assert.Equal((PriceLevel.Wholesale, PriceScope.Company, SalesLinePriceSource.List, 90m), (line.PriceLevel, line.PriceScope, line.PriceSource, line.ListUnitPrice));
        Assert.Equal(PriceLevel.Wholesale, invoice.PriceLevel);
    }

    [Fact]
    public async Task Sale_BranchPrice_WinsAtThatBranch_AndTheCompanyPriceStaysForTheOthers()
    {
        var f = await SeedAsync();
        await SetAsync(f, 105m, PriceLevel.Retail, Main);

        var stale = await Assert.ThrowsAsync<DomainValidationException>(() => SellAsync(f, f.Walkin, 100m));
        Assert.Contains(stale.Errors, e => e.Field == "lines[0].unitPrice" && e.Message.Contains("is now 105.00"));

        var line = Assert.Single((await SellAsync(f, f.Walkin, 105m)).Lines);
        Assert.Equal((PriceLevel.Retail, PriceScope.Branch), (line.PriceLevel, line.PriceScope));

        // AC-5: the branch price removed -> the company price again; the company row was never touched (AC-16).
        await f.Pricing.ClearPriceAsync(f.Pc.Id, PriceLevel.Retail, Main, f.UserId);
        var after = Assert.Single((await SellAsync(f, f.Walkin, 100m)).Lines);
        Assert.Equal((PriceLevel.Retail, PriceScope.Company), (after.PriceLevel, after.PriceScope));
    }

    [Fact]
    public async Task Sale_LevelWithoutAPrice_FallsBackToRetail_AndRecordsTheLevelActuallyUsed()
    {
        var f = await SeedAsync();

        var line = Assert.Single((await SellAsync(f, f.Trade, 100m)).Lines); // Wholesale customer, Retail price only

        Assert.Equal((PriceLevel.Retail, PriceScope.Company), (line.PriceLevel, line.PriceScope));
    }

    [Fact]
    public async Task Sale_NoPriceAtAnyLevel_KeepsTheR3aPath_NoLevelOnTheLine()
    {
        var f = await SeedAsync(retail: null);

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => SellAsync(f, f.Walkin, 50m));
        Assert.Contains(ex.Errors, e => e.Field == "lines[0].productUnitId" && e.Message.Contains("has no price"));

        // With the permission the manual price is accepted as before (R3a-OQ4): source Manual, no level, no scope.
        var manual = await f.Sales.CreateSaleAsync(new CreateSaleInput(f.Walkin.Id, D, PaymentMethod.Cash, 0,
            [new SaleLineInput(f.Pc.ProductId, f.Pc.Id, 1m, 50m, 0m, OverridePrice: true)], CanOverridePrice: true), f.UserId);
        var line = Assert.Single(manual.Lines);
        Assert.Equal((SalesLinePriceSource.Manual, null, null), (line.PriceSource, line.PriceLevel, line.PriceScope));
    }

    [Fact]
    public async Task Sale_WalkInCustomer_AlwaysBillsAtRetail_EvenWithAStoredWholesaleLevel()
    {
        var f = await SeedAsync();
        await SetAsync(f, 90m, PriceLevel.Wholesale);
        f.Walkin.DefaultPriceLevel = PriceLevel.Wholesale; // the DB CHECK forbids it; the service must not trust it either
        await f.Db.SaveChangesAsync();

        var invoice = await SellAsync(f, f.Walkin, 100m);

        Assert.Equal(PriceLevel.Retail, invoice.PriceLevel);
        Assert.Equal(PriceLevel.Retail, invoice.Lines.Single().PriceLevel);
    }

    [Fact]
    public async Task Sale_OnlyCompanyRetailPrices_BehavesAsBefore()
    {
        var f = await SeedAsync();

        var invoice = await SellAsync(f, f.Walkin, 100m);

        Assert.Equal(PriceLevel.Retail, invoice.PriceLevel);
        var line = invoice.Lines.Single();
        Assert.Equal((100m, false, PriceScope.Company), (line.UnitPrice, line.PriceOverridden, line.PriceScope));
    }

    // ---- cheaper-level check (OQ4 / DQ2) ----

    [Fact]
    public async Task Sale_ACheaperLevelThanTheDefault_NeedsPriceOverride_PerLineByActualPrice()
    {
        var f = await SeedAsync();
        await SetAsync(f, 90m, PriceLevel.Wholesale);
        await SetAsync(f, 120m, PriceLevel.Special);

        // Retail customer asking for Wholesale: 90 < 100 -> refused without the permission, allowed with it.
        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => SellAsync(f, f.Walkin, 90m, PriceLevel.Wholesale));
        Assert.Contains(ex.Errors, e => e.Field == "priceLevel" && e.Message == "You are not allowed to bill Walk-in Customer at Wholesale prices.");
        Assert.Equal(PriceLevel.Wholesale, (await SellAsync(f, f.Walkin, 90m, PriceLevel.Wholesale, canOverride: true)).PriceLevel);

        // A dearer level is not cheaper: no permission needed.
        Assert.Equal(PriceLevel.Special, (await SellAsync(f, f.Walkin, 120m, PriceLevel.Special)).PriceLevel);
    }

    [Fact]
    public async Task Sale_ALevelWhosePriceIsNotLowerForTheLine_NeedsNoOverride()
    {
        var f = await SeedAsync();
        await SetAsync(f, 100m, PriceLevel.Wholesale); // same as Retail: not cheaper, so a Retail customer may be billed at Wholesale

        Assert.Equal(PriceLevel.Wholesale, (await SellAsync(f, f.Walkin, 100m, PriceLevel.Wholesale)).PriceLevel);
    }

    // ---- pricing service ----

    [Fact]
    public async Task SetPrice_ClosesOnlyTheRowOfTheSameUnitLevelAndBranch()
    {
        var f = await SeedAsync();
        await SetAsync(f, 90m, PriceLevel.Wholesale);
        await SetAsync(f, 105m, PriceLevel.Retail, Main);

        await SetAsync(f, 110m, PriceLevel.Retail);

        var open = await f.Db.SellingPrices.Where(p => p.EffectiveTo == null).ToListAsync();
        Assert.Equal(3, open.Count);
        Assert.Equal(110m, open.Single(p => p.PriceLevel == PriceLevel.Retail && p.BranchId == null).Price);
        Assert.Equal(105m, open.Single(p => p.BranchId == Main).Price);
        Assert.Equal(90m, open.Single(p => p.PriceLevel == PriceLevel.Wholesale).Price);
        Assert.Equal(2, await f.Db.SellingPrices.CountAsync(p => p.PriceLevel == PriceLevel.Retail && p.BranchId == null));
        Assert.Equal(4, await f.Db.AuditEvents.CountAsync(a => a.Action == PriceAuditActions.Changed)); // every set is audited: the seed Retail price plus these three
    }

    [Fact]
    public async Task ClearPrice_CompanyRetailIsRefused_OthersCloseAndAClearIsIdempotent()
    {
        var f = await SeedAsync();
        await SetAsync(f, 90m, PriceLevel.Wholesale);

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => f.Pricing.ClearPriceAsync(f.Pc.Id, PriceLevel.Retail, null, f.UserId));
        Assert.Contains(ex.Errors, e => e.Field == "level" && e.Message == "The company Retail price cannot be removed.");

        await f.Pricing.ClearPriceAsync(f.Pc.Id, PriceLevel.Wholesale, null, f.UserId);
        await f.Pricing.ClearPriceAsync(f.Pc.Id, PriceLevel.Wholesale, null, f.UserId); // nothing open: no error

        Assert.DoesNotContain(await f.Db.SellingPrices.Where(p => p.EffectiveTo == null).ToListAsync(), p => p.PriceLevel == PriceLevel.Wholesale);
        Assert.Equal(1, await f.Db.AuditEvents.CountAsync(a => a.Action == PriceAuditActions.Cleared));
    }

    [Fact]
    public async Task SetPrice_ForAnUnknownOrInactiveBranch_IsRejectedOnBranchId()
    {
        var f = await SeedAsync();
        var closed = BranchBuilder.Extra("CLS", active: false);
        f.Db.Branches.Add(closed);
        await f.Db.SaveChangesAsync();

        foreach (var branch in new[] { Guid.NewGuid(), closed.Id })
        {
            var ex = await Assert.ThrowsAsync<DomainValidationException>(() => SetAsync(f, 105m, PriceLevel.Retail, branch));
            Assert.Contains(ex.Errors, e => e.Field == "branchId" && e.Message == "Select a valid, active branch.");
        }
    }

    [Fact]
    public async Task SetPrice_CompanyPriceNeedsCompanyLevelInventoryPrice_AndBranchPriceNeedsItAtThatBranch()
    {
        var f = await SeedAsync();
        var other = BranchBuilder.Extra("BLR");
        f.Db.Branches.Add(other);
        await f.Db.SaveChangesAsync();
        var atMain = WithPermissions(f, FakeScopedPermissions.AtBranch(Main, "Inventory.Price"));

        // DQ1: a branch-scoped pricing user cannot touch the company price.
        await Assert.ThrowsAsync<PriceAccessForbiddenException>(() => atMain.SetPriceAsync(f.Pc.Id, 99m, PriceLevel.Retail, null, f.UserId));
        await Assert.ThrowsAsync<PriceAccessForbiddenException>(() => atMain.ClearPriceAsync(f.Pc.Id, PriceLevel.Wholesale, null, f.UserId));
        // ... nor another branch's price, though the branch itself is usable.
        await Assert.ThrowsAsync<PriceAccessForbiddenException>(() => atMain.SetPriceAsync(f.Pc.Id, 99m, PriceLevel.Retail, other.Id, f.UserId));
        // ... but their own branch's price is fine.
        await atMain.SetPriceAsync(f.Pc.Id, 105m, PriceLevel.Retail, Main, f.UserId);
        Assert.Equal(105m, (await f.Db.SellingPrices.SingleAsync(p => p.BranchId == Main && p.EffectiveTo == null)).Price);

        // A company-level holder may do both; without any permission service the check fails closed.
        var company = WithPermissions(f, new FakeEffectivePermissions("Inventory.Price"));
        await company.SetPriceAsync(f.Pc.Id, 101m, PriceLevel.Retail, null, f.UserId);
        await Assert.ThrowsAsync<PriceAccessForbiddenException>(() => new PricingService(f.Db).SetPriceAsync(f.Pc.Id, 99m, PriceLevel.Retail, null, f.UserId));
        Assert.Equal(101m, (await f.Db.SellingPrices.SingleAsync(p => p.BranchId == null && p.EffectiveTo == null)).Price);
    }

    // ---- per-branch reorder level ----

    private static ProductBranchSettingService Settings(F f, params string[] codes) => new(f.Db, new FakeEffectivePermissions(codes));

    [Fact]
    public async Task SetReorderLevel_ValidatesUpsertsAndClears_WithAnAuditTrail()
    {
        var f = await SeedAsync();
        var service = Settings(f, "Inventory.Edit");

        var negative = await Assert.ThrowsAsync<DomainValidationException>(() => service.SetReorderLevelAsync(f.Product.Id, Main, -1m, f.UserId));
        Assert.Contains(negative.Errors, e => e.Field == "reorderLevel" && e.Message == "Reorder level cannot be negative.");
        var decimals = await Assert.ThrowsAsync<DomainValidationException>(() => service.SetReorderLevelAsync(f.Product.Id, Main, 1.2345m, f.UserId));
        Assert.Contains(decimals.Errors, e => e.Field == "reorderLevel" && e.Message == "Reorder level can have at most 3 decimal places.");

        await service.SetReorderLevelAsync(f.Product.Id, Main, 20m, f.UserId);
        await service.SetReorderLevelAsync(f.Product.Id, Main, 0m, f.UserId);   // explicit 0 = no alert, not "unset"
        Assert.Equal(0m, (await f.Db.ProductBranchSettings.SingleAsync()).ReorderLevel);
        await service.SetReorderLevelAsync(f.Product.Id, Main, null, f.UserId); // null = inherit
        Assert.Null((await f.Db.ProductBranchSettings.SingleAsync()).ReorderLevel);
        Assert.Equal(3, await f.Db.AuditEvents.CountAsync(a => a.Action == PriceAuditActions.BranchSettingChanged));

        await Assert.ThrowsAsync<ProductBranchSettingForbiddenException>(() => Settings(f, "Inventory.View").SetReorderLevelAsync(f.Product.Id, Main, 5m, f.UserId));
        Assert.Null(await service.SetReorderLevelAsync(Guid.NewGuid(), Main, 5m, f.UserId));
    }

    private static async Task SeedStockAtMainAsync(F f)
    {
        var store = await f.Db.StockLocations.AsNoTracking().FirstAsync(l => l.BranchId == Main);
        f.Db.StockItems.Add(new StockItem { StockLocationId = store.Id, ProductId = f.Product.Id, QuantityOnHand = 15m, AverageCost = 5m });
        await f.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task ReorderLevel_BranchLevelOverridesTheProductLevel_ZeroMeansNoAlert_AndTheStockReportAgrees()
    {
        var f = await SeedAsync(stock: false); // product level 10
        await SeedStockAtMainAsync(f);
        var branch = new BranchContext();
        branch.Set(Main, null);
        await using var db = new SelloraDbContext(f.Options, TestCompany.Context, branch);

        async Task<(int Alerts, StockStatus Status)> ReadAsync()
        {
            var dashboard = (DashboardDtoOf(await new DashboardController(db, new FakeEffectivePermissions("Inventory.View"), branch).Get(default)));
            var visibility = await StockVisibility.LoadForBalancesAsync(db, new FakeEffectivePermissions("Inventory.View"), "Inventory.View", default);
            var page = await new StockReportQueries(db).OverviewAsync(visibility, new StockReportFilter(null, null, null, null, null, null), 1, 50, default);
            return (dashboard.LowStockItems!.Count, page.Items.Single().Status);
        }

        Assert.Equal((0, StockStatus.Normal), await ReadAsync());           // 15 vs the product level 10

        db.ProductBranchSettings.Add(new ProductBranchSetting { Id = Guid.NewGuid(), CompanyId = TestCompany.DefaultId, ProductId = f.Product.Id, BranchId = Main, ReorderLevel = 20m });
        await db.SaveChangesAsync();
        Assert.Equal((1, StockStatus.Low), await ReadAsync());              // 15 vs the branch level 20: same answer on both screens (AC-18)

        (await db.ProductBranchSettings.SingleAsync()).ReorderLevel = 0m;
        await db.SaveChangesAsync();
        Assert.Equal((0, StockStatus.Normal), await ReadAsync());           // explicit 0 = no alert

        (await db.ProductBranchSettings.SingleAsync()).ReorderLevel = null;
        await db.SaveChangesAsync();
        Assert.Equal((0, StockStatus.Normal), await ReadAsync());           // cleared = the product level again

        (await db.ProductBranchSettings.SingleAsync()).BranchId = Guid.NewGuid(); // another branch's setting is ignored
        (await db.ProductBranchSettings.SingleAsync()).ReorderLevel = 20m;
        await db.SaveChangesAsync();
        Assert.Equal((0, StockStatus.Normal), await ReadAsync());
    }

    // ---- AC gaps: override rules on resolved prices, MRP, snapshots, returns, stock, seeding ----

    private static Task<SalesInvoice> SellLineAsync(F f, Customer customer, SaleLineInput line, bool canOverride = false, PriceLevel? level = null) =>
        f.Sales.CreateSaleAsync(new CreateSaleInput(customer.Id, D, PaymentMethod.Cash, 0, [line], CanOverridePrice: canOverride, PriceLevel: level), f.UserId);

    private static SaleLineInput LineAt(F f, decimal price, bool overridePrice = false, string? reason = null, decimal qty = 1m) =>
        new(f.Pc.ProductId, f.Pc.Id, qty, price, 0m, OverridePrice: overridePrice, AboveMrpReason: reason);

    [Fact]
    public async Task Sale_BelowTheResolvedBranchLevelPrice_NeedsPriceOverride_AndTheLineIsFlaggedWithTheListPrice() // AC-9
    {
        var f = await SeedAsync();
        await SetAsync(f, 88m, PriceLevel.Wholesale, Main);

        var denied = await Assert.ThrowsAsync<DomainValidationException>(() => SellLineAsync(f, f.Trade, LineAt(f, 80m, overridePrice: true)));
        Assert.Contains(denied.Errors, e => e.Field == "lines[0].unitPrice" && e.Message.Contains("not allowed to change the price"));
        Assert.Empty(f.Db.SalesInvoices);

        var line = Assert.Single((await SellLineAsync(f, f.Trade, LineAt(f, 80m, overridePrice: true), canOverride: true)).Lines);
        Assert.Equal((80m, 88m, true, PriceLevel.Wholesale, PriceScope.Branch), (line.UnitPrice, line.ListUnitPrice, line.PriceOverridden, line.PriceLevel, line.PriceScope));
    }

    [Fact]
    public async Task Sale_AtABranchPriceAboveTheMrp_FollowsTheR3aRules() // AC-10
    {
        var f = await SeedAsync(stock: false);
        var supplier = await f.Db.Suppliers.AsNoTracking().FirstAsync();
        await new PurchaseService(f.Db, new ExchangeRateService(f.Db)).CreatePurchaseAsync(new CreatePurchaseInput(supplier.Id, D, null, null, PaymentMethod.Cash, 0,
            [new PurchaseLineInput(f.Pc.ProductId, f.Pc.Id, 10m, 5m, 0, 0, null, 100m)]), f.UserId);
        await SetAsync(f, 120m, PriceLevel.Retail, Main);   // the branch price is above the MRP of 100: the price setup only warns, the till enforces

        var plain = await Assert.ThrowsAsync<DomainValidationException>(() => SellLineAsync(f, f.Walkin, LineAt(f, 120m)));
        Assert.Contains(plain.Errors, e => e.Field == "lines[0].unitPrice" && e.Message.Contains("above its MRP"));

        var noReason = await Assert.ThrowsAsync<DomainValidationException>(() => SellLineAsync(f, f.Walkin, LineAt(f, 120m), canOverride: true));
        Assert.Contains(noReason.Errors, e => e.Field == "lines[0].aboveMrpReason");

        var line = Assert.Single((await SellLineAsync(f, f.Walkin, LineAt(f, 120m, reason: "festival stock"), canOverride: true)).Lines);
        Assert.Equal((true, "festival stock", 120m, PriceScope.Branch), (line.AboveMrp, line.AboveMrpReason, line.ListUnitPrice, line.PriceScope));

        (await f.Db.BusinessSettings.SingleAsync()).BlockSalesAboveMrp = true;
        await f.Db.SaveChangesAsync();
        var blocked = await Assert.ThrowsAsync<DomainValidationException>(() => SellLineAsync(f, f.Walkin, LineAt(f, 120m, reason: "festival stock"), canOverride: true));
        Assert.Contains(blocked.Errors, e => e.Field == "lines[0].unitPrice" && e.Message.Contains("is blocked"));
    }

    [Fact]
    public async Task SavedInvoice_KeepsItsLevelScopeAndPrice_WhenPricesAndTheCustomerLevelChangeLater() // AC-12
    {
        var f = await SeedAsync();
        await SetAsync(f, 90m, PriceLevel.Wholesale);
        var invoice = await SellAsync(f, f.Trade, 90m);

        await SetAsync(f, 70m, PriceLevel.Wholesale, Main);
        await SetAsync(f, 120m, PriceLevel.Retail);
        f.Trade.DefaultPriceLevel = PriceLevel.Special;
        await f.Db.SaveChangesAsync();

        f.Db.ChangeTracker.Clear();   // read it back from the store, not from the tracked graph
        var saved = await f.Db.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == invoice.Id);
        var line = Assert.Single(saved.Lines);
        Assert.Equal((PriceLevel.Wholesale, PriceLevel.Wholesale, PriceScope.Company, 90m, 90m), (saved.PriceLevel, line.PriceLevel, line.PriceScope, line.UnitPrice, line.ListUnitPrice));
    }

    [Fact]
    public async Task SalesReturn_CreditsTheOriginalLinePrice_WhateverThePricesAreNow() // AC-13
    {
        var f = await SeedAsync();
        await SetAsync(f, 90m, PriceLevel.Wholesale);
        var invoice = await SellAsync(f, f.Trade, 90m);
        await SetAsync(f, 50m, PriceLevel.Wholesale);
        await SetAsync(f, 40m, PriceLevel.Retail, Main);

        var credit = await f.Sales.CreateReturnAsync(new CreateSaleReturnInput(invoice.Id, D, "damaged", [new SaleReturnLineInput(invoice.Lines.Single().Id, null, 1m)]), f.UserId);

        Assert.Equal(90m, credit.Total);
    }

    [Fact]
    public async Task Sale_StockAndBatchQuantitiesAreIdentical_WhateverThePriceSource() // AC-24
    {
        var f = await SeedAsync();
        await SetAsync(f, 105m, PriceLevel.Retail, Main);
        await SetAsync(f, 90m, PriceLevel.Wholesale);

        await SellAsync(f, f.Walkin, 105m, qty: 2m);   // branch price
        await SellAsync(f, f.Trade, 90m, qty: 2m);     // company wholesale price
        await SellAsync(f, f.Trade, 105m, qty: 2m, level: PriceLevel.Retail);   // another level, dearer than the default: no override needed, still the same stock effect

        var sales = await f.Db.StockMovements.Where(m => m.Type == StockMovementType.Sale).ToListAsync();
        Assert.Equal([-2m, -2m, -2m], sales.Select(m => m.QuantityBaseUnits).ToArray());
        Assert.Equal(94m, (await f.Db.StockItems.SingleAsync(s => s.ProductId == f.Product.Id)).QuantityOnHand);
        Assert.Equal(94m, await f.Db.PurchaseBatches.Where(b => b.ProductId == f.Product.Id).SumAsync(b => b.RemainingBaseQty));
    }

    [Fact]
    public async Task PriceLevelSeeder_AddsTheThreeLabelsForANewCompany_AndEnsureIsIdempotentAndKeepsRenamedLabels()
    {
        var f = await SeedAsync();
        var company = TestCompany.DefaultId;   // a context only writes its own company
        PriceLevelSeeder.AddFor(f.Db, company);
        await f.Db.SaveChangesAsync();
        Assert.Equal(["Retail", "Wholesale", "Special"], (await f.Db.PriceLevels.Where(l => l.CompanyId == company).OrderBy(l => l.SortOrder).ToListAsync()).Select(l => l.Name).ToArray());

        var existing = await f.Db.PriceLevels.SingleAsync(l => l.CompanyId == company && l.Code == PriceLevel.Wholesale);
        existing.Name = "Trade";
        f.Db.PriceLevels.Remove(await f.Db.PriceLevels.SingleAsync(l => l.CompanyId == company && l.Code == PriceLevel.Special));
        await f.Db.SaveChangesAsync();

        await PriceLevelSeeder.EnsureAsync(f.Db, company, default);
        await PriceLevelSeeder.EnsureAsync(f.Db, company, default);

        var labels = await f.Db.PriceLevels.Where(l => l.CompanyId == company).OrderBy(l => l.SortOrder).ToListAsync();
        Assert.Equal(["Retail", "Trade", "Special"], labels.Select(l => l.Name).ToArray());
    }

    [Fact]
    public void Resolve_ZeroIsAPrice_AndANullBranchSeesNoBranchRows()
    {
        var unit = Guid.NewGuid();
        var rows = new[] { new PriceResolver.OpenPrice(unit, PriceLevel.Retail, Main, 0m), new PriceResolver.OpenPrice(unit, PriceLevel.Retail, null, 100m) };

        Assert.Equal(new PriceResolver.Resolved(0m, PriceLevel.Retail, PriceScope.Branch), PriceResolver.Resolve(rows, PriceLevel.Retail, Main));   // a free item is not "no price"
        Assert.Equal(new PriceResolver.Resolved(100m, PriceLevel.Retail, PriceScope.Company), PriceResolver.Resolve(rows, PriceLevel.Retail, null));
        Assert.Null(PriceResolver.Resolve([], PriceLevel.Retail, Main));
    }

    private static Sellora.Api.Contracts.DashboardDto DashboardDtoOf(ActionResult<Sellora.Api.Contracts.DashboardDto> result) =>
        (Sellora.Api.Contracts.DashboardDto)Assert.IsType<OkObjectResult>(result.Result).Value!;
}
