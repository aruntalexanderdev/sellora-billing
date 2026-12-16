using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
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

public class PrintDocumentTests
{
    private sealed record Fixture(
        DbContextOptions<SelloraDbContext> Options, SelloraDbContext Db, ISalesService Sales, Customer Customer, Customer Walkin, Product Product, ProductUnit Bag, ProductUnit LooseKg, Guid UserId,
        BusinessSettings Settings);

    private static async Task<Fixture> SeedAsync()
    {
        var options = new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = TestCompany.NewDb(options);

        var role = new Role { Id = Guid.NewGuid(), Name = "Administrator", IsSystem = true };
        var user = new User { Id = Guid.NewGuid(), FirstName = "Ravi", LastName = "Krishnan", Username = "admin", Email = "admin@selloramart.in", PasswordHash = "x", RoleId = role.Id, Role = role };
        var unit = new Unit { Id = Guid.NewGuid(), Name = "Kilogram", ShortCode = "kg", MeasurementCategory = MeasurementCategory.Weight, DecimalPlaces = 3, StandardFactor = 1m };
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST 5%", RatePercent = 5m };
        var inr = new Currency { Id = Guid.NewGuid(), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        var supplier = new Supplier { Id = Guid.NewGuid(), Name = "Annapoorna Traders", CurrencyId = inr.Id };
        var walkin = new Customer { Id = Guid.NewGuid(), Name = "Walk-in Customer", IsWalkIn = true };
        var customer = new Customer { Id = Guid.NewGuid(), Name = "Kerala Stores", Phone = "9447000000", Address = "12 MG Road", Gstin = "32ABCDE1234F1Z5" };
        var settings = new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "Sellora Mart", AddressLine = "1 Main St", City = "Kochi", Gstin = "32AAACS1234A1Z9", InvoicePrefix = "INV", BaseCurrencyId = inr.Id };
        var product = new Product { Id = Guid.NewGuid(), Sku = "RICE-BP10", Name = "Ponni Rice", BaseUnitId = unit.Id, BaseUnit = unit, TaxId = tax.Id, Tax = tax, ReorderLevel = 100 };
        var looseKg = TestProductUnits.Base(product, "Loose kg");
        var bag = TestProductUnits.Pack(product, TestUnits.Bag(), looseKg, 10m, "10 kg bag");
        db.AddRange(role, user, unit, tax, inr, supplier, walkin, customer, settings, product);
        await db.SaveChangesAsync();
        await TaxFixtures.EnablePurchasesAsync(db);

        await new PurchaseService(db, new ExchangeRateService(db)).CreatePurchaseAsync(
            new CreatePurchaseInput(supplier.Id, new DateOnly(2026, 9, 1), null, null, PaymentMethod.Cash, 0, [new PurchaseLineInput(product.Id, bag.Id, 30, 580, 0, 0)]), user.Id);
        return new Fixture(options, db, ListPricedSales.For(db), customer, walkin, product, bag, looseKg, user.Id, settings);
    }

    private static Task<SalesInvoice> SellAsync(Fixture f, Customer? customer = null, decimal qty = 2, ProductUnit? unit = null, decimal price = 650) =>
        f.Sales.CreateSaleAsync(new CreateSaleInput((customer ?? f.Customer).Id, new DateOnly(2026, 9, 18), PaymentMethod.Cash, 0,
            [new SaleLineInput(f.Product.Id, (unit ?? f.Bag).Id, qty, price, 0)]), f.UserId);

    private static PrintService NewService(SelloraDbContext db, params string[] permissions) =>
        new(db, new FakeEffectivePermissions(permissions), new PrintSettingsResolver(db), [new SalesInvoicePrintBuilder(db)], new PrintPdfRenderer());

    private static PrintInput Browser(PrintFormat format = PrintFormat.A4, bool preview = false, int? copies = null) => new(format, copies, preview);

    [Fact]
    public async Task Print_FormatNotAllowedForType_IsRejectedOnFormatField()
    {
        // AC24
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var service = NewService(f.Db, "Sales.View");

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(PrintFormat.A4Landscape), f.UserId));
        Assert.Equal("format", ex.Field);
        Assert.Empty(f.Db.PrintLogs);
    }

    [Fact]
    public async Task Print_VoucherTypes_AreNotPrintableYet()
    {
        var f = await SeedAsync();
        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => NewService(f.Db, "FinancialTransactions.View").PrintAsync(PrintDocumentType.ReceiptVoucher, Guid.NewGuid(), Browser(), f.UserId));
        Assert.Contains("not printable yet", ex.Message);
    }

    [Fact]
    public async Task Preview_WritesNoLog_AndShowsTheNextCopyNo()
    {
        // PD-D31
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var service = NewService(f.Db, "Sales.View");

        var preview = await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(preview: true), f.UserId);

        Assert.Equal(1, preview!.CopyNo);
        Assert.False(preview.IsReprint);
        Assert.Empty(f.Db.PrintLogs);
    }

    [Fact]
    public async Task Print_LogsCopyNoIncreasing_AndMarksReprintFromTheSecond()
    {
        // AC8, AC9
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var service = NewService(f.Db, "Sales.View");

        var first = await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(PrintFormat.T80), f.UserId);
        var second = await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(PrintFormat.A4), f.UserId);
        var preview = await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(preview: true), f.UserId);

        Assert.Equal((1, false), (first!.CopyNo, first.IsReprint));
        Assert.Equal((2, true), (second!.CopyNo, second.IsReprint));
        Assert.Equal(3, preview!.CopyNo);
        var logs = await f.Db.PrintLogs.OrderBy(l => l.CopyNo).ToListAsync();
        Assert.Equal([1, 2], logs.Select(l => l.CopyNo));
        Assert.All(logs, l => { Assert.Equal(sale.InvoiceNo, l.DocumentNumber); Assert.Equal(PrintOutput.Browser, l.Output); Assert.Equal(f.UserId, l.PrintedByUserId); });
        Assert.Equal([PrintFormat.T80, PrintFormat.A4], logs.Select(l => l.Format));

        var options = await service.GetOptionsAsync(PrintDocumentType.SalesInvoice, sale.Id);
        Assert.Equal(3, options!.NextCopyNo);
        Assert.Equal(PrintFormat.T80, options.DefaultFormat);
        Assert.Equal([PrintFormat.T80, PrintFormat.T112, PrintFormat.A4, PrintFormat.A5], options.AllowedFormats);
        Assert.Equal(2, (await service.GetLogsAsync(PrintDocumentType.SalesInvoice, sale.Id))!.Count);
    }

    [Fact]
    public async Task Print_InvoiceOutsideTheCallersBranches_IsNotFound_AndNothingIsLogged()
    {
        // AC16
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        await using var scoped = new SelloraDbContext(f.Options, TestCompany.Context, BranchContext.None);

        var service = NewService(scoped, "Sales.View");

        Assert.Null(await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(), f.UserId));
        Assert.Null(await service.GetOptionsAsync(PrintDocumentType.SalesInvoice, sale.Id));
        Assert.Null(await service.PrintPdfAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(), f.UserId));
        Assert.Empty(f.Db.PrintLogs);
    }

    [Fact]
    public async Task Print_WithoutTheViewPermission_IsForbidden_AndNothingIsLogged()
    {
        // AC16
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var service = NewService(f.Db, "Purchase.View");

        await Assert.ThrowsAsync<PrintForbiddenException>(() => service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(), f.UserId));
        Assert.Empty(f.Db.PrintLogs);
    }

    [Fact]
    public async Task Print_UsesTheSavedSnapshots_EvenAfterCustomerAndProductAreRenamed()
    {
        // AC2, BR1, PD-D29
        var f = await SeedAsync();
        var sale = await SellAsync(f, qty: 2, unit: f.Bag);
        Assert.Equal("Kerala Stores", sale.CustomerName);
        Assert.Equal("32ABCDE1234F1Z5", sale.CustomerGstin);
        Assert.Equal("Ponni Rice", sale.Lines.Single().ProductName);

        var customer = await f.Db.Customers.SingleAsync(c => c.Id == f.Customer.Id);
        customer.Name = "Renamed Stores"; customer.Address = "Elsewhere"; customer.Gstin = null;
        (await f.Db.Products.SingleAsync(p => p.Id == f.Product.Id)).Name = "Renamed Rice";
        await f.Db.SaveChangesAsync();

        var doc = (await NewService(f.Db, "Sales.View").PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(), f.UserId))!;

        Assert.Equal("Kerala Stores", doc.Party!.Name);
        Assert.Equal("32ABCDE1234F1Z5", doc.Party.Gstin);
        Assert.Contains("12 MG Road", doc.Party.AddressLines);
        var line = doc.Lines.Single();
        Assert.Equal("Ponni Rice", line.Name);
        Assert.Equal(2m, line.EnteredQty);          // entered quantity, not base (20 kg)
        Assert.Equal(sale.Lines.Single().UnitCode, line.UnitCode);
        Assert.Equal(650m, line.Rate);
        Assert.Equal(sale.GrandTotal, doc.Totals.Net);
        Assert.Equal(AmountInWords.Convert(sale.GrandTotal, CurrencyWords.For("INR")), doc.AmountInWords);
        Assert.Equal("sales-invoice", doc.DocumentType);
        Assert.False(doc.Columns.Mrp);
    }

    private static string GoldenPath([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "Golden", "sales-invoice-p1.json");

    [Fact]
    public async Task SalesInvoiceDto_SerializedJson_MatchesTheP1Golden()
    {
        // PD-D39 regression: extracting PrintBuilderCommon must not change the sales invoice output. The golden was captured from the P1 builder and
        // only gained the intended new fields (party.label, meta.references, currency.decimals/baseCode; poweredBy for the print footer).
        var f = await SeedAsync();
        var sale = await SellAsync(f, qty: 2, unit: f.Bag);
        var doc = (await NewService(f.Db, "Sales.View").PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(preview: true), f.UserId))!;
        var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true };
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        var json = System.Text.Json.JsonSerializer.Serialize(doc, options);

        if (!File.Exists(GoldenPath()) && Environment.GetEnvironmentVariable("WRITE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(GoldenPath())!);
            await File.WriteAllTextAsync(GoldenPath(), json);
        }
        Assert.Equal((await File.ReadAllTextAsync(GoldenPath())).ReplaceLineEndings(), json.ReplaceLineEndings());
    }

    [Fact]
    public async Task Print_LegacyRowWithoutSnapshot_FallsBackToTheMasterName()
    {
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var row = await f.Db.SalesInvoices.SingleAsync(i => i.Id == sale.Id);
        row.CustomerName = null;
        foreach (var l in f.Db.SalesInvoiceLines) l.ProductName = null;
        await f.Db.SaveChangesAsync();

        var doc = (await NewService(f.Db, "Sales.View").PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(preview: true), f.UserId))!;

        Assert.Equal("Kerala Stores", doc.Party!.Name);
        Assert.Equal("Ponni Rice", doc.Lines.Single().Name);
    }

    [Fact]
    public async Task Sale_PrintsThePaymentProof_UtrCardAndGatewayId_ButNotCashOrReversedPayments()
    {
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var day = new DateOnly(2026, 9, 18);
        SalesPayment Pay(PaymentMethod method, string? reference = null) => new()
        {
            Id = Guid.NewGuid(), SalesInvoiceId = sale.Id, PaymentDate = day, Amount = 10, BaseAmount = 10, PaymentMethod = method, Reference = reference, CreatedByUserId = f.UserId,
        };
        var upi = Pay(PaymentMethod.Upi, "412398765012");
        var card = Pay(PaymentMethod.Card, "083XKQ");
        card.CardNetwork = CardNetwork.Visa;
        card.CardLast4 = "4242";
        var cash = Pay(PaymentMethod.Cash);
        var reversedTransfer = Pay(PaymentMethod.BankTransfer, "HDFCN52026121200");
        var reversal = Pay(PaymentMethod.BankTransfer);
        reversal.Kind = PaymentEntryKind.Reversal;
        reversal.ReversesPaymentId = reversedTransfer.Id;
        var gatewayPayment = new GatewayPayment
        {
            Id = Guid.NewGuid(), CompanyId = TestCompany.DefaultId, ConnectionId = Guid.NewGuid(), SalesInvoiceId = sale.Id, Provider = PaymentProvider.Razorpay,
            ProviderPaymentId = "pay_PQx81Lm2Z", Method = PaymentMethod.Upi, Amount = 10, PaidAt = DateTimeOffset.UtcNow,
        };
        var viaGateway = Pay(PaymentMethod.Upi); // the gateway gave no UTR, so the bill shows the gateway payment id (PG-D18)
        viaGateway.Provider = PaymentProvider.Razorpay;
        viaGateway.GatewayPaymentId = gatewayPayment.Id;
        f.Db.AddRange(gatewayPayment, upi, card, cash, reversedTransfer, reversal, viaGateway);
        await f.Db.SaveChangesAsync();

        var doc = (await NewService(f.Db, "Sales.View").PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(preview: true), f.UserId))!;

        Assert.Equal(
            [("UPI UTR", "412398765012"), ("Card", "Visa ****4242 Auth 083XKQ"), ("Razorpay payment", "pay_PQx81Lm2Z")],
            doc.Meta.References.Select(r => (r.Type, r.Number)).ToList());
        Assert.All(doc.Meta.References, r => Assert.Equal(day, r.Date));
    }

    [Fact]
    public async Task Sale_ToWalkIn_SnapshotsTheCustomerAndPrintsNoBuyerBlock()
    {
        var f = await SeedAsync();
        var sale = await SellAsync(f, f.Walkin);
        Assert.Equal("Walk-in Customer", sale.CustomerName);

        var doc = (await NewService(f.Db, "Sales.View").PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(preview: true), f.UserId))!;

        Assert.Null(doc.Party);
        Assert.Equal("Tax Invoice", doc.Title); // BR13: the title follows the seller registration, not the buyer
    }

    [Fact]
    public async Task Title_RegularIsTaxInvoice_CompositionOrWhollyExemptIsBillOfSupply()
    {
        // AC6, BR13
        var f = await SeedAsync();
        var sale = await SellAsync(f, f.Walkin);
        var service = NewService(f.Db, "Sales.View");
        Task<string> TitleAsync() => service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(preview: true), f.UserId).ContinueWith(t => t.Result!.Title);

        Assert.Equal("Tax Invoice", await TitleAsync());

        (await f.Db.BusinessSettings.SingleAsync()).GstRegistrationType = GstRegistrationType.Composition;
        await f.Db.SaveChangesAsync();
        Assert.Equal("Bill of Supply", await TitleAsync());

        (await f.Db.BusinessSettings.SingleAsync()).GstRegistrationType = GstRegistrationType.Regular;
        (await f.Db.SalesInvoices.SingleAsync()).TaxTotal = 0;
        foreach (var t in f.Db.SalesInvoiceLineTaxes) t.Treatment = TaxTreatment.Exempt;
        await f.Db.SaveChangesAsync();
        Assert.Equal("Bill of Supply", await TitleAsync());

        // ZeroRated is not exempt, and legacy NULL treatment counts as taxable.
        foreach (var t in f.Db.SalesInvoiceLineTaxes) t.Treatment = null;
        await f.Db.SaveChangesAsync();
        Assert.Equal("Tax Invoice", await TitleAsync());
    }

    [Fact]
    public async Task Print_CancelledInvoice_IsFlagged_AndCopyLabelsFollowCopiesAndSetting()
    {
        // AC7, AC11
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var service = NewService(f.Db, "Sales.View");

        var three = (await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(copies: 3, preview: true), f.UserId))!;
        Assert.Equal(["Original for Recipient", "Duplicate for Transporter", "Triplicate for Supplier"], three.CopyLabels);

        var inv = await f.Db.SalesInvoices.SingleAsync();
        inv.Status = SalesStatus.Cancelled;
        f.Db.PrintSettings.Add(new PrintSettings
        {
            Id = Guid.NewGuid(), CompanyId = inv.CompanyId,
            DocumentTypes = { new PrintDocumentTypeSettings { Id = Guid.NewGuid(), CompanyId = inv.CompanyId, DocumentType = PrintDocumentType.SalesInvoice, CopyLabelsEnabled = false } },
        });
        await f.Db.SaveChangesAsync();
        var cancelled = (await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(preview: true), f.UserId))!;
        Assert.True(cancelled.IsCancelled);
        Assert.Empty(cancelled.CopyLabels);
        Assert.Null(cancelled.Upi);

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(copies: 4), f.UserId));
        Assert.Equal("copies", ex.Field);
    }

    [Fact]
    public async Task Settings_BranchValueOverridesCompany_NullInherits_NothingFallsBackToDefaults()
    {
        // AC4, BR3
        var f = await SeedAsync();
        var branchId = TestCompany.MainBranchId;
        var companyId = f.Settings.CompanyId;
        var company = new PrintSettings { Id = Guid.NewGuid(), CompanyId = companyId, FooterText = "Company footer", TermsText = "Company terms", ShowHsn = false };
        var branch = new PrintSettings { Id = Guid.NewGuid(), CompanyId = companyId, BranchId = branchId, FooterText = null, ShowHsn = true };
        f.Db.PrintSettings.AddRange(company, branch);
        await f.Db.SaveChangesAsync();
        var resolver = new PrintSettingsResolver(f.Db);

        var inherited = await resolver.ResolveAsync(branchId);
        Assert.Equal("Company footer", inherited.FooterText);
        Assert.Equal("Company terms", inherited.TermsText);
        Assert.True(inherited.ShowHsn);                         // branch tri-state wins
        Assert.Equal(PrintDefaults.ShowDiscount, inherited.ShowDiscount); // nobody set it: system default

        branch.FooterText = "Branch footer";
        await f.Db.SaveChangesAsync();
        Assert.Equal("Branch footer", (await resolver.ResolveAsync(branchId)).FooterText);
        Assert.Equal("Company footer", (await resolver.ResolveAsync(null)).FooterText);
        Assert.False((await resolver.ResolveAsync(null)).ShowHsn);
    }

    [Fact]
    public async Task Settings_NoRowsAtAll_UseSystemDefaults()
    {
        var f = await SeedAsync();
        var effective = await new PrintSettingsResolver(f.Db).ResolveAsync(TestCompany.MainBranchId);
        var invoice = effective.For(PrintDocumentType.SalesInvoice);
        Assert.Equal((PrintFormat.T80, (short)1, true), (invoice.DefaultFormat, invoice.Copies, invoice.CopyLabelsEnabled));
        Assert.False(effective.For(PrintDocumentType.Purchase).CopyLabelsEnabled);
    }

    [Fact]
    public async Task Print_UsesBranchAndCompanyHeader_BankTermsAndUpiOnlyWhileDue()
    {
        // BR8, PD-D25, OP-007
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var account = new FinancialAccount { Id = Guid.NewGuid(), Name = "HDFC", Kind = FinancialAccountKind.Bank, UpiVpa = "sellora@hdfc", UpiPayeeName = "Sellora Mart", CreatedByUserId = f.UserId };
        f.Db.FinancialAccounts.Add(account);
        f.Db.PrintSettings.Add(new PrintSettings
        {
            Id = Guid.NewGuid(), CompanyId = f.Settings.CompanyId, BankName = "HDFC Bank", BankAccountNumber = "5020001", BankIfsc = "HDFC0001", TermsText = "No returns after 7 days.",
            UpiFinancialAccountId = account.Id, ShowYouSaved = true,
        });
        var branch = await f.Db.Branches.SingleAsync();
        branch.Phone = "0484-111";
        await f.Db.SaveChangesAsync();
        var service = NewService(f.Db, "Sales.View");

        var doc = (await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(preview: true), f.UserId))!;

        Assert.Equal("Sellora Mart", doc.Seller.Name);
        Assert.Equal("0484-111", doc.Seller.Phone);
        Assert.Equal("32AAACS1234A1Z9", doc.Seller.Gstin);
        Assert.Equal("Regular", doc.Seller.RegistrationType);
        Assert.Equal("HDFC Bank", doc.Bank!.BankName);
        Assert.Equal("HDFC0001", doc.Bank.Ifsc);
        Assert.Equal("No returns after 7 days.", doc.Terms);
        Assert.Equal(new PrintUpiDto("sellora@hdfc", "Sellora Mart", sale.GrandTotal), doc.Upi);

        (await f.Db.SalesInvoices.SingleAsync()).PaidAmount = sale.GrandTotal;
        await f.Db.SaveChangesAsync();
        var paid = (await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(preview: true), f.UserId))!;
        Assert.Null(paid.Upi);
        Assert.Equal(0m, paid.Totals.Due);
    }

    [Theory]
    [InlineData(PrintFormat.T80)]
    [InlineData(PrintFormat.T112)]
    [InlineData(PrintFormat.A4)]
    [InlineData(PrintFormat.A5)]
    public async Task Pdf_ReturnsPdfBytes_NamedByInvoiceNumber_AndAlwaysLogs(PrintFormat format)
    {
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        f.Db.PrintSettings.Add(new PrintSettings { Id = Guid.NewGuid(), CompanyId = f.Settings.CompanyId, ShowYouSaved = true, FooterText = "Thank you" });
        await f.Db.SaveChangesAsync();

        var pdf = await NewService(f.Db, "Sales.View").PrintPdfAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(format, preview: true), f.UserId);

        Assert.Equal(sale.InvoiceNo + ".pdf", pdf!.FileName);
        Assert.True(pdf.Content.Length > 1000);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf.Content, 0, 4));
        var log = await f.Db.PrintLogs.SingleAsync();
        Assert.Equal((PrintOutput.Pdf, format, 1), (log.Output, log.Format, log.CopyNo));
    }

    [Fact]
    public async Task Pdf_ManyLinesCancelledReprintWithLongNames_Renders()
    {
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var line = await f.Db.SalesInvoiceLines.SingleAsync();
        line.ProductName = new string('x', 200) + " ചോറ്"; // wraps in full; Malayalam falls back to the bundled font
        (await f.Db.SalesInvoices.SingleAsync()).Status = SalesStatus.Cancelled;
        await f.Db.SaveChangesAsync();
        var service = NewService(f.Db, "Sales.View");
        await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(), f.UserId);

        var pdf = await service.PrintPdfAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(PrintFormat.T80, copies: 3), f.UserId);

        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf!.Content, 0, 4));
        Assert.True(PdfFonts.FontsRegistered);
    }

    [Fact]
    public async Task PrintController_UnknownDocType_IsBadRequest_AndPdfActionReturnsAPdfFile()
    {
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var service = NewService(f.Db, "Sales.View");
        var controller = new PrintController(service, f.Db) { ControllerContext = Context(f.UserId) };

        await Assert.ThrowsAsync<DomainValidationException>(() => controller.Options("nope", sale.Id, default));
        var result = Assert.IsType<FileContentResult>(await controller.Pdf("sales-invoice", sale.Id, new PrintRequest(PrintFormat.A4, null, null), default));
        Assert.Equal("application/pdf", result.ContentType);
        Assert.Equal(sale.InvoiceNo + ".pdf", result.FileDownloadName);
        Assert.IsType<NotFoundResult>(await controller.Pdf("sales-invoice", Guid.NewGuid(), new PrintRequest(PrintFormat.A4, null, null), default));
    }

    [Fact]
    public async Task CustomerGstin_IsNormalisedOnCreateAndUpdate_AndInvalidIsAFieldError()
    {
        // PD-D28
        var f = await SeedAsync();
        var controller = new CustomersController(f.Db) { ControllerContext = Context(f.UserId) };

        var created = await controller.Create(new UpsertCustomerRequest("B2B Buyer", null, null, Gstin: " 27abcde1234f1z5 "), default);
        var dto = Assert.IsType<CustomerDto>(Assert.IsType<CreatedAtActionResult>(created.Result).Value);
        Assert.Equal("27ABCDE1234F1Z5", dto.Gstin);

        var bad = await controller.Update(dto.Id, new UpsertCustomerRequest("B2B Buyer", null, null, Gstin: "NOT-A-GSTIN"), default);
        var problem = Assert.IsType<ValidationProblemDetails>(Assert.IsAssignableFrom<ObjectResult>(bad.Result).Value);
        Assert.Contains("Gstin", problem.Errors.Keys);
        Assert.Equal("27ABCDE1234F1Z5", (await f.Db.Customers.SingleAsync(c => c.Id == dto.Id)).Gstin);

        controller = new CustomersController(f.Db) { ControllerContext = Context(f.UserId) }; // a fresh ModelState
        var cleared = await controller.Update(dto.Id, new UpsertCustomerRequest("B2B Buyer", null, null, Gstin: "  "), default);
        Assert.Null(Assert.IsType<CustomerDto>(Assert.IsType<OkObjectResult>(cleared.Result).Value).Gstin);
    }

    [Fact]
    public async Task BusinessSettings_GstRegistrationType_IsExposedAndUpdated()
    {
        var f = await SeedAsync();
        f.Db.Companies.Add(new Company { Id = Sellora.Domain.Companies.DefaultTenant.CompanyId, Code = "DEF", Name = "Sellora Mart" });
        await f.Db.SaveChangesAsync();
        var controller = new SettingsController(f.Db, new BranchService(f.Db, new StockLocationUsageService(f.Db))) { ControllerContext = Context(f.UserId) };
        var current = Assert.IsType<BusinessSettingsDto>(Assert.IsType<OkObjectResult>((await controller.Get(default)).Result).Value);
        Assert.Equal(GstRegistrationType.Regular, current.GstRegistrationType);

        var updated = await controller.Update(new UpdateBusinessSettingsRequest("Sellora Mart", null, null, null, null, null, null, "INV", f.Settings.BaseCurrencyId, GstRegistrationType: GstRegistrationType.Composition), default);
        Assert.Equal(GstRegistrationType.Composition, Assert.IsType<BusinessSettingsDto>(Assert.IsType<OkObjectResult>(updated.Result).Value).GstRegistrationType);

        var unchanged = await controller.Update(new UpdateBusinessSettingsRequest("Sellora Mart", null, null, null, null, null, null, "INV", f.Settings.BaseCurrencyId), default);
        Assert.Equal(GstRegistrationType.Composition, Assert.IsType<BusinessSettingsDto>(Assert.IsType<OkObjectResult>(unchanged.Result).Value).GstRegistrationType);
    }

    [Fact]
    public async Task SettingsService_ValidatesFormatCopiesAndLogo_ReplacesLogoWithoutOrphans()
    {
        var f = await SeedAsync();
        var service = new PrintSettingsService(f.Db);
        PrintSettingsInput Input(params PrintDocumentTypeSettingInput[] types) =>
            new(null, "Footer", null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, types);

        var format = await Assert.ThrowsAsync<DomainValidationException>(() => service.UpsertAsync(null, Input(new PrintDocumentTypeSettingInput(PrintDocumentType.Purchase, PrintFormat.T80, null, null)), f.UserId));
        Assert.Equal("DefaultFormat", format.Errors.Single().Field);
        var copies = await Assert.ThrowsAsync<DomainValidationException>(() => service.UpsertAsync(null, Input(new PrintDocumentTypeSettingInput(PrintDocumentType.SalesInvoice, null, 4, null)), f.UserId));
        Assert.Equal("Copies", copies.Errors.Single().Field);

        var row = await service.UpsertAsync(null, Input(new PrintDocumentTypeSettingInput(PrintDocumentType.SalesInvoice, PrintFormat.A4, 2, true)), f.UserId);
        Assert.Equal("Footer", row!.FooterText);
        Assert.Equal(PrintFormat.A4, (await new PrintSettingsResolver(f.Db).ResolveAsync(null)).For(PrintDocumentType.SalesInvoice).DefaultFormat);
        // a second PUT is a full replace: the unlisted type inherits again
        await service.UpsertAsync(null, Input(), f.UserId);
        Assert.Equal(PrintFormat.T80, (await new PrintSettingsResolver(f.Db).ResolveAsync(null)).For(PrintDocumentType.SalesInvoice).DefaultFormat);

        var notImage = await Assert.ThrowsAsync<DomainValidationException>(() => service.SetLogoAsync(null, Encoding.ASCII.GetBytes("GIF89a....."), f.UserId));
        Assert.Equal("Logo", notImage.Field);
        var tooBig = await Assert.ThrowsAsync<DomainValidationException>(() => service.SetLogoAsync(null, Png(PrintSettingsService.MaxLogoBytes + 1), f.UserId));
        Assert.Equal("Logo", tooBig.Field);

        var first = await service.SetLogoAsync(null, Png(100), f.UserId);
        var second = await service.SetLogoAsync(null, Png(200), f.UserId);
        Assert.NotEqual(first!.LogoId, second!.LogoId);
        var logo = await f.Db.PrintLogos.SingleAsync(); // the replaced logo is gone
        Assert.Equal((second.LogoId, "image/png", 200), (logo.Id, logo.ContentType, logo.SizeBytes));
        Assert.Equal(second.Sha256, logo.Sha256);

        Assert.True(await service.RemoveLogoAsync(null));
        Assert.Empty(f.Db.PrintLogos);
        Assert.False(await service.RemoveLogoAsync(null));
    }

    [Fact]
    public async Task SettingsService_UpiAccountMustBeABankAccountWithVpaInScope()
    {
        var f = await SeedAsync();
        var branchId = TestCompany.MainBranchId;
        var cash = new FinancialAccount { Id = Guid.NewGuid(), Name = "Cash", Kind = FinancialAccountKind.Cash, CreatedByUserId = f.UserId };
        var branchBank = new FinancialAccount { Id = Guid.NewGuid(), Name = "Branch bank", Kind = FinancialAccountKind.Bank, UpiVpa = "b@bank", BranchId = branchId, CreatedByUserId = f.UserId };
        var companyBank = new FinancialAccount { Id = Guid.NewGuid(), Name = "Company bank", Kind = FinancialAccountKind.Bank, UpiVpa = "c@bank", CreatedByUserId = f.UserId };
        f.Db.FinancialAccounts.AddRange(cash, branchBank, companyBank);
        await f.Db.SaveChangesAsync();
        var service = new PrintSettingsService(f.Db);
        PrintSettingsInput With(Guid account) => new(null, null, null, null, null, null, null, null, null, account, null, null, null, null, null, null, null, null, null, null);

        Assert.Equal("UpiFinancialAccountId", (await Assert.ThrowsAsync<DomainValidationException>(() => service.UpsertAsync(null, With(cash.Id), f.UserId))).Field);
        Assert.Equal("UpiFinancialAccountId", (await Assert.ThrowsAsync<DomainValidationException>(() => service.UpsertAsync(null, With(branchBank.Id), f.UserId))).Field);
        Assert.NotNull(await service.UpsertAsync(null, With(companyBank.Id), f.UserId));
        Assert.NotNull(await service.UpsertAsync(branchId, With(branchBank.Id), f.UserId));
        Assert.Null(await service.UpsertAsync(Guid.NewGuid(), With(companyBank.Id), f.UserId)); // unknown branch = 404
        Assert.True(await service.DeleteBranchAsync(branchId));
    }

    [Fact]
    public async Task CopyLabels_ThreeCopiesWithLabelsOn_AreOrdered_AndOffMeansNone()
    {
        // AC7: the label list is the first N of Original / Duplicate / Triplicate, N = copies.
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var service = NewService(f.Db, "Sales.View");

        Assert.Equal(["Original for Recipient"], (await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(copies: 1, preview: true), f.UserId))!.CopyLabels);
        Assert.Equal(["Original for Recipient", "Duplicate for Transporter"], (await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(copies: 2, preview: true), f.UserId))!.CopyLabels);
        Assert.Equal(["Original for Recipient", "Duplicate for Transporter", "Triplicate for Supplier"],
            (await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(copies: 3, preview: true), f.UserId))!.CopyLabels);

        f.Db.PrintSettings.Add(new PrintSettings
        {
            Id = Guid.NewGuid(), CompanyId = f.Settings.CompanyId,
            DocumentTypes = { new PrintDocumentTypeSettings { Id = Guid.NewGuid(), CompanyId = f.Settings.CompanyId, DocumentType = PrintDocumentType.SalesInvoice, CopyLabelsEnabled = false, Copies = 3 } },
        });
        await f.Db.SaveChangesAsync();
        // labels off: none, whether copies come from the setting (3) or the request
        Assert.Empty((await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(preview: true), f.UserId))!.CopyLabels);
        Assert.Empty((await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(copies: 3, preview: true), f.UserId))!.CopyLabels);
    }

    [Fact]
    public async Task Print_NotCancelledInvoice_IsNotFlaggedCancelled()
    {
        // AC11 (negative side)
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        Assert.False((await NewService(f.Db, "Sales.View").PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(preview: true), f.UserId))!.IsCancelled);
    }

    [Theory]
    [InlineData(PrintFormat.T80)]
    [InlineData(PrintFormat.A4)]
    public async Task Print_NoLogoAndNoGstinAnywhere_PrintsWithoutError_AndOmitsThoseFields(PrintFormat format)
    {
        // AC15
        var f = await SeedAsync();
        var customer = await f.Db.Customers.SingleAsync(c => c.Id == f.Customer.Id);
        customer.Gstin = null;
        (await f.Db.BusinessSettings.SingleAsync()).Gstin = null;
        (await f.Db.Branches.SingleAsync()).Gstin = null;
        await f.Db.SaveChangesAsync();
        var sale = await SellAsync(f); // snapshots the (now empty) customer GSTIN
        var service = NewService(f.Db, "Sales.View");

        var doc = (await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(format, preview: true), f.UserId))!;
        Assert.Null(doc.Seller.Gstin);
        Assert.Null(doc.Seller.LogoId);
        Assert.Null(doc.Party!.Gstin);
        Assert.Null(doc.Party.PlaceOfSupply);
        Assert.Equal("Tax Invoice", doc.Title); // BR13: the title follows the seller registration, not the missing GSTIN

        var pdf = await service.PrintPdfAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(format), f.UserId);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf!.Content, 0, 4));
    }

    [Fact]
    public async Task Print_ShowLogoWithAnUndecodableLogo_StillRendersThePdf()
    {
        // AC15: a logo row whose bytes are not an image must not fail the document.
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var logoId = Guid.NewGuid();
        f.Db.PrintLogos.Add(new PrintLogo { Id = logoId, CompanyId = f.Settings.CompanyId, ContentType = "image/png", Content = [1, 2, 3, 4, 5, 6, 7, 8], SizeBytes = 8, Sha256 = "x" });
        f.Db.PrintSettings.Add(new PrintSettings { Id = Guid.NewGuid(), CompanyId = f.Settings.CompanyId, LogoId = logoId, ShowLogo = true });
        await f.Db.SaveChangesAsync();

        var pdf = await NewService(f.Db, "Sales.View").PrintPdfAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(PrintFormat.A4), f.UserId);

        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf!.Content, 0, 4));
    }

    [Fact]
    public async Task Pdf_A4With150Lines_SpansSeveralPages_AndRendersUnderThreeSeconds()
    {
        // AC13
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var service = NewService(f.Db, "Sales.View");
        var single = (await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(PrintFormat.A4, preview: true), f.UserId))!;
        var template = single.Lines.Single();
        var big = single with { Lines = Enumerable.Range(1, 150).Select(i => template with { Sn = i, Name = $"Product number {i} with a reasonably long descriptive name" }).ToList() };
        var renderer = new PrintPdfRenderer();
        renderer.Render(single, null); // warm-up: font registration and QuestPDF initialisation are not part of the budget

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var bigPdf = renderer.Render(big, null);
        watch.Stop();
        var onePage = renderer.Render(single, null);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"150-line A4 PDF took {watch.Elapsed.TotalSeconds:F2}s");
        Assert.Equal(1, PageCount(onePage));
        Assert.True(PageCount(bigPdf) > 1, $"expected more than one page, found {PageCount(bigPdf)}");
    }

    private static int PageCount(byte[] pdf) =>
        System.Text.RegularExpressions.Regex.Matches(Encoding.Latin1.GetString(pdf), @"/Type\s*/Page(?![a-zA-Z])").Count;

    private sealed class ThrowingRenderer : IPrintPdfRenderer
    {
        public byte[] Render(PrintDocumentDto document, byte[]? logo) => throw new InvalidOperationException("renderer failed");
    }

    [Fact]
    public async Task PdfRenderFailure_LeavesTheSaleUntouched_AndOnlyThePrintLogChanges()
    {
        // AC19-adjacent: printing never writes to the sale; a failing render surfaces the error and the document is unchanged.
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var before = await f.Db.SalesInvoices.AsNoTracking().SingleAsync();
        var stockBefore = await f.Db.StockItems.AsNoTracking().Select(s => s.QuantityOnHand).SingleAsync();
        var movements = await f.Db.StockMovements.CountAsync();
        var service = new PrintService(f.Db, new FakeEffectivePermissions("Sales.View"), new PrintSettingsResolver(f.Db), [new SalesInvoicePrintBuilder(f.Db)], new ThrowingRenderer());

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PrintPdfAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(PrintFormat.A4), f.UserId));

        var after = await f.Db.SalesInvoices.AsNoTracking().SingleAsync();
        Assert.Equal((before.GrandTotal, before.PaidAmount, before.Status, before.InvoiceNo, before.CustomerName), (after.GrandTotal, after.PaidAmount, after.Status, after.InvoiceNo, after.CustomerName));
        Assert.Equal(stockBefore, await f.Db.StockItems.AsNoTracking().Select(s => s.QuantityOnHand).SingleAsync());
        Assert.Equal(movements, await f.Db.StockMovements.CountAsync());
    }

    [Fact]
    public async Task CreateSale_SnapshotsPartyAndProductNames_IncludingTheCustomerState()
    {
        // PD-D27/PD-D29: every sale is created by SalesService.CreateSaleAsync (POS, van and API all call it), so the snapshot is written for each.
        var f = await SeedAsync();
        var country = new Country { Id = Guid.NewGuid(), Code = "IN", Name = "India" };
        var state = new State { Id = Guid.NewGuid(), Name = "Kerala", Code = "KL", CountryId = country.Id };
        var customer = await f.Db.Customers.SingleAsync(c => c.Id == f.Customer.Id);
        f.Db.AddRange(country, state);
        customer.CountryId = country.Id;
        customer.StateId = state.Id;
        await f.Db.SaveChangesAsync();

        var sale = await SellAsync(f);
        var walkIn = await SellAsync(f, f.Walkin);

        Assert.Equal(("Kerala Stores", "9447000000", "12 MG Road", "Kerala", "32ABCDE1234F1Z5"), (sale.CustomerName, sale.CustomerPhone, sale.CustomerAddress, sale.CustomerStateName, sale.CustomerGstin));
        Assert.Null(walkIn.CustomerStateName);
        Assert.All(new[] { sale, walkIn }, s => Assert.All(s.Lines, l => Assert.Equal("Ponni Rice", l.ProductName)));
    }

    private static PrintSettingsController SettingsController(Fixture f) =>
        new(f.Db, new PrintSettingsService(f.Db), new PrintSettingsResolver(f.Db), new PrintPreviewService(f.Db, new PrintPdfRenderer())) { ControllerContext = Context(f.UserId) };

    private static PrintSettingsRequest Request(string? footer = null, params PrintDocumentTypeSettingDto[] types) =>
        new(HeaderLines: null, FooterText: footer, TermsText: null, SignatureLabel: null, BankAccountName: null, BankName: null, BankAccountNumber: null, BankIfsc: null, BankBranchName: null,
            UpiFinancialAccountId: null, ShowLogo: null, ShowBankDetails: null, ShowUpiQr: null, ShowHsn: null, ShowDiscount: null, ShowYouSaved: null, ShowSignature: null, ShowTerms: null, ChallanShowValue: null, DocumentTypes: types);

    [Fact]
    public void PrintSettingsEndpoints_RequireThePrintSettingsManagePolicy_OnEveryAction()
    {
        // AC17: a caller without PrintSettings.Manage is refused (403) by the policy; no action opts out.
        var type = typeof(PrintSettingsController);
        var policies = type.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true).Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().Select(a => a.Policy).ToList();
        Assert.Contains("PrintSettings.Manage", policies);
        Assert.Empty(type.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute), true));
        foreach (var m in type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
        {
            Assert.Empty(m.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute), true));
        }
        Assert.Contains(Sellora.Domain.Permissions.PermissionCatalog.All, p => p.Code == "PrintSettings.Manage");
    }

    [Fact]
    public async Task SettingsEndpoints_CompanyPutThenEffectiveGet_ReflectsIt_AndBranchDeleteInheritsAgain()
    {
        // AC17, AC4
        var f = await SeedAsync();
        var controller = SettingsController(f);
        var branchId = TestCompany.MainBranchId;

        Assert.IsType<OkObjectResult>((await controller.PutCompany(Request("Company footer", new PrintDocumentTypeSettingDto(PrintDocumentType.SalesInvoice, PrintFormat.A5, 2, true)), default)).Result);
        var effective = Assert.IsType<EffectivePrintSettings>(Assert.IsType<OkObjectResult>((await controller.Effective(branchId, default)).Result).Value);
        Assert.Equal("Company footer", effective.FooterText);
        Assert.Equal((PrintFormat.A5, (short)2), (effective.For(PrintDocumentType.SalesInvoice).DefaultFormat, effective.For(PrintDocumentType.SalesInvoice).Copies));

        Assert.IsType<OkObjectResult>((await controller.PutBranch(branchId, Request("Branch footer"), default)).Result);
        Assert.Equal("Branch footer", Assert.IsType<EffectivePrintSettings>(Assert.IsType<OkObjectResult>((await controller.Effective(branchId, default)).Result).Value).FooterText);

        Assert.IsType<NoContentResult>(await controller.DeleteBranch(branchId, default));
        Assert.Equal("Company footer", Assert.IsType<EffectivePrintSettings>(Assert.IsType<OkObjectResult>((await controller.Effective(branchId, default)).Result).Value).FooterText);
        Assert.IsType<NotFoundResult>(await controller.DeleteBranch(branchId, default)); // nothing left to remove
    }

    [Fact]
    public async Task Print_CarriesPoweredBy_OnByDefault_AndOffOnceTheSettingIsOff()
    {
        var f = await SeedAsync();
        var sale = await SellAsync(f);
        var service = NewService(f.Db, "Sales.View");

        Assert.True((await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(preview: true), f.UserId))!.PoweredBy);

        await SettingsController(f).PutCompany(Request() with { ShowPoweredBy = false }, default);
        f.Db.ChangeTracker.Clear();
        Assert.False((await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(preview: true), f.UserId))!.PoweredBy);
        Assert.False((await service.PrintAsync(PrintDocumentType.SalesInvoice, sale.Id, Browser(PrintFormat.A4), f.UserId))!.PoweredBy);
    }

    [Fact]
    public async Task SettingsList_ShowsWhoLastChangedTheRow()
    {
        var f = await SeedAsync();
        var controller = SettingsController(f);
        await controller.PutCompany(Request("Footer") with { ShowPoweredBy = false }, default);

        var list = Assert.IsType<PrintSettingsListDto>(Assert.IsType<OkObjectResult>((await controller.Get(default)).Result).Value);
        Assert.Equal("Ravi Krishnan", list.Company.UpdatedByName);
        Assert.NotNull(list.Company.UpdatedAt);
        Assert.False(list.Company.ShowPoweredBy);
    }

    [Fact]
    public async Task SettingsEndpoints_UnknownBranch_IsNotFound_OnPutDeleteAndEffective()
    {
        // AC17: a branch outside the caller's company (invisible through the company filter) behaves as unknown.
        var f = await SeedAsync();
        var controller = SettingsController(f);
        var other = Guid.NewGuid();

        Assert.IsType<NotFoundResult>((await controller.PutBranch(other, Request("x"), default)).Result);
        Assert.IsType<NotFoundResult>(await controller.DeleteBranch(other, default));
        Assert.IsType<NotFoundResult>((await controller.Effective(other, default)).Result);
        Assert.Empty(f.Db.PrintSettings);
    }

    [Fact]
    public async Task SettingsEndpoints_FormatNotAllowedOrCopiesAboveThree_AreFieldErrors()
    {
        // AC17: surfaces as 400 ValidationProblemDetails keyed DefaultFormat / Copies through the global exception handler.
        var f = await SeedAsync();
        var controller = SettingsController(f);

        var format = await Assert.ThrowsAsync<DomainValidationException>(() => controller.PutCompany(Request(null, new PrintDocumentTypeSettingDto(PrintDocumentType.Purchase, PrintFormat.T112, null, null)), default));
        Assert.Equal("DefaultFormat", format.Field);
        var copies = await Assert.ThrowsAsync<DomainValidationException>(() => controller.PutCompany(Request(null, new PrintDocumentTypeSettingDto(PrintDocumentType.SalesInvoice, null, 4, null)), default));
        Assert.Equal("Copies", copies.Field);
        Assert.Empty(f.Db.PrintSettings);
    }

    [Fact]
    public async Task UploadLogo_NonImageBytesLabelledPng_IsALogoFieldError_AndOverLimitIsRefused_AndReplaceDeletesTheOldRow()
    {
        var f = await SeedAsync();
        var controller = SettingsController(f);

        var fake = await Assert.ThrowsAsync<DomainValidationException>(() => controller.UploadLogo(FormFileOf(Encoding.ASCII.GetBytes("this is not an image at all"), "image/png"), null, default));
        Assert.Equal("Logo", fake.Field);

        var big = Assert.IsAssignableFrom<ObjectResult>((await controller.UploadLogo(FormFileOf(Png(PrintSettingsService.MaxLogoBytes + 1), "image/png"), null, default)).Result);
        Assert.Contains("Logo", Assert.IsType<ValidationProblemDetails>(big.Value).Errors.Keys);
        Assert.Empty(f.Db.PrintLogos);

        var atLimit = Assert.IsType<OkObjectResult>((await controller.UploadLogo(FormFileOf(Png(PrintSettingsService.MaxLogoBytes), "image/png"), null, default)).Result);
        var firstId = Assert.IsType<PrintLogoDto>(atLimit.Value).LogoId;
        var replaced = Assert.IsType<OkObjectResult>((await controller.UploadLogo(FormFileOf(Png(300), "image/png"), null, default)).Result);

        var only = await f.Db.PrintLogos.SingleAsync();
        Assert.Equal(Assert.IsType<PrintLogoDto>(replaced.Value).LogoId, only.Id);
        Assert.NotEqual(firstId, only.Id);
    }

    private static Microsoft.AspNetCore.Http.IFormFile FormFileOf(byte[] bytes, string contentType) =>
        new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "logo.png") { Headers = new HeaderDictionary(), ContentType = contentType };

    private static byte[] Png(int length)
    {
        var bytes = new byte[length];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
        return bytes;
    }

    private static ControllerContext Context(Guid userId)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId.ToString()) };
        var services = new ServiceCollection().AddLogging().AddMvcCore().Services.BuildServiceProvider();
        return new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")), RequestServices = services } };
    }
}
