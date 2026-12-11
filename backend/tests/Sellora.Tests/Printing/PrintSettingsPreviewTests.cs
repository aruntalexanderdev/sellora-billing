using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services.Printing;
using Sellora.Infrastructure.Services.Printing.Pdf;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Printing;

/// <summary>Print settings preview: draft merged like a real print, applied to the sample document, nothing saved or logged.</summary>
public class PrintSettingsPreviewTests
{
    private static async Task<SelloraDbContext> SeedAsync()
    {
        var options = new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = TestCompany.NewDb(options);
        var inr = new Currency { Id = Guid.NewGuid(), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        db.AddRange(inr, new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "Sellora Mart", AddressLine = "1 Main St", City = "Kochi", Gstin = "32AAACS1234A1Z9", InvoicePrefix = "INV", BaseCurrencyId = inr.Id });
        await db.SaveChangesAsync();
        return db;
    }

    private static PrintPreviewService Service(SelloraDbContext db) => new(db, new PrintPdfRenderer());

    private static PrintSettingsInput Draft(
        string? footer = null, string? terms = null, string? signature = null, bool? showHsn = null, bool? showSignature = null, bool? challanValue = null,
        bool? poweredBy = null, params PrintDocumentTypeSettingInput[] types) =>
        new(null, footer, terms, signature, null, null, null, null, null, null, null, null, null, showHsn, null, null, showSignature, null, challanValue, types, poweredBy);

    private static PrintPreviewInput Input(PrintSettingsInput draft, PrintDocumentType type = PrintDocumentType.SalesInvoice, PrintFormat format = PrintFormat.A4, Guid? branchId = null) =>
        new(branchId, type, format, draft);

    [Fact]
    public async Task CompanyDraft_IsAppliedToTheSample_WithoutSavingOrLogging()
    {
        var db = await SeedAsync();

        var doc = await Service(db).BuildAsync(Input(Draft(footer: "  Draft footer  ", showHsn: false, poweredBy: false)));

        Assert.NotNull(doc);
        Assert.Equal("Draft footer", doc.Footer);
        Assert.False(doc.Columns.Hsn);
        Assert.False(doc.PoweredBy);
        Assert.Equal("Tax Invoice", doc.Title);
        Assert.Equal("Sellora Mart", doc.Seller.Name);
        Assert.Empty(db.PrintSettings);
        Assert.Empty(db.PrintLogs);
    }

    [Fact]
    public async Task BranchDraft_InheritsTheSavedCompanyRow_ForUnsetFields()
    {
        var db = await SeedAsync();
        await new PrintSettingsService(db).UpsertAsync(null, Draft(footer: "Company footer", terms: "Company terms"), Guid.NewGuid());

        var doc = await Service(db).BuildAsync(Input(Draft(signature: "Store manager", showSignature: true), branchId: TestCompany.MainBranchId));

        Assert.Equal(("Company footer", "Company terms", "Store manager"), (doc!.Footer, doc.Terms, doc.SignatureLabel));
        Assert.True(doc.PoweredBy); // system default
        Assert.Single(db.PrintSettings); // the branch draft was not saved
    }

    [Fact]
    public async Task CopyLabels_FollowTheDraftCopies_AndTypesWithoutLabelsGetNone()
    {
        var db = await SeedAsync();
        var draft = Draft(types: [new(PrintDocumentType.SalesInvoice, null, 3, true), new(PrintDocumentType.Shipment, null, 2, true)]);

        var invoice = await Service(db).BuildAsync(Input(draft));
        var shipment = await Service(db).BuildAsync(Input(draft, PrintDocumentType.Shipment));

        Assert.Equal(PrintDefaults.CopyLabels, invoice!.CopyLabels);
        Assert.Empty(shipment!.CopyLabels);
        Assert.Equal(PrintLayout.Challan, shipment.Layout);
    }

    [Fact]
    public async Task ChallanValueOff_SendsNoMoneyOnTheChallan()
    {
        var db = await SeedAsync();

        var doc = await Service(db).BuildAsync(Input(Draft(challanValue: false), PrintDocumentType.StockTransfer));

        Assert.False(doc!.Columns.Value);
        Assert.All(doc.Lines, l => Assert.Equal((0m, 0m), (l.Rate, l.LineTotal)));
        Assert.Equal(0m, doc.Totals.Net);
    }

    [Theory]
    [InlineData(PrintDocumentType.SalesInvoice, PrintLayout.Invoice)]
    [InlineData(PrintDocumentType.SalesReturn, PrintLayout.Invoice)]
    [InlineData(PrintDocumentType.Purchase, PrintLayout.Invoice)]
    [InlineData(PrintDocumentType.PurchaseReturn, PrintLayout.Invoice)]
    [InlineData(PrintDocumentType.StockTransfer, PrintLayout.Challan)]
    [InlineData(PrintDocumentType.Shipment, PrintLayout.Challan)]
    [InlineData(PrintDocumentType.Consignment, PrintLayout.Challan)]
    [InlineData(PrintDocumentType.SendBack, PrintLayout.Challan)]
    [InlineData(PrintDocumentType.StockAdjustment, PrintLayout.Challan)]
    [InlineData(PrintDocumentType.Expense, PrintLayout.Voucher)]
    public async Task EveryPrintableType_HasASample_InItsLayout(PrintDocumentType type, PrintLayout layout)
    {
        var db = await SeedAsync();
        var doc = await Service(db).BuildAsync(Input(Draft(), type));
        Assert.Equal(layout, doc!.Layout);
        Assert.NotEmpty(doc.Lines);
        Assert.Equal(PrintFormats.ToSlug(type), doc.DocumentType);
    }

    [Fact]
    public async Task FormatNotAllowed_OrVoucherType_AreFieldErrors_AndUnknownBranchIsNull()
    {
        var db = await SeedAsync();

        var format = await Assert.ThrowsAsync<DomainValidationException>(() => Service(db).BuildAsync(Input(Draft(), PrintDocumentType.Purchase, PrintFormat.T80)));
        Assert.Equal("format", format.Field);
        var type = await Assert.ThrowsAsync<DomainValidationException>(() => Service(db).BuildAsync(Input(Draft(), PrintDocumentType.ReceiptVoucher)));
        Assert.Equal("documentType", type.Field);
        Assert.Null(await Service(db).BuildAsync(Input(Draft(), branchId: Guid.NewGuid())));
    }

    [Fact]
    public async Task Inherited_IsTheSystemDefaultForTheCompany_AndTheCompanyForABranch()
    {
        var db = await SeedAsync();
        await new PrintSettingsService(db).UpsertAsync(null, Draft(footer: "Company footer", poweredBy: false, types: [new(PrintDocumentType.SalesInvoice, PrintFormat.A5, 2, null)]), Guid.NewGuid());

        var company = await Service(db).InheritedAsync(null);
        var branch = await Service(db).InheritedAsync(TestCompany.MainBranchId);

        Assert.Null(company!.FooterText);
        Assert.True(company.ShowPoweredBy);
        Assert.Equal(PrintFormat.T80, company.For(PrintDocumentType.SalesInvoice).DefaultFormat);
        Assert.Equal(("Company footer", false), (branch!.FooterText, branch.ShowPoweredBy));
        Assert.Equal((PrintFormat.A5, (short)2), (branch.For(PrintDocumentType.SalesInvoice).DefaultFormat, branch.For(PrintDocumentType.SalesInvoice).Copies));
        Assert.Null(await Service(db).InheritedAsync(Guid.NewGuid()));
    }

    [Theory]
    [InlineData(PrintDocumentType.SalesInvoice, PrintFormat.A4)]
    [InlineData(PrintDocumentType.SalesInvoice, PrintFormat.T80)]
    [InlineData(PrintDocumentType.Consignment, PrintFormat.A5)]
    public async Task Pdf_RendersTheSample_WithThePoweredByLine(PrintDocumentType type, PrintFormat format)
    {
        var db = await SeedAsync();

        var pdf = await Service(db).PdfAsync(Input(Draft(), type, format));

        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdf!.Content, 0, 4));
        Assert.EndsWith(".pdf", pdf.FileName);
        Assert.Empty(db.PrintLogs);
    }
}
