using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Sales;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Sales;

/// <summary>R5a step 1: the preview gives the total the save stores, for the same cart, and refuses or allows what the design says.</summary>
public class SalePreviewTests
{
    private static readonly DateOnly D = new(2026, 12, 10);

    private sealed record F(SelloraDbContext Db, SalesService Sales, SalePreviewService Preview, PurchaseService Purchases, BusinessSettings Settings, Supplier Supplier, Customer Walkin, Guid UserId, ProductUnit Pc);

    private static async Task<F> SeedAsync(decimal taxRate = 18m, decimal? listPrice = 100m)
    {
        var db = TestDb.NewInMemory();
        var user = TestUsers.Admin();
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST", RatePercent = taxRate };
        var inr = new Currency { Id = Guid.NewGuid(), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        var settings = new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "Sellora Mart", InvoicePrefix = "INV", BaseCurrencyId = inr.Id };
        var supplier = new Supplier { Id = Guid.NewGuid(), Name = "Annapoorna Traders", CurrencyId = inr.Id };
        var walkin = new Customer { Id = Guid.NewGuid(), Name = "Walk-in Customer", IsWalkIn = true };
        var pcUnit = TestUnits.Piece();
        db.AddRange(user.Role, user, tax, inr, settings, supplier, walkin, pcUnit);
        await db.SaveChangesAsync();
        await TaxFixtures.UseAsCompanyDefaultAsync(db, tax);
        await TaxFixtures.EnablePurchasesAsync(db);
        var product = await new ProductService(db).CreateProductAsync(new UpsertProductInput("STN-PEN", "Ball Pen", null, null, pcUnit.Id, 0m,
            [new(null, pcUnit.Id, null, null, null, null, true, true, false, false, true, null)]));
        var pc = await db.ProductUnits.AsNoTracking().SingleAsync(u => u.ProductId == product.Id);
        if (listPrice is { } price) await new PricingService(db).SetPriceAsync(pc.Id, price, user.Id);
        var permissions = new FakeEffectivePermissions("Sales.Create", "Sales.BillDiscount");
        return new F(db, new SalesService(db, permissions), new SalePreviewService(db, new TaxResolver(db), permissions),
            new PurchaseService(db, new ExchangeRateService(db)), settings, supplier, walkin, user.Id, pc);
    }

    private static Task BuyAsync(F f, decimal qty, decimal? mrp = null) =>
        f.Purchases.CreatePurchaseAsync(new CreatePurchaseInput(f.Supplier.Id, D, null, null, PaymentMethod.Cash, 0,
            [new PurchaseLineInput(f.Pc.ProductId, f.Pc.Id, qty, 5m, 0, 0, null, mrp)]), f.UserId);

    private static SalePreviewInput Cart(F f, decimal? percent, decimal? amount, decimal charges, params (decimal Qty, decimal Price, decimal Discount)[] lines) =>
        new(f.Walkin.Id, D, lines.Select(l => new SalePreviewLineInput(f.Pc.ProductId, f.Pc.Id, l.Qty, l.Price, l.Discount)).ToList(),
            BillDiscountPercent: percent, BillDiscountAmount: amount, BillCharges: charges);

    private static Task<SalesInvoice> SaveAsync(F f, SalePreviewInput cart, decimal? expected = null, string? reason = null) =>
        f.Sales.CreateSaleAsync(new CreateSaleInput(cart.CustomerId, cart.InvoiceDate, PaymentMethod.Cash, 0,
            cart.Lines.Select(l => new SaleLineInput(l.ProductId, l.ProductUnitId, l.Qty, l.UnitPrice, l.Discount, true, reason)).ToList(), CanOverridePrice: true,
            BillDiscountPercent: cart.BillDiscountPercent, BillDiscountAmount: cart.BillDiscountAmount, BillCharges: cart.BillCharges, ExpectedGrandTotal: expected), f.UserId);

    [Theory]
    [InlineData(null, null, 0, false)]
    [InlineData(7.5, null, 3.33, false)]
    [InlineData(null, 11.11, 0, false)]
    [InlineData(7.5, null, 3.33, true)]
    public async Task Preview_MatchesTheSavedInvoice_LineByLine_IncludingTheMrpSplit(double? percent, double? amount, double charges, bool pricesIncludeTax)
    {
        var f = await SeedAsync();
        f.Settings.SellingPricesIncludeTax = pricesIncludeTax;
        await f.Db.SaveChangesAsync();
        await BuyAsync(f, 3m, 150m);
        await BuyAsync(f, 10m, 160m);
        var cart = Cart(f, (decimal?)percent, (decimal?)amount, (decimal)charges, (5m, 99.99m, 7.77m), (2m, 100m, 0m));

        var preview = await f.Preview.PreviewAsync(cart);
        var saved = await SaveAsync(f, cart, preview.Tax.Totals.GrandTotal);

        Assert.Equal([0, 0, 1], preview.Tax.Lines.Select(l => l.Index));
        Assert.Equal([(3m, (decimal?)150m), (2m, 160m), (2m, 160m)], preview.Lines.Select(l => (l.Qty, l.Mrp)));
        Assert.Equal((saved.Subtotal, saved.DiscountTotal, saved.TaxableTotal, saved.TaxTotal, saved.GrandTotal),
            (preview.Tax.Totals.Subtotal, preview.Tax.Totals.DiscountTotal, preview.Tax.Totals.TaxableTotal, preview.Tax.Totals.TaxTotal, preview.Tax.Totals.GrandTotal));
        Assert.Equal(saved.Lines.Select(l => (l.Qty, l.Discount, l.BillDiscountShare, l.TaxableValue, l.TaxAmount, l.LineTotal)),
            preview.Tax.Lines.Zip(preview.Lines, (t, l) => (l.Qty, t.Calc.LineDiscount, t.Calc.BillDiscountShare, t.Calc.Taxable, t.Calc.TaxTotal, t.Calc.LineTotal)));
    }

    [Fact]
    public async Task Preview_WritesNothing()
    {
        var f = await SeedAsync();
        await BuyAsync(f, 10m);
        var movements = await f.Db.StockMovements.CountAsync();

        await f.Preview.PreviewAsync(Cart(f, null, null, 0m, (4m, 100m, 0m)));

        Assert.False(f.Db.ChangeTracker.HasChanges());
        Assert.Equal((0, movements), (await f.Db.SalesInvoices.CountAsync(), await f.Db.StockMovements.CountAsync()));
        Assert.Equal(10m, (await f.Db.StockItems.AsNoTracking().SingleAsync()).QuantityOnHand);
    }

    [Fact]
    public async Task Preview_StockShort_StillGivesTheTotal_AndMarksTheLine_WhileTheSaveRefuses()
    {
        var f = await SeedAsync();
        await BuyAsync(f, 2m);
        var cart = Cart(f, null, null, 0m, (5m, 100m, 0m));

        var preview = await f.Preview.PreviewAsync(cart);

        Assert.True(Assert.Single(preview.Lines).StockShort);
        Assert.Equal(590m, preview.Tax.Totals.GrandTotal);
        await Assert.ThrowsAsync<DomainValidationException>(() => SaveAsync(f, cart));
    }

    [Fact]
    public async Task Preview_AboveMrp_IsMarkedNotRefused_WhileTheSaveNeedsAReason()
    {
        var f = await SeedAsync();
        await BuyAsync(f, 10m, 110m);
        var cart = Cart(f, null, null, 0m, (1m, 100m, 0m)); // 118 with tax

        Assert.True(Assert.Single((await f.Preview.PreviewAsync(cart)).Lines).AboveMrp);
        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => SaveAsync(f, cart));
        Assert.Equal("lines[0].aboveMrpReason", Assert.Single(ex.Errors).Field);
    }

    [Fact]
    public async Task Preview_WithNoListPrice_PricesTheLineAsTyped()
    {
        var f = await SeedAsync(listPrice: null);
        await BuyAsync(f, 10m);

        Assert.Equal(94.4m, (await f.Preview.PreviewAsync(Cart(f, null, null, 0m, (2m, 40m, 0m)))).Tax.Totals.GrandTotal);
    }

    [Fact]
    public async Task Preview_BillDiscountOverTheCap_IsRefusedOnTheFieldThatWasSent()
    {
        var f = await SeedAsync();
        f.Settings.MaxBillDiscountPercent = 5m;
        await f.Db.SaveChangesAsync();
        await BuyAsync(f, 10m);

        var percent = await Assert.ThrowsAsync<DomainValidationException>(() => f.Preview.PreviewAsync(Cart(f, 6m, null, 0m, (1m, 100m, 0m))));
        var amount = await Assert.ThrowsAsync<DomainValidationException>(() => f.Preview.PreviewAsync(Cart(f, null, 6m, 0m, (1m, 100m, 0m))));

        Assert.Equal(("billDiscountPercent", "billDiscountAmount"), (Assert.Single(percent.Errors).Field, Assert.Single(amount.Errors).Field));
    }

    [Fact]
    public async Task Preview_InvalidLines_ReportsEveryLine_WithTheRequestIndex()
    {
        var f = await SeedAsync();
        var cart = Cart(f, null, null, 0m, (1m, 100m, 0m), (1.5m, 100m, 0m)) with { };
        cart = cart with { Lines = [cart.Lines[0] with { ProductId = Guid.NewGuid() }, cart.Lines[1]] };

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => f.Preview.PreviewAsync(cart));

        Assert.Equal(["lines[0].productId", "lines[1].qty"], ex.Errors.Select(e => e.Field));
    }
}
