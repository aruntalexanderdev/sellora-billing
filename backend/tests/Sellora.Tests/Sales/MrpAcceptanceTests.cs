using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Domain.Printing;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Sales;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Infrastructure.Services.Printing;
using Sellora.Infrastructure.Services.Printing.Builders;
using Sellora.Infrastructure.Services.Printing.Pdf;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Sales;

/// <summary>R3a acceptance gaps not covered by <see cref="MrpTests"/>: master MRP validation and edits (AC-2, AC-5), the master fallback (AC-6), the line at, below and above the MRP (AC-9, AC-16),
/// the return refund (AC-20), the pricing grid flag (AC-21), print and snapshot stability (AC-19, AC-23, AC-24) and the new defaults (AC-15, AC-25).</summary>
public class MrpAcceptanceTests
{
    private static readonly DateOnly D = new(2026, 12, 10);

    private sealed record F(
        SelloraDbContext Db, SalesService Sales, PurchaseService Purchases, StockAdjustmentService Adjustments, ProductService Products, PricingService Pricing,
        Customer Customer, Guid UserId, ProductUnit Pc, ProductUnit Box, Product Product, Unit PcUnit, Unit BoxUnit);

    private static ProductUnitInputItem[] Rows(Unit pcUnit, Unit boxUnit, ProductUnit? pc, ProductUnit? box, decimal? pcMrp, decimal? boxMrp) =>
    [
        new(pc?.Id, pcUnit.Id, null, null, null, null, true, true, false, false, true, pcMrp),
        new(box?.Id, boxUnit.Id, pcUnit.Id, 10m, null, null, true, true, false, false, true, boxMrp),
    ];

    private static async Task<F> SeedAsync(decimal? pcMrp = null, decimal? boxMrp = null, decimal? pcPrice = 12m)
    {
        var db = TestDb.NewInMemory();
        var user = TestUsers.Admin();
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST 0%", RatePercent = 0m };
        var inr = new Currency { Id = Guid.NewGuid(), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        var settings = new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "Sellora Mart", InvoicePrefix = "INV", BaseCurrencyId = inr.Id };
        var supplier = new Supplier { Id = Guid.NewGuid(), Name = "Annapoorna Traders", CurrencyId = inr.Id };
        var customer = new Customer { Id = Guid.NewGuid(), Name = "Walk-in Customer", IsWalkIn = true };
        var (pcUnit, boxUnit) = (TestUnits.Piece(), TestUnits.Box());
        db.AddRange(user.Role, user, tax, inr, settings, supplier, customer, pcUnit, boxUnit);
        await db.SaveChangesAsync();
        await TaxFixtures.UseAsCompanyDefaultAsync(db, tax);
        await TaxFixtures.EnablePurchasesAsync(db);

        var products = new ProductService(db);
        var product = await products.CreateProductAsync(new UpsertProductInput("STN-PEN", "Ball Pen", null, null, pcUnit.Id, 0m, Rows(pcUnit, boxUnit, null, null, pcMrp, boxMrp)));
        var rows = await db.ProductUnits.AsNoTracking().Where(u => u.ProductId == product.Id).ToDictionaryAsync(u => u.UnitId);
        var pricing = new PricingService(db);
        if (pcPrice is { } price) await pricing.SetPriceAsync(rows[pcUnit.Id].Id, price, user.Id);
        return new F(db, new SalesService(db), new PurchaseService(db, new ExchangeRateService(db)), new StockAdjustmentService(db), products, pricing,
            customer, user.Id, rows[pcUnit.Id], rows[boxUnit.Id], product, pcUnit, boxUnit);
    }

    private static Task<PurchaseOrder> BuyAsync(F f, decimal qty, decimal? mrp) =>
        f.Purchases.CreatePurchaseAsync(new CreatePurchaseInput(f.Db.Suppliers.Single().Id, D, null, null, PaymentMethod.Cash, 0,
            [new PurchaseLineInput(f.Pc.ProductId, f.Pc.Id, qty, 5m, 0, 0, null, mrp)]), f.UserId);

    private static Task<SalesInvoice> SellAsync(F f, decimal qty, decimal price, bool overridePrice = false, string? reason = null) =>
        f.Sales.CreateSaleAsync(new CreateSaleInput(f.Customer.Id, D, PaymentMethod.Cash, 0,
            [new SaleLineInput(f.Pc.ProductId, f.Pc.Id, qty, price, 0m, overridePrice, reason)], CanOverridePrice: true), f.UserId);

    private static Task<PrintDocumentDto?> PrintAsync(F f, Guid invoiceId) =>
        new PrintService(f.Db, new FakeEffectivePermissions("Sales.View"), new PrintSettingsResolver(f.Db), [new SalesInvoicePrintBuilder(f.Db)], new PrintPdfRenderer())
            .PrintAsync(PrintDocumentType.SalesInvoice, invoiceId, new PrintInput(PrintFormat.A4, null, true), f.UserId);

    // ---- AC-2 ----

    [Theory]
    [InlineData(0, "MRP must be greater than zero.")]
    [InlineData(-5, "MRP must be greater than zero.")]
    [InlineData(1.00001, "MRP can have at most 4 decimal places.")]
    public async Task CreateProductAsync_InvalidMasterMrp_RejectedOnTheUnitsMrpField(double mrp, string message)
    {
        var f = await SeedAsync();
        var input = new UpsertProductInput("STN-PEN2", "Gel Pen", null, null, f.PcUnit.Id, 0m, Rows(f.PcUnit, f.BoxUnit, null, null, null, (decimal)mrp));

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => f.Products.CreateProductAsync(input));

        Assert.Contains(ex.Errors, e => e.Field == "Units[1].Mrp" && e.Message == message);
        Assert.False(await f.Db.Products.AnyAsync(p => p.Sku == "STN-PEN2"));
    }

    [Fact]
    public async Task CreateProductAsync_ValidMasterMrp_IsStoredOnTheUnitWithFourDecimals()
    {
        var f = await SeedAsync(pcMrp: 120m, boxMrp: 1199.9999m);

        var rows = await f.Db.ProductUnits.AsNoTracking().Where(u => u.ProductId == f.Product.Id).ToListAsync();

        Assert.Equal(120m, rows.Single(r => r.IsBaseUnit).Mrp);
        Assert.Equal(1199.9999m, rows.Single(r => !r.IsBaseUnit).Mrp);
    }

    // ---- AC-3 / AC-4 / AC-5 / AC-19 ----

    [Fact]
    public async Task EditedPurchaseMrp_GivesTheBatch_AndLaterMasterAndBatchChangesLeaveSavedInvoicesAndPrintsAlone()
    {
        var f = await SeedAsync(pcMrp: 120m);
        await BuyAsync(f, 10m, 110m);                                   // the line MRP was edited from the master 120 to 110
        var batch = await f.Db.PurchaseBatches.SingleAsync();
        Assert.Equal((110m, 1m), (batch.Mrp, batch.MrpUnitFactor));
        Assert.Equal(120m, (await f.Db.ProductUnits.AsNoTracking().SingleAsync(u => u.Id == f.Pc.Id)).Mrp);   // AC-4: the master stays
        var sale = await SellAsync(f, 2m, 90m, overridePrice: true);
        Assert.Equal(110m, sale.Lines.Single().Mrp);
        var before = await PrintAsync(f, sale.Id);

        await f.Products.UpdateProductAsync(f.Product.Id, new UpsertProductInput("STN-PEN", "Ball Pen", null, null, f.PcUnit.Id, 0m, Rows(f.PcUnit, f.BoxUnit, f.Pc, f.Box, 130m, null)));
        await f.Adjustments.CorrectBatchMrpAsync(batch.Id, new CorrectBatchMrpInput(f.Pc.Id, 150m, "sticker said 150"), f.UserId);

        Assert.Equal(130m, (await f.Db.ProductUnits.AsNoTracking().SingleAsync(u => u.Id == f.Pc.Id)).Mrp);   // AC-2: the master edit is stored
        Assert.Equal(150m, (await f.Db.PurchaseBatches.AsNoTracking().SingleAsync()).Mrp);                     // the correction is the only path to a batch
        var saved = await f.Db.SalesInvoiceLines.AsNoTracking().SingleAsync();
        Assert.Equal(110m, saved.Mrp);                                                                         // AC-19: the line keeps its snapshot
        var after = await PrintAsync(f, sale.Id);
        Assert.Equal(before!.Lines.Single().Mrp, after!.Lines.Single().Mrp);
        Assert.Equal(before.Totals.YouSaved, after.Totals.YouSaved);
    }

    [Fact]
    public async Task UpdateProductAsync_MasterMrpEditOnAUnitWithHistory_IsAllowedAndTouchesNoBatch()
    {
        var f = await SeedAsync(pcMrp: 120m);
        await BuyAsync(f, 10m, null);

        await f.Products.UpdateProductAsync(f.Product.Id, new UpsertProductInput("STN-PEN", "Ball Pen", null, null, f.PcUnit.Id, 0m, Rows(f.PcUnit, f.BoxUnit, f.Pc, f.Box, 130m, null)));

        Assert.Null((await f.Db.PurchaseBatches.AsNoTracking().SingleAsync()).Mrp);   // E3: the batch stays null, never backfilled
        Assert.Null(await f.Db.PurchaseOrderLines.AsNoTracking().Select(l => l.Mrp).SingleAsync());
    }

    // ---- AC-6 / AC-9 / AC-16 ----

    [Fact]
    public async Task CreateSaleAsync_BatchWithoutMrp_UsesTheMasterMrp_AndTheBatchStaysNull()
    {
        var f = await SeedAsync(pcMrp: 120m);
        await BuyAsync(f, 10m, null);

        var sale = await SellAsync(f, 1m, 12m);

        Assert.Equal(120m, sale.Lines.Single().Mrp);
        Assert.False(sale.Lines.Single().AboveMrp);
        Assert.Null((await f.Db.PurchaseBatches.AsNoTracking().SingleAsync()).Mrp);
    }

    [Fact]
    public async Task CreateSaleAsync_PriceEqualToOrBelowTheBatchMrp_HasNoFlagAndNeedsNoReason()
    {
        var f = await SeedAsync(pcMrp: 120m);
        await BuyAsync(f, 10m, 110m);       // the batch MRP 110 wins over the master 120

        var atMrp = await SellAsync(f, 1m, 110m, overridePrice: true);
        var below = await SellAsync(f, 1m, 108m, overridePrice: true);

        Assert.All(new[] { atMrp, below }, s => Assert.Equal((110m, false, null), (s.Lines.Single().Mrp, s.Lines.Single().AboveMrp, s.Lines.Single().AboveMrpReason)));
        Assert.Equal(108m, below.Lines.Single().MrpCheckUnitPrice);
    }

    // ---- AC-20 ----

    [Fact]
    public async Task CreateReturnAsync_LineSoldAboveMrp_RefundsAtTheSoldPriceAndNeedsNoReason()
    {
        var f = await SeedAsync();
        await BuyAsync(f, 10m, 100m);
        var sale = await SellAsync(f, 2m, 120m, overridePrice: true, reason: "old stock");
        var line = sale.Lines.Single();

        var ret = await f.Sales.CreateReturnAsync(new CreateSaleReturnInput(sale.Id, D, null, [new SaleReturnLineInput(line.Id, null, 1m)]), f.UserId);

        Assert.Equal(100m, ret.Lines.Single().Mrp);
        Assert.Equal(120m, ret.Lines.Single().LineTotal);   // the price actually charged, 0% tax
    }

    // ---- AC-21 ----

    private static PricingController Pricing(F f)
    {
        f.Db.ChangeTracker.Clear();
        return new PricingController(f.Db, f.Pricing, new FakeEffectivePermissions("Inventory.Price", "Inventory.View"), new TaxResolver(f.Db))
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
    }

    private static IReadOnlyList<PricingRowDto> Rows(ActionResult<IReadOnlyList<PricingRowDto>> r) => (IReadOnlyList<PricingRowDto>)Assert.IsType<OkObjectResult>(r.Result).Value!;

    [Fact]
    public async Task PricingList_PriceAboveTheMrp_FlagsTheRow_AndSavingThatPriceIsNotBlocked()
    {
        var f = await SeedAsync(pcMrp: 10m, boxMrp: null, pcPrice: 12m);

        var pc = Rows(await Pricing(f).List(null, default)).Single(r => r.UnitCode == "pc");

        Assert.Equal((10m, false, true), (pc.Mrp, pc.MrpIsDerived, pc.AboveMrp));
        await f.Pricing.SetPriceAsync(f.Pc.Id, 50m, f.UserId);   // BR14 / OQ8: a warning only, never a block
        Assert.True(Rows(await Pricing(f).List(null, default)).Single(r => r.UnitCode == "pc").AboveMrp);
        await f.Pricing.SetPriceAsync(f.Pc.Id, 10m, f.UserId);
        Assert.False(Rows(await Pricing(f).List(null, default)).Single(r => r.UnitCode == "pc").AboveMrp);   // equal is not above
    }

    [Fact]
    public async Task PricingList_UnitWithoutItsOwnMrp_ShowsTheDerivedMrpFromTheLargerUnit_NoMrpAnywhereShowsNone()
    {
        var derived = await SeedAsync(pcMrp: null, boxMrp: 500m, pcPrice: 12m);
        var none = await SeedAsync(pcPrice: 12m);

        var pc = Rows(await Pricing(derived).List(null, default)).Single(r => r.UnitCode == "pc");
        var plain = Rows(await Pricing(none).List(null, default)).Single(r => r.UnitCode == "pc");

        Assert.Equal((50m, true, false), (pc.Mrp, pc.MrpIsDerived, pc.AboveMrp));
        Assert.Equal((null, false, false), (plain.Mrp, plain.MrpIsDerived, plain.AboveMrp));
    }

    // ---- AC-23 / AC-24 ----

    [Fact]
    public async Task Print_LinesWithAndWithoutMrp_ShowTheMrpColumn_AndYouSavedCountsOnlyTheMrpLines()
    {
        var f = await SeedAsync();
        await BuyAsync(f, 3m, 100m);
        await BuyAsync(f, 2m, null);

        f.Db.PrintSettings.Add(new PrintSettings { Id = Guid.NewGuid(), CompanyId = TestCompany.DefaultId, ShowYouSaved = true });   // off by default
        await f.Db.SaveChangesAsync();
        var sale = await SellAsync(f, 5m, 90m, overridePrice: true);   // 3 pieces from the MRP 100 batch, 2 from the batch without MRP
        var doc = (await PrintAsync(f, sale.Id))!;

        Assert.True(doc.Columns.Mrp);
        Assert.Equal(new decimal?[] { null, 100m }, doc.Lines.Select(l => l.Mrp).OrderBy(m => m).ToArray());
        Assert.Equal(30m, doc.Totals.YouSaved);   // (100 - 90) x 3; the line without MRP: list 12 is below the price, so nothing
    }

    [Fact]
    public async Task Print_NoLineHasAnMrp_OrShowMrpIsOff_HidesTheMrpColumn()
    {
        var f = await SeedAsync();
        await BuyAsync(f, 10m, null);
        var plain = await SellAsync(f, 1m, 12m);
        Assert.False((await PrintAsync(f, plain.Id))!.Columns.Mrp);          // AC-25: existing prints do not change

        await BuyAsync(f, 10m, 100m);
        await SellAsync(f, 9m, 12m);                                         // drains the first batch so the next draw is from the MRP batch
        var withMrp = await SellAsync(f, 1m, 12m);
        Assert.True((await PrintAsync(f, withMrp.Id))!.Columns.Mrp);

        f.Db.PrintSettings.Add(new PrintSettings { Id = Guid.NewGuid(), CompanyId = TestCompany.DefaultId, ShowMrp = false });
        await f.Db.SaveChangesAsync();
        Assert.False((await PrintAsync(f, withMrp.Id))!.Columns.Mrp);        // AC-24
    }

    [Theory]
    [InlineData(null, null, true)]     // PrintDefaults.ShowMrp
    [InlineData(null, false, false)]   // company off
    [InlineData(true, false, true)]    // branch overrides company
    [InlineData(false, true, false)]
    public void PrintSettingsMerge_ShowMrp_BranchThenCompanyThenDefault(bool? branch, bool? company, bool expected)
    {
        var merged = PrintSettingsResolver.Merge(new PrintSettings { ShowMrp = branch }, new PrintSettings { ShowMrp = company });

        Assert.Equal(expected, merged.ShowMrp);
        Assert.True(PrintDefaults.ShowMrp);
    }

    // ---- AC-15 / AC-25 ----

    [Fact]
    public async Task BlockSalesAboveMrp_DefaultsToOff_ForNewAndExistingCompanies()
    {
        var f = await SeedAsync();

        Assert.False(new BusinessSettings { BusinessName = "x", InvoicePrefix = "INV" }.BlockSalesAboveMrp);
        Assert.False((await f.Db.BusinessSettings.AsNoTracking().SingleAsync()).BlockSalesAboveMrp);
    }

    [Fact]
    public async Task CreateSaleAsync_AboveListPriceWithNoMrpAnywhere_StillNeedsOnlyThePriceOverridePermission()
    {
        var f = await SeedAsync();
        await BuyAsync(f, 10m, null);

        var sale = await SellAsync(f, 1m, 15m, overridePrice: true);   // raised above the list price of 12: as before MRP existed

        var line = sale.Lines.Single();
        Assert.Equal((null, false, null, 12m, true), (line.Mrp, line.AboveMrp, line.AboveMrpReason, line.ListUnitPrice, line.PriceOverridden));
        Assert.Empty(await f.Db.AuditEvents.Where(a => a.Action == MrpAuditActions.SalesAboveMrp).ToListAsync());
    }
}
