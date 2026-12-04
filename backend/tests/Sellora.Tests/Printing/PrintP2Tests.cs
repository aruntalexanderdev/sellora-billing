using System.Text;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Sales;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Infrastructure.Services.Printing;
using Sellora.Infrastructure.Services.Printing.Builders;
using Sellora.Infrastructure.Services.Printing.Pdf;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Printing;

/// <summary>P2 builders: purchase (Goods Received Note), sales return (Credit Note), purchase return (Debit Note). AC27-AC33.</summary>
public class PrintP2Tests
{
    private static readonly DateOnly PurchaseDay = new(2026, 9, 5);
    private static readonly DateOnly SaleDay = new(2026, 9, 18);

    private sealed record Fixture(
        DbContextOptions<SelloraDbContext> Options, SelloraDbContext Db, PurchaseService Purchases, ISalesService Sales, Supplier InrSupplier, Supplier UsdSupplier,
        Customer Customer, Customer Walkin, Product Product, ProductUnit Bag, ProductUnit LooseKg, Guid UserId);

    private static async Task<Fixture> SeedAsync()
    {
        var options = new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = TestCompany.NewDb(options);

        var role = new Role { Id = Guid.NewGuid(), Name = "Administrator", IsSystem = true };
        var user = new User { Id = Guid.NewGuid(), FirstName = "Ravi", LastName = "Krishnan", Username = "admin", Email = "admin@selloramart.in", PasswordHash = "x", RoleId = role.Id, Role = role };
        var unit = new Unit { Id = Guid.NewGuid(), Name = "Kilogram", ShortCode = "kg", MeasurementCategory = MeasurementCategory.Weight, DecimalPlaces = 3, StandardFactor = 1m };
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST 5%", RatePercent = 5m };
        var inr = new Currency { Id = Guid.NewGuid(), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        var usd = new Currency { Id = Guid.NewGuid(), Code = "USD", Name = "US Dollar", Symbol = "$" };
        var settings = new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "Sellora Mart", AddressLine = "1 Main St", City = "Kochi", Gstin = "32AAACS1234A1Z9", InvoicePrefix = "INV", BaseCurrencyId = inr.Id };
        var country = await TaxFixtures.EnsureCountryAsync(db);
        var state = new State { Id = Guid.NewGuid(), CountryId = country.Id, Code = "KL", Name = "Kerala" };
        var inrSupplier = new Supplier { Id = Guid.NewGuid(), Name = "Annapoorna Traders", City = "Thrissur", Gstin = "32AAAAA0000A1Z5", CurrencyId = inr.Id, CountryId = country.Id, StateId = state.Id };
        var usdSupplier = new Supplier { Id = Guid.NewGuid(), Name = "Global Ingredients Inc.", CurrencyId = usd.Id };
        var walkin = new Customer { Id = Guid.NewGuid(), Name = "Walk-in Customer", IsWalkIn = true };
        var customer = new Customer { Id = Guid.NewGuid(), Name = "Kerala Stores", Phone = "9447000000", Address = "12 MG Road", Gstin = "32ABCDE1234F1Z5" };
        var product = new Product { Id = Guid.NewGuid(), Sku = "RICE-BP10", Name = "Ponni Rice", BaseUnitId = unit.Id, BaseUnit = unit, TaxId = tax.Id, Tax = tax, ReorderLevel = 100 };
        var looseKg = TestProductUnits.Base(product, "Loose kg");
        var bag = TestProductUnits.Pack(product, TestUnits.Bag(), looseKg, 10m, "10 kg bag");
        var rate = new ExchangeRate { Id = Guid.NewGuid(), CurrencyId = usd.Id, RateToBase = 83.10m, EffectiveDate = new DateOnly(2026, 9, 1), CreatedByUserId = user.Id };
        db.AddRange(role, user, unit, tax, inr, usd, settings, state, inrSupplier, usdSupplier, walkin, customer, product, rate);
        await db.SaveChangesAsync();
        await TaxFixtures.EnablePurchasesAsync(db);
        return new Fixture(options, db, new PurchaseService(db, new ExchangeRateService(db)), ListPricedSales.For(db), inrSupplier, usdSupplier, customer, walkin, product, bag, looseKg, user.Id);
    }

    private static Task<PurchaseOrder> BuyAsync(Fixture f, Supplier? supplier = null, decimal qty = 30, decimal rate = 120m, string? supplierInvoice = "SI-77") =>
        f.Purchases.CreatePurchaseAsync(new CreatePurchaseInput((supplier ?? f.InrSupplier).Id, PurchaseDay, supplierInvoice, null, PaymentMethod.Cash, 0,
            [new PurchaseLineInput(f.Product.Id, f.Bag.Id, qty, rate, 0, 0)]), f.UserId);

    private static Task<SalesInvoice> SellAsync(Fixture f, Customer? customer = null, decimal qty = 4, decimal price = 650) =>
        f.Sales.CreateSaleAsync(new CreateSaleInput((customer ?? f.Customer).Id, SaleDay, PaymentMethod.Cash, 0, [new SaleLineInput(f.Product.Id, f.Bag.Id, qty, price, 0)]), f.UserId);

    private static PrintService NewService(SelloraDbContext db, params string[] permissions) =>
        new(db, new FakeEffectivePermissions(permissions), new PrintSettingsResolver(db),
            [new SalesInvoicePrintBuilder(db), new PurchasePrintBuilder(db), new SalesReturnPrintBuilder(db), new PurchaseReturnPrintBuilder(db)], new PrintPdfRenderer());

    private static PrintInput Preview(PrintFormat format = PrintFormat.A4) => new(format, null, true);

    private static async Task<PrintDocumentDto> PrintAsync(Fixture f, PrintDocumentType type, Guid id, string permission, PrintFormat format = PrintFormat.A4) =>
        (await NewService(f.Db, permission).PrintAsync(type, id, Preview(format), f.UserId))!;

    // ---- write path (task 4) ----

    [Fact]
    public async Task CreatePurchase_SavesSupplierAndProductSnapshots()
    {
        var f = await SeedAsync();
        var purchase = await BuyAsync(f);

        Assert.Equal(("Annapoorna Traders", "32AAAAA0000A1Z5", "Thrissur", "Kerala"), (purchase.SupplierName, purchase.SupplierGstin, purchase.SupplierCity, purchase.SupplierStateName));
        Assert.Equal("Ponni Rice", purchase.Lines.Single().ProductName);
    }

    [Fact]
    public async Task CreatePurchase_SupplierWithoutStateOrGstin_SavesNullParts()
    {
        var f = await SeedAsync();
        var purchase = await BuyAsync(f, f.UsdSupplier);

        Assert.Equal(("Global Ingredients Inc.", null, null, null), (purchase.SupplierName, purchase.SupplierGstin, purchase.SupplierCity, purchase.SupplierStateName));
    }

    // ---- purchase (AC27-AC30) ----

    [Fact]
    public async Task Purchase_RenamedSupplierAndProduct_PrintsTheSavedSnapshot()
    {
        // AC27, AC28
        var f = await SeedAsync();
        var purchase = await BuyAsync(f, qty: 3, rate: 120m);
        (await f.Db.Suppliers.SingleAsync(x => x.Id == f.InrSupplier.Id)).Name = "Renamed Traders";
        (await f.Db.Suppliers.SingleAsync(x => x.Id == f.InrSupplier.Id)).Gstin = null;
        (await f.Db.Products.SingleAsync(x => x.Id == f.Product.Id)).Name = "Renamed Rice";
        await f.Db.SaveChangesAsync();

        var doc = await PrintAsync(f, PrintDocumentType.Purchase, purchase.Id, "Purchase.View");

        Assert.Equal(("purchase", "Goods Received Note", false), (doc.DocumentType, doc.Title, doc.IsCancelled));
        Assert.Equal(("Supplier", "Annapoorna Traders", "32AAAAA0000A1Z5"), (doc.Party!.Label, doc.Party.Name, doc.Party.Gstin));
        Assert.Equal(["Thrissur", "Kerala"], doc.Party.AddressLines);
        var reference = Assert.Single(doc.Meta.References);
        Assert.Equal(("Supplier invoice", "SI-77", null), (reference.Type, reference.Number, reference.Date));
        var line = Assert.Single(doc.Lines);
        Assert.Equal(("Ponni Rice", 3m, purchase.Lines.Single().UnitCode, 120m), (line.Name, line.EnteredQty, line.UnitCode, line.Rate));
        Assert.Equal(purchase.Lines.Single().TaxableValue, line.TaxableValue);
        Assert.Equal(purchase.GrandTotal, doc.Totals.Net);
        Assert.Equal(("INR", 2, "INR", 1m), (doc.Currency.Code, doc.Currency.Decimals, doc.Currency.BaseCode, doc.Currency.Rate));
        Assert.Null(doc.Upi);
        Assert.Null(doc.Bank);
        Assert.Null(doc.Terms);
        Assert.Empty(doc.CopyLabels); // PD-D37
    }

    [Fact]
    public async Task Purchase_WithoutSnapshot_FallsBackToTheLiveSupplierAndProduct()
    {
        var f = await SeedAsync();
        var purchase = await BuyAsync(f);
        var row = await f.Db.PurchaseOrders.SingleAsync();
        row.SupplierName = row.SupplierGstin = row.SupplierCity = row.SupplierStateName = null;
        foreach (var l in f.Db.PurchaseOrderLines) l.ProductName = null;
        await f.Db.SaveChangesAsync();

        var doc = await PrintAsync(f, PrintDocumentType.Purchase, purchase.Id, "Purchase.View");

        Assert.Equal(("Annapoorna Traders", "32AAAAA0000A1Z5"), (doc.Party!.Name, doc.Party.Gstin));
        Assert.Equal(["Thrissur", "Kerala"], doc.Party.AddressLines);
        Assert.Equal("Ponni Rice", doc.Lines.Single().Name);
    }

    [Fact]
    public async Task Purchase_UsdSupplier_PrintsInTheDocumentCurrency()
    {
        // AC29, PD-D34
        var f = await SeedAsync();
        var purchase = await BuyAsync(f, f.UsdSupplier, qty: 10, rate: 100m);

        var doc = await PrintAsync(f, PrintDocumentType.Purchase, purchase.Id, "Purchase.View");

        Assert.Equal(("USD", "$", 83.10m, 2, "INR"), (doc.Currency.Code, doc.Currency.Symbol, doc.Currency.Rate, doc.Currency.Decimals, doc.Currency.BaseCode));
        Assert.Equal(100m, doc.Lines.Single().Rate);
        Assert.Equal(purchase.OriginalGrandTotal, doc.Totals.Net);
        Assert.Equal(purchase.Lines.Single().OriginalTaxableValue, doc.Lines.Single().TaxableValue);
        Assert.Equal(AmountInWords.Convert(purchase.OriginalGrandTotal, CurrencyWords.For("USD")), doc.AmountInWords);
        Assert.Equal(doc.Totals.Taxable, doc.TaxSummary.GroupBy(r => r.ComponentCode).First().Sum(r => r.Taxable));
    }

    [Fact]
    public async Task Purchase_LineWithoutOriginalValues_PrintsTheWholeDocumentInBaseCurrency()
    {
        // PD-D34
        var f = await SeedAsync();
        var purchase = await BuyAsync(f, f.UsdSupplier, qty: 10, rate: 100m);
        (await f.Db.PurchaseOrderLines.SingleAsync()).OriginalRate = null;
        await f.Db.SaveChangesAsync();

        var doc = await PrintAsync(f, PrintDocumentType.Purchase, purchase.Id, "Purchase.View");

        Assert.Equal(("INR", 1m), (doc.Currency.Code, doc.Currency.Rate));
        Assert.Equal(purchase.Lines.Single().Rate, doc.Lines.Single().Rate);
        Assert.Equal(purchase.GrandTotal, doc.Totals.Net);
    }

    [Fact]
    public async Task Purchase_OnlyOneOfTwoLinesLacksOriginalValues_FallsBackToBaseCurrencyForEveryLine()
    {
        // PD-D34: "if ANY line lacks Original*": no mixed-currency document
        var f = await SeedAsync();
        var purchase = await f.Purchases.CreatePurchaseAsync(new CreatePurchaseInput(f.UsdSupplier.Id, PurchaseDay, "SI-78", null, PaymentMethod.Cash, 0,
            [new PurchaseLineInput(f.Product.Id, f.Bag.Id, 10, 100m, 0, 0), new PurchaseLineInput(f.Product.Id, f.LooseKg.Id, 5, 12m, 0, 0)]), f.UserId);
        var partial = await f.Db.PurchaseOrderLines.OrderBy(l => l.Qty).FirstAsync();
        partial.OriginalRate = null;
        await f.Db.SaveChangesAsync();

        var doc = await PrintAsync(f, PrintDocumentType.Purchase, purchase.Id, "Purchase.View");

        Assert.Equal(("INR", 1m), (doc.Currency.Code, doc.Currency.Rate));
        Assert.Equal(purchase.Lines.Select(l => l.Rate).Order(), doc.Lines.Select(l => l.Rate).Order());
        Assert.Equal(purchase.GrandTotal, doc.Totals.Net);
    }

    [Fact]
    public async Task Purchase_UsdPdfData_TotalsEqualTheDtoTotals_AndThePdfRenders()
    {
        // AC29: browser (DTO) and PDF show the same amounts
        var f = await SeedAsync();
        var purchase = await BuyAsync(f, f.UsdSupplier, qty: 10, rate: 100m);
        var doc = await PrintAsync(f, PrintDocumentType.Purchase, purchase.Id, "Purchase.View");
        var data = new PdfData(doc, null, null);

        Assert.Equal(data.Money(purchase.OriginalGrandTotal), data.Money(doc.Totals.Net));
        Assert.Equal(data.Money(purchase.Lines.Single().OriginalTaxableValue ?? 0m), data.Money(doc.Totals.Taxable));
        var pdf = await NewService(f.Db, "Purchase.View").PrintPdfAsync(PrintDocumentType.Purchase, purchase.Id, new PrintInput(PrintFormat.A4, null, true), f.UserId);
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(pdf!.Content, 0, 4));
    }

    [Fact]
    public async Task Purchase_Cancelled_IsMarkedCancelled()
    {
        // AC30
        var f = await SeedAsync();
        var purchase = await BuyAsync(f);
        Assert.False((await PrintAsync(f, PrintDocumentType.Purchase, purchase.Id, "Purchase.View")).IsCancelled);
        await f.Purchases.CancelPurchaseAsync(purchase.Id, f.UserId);

        var doc = await PrintAsync(f, PrintDocumentType.Purchase, purchase.Id, "Purchase.View");

        Assert.True(doc.IsCancelled);
        Assert.Equal(0m, doc.Totals.Due);
    }

    // ---- sales return (AC31) ----

    private static async Task<SalesReturn> ReturnSaleAsync(Fixture f, SalesInvoice sale, decimal qty = 1, Guid? unitId = null) =>
        await f.Sales.CreateReturnAsync(new CreateSaleReturnInput(sale.Id, new DateOnly(2026, 9, 20), "damaged", [new SaleReturnLineInput(sale.Lines.Single().Id, unitId ?? f.Bag.Id, qty)]), f.UserId);

    [Fact]
    public async Task SalesReturn_PrintsCreditNote_FromTheInvoiceSnapshot()
    {
        var f = await SeedAsync();
        await BuyAsync(f);
        var sale = await SellAsync(f);
        var ret = await ReturnSaleAsync(f, sale, qty: 1);
        var customer = await f.Db.Customers.SingleAsync(c => c.Id == f.Customer.Id);
        customer.Name = "Renamed Stores"; customer.Gstin = null;
        await f.Db.SaveChangesAsync();

        var doc = await PrintAsync(f, PrintDocumentType.SalesReturn, ret.Id, "Sales.View", PrintFormat.T80);

        Assert.Equal(("sales-return", "Credit Note", false, PrintFormat.T80), (doc.DocumentType, doc.Title, doc.IsCancelled, doc.Format));
        Assert.Equal(("Customer", "Kerala Stores", "32ABCDE1234F1Z5"), (doc.Party!.Label, doc.Party.Name, doc.Party.Gstin));
        var reference = Assert.Single(doc.Meta.References);
        Assert.Equal(("Original invoice", sale.InvoiceNo, (DateOnly?)SaleDay), (reference.Type, reference.Number, reference.Date));
        Assert.Equal(ret.ReturnNo, doc.Meta.Number);
        var line = Assert.Single(doc.Lines);
        Assert.Equal(("Ponni Rice", 1m, 650m), (line.Name, line.EnteredQty, line.Rate)); // same unit: the original saved rate (PD-D35)
        Assert.Equal(ret.Total, doc.Totals.Net);
        Assert.Equal(("INR", 1m, "INR"), (doc.Currency.Code, doc.Currency.Rate, doc.Currency.BaseCode));
        Assert.NotEmpty(doc.TaxSummary);
    }

    [Fact]
    public async Task SalesReturn_InADifferentUnit_ShowsTheDerivedDisplayRate()
    {
        // PD-D35
        var f = await SeedAsync();
        await BuyAsync(f);
        var sale = await SellAsync(f);
        var ret = await ReturnSaleAsync(f, sale, qty: 5, unitId: f.LooseKg.Id);

        var doc = await PrintAsync(f, PrintDocumentType.SalesReturn, ret.Id, "Sales.View");

        var line = doc.Lines.Single();
        Assert.Equal(Math.Round(line.TaxableValue / line.EnteredQty, 2, MidpointRounding.AwayFromZero), line.Rate);
    }

    [Fact]
    public async Task SalesReturn_WalkInInvoice_HasNoPartyBlock()
    {
        var f = await SeedAsync();
        await BuyAsync(f);
        var sale = await SellAsync(f, f.Walkin);
        var ret = await ReturnSaleAsync(f, sale);

        Assert.Null((await PrintAsync(f, PrintDocumentType.SalesReturn, ret.Id, "Sales.View")).Party);
    }

    // ---- purchase return (AC32) ----

    private static async Task<PurchaseReturn> ReturnPurchaseAsync(Fixture f, PurchaseOrder purchase, decimal qty = 2, Guid? unitId = null) =>
        await f.Purchases.CreateReturnAsync(new CreatePurchaseReturnInput(purchase.Id, new DateOnly(2026, 9, 8), "short", [new PurchaseReturnLineInput(purchase.Lines.Single().Id, unitId, qty)]), f.UserId);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Purchase_AfterAReturn_PrintsAReturnedRow_AndNetEqualsReturnedPlusPaidPlusDue(bool usd)
    {
        // PD-D41: Due already excludes returns, so the returned value is its own row and the totals reconcile.
        var f = await SeedAsync();
        var purchase = await BuyAsync(f, usd ? f.UsdSupplier : null, qty: 10, rate: 100m);
        await ReturnPurchaseAsync(f, purchase, qty: 3);

        var doc = await PrintAsync(f, PrintDocumentType.Purchase, purchase.Id, "Purchase.View");
        var saved = await f.Db.PurchaseOrders.SingleAsync(x => x.Id == purchase.Id);

        Assert.Equal(usd ? saved.OriginalReturnedAmount : saved.ReturnedAmount, doc.Totals.Returned);
        Assert.True(doc.Totals.Returned > 0);
        Assert.Equal(doc.Totals.Net, doc.Totals.Returned + doc.Totals.Paid + doc.Totals.Due);
        foreach (var format in new[] { PrintFormat.A4, PrintFormat.A5 })
        {
            var pdf = await NewService(f.Db, "Purchase.View").PrintPdfAsync(PrintDocumentType.Purchase, purchase.Id, new PrintInput(format, null, true), f.UserId);
            Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf!.Content, 0, 4));
        }
    }

    [Fact]
    public async Task Purchase_WithoutReturns_HasNoReturnedValue()
    {
        var f = await SeedAsync();
        var purchase = await BuyAsync(f);

        var doc = await PrintAsync(f, PrintDocumentType.Purchase, purchase.Id, "Purchase.View");

        Assert.Equal(0m, doc.Totals.Returned);
    }

    [Fact]
    public async Task PurchaseReturn_UsdPurchase_PrintsDebitNoteInTheOriginalCurrency()
    {
        var f = await SeedAsync();
        var purchase = await BuyAsync(f, f.UsdSupplier, qty: 10, rate: 100m);
        var ret = await ReturnPurchaseAsync(f, purchase, qty: 2);
        (await f.Db.Suppliers.SingleAsync(x => x.Id == f.UsdSupplier.Id)).Name = "Renamed Inc.";
        await f.Db.SaveChangesAsync();

        var doc = await PrintAsync(f, PrintDocumentType.PurchaseReturn, ret.Id, "Purchase.View");

        Assert.Equal(("purchase-return", "Debit Note", false), (doc.DocumentType, doc.Title, doc.IsCancelled));
        Assert.Equal(("Supplier", "Global Ingredients Inc."), (doc.Party!.Label, doc.Party.Name));
        Assert.Equal([("Against purchase", purchase.PurchaseNo, (DateOnly?)PurchaseDay), ("Supplier invoice", "SI-77", null)], doc.Meta.References.Select(r => (r.Type, r.Number, r.Date)).ToArray());
        Assert.Equal(("USD", 83.10m, 2, "INR"), (doc.Currency.Code, doc.Currency.Rate, doc.Currency.Decimals, doc.Currency.BaseCode));
        Assert.Equal(ret.OriginalTotal, doc.Totals.Net);
        var line = doc.Lines.Single();
        Assert.Equal((2m, 100m), (line.EnteredQty, line.Rate)); // same unit: the original saved rate in document currency
        Assert.Equal(ret.Lines.Single().OriginalTaxableValue, line.TaxableValue);
    }

    [Fact]
    public async Task PurchaseReturn_LineWithoutOriginalValues_PrintsInBaseCurrency()
    {
        var f = await SeedAsync();
        var purchase = await BuyAsync(f, f.UsdSupplier, qty: 10, rate: 100m);
        var ret = await ReturnPurchaseAsync(f, purchase, qty: 2);
        (await f.Db.PurchaseReturnLines.SingleAsync()).OriginalTaxableValue = null;
        await f.Db.SaveChangesAsync();

        var doc = await PrintAsync(f, PrintDocumentType.PurchaseReturn, ret.Id, "Purchase.View");

        Assert.Equal(("INR", 1m), (doc.Currency.Code, doc.Currency.Rate));
        Assert.Equal(ret.Total, doc.Totals.Net);
    }

    [Fact]
    public async Task PurchaseReturn_InADifferentUnit_ShowsTheDerivedDisplayRate()
    {
        var f = await SeedAsync();
        var purchase = await BuyAsync(f);
        var ret = await ReturnPurchaseAsync(f, purchase, qty: 5, unitId: f.LooseKg.Id);

        var line = (await PrintAsync(f, PrintDocumentType.PurchaseReturn, ret.Id, "Purchase.View")).Lines.Single();

        Assert.Equal(Math.Round(line.TaxableValue / line.EnteredQty, 2, MidpointRounding.AwayFromZero), line.Rate);
    }

    // ---- generic flow: formats, permissions, branch scope, PDF (AC32, AC33) ----

    [Fact]
    public async Task PurchaseReturn_ThermalFormat_IsRejectedOnFormatField_AndNothingIsLogged()
    {
        var f = await SeedAsync();
        var ret = await ReturnPurchaseAsync(f, await BuyAsync(f));

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => NewService(f.Db, "Purchase.View").PrintAsync(PrintDocumentType.PurchaseReturn, ret.Id, new PrintInput(PrintFormat.T80, null, false), f.UserId));

        Assert.Equal("format", ex.Field);
        Assert.Empty(f.Db.PrintLogs);
    }

    [Fact]
    public async Task P2Types_WithoutTheViewPermission_AreForbidden_AndNothingIsLogged()
    {
        var f = await SeedAsync();
        await BuyAsync(f);
        var purchase = await f.Db.PurchaseOrders.Include(p => p.Lines).SingleAsync();
        var purchaseReturn = await ReturnPurchaseAsync(f, purchase);
        var sale = await SellAsync(f);
        var salesReturn = await ReturnSaleAsync(f, sale);

        await Assert.ThrowsAsync<PrintForbiddenException>(() => NewService(f.Db, "Sales.View").PrintAsync(PrintDocumentType.Purchase, purchase.Id, Preview(), f.UserId));
        await Assert.ThrowsAsync<PrintForbiddenException>(() => NewService(f.Db, "Sales.View").PrintAsync(PrintDocumentType.PurchaseReturn, purchaseReturn.Id, Preview(), f.UserId));
        await Assert.ThrowsAsync<PrintForbiddenException>(() => NewService(f.Db, "Purchase.View").PrintAsync(PrintDocumentType.SalesReturn, salesReturn.Id, Preview(), f.UserId));
        Assert.Empty(f.Db.PrintLogs);
    }

    [Fact]
    public async Task P2Types_OutsideTheCallersBranches_AreNotFound_AndNothingIsLogged()
    {
        var f = await SeedAsync();
        var purchase = await BuyAsync(f);
        var purchaseReturn = await ReturnPurchaseAsync(f, purchase);
        await BuyAsync(f); // stock for the sale
        var salesReturn = await ReturnSaleAsync(f, await SellAsync(f));
        await using var scoped = new SelloraDbContext(f.Options, TestCompany.Context, BranchContext.None);
        var service = NewService(scoped, "Purchase.View", "Sales.View");

        Assert.Null(await service.PrintAsync(PrintDocumentType.Purchase, purchase.Id, new PrintInput(PrintFormat.A4, null, false), f.UserId));
        Assert.Null(await service.PrintAsync(PrintDocumentType.PurchaseReturn, purchaseReturn.Id, new PrintInput(PrintFormat.A4, null, false), f.UserId));
        Assert.Null(await service.PrintAsync(PrintDocumentType.SalesReturn, salesReturn.Id, new PrintInput(PrintFormat.A4, null, false), f.UserId));
        Assert.Empty(f.Db.PrintLogs);
    }

    [Fact]
    public async Task Purchase_SecondPrint_IsCopyTwoReprint()
    {
        var f = await SeedAsync();
        var purchase = await BuyAsync(f);
        var service = NewService(f.Db, "Purchase.View");

        var first = await service.PrintAsync(PrintDocumentType.Purchase, purchase.Id, new PrintInput(PrintFormat.A4, null, false), f.UserId);
        var second = await service.PrintAsync(PrintDocumentType.Purchase, purchase.Id, new PrintInput(PrintFormat.A5, null, false), f.UserId);

        Assert.Equal((1, false, 2, true), (first!.CopyNo, first.IsReprint, second!.CopyNo, second.IsReprint));
        Assert.Equal(2, await f.Db.PrintLogs.CountAsync());
    }

    [Theory]
    [InlineData(PrintDocumentType.Purchase, PrintFormat.A4)]
    [InlineData(PrintDocumentType.Purchase, PrintFormat.A5)]
    [InlineData(PrintDocumentType.SalesReturn, PrintFormat.A4)]
    [InlineData(PrintDocumentType.SalesReturn, PrintFormat.T80)]
    [InlineData(PrintDocumentType.SalesReturn, PrintFormat.T112)]
    [InlineData(PrintDocumentType.PurchaseReturn, PrintFormat.A5)]
    public async Task Pdf_ForP2Documents_RendersForeignCurrencyDocuments(PrintDocumentType type, PrintFormat format)
    {
        var f = await SeedAsync();
        var usdPurchase = await BuyAsync(f, f.UsdSupplier, qty: 10, rate: 100m);
        Guid id;
        string permission;
        if (type == PrintDocumentType.Purchase) { id = usdPurchase.Id; permission = "Purchase.View"; }
        else if (type == PrintDocumentType.PurchaseReturn) { id = (await ReturnPurchaseAsync(f, usdPurchase)).Id; permission = "Purchase.View"; }
        else { await BuyAsync(f); id = (await ReturnSaleAsync(f, await SellAsync(f))).Id; permission = "Sales.View"; }

        var pdf = await NewService(f.Db, permission).PrintPdfAsync(type, id, new PrintInput(format, null, true), f.UserId);

        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf!.Content, 0, 4));
        Assert.True(pdf.Content.Length > 1000);
    }

    [Fact]
    public async Task PdfData_FormatsMoneyReferencesAndExchangeRateLikeTheBrowser()
    {
        var f = await SeedAsync();
        var doc = await PrintAsync(f, PrintDocumentType.Purchase, (await BuyAsync(f, f.UsdSupplier, qty: 10, rate: 100m)).Id, "Purchase.View");
        var data = new PdfData(doc, null, null);

        Assert.Equal("Exchange rate: 1 USD = 83.10 INR", data.ExchangeRateLine());
        Assert.Equal("Supplier invoice: SI-77", PdfData.ReferenceLine(new PrintReferenceDto("Supplier invoice", "SI-77", null)));
        Assert.Equal("Original invoice: INV-1 (01-12-2026)", PdfData.ReferenceLine(new PrintReferenceDto("Original invoice", "INV-1", new DateOnly(2026, 12, 1))));
        Assert.Equal("12,34,567.50", new PdfData(doc with { Currency = doc.Currency with { Decimals = 2 } }, null, null).Money(1234567.5m));
        Assert.Equal("1,235", new PdfData(doc with { Currency = doc.Currency with { Decimals = 0 } }, null, null).Money(1234.5m));
        Assert.Null(new PdfData(doc with { Currency = doc.Currency with { Code = "INR" } }, null, null).ExchangeRateLine());
        Assert.True(data.ShowPaidDue);
        Assert.False(new PdfData(doc with { Totals = doc.Totals with { Paid = 0, Due = 0 } }, null, null).ShowPaidDue);
    }

    // ---- gate (task 5) ----

    [Theory]
    [InlineData(PrintDocumentType.SalesInvoice, true)]
    [InlineData(PrintDocumentType.Purchase, true)]
    [InlineData(PrintDocumentType.SalesReturn, true)]
    [InlineData(PrintDocumentType.PurchaseReturn, true)]
    [InlineData(PrintDocumentType.StockTransfer, true)]
    [InlineData(PrintDocumentType.Shipment, true)]
    [InlineData(PrintDocumentType.Consignment, true)]
    [InlineData(PrintDocumentType.SendBack, true)]
    [InlineData(PrintDocumentType.StockAdjustment, true)]
    [InlineData(PrintDocumentType.Expense, true)]
    [InlineData(PrintDocumentType.ReceiptVoucher, false)]
    [InlineData(PrintDocumentType.PaymentVoucher, false)]
    public void IsPrintableNow_AllowsP1ToP3Types(PrintDocumentType type, bool expected) => Assert.Equal(expected, PrintFormats.IsPrintableNow(type));

    [Fact]
    public void P2Formats_PurchaseTypesAreSheetOnly_SalesReturnAlsoThermal()
    {
        Assert.Equal([PrintFormat.A4, PrintFormat.A5], PrintFormats.Allowed(PrintDocumentType.Purchase));
        Assert.Equal([PrintFormat.A4, PrintFormat.A5], PrintFormats.Allowed(PrintDocumentType.PurchaseReturn));
        Assert.Contains(PrintFormat.T80, PrintFormats.Allowed(PrintDocumentType.SalesReturn));
        Assert.Contains(PrintFormat.T112, PrintFormats.Allowed(PrintDocumentType.SalesReturn));
    }
}
