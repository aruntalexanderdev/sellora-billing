using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Api.Reports;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Companies;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services.Printing;
using Sellora.Infrastructure.Services.Printing.Pdf;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Reports;

/// <summary>P4b report print (print-documents "P4 design"): the eleven remaining reports' mappers, the row cap, hidden cash-bank figures, authorization parity with the screen actions, PDFs and defaults.</summary>
public class ReportPrintP4bTests
{
    private static readonly Guid UserId = new("00000001-0000-4000-8000-000000000001");
    private static readonly DateOnly Sep1 = new(2026, 9, 1);
    private static readonly DateOnly Sep30 = new(2026, 9, 30);
    private static readonly string[] Codes = ["Reports.Purchase", "Reports.Movement", "Reports.Tax", "Reports.Accounts", "Inventory.View"];

    private static ReportPrintController Print(SelloraDbContext db, IEffectivePermissionService? permissions = null, int maxRows = 5000)
    {
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, UserId.ToString())], "test")) };
        return new ReportPrintController(db, permissions ?? new FakeEffectivePermissions(Codes), new PrintSettingsResolver(db), new ReportPdfRenderer(), Options.Create(new PrintingOptions { ReportMaxRows = maxRows }),
            NullLogger<ReportPrintController>.Instance, null) { ControllerContext = new ControllerContext { HttpContext = http } };
    }

    private static ReportPrintDto Report(IActionResult result) => Assert.IsType<ReportPrintDto>(Assert.IsType<OkObjectResult>(result).Value);

    private static void AssertPdf(IActionResult result)
    {
        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("application/pdf", file.ContentType);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(file.FileContents, 0, 4));
    }

    private static ReportPrintFrame Frame(string key = "x") => new(key, "T", PrintFormat.A4Landscape, new ReportPrintHeader(new PrintSellerDto("S", [], null, null, null, "Regular", null), "All branches"), [],
        new ReportPrintPeriod(null, null), "u", DateTimeOffset.UnixEpoch, "x", new ReportPrintCurrency("INR", "₹", 2));

    // ------------------------------------------------------------------ mappers (pure)

    [Fact]
    public void Purchases_TotalsAreValueOnly_AndNoteCancelledAndForeignCurrency()
    {
        PurchaseReportRowDto Row(string no, decimal taxable, decimal tax, decimal grand, decimal paid, PurchaseStatus status, string currency) =>
            new(Guid.NewGuid(), no, Sep1, "S", taxable, tax, 0m, grand, paid, grand - paid, status, currency, grand, Guid.NewGuid(), "B", "Branch", taxable);
        var all = new PagedResult<PurchaseReportRowDto>([Row("P1", 100m, 5m, 105m, 100m, PurchaseStatus.Completed, "INR"), Row("P2", 200m, 10m, 210m, 0m, PurchaseStatus.Cancelled, "USD")], 2, 1, 2);

        var r = ReportPrintMappers.Purchases(all, Frame());

        var totals = r.Tables.Single().Totals!;
        Assert.Equal(300m, totals["taxable"]);
        Assert.Equal(315m, totals["grandTotal"]);
        Assert.Equal(215m, totals["due"]);
        Assert.Equal(2, r.RowCount);
        Assert.Contains(r.Notes, n => n.Contains("1 cancelled"));
        Assert.Contains(r.Notes, n => n.Contains("foreign-currency"));
    }

    [Fact]
    public void StockMovement_HasNoTotals_QuantityCarriesTheBaseDecimals_AndTimesAreIst()
    {
        var at = new DateTimeOffset(2026, 9, 30, 23, 30, 0, TimeSpan.Zero); // 05:00 IST on 1 Oct
        StockMovementReportRowDto Row(decimal qty, int dp, decimal? entered, int? enteredDp, string? unit) =>
            new(Guid.NewGuid(), at, "P", "SKU", "kg", StockMovementType.Sale, qty, "SalesInvoice", "INV-1", "U", null, entered, null, unit, null, enteredDp, dp, Guid.NewGuid(), "M", "Main", null);
        var all = new PagedResult<StockMovementReportRowDto>([Row(-0.25m, 3, 0.25m, 3, "kg"), Row(-3m, 0, null, null, null)], 2, 1, 2);

        var r = ReportPrintMappers.StockMovement(all, Frame());

        var table = r.Tables.Single();
        Assert.Null(table.Totals);
        Assert.Empty(table.Groups);
        Assert.Equal(3, table.Rows[0].DecimalsOverride!["quantity"]);
        Assert.Equal(0, table.Rows[1].DecimalsOverride!["quantity"]);
        Assert.Equal("2026-10-01T05:00", table.Rows[0].Cells["occurredAt"]);
        Assert.Equal("0.250 kg", table.Rows[0].Cells["entered"]);
        Assert.Null(table.Rows[1].Cells["entered"]);
        Assert.Contains("not totalled", r.Notes.Single());
        Assert.Equal(ReportColumnKinds.Qty, table.Columns.Single(c => c.Key == "quantity").Kind);
    }

    [Fact]
    public void HsnSummary_QuantityIsPerRowWithItsUnitDecimals_AndNeverTotalled()
    {
        HsnSummaryRowDto Row(string? hsn, string uqc, int dp, decimal qty, decimal taxable) => new(hsn, Guid.NewGuid(), uqc.ToLower(), uqc, dp, 5m, qty, taxable, taxable / 40, taxable / 40, 0m, 0m, 0m, taxable * 1.05m);
        var dto = new HsnSummaryDto(Sep1, Sep30, null, HsnDirection.Sales, "INR", [Row("1006", "KGS", 3, 10.5m, 1000m), Row("9608", "PCS", 0, 20m, 500m), Row(null, "PCS", 0, 2m, 100m)],
            new HsnTotalsDto(1600m, 80m, 1680m), [new TaxReportLimitationDto("HsnNotRecorded", "Some lines have no HSN.")]);

        var r = ReportPrintMappers.HsnSummary(dto, Frame());

        var table = r.Tables.Single();
        Assert.DoesNotContain("quantity", table.Totals!.Keys);
        Assert.Equal(1600m, table.Totals["taxable"]);
        Assert.Equal(3, table.Rows[0].DecimalsOverride!["quantity"]);
        Assert.Equal(0, table.Rows[1].DecimalsOverride!["quantity"]);
        Assert.Equal("Not recorded", table.Rows[2].Cells["hsn"]);
        Assert.Contains(r.Notes, n => n.Contains("not totalled"));
        Assert.Contains(r.Notes, n => n == "Some lines have no HSN.");
        Assert.DoesNotContain(table.Columns, c => c.Key == "legacyTax");
    }

    [Fact]
    public void VatSummary_GroupsPerSection_WithSubtotalsThatSkipDocumentCounts()
    {
        var dto = new VatSummaryDto(Sep1, Sep30, null, "AED",
            [new(VatReportSection.Output, VatCategory.StandardRated, null, "Dubai", 5m, 1000m, 50m, 3), new(VatReportSection.Output, VatCategory.ZeroRated, null, "Dubai", 0m, 200m, 0m, 1), new(VatReportSection.Input, VatCategory.StandardRated, null, "Dubai", 5m, 400m, 20m, 2)],
            [new(VatReportSection.Output, 1200m, 50m, 4), new(VatReportSection.OutputReturn, 0m, 0m, 0), new(VatReportSection.Input, 400m, 20m, 2), new(VatReportSection.InputReturn, 0m, 0m, 0)],
            new VatNetDto(1200m, 50m), new VatNetDto(400m, 20m), [new TaxReportLimitationDto("NoPartyTaxRegistration", "No B2B split.")]);

        var r = ReportPrintMappers.VatSummary(dto, Frame());

        var table = r.Tables.Single();
        Assert.Equal(["Output", "Input"], table.Groups.Select(g => g.Key));
        Assert.Equal(1200m, table.Groups[0].Subtotals["taxable"]);
        Assert.DoesNotContain("documents", table.Groups[0].Subtotals.Keys);
        Assert.Null(table.Totals);
        Assert.Equal(["Net output VAT (sales less returns)", "Net input VAT (purchases less returns)"], r.Summary.Select(s => s.Label));
        Assert.Equal(["No B2B split."], r.Notes);
    }

    [Fact]
    public void Payments_SummaryComesFromTheFullFilter_AndRowAmountsAreNotTotalled()
    {
        PaymentReportRowDto Row(string currency, decimal amount, decimal baseAmount) =>
            new(Guid.NewGuid(), Sep1, PaymentEntryKind.Payment, "Party", Guid.NewGuid(), "D-1", PaymentMethod.Card, amount, currency, 1m, baseAmount, PaymentStatus.Paid, null, null, "AUTH", "4242", CardNetwork.Visa);
        var dto = new PaymentReportDto([Row("INR", 100m, 100m), Row("USD", 1m, 83m)], 40, 1, 2, 900m, 50m, 30m, 820m, new BaseCurrencyDto("INR", "₹", 2));

        var r = ReportPrintMappers.Payments(dto, Frame(), purchases: false);

        Assert.Null(r.Tables.Single().Totals);
        Assert.Equal(["Entries", "Payments", "Refunds", "Reversals", "Net"], r.Summary.Select(s => s.Label));
        Assert.Equal("40", r.Summary[0].Value);   // the whole filter, not the two rows
        Assert.Equal("820.00", r.Summary[4].Value);
        Assert.Equal("AUTH / Visa ****4242", r.Tables.Single().Rows[0].Cells["reference"]);
        Assert.Contains(r.Notes, n => n.Contains("not totalled"));
    }

    [Fact]
    public void Expenses_TotalIsTheActiveTotal_AndCategoriesAreSummaryLines()
    {
        ExpenseReportRowDto Row(decimal amount, ExpenseStatus status) => new(Guid.NewGuid(), "E", Sep1, "Rent", null, PaymentMethod.Cash, amount, "INR", 1m, amount, status, null);
        var dto = new ExpenseReportDto([Row(300m, ExpenseStatus.Active), Row(999m, ExpenseStatus.Cancelled)], 2, 1, 2, 300m, [new ExpenseCategoryTotalDto("Rent", 1, 300m)], new BaseCurrencyDto("INR", "₹", 2));

        var r = ReportPrintMappers.Expenses(dto, Frame());

        Assert.Equal(300m, r.Tables.Single().Totals!["baseAmount"]);
        Assert.Contains(r.Summary, s => s.Label == "Rent (1)" && s.Value == "300.00");
        Assert.Contains(r.Notes, n => n.Contains("Cancelled expenses"));
        Assert.Single(r.Tables);
    }

    [Fact]
    public void CashBank_HiddenFiguresPrintAsDash_AndStayOutOfTheTotals()
    {
        var dto = new CashBankReportDto(null, null,
            [new(Guid.NewGuid(), "Till", FinancialAccountKind.Cash, true, 100m, 10m, 5m, 0m, 0m, 105m, 2), new(Guid.NewGuid(), "HDFC", FinancialAccountKind.Bank, true, null, null, null, null, null, null, 0)],
            100m, 10m, 5m, 0m, 0m, 105m, new BaseCurrencyDto("INR", "₹", 2));

        var r = ReportPrintMappers.CashBank(dto, Frame());

        var rows = r.Tables.Single().Rows;
        Assert.Equal(100m, rows[0].Cells["opening"]);
        foreach (var key in new[] { "opening", "moneyIn", "moneyOut", "transfersIn", "transfersOut", "closing", "unreconciled" }) Assert.Equal("—", rows[1].Cells[key]);
        Assert.Equal(105m, r.Tables.Single().Totals!["closing"]);
        Assert.Contains(r.Notes, n => n.Contains("left out of the totals"));
        var column = r.Tables.Single().Columns.Single(c => c.Key == "closing");
        Assert.Equal("—", ReportFormat.Cell(rows[1].Cells["closing"], column, r.Currency));
    }

    [Fact]
    public void CashFlow_SummaryCarriesTheTotals_AndMonthsAreNotTotalled()
    {
        var dto = new CashFlowReportDto(null, null, 1550m, 1450m, 1299m, 100m, 50m, 50m, 0m, 500m, 2000m, 0m, 1600m, 3349m, -1749m,
            [new("2026-09", 1600m, 2849m, -1249m, 1550m, 1050m, 300m, 50m)], new BaseCurrencyDto("INR", "₹", 2), [new FundingSourceTotalDto(FundingSource.OwnerCapital, 5000m)], 5000m);

        var r = ReportPrintMappers.CashFlow(dto, Frame());

        Assert.Null(r.Tables.Single().Totals);
        Assert.Contains(r.Summary, s => s.Label == "Net" && s.Value == "-1,749.00");
        Assert.Contains(r.Summary, s => s.Label == "Funding: OwnerCapital" && s.Value == "5,000.00");
        Assert.Equal(2, r.Notes.Count);
    }

    [Fact]
    public void PaymentMethods_TotalsAreValueOnly()
    {
        var dto = new PaymentMethodSummaryDto(null, null, [new(PaymentMethod.Cash, 3, 100m, 40m, 60m), new(PaymentMethod.Upi, 2, 50m, 0m, 50m)], 150m, 40m, 110m, new BaseCurrencyDto("INR", "₹", 2));

        var r = ReportPrintMappers.PaymentMethods(dto, Frame());

        Assert.Equal(["received", "paid", "net"], r.Tables.Single().Totals!.Keys);
        Assert.Equal(110m, r.Tables.Single().Totals!["net"]);
    }

    [Fact]
    public void SupplierOutstanding_UsesTheSupplierLabel()
    {
        var dto = new OutstandingReportDto([new(Guid.NewGuid(), "Annapoorna", 2, 100m, 0m, 100m, 40m, 60m, 0m, 1, 1, 0)], 1, 1, 1, 100m, 40m, 60m, 0m, new BaseCurrencyDto("INR", "₹", 2));

        var r = ReportPrintMappers.SupplierOutstanding(dto, Frame());

        Assert.Equal("Supplier", r.Tables.Single().Columns[0].Label);
        Assert.Equal("Suppliers", r.Summary[0].Label);
        Assert.Equal(60m, r.Tables.Single().Totals!["outstanding"]);
    }

    // ------------------------------------------------------------------ endpoints

    [Fact]
    public async Task Purchases_PrintsEveryRow_ResolvesNames_AndHonoursTheRowCap()
    {
        var w = await ReportGoldenP4bTests.SeedAsync();

        var r = Report(await Print(w.Db).Purchases("pur", new Guid("00000031-0000-4000-8000-000000000001"), null, null, null, null));

        Assert.Equal(3, r.RowCount);                               // PUR-0001, -0003, -0004 of Annapoorna
        Assert.Contains(r.Filters, f => f.Label == "Supplier" && f.Value == "Annapoorna Traders");
        Assert.Equal(1050m + 550m + 300m, r.Tables.Single().Totals!["grandTotal"]);
        Assert.Equal(PrintFormat.A4Landscape, r.Orientation);

        Assert.Equal(400, Assert.IsAssignableFrom<ObjectResult>(await Print(w.Db, maxRows: 3).Purchases(null, null, null, null, null, null)).StatusCode);
        Assert.Equal(4, Report(await Print(w.Db, maxRows: 4).Purchases(null, null, null, null, null, null)).RowCount);
    }

    [Fact]
    public async Task Expenses_Payments_AndMovements_AreCappedBeforeAnyRowIsLoaded()
    {
        var w = await ReportGoldenP4bTests.SeedAsync();
        var print = Print(w.Db, maxRows: 1);

        foreach (var result in new[]
        {
            await print.Expenses(null, null, null, false, null, null, null), await print.PurchasePayments(null, null, null, null, null, null, null),
            await print.SalesPaymentsPdf(null, null, null, null, null, null, null), await print.StockMovement(null, null, null, null, null, null),
        })
        {
            var problem = Assert.IsType<ProblemDetails>(Assert.IsAssignableFrom<ObjectResult>(result).Value);
            Assert.Equal("report_too_large", problem.Extensions["code"]);
        }
    }

    [Fact]
    public async Task CashBank_BranchLimitedReader_PrintsTheSharedAccountAsDash_LikeTheScreen()
    {
        var w = await ReportGoldenP4bTests.SeedAsync();
        var limited = FakeScopedPermissions.AtBranch(DefaultTenant.BranchId, "Reports.Accounts");

        var r = Report(await Print(w.Db, limited).CashBank(null, null, null));
        var full = Report(await Print(w.Db).CashBank(null, null, null));

        var shared = r.Tables.Single().Rows.Single(x => (string)x.Cells["account"]! == "HDFC Current");
        Assert.Equal("—", shared.Cells["closing"]);
        Assert.NotEqual("—", full.Tables.Single().Rows.Single(x => (string)x.Cells["account"]! == "HDFC Current").Cells["closing"]);
        Assert.Equal(PrintFormat.A4Landscape, r.Orientation);
    }

    [Fact]
    public async Task HsnAndVat_RequireThePeriod_LikeTheScreen_AndPrintFromTheTaxWorlds()
    {
        var india = await ReportGoldenP4bTests.SeedTaxAsync("IN");
        var problem = Assert.IsType<ValidationProblemDetails>(Assert.IsAssignableFrom<ObjectResult>(await Print(india.Db).HsnSummary(null, Sep30, HsnDirection.Sales, null, null)).Value);
        Assert.Contains("dateFrom", problem.Errors.Keys);

        var hsn = Report(await Print(india.Db).HsnSummary(Sep1, Sep30, HsnDirection.Sales, null, null));
        Assert.Contains(hsn.Filters, f => f.Label == "Direction" && f.Value == "Sales");
        Assert.DoesNotContain("quantity", hsn.Tables.Single().Totals!.Keys);

        var uae = await ReportGoldenP4bTests.SeedTaxAsync("AE");
        var vat = Report(await Print(uae.Db).VatSummary(Sep1, Sep30, null, null));
        Assert.NotEmpty(vat.Tables.Single().Groups);
        Assert.IsAssignableFrom<ObjectResult>(await Print(uae.Db).VatSummary(null, null, null, null));
    }

    [Fact]
    public async Task EveryP4bReport_RendersAPdf_InBothOrientations()
    {
        var w = await ReportGoldenP4bTests.SeedAsync();
        var india = await ReportGoldenP4bTests.SeedTaxAsync("IN");
        var uae = await ReportGoldenP4bTests.SeedTaxAsync("AE");

        foreach (var o in new[] { "A4Portrait", "A4Landscape" })
        {
            var p = Print(w.Db);
            AssertPdf(await p.PurchasesPdf(null, null, null, null, null, o));
            AssertPdf(await p.StockMovementPdf(null, null, null, null, null, o));
            AssertPdf(await p.PurchasePaymentsPdf(null, null, null, null, null, null, o));
            AssertPdf(await p.SalesPaymentsPdf(null, null, null, null, null, null, o));
            AssertPdf(await p.SupplierOutstandingPdf(null, false, null, null, o));
            AssertPdf(await p.ExpensesPdf(null, null, null, false, null, null, o));
            AssertPdf(await p.CashFlowPdf(null, null, o));
            AssertPdf(await p.CashBankPdf(null, null, o));
            AssertPdf(await p.PaymentMethodsPdf(null, null, o));
            AssertPdf(await Print(india.Db).HsnSummaryPdf(Sep1, Sep30, HsnDirection.Sales, null, o));
            AssertPdf(await Print(uae.Db).VatSummaryPdf(Sep1, Sep30, null, o));
        }
    }

    [Fact]
    public async Task DefaultOrientation_IsLandscape_ExceptExpensesAndPaymentMethods()
    {
        var w = await ReportGoldenP4bTests.SeedAsync();
        var p = Print(w.Db);

        Assert.Equal(PrintFormat.A4Portrait, Report(await p.Expenses(null, null, null, false, null, null, null)).Orientation);
        Assert.Equal(PrintFormat.A4Portrait, Report(await p.PaymentMethods(null, null, null)).Orientation);
        foreach (var report in new[] { Report(await p.Purchases(null, null, null, null, null, null)), Report(await p.CashFlow(null, null, null)), Report(await p.CashBank(null, null, null)), Report(await p.SupplierOutstanding(null, false, null, null, null)) })
        {
            Assert.Equal(PrintFormat.A4Landscape, report.Orientation);
        }
    }

    [Theory]
    [InlineData(typeof(ReportsController), nameof(ReportsController.Purchases), nameof(ReportPrintController.Purchases), "page,pageSize")]
    [InlineData(typeof(ReportsController), nameof(ReportsController.StockMovement), nameof(ReportPrintController.StockMovement), "page,pageSize")]
    [InlineData(typeof(TaxReportsController), nameof(TaxReportsController.HsnSummary), nameof(ReportPrintController.HsnSummary), "")]
    [InlineData(typeof(TaxReportsController), nameof(TaxReportsController.VatSummary), nameof(ReportPrintController.VatSummary), "")]
    [InlineData(typeof(AccountsReportsController), nameof(AccountsReportsController.PurchasePayments), nameof(ReportPrintController.PurchasePayments), "page,pageSize")]
    [InlineData(typeof(AccountsReportsController), nameof(AccountsReportsController.SalesPayments), nameof(ReportPrintController.SalesPayments), "page,pageSize")]
    [InlineData(typeof(AccountsReportsController), nameof(AccountsReportsController.SupplierOutstanding), nameof(ReportPrintController.SupplierOutstanding), "page,pageSize")]
    [InlineData(typeof(AccountsReportsController), nameof(AccountsReportsController.Expenses), nameof(ReportPrintController.Expenses), "page,pageSize")]
    [InlineData(typeof(AccountsReportsController), nameof(AccountsReportsController.CashFlow), nameof(ReportPrintController.CashFlow), "")]
    [InlineData(typeof(AccountsReportsController), nameof(AccountsReportsController.CashBank), nameof(ReportPrintController.CashBank), "")]
    [InlineData(typeof(AccountsReportsController), nameof(AccountsReportsController.PaymentMethods), nameof(ReportPrintController.PaymentMethods), "")]
    public void PrintActions_CarryTheScreensPolicyAndQueryParameters(Type screen, string screenAction, string printAction, string pagingOnly)
    {
        var screenMethod = screen.GetMethod(screenAction)!;
        foreach (var name in new[] { printAction, printAction + "Pdf" })
        {
            var print = typeof(ReportPrintController).GetMethod(name)!;
            Assert.Equal(Policy(screen, screenMethod), Policy(typeof(ReportPrintController), print));
            Assert.NotNull(typeof(ReportPrintController).GetCustomAttribute<CompanyScopeReadAttribute>());

            var screenParams = screenMethod.GetParameters().Select(p => p.Name!).Where(n => n != "ct" && !pagingOnly.Split(',').Contains(n)).ToHashSet();
            var printParams = print.GetParameters().Select(p => p.Name!).Where(n => n is not ("ct" or "orientation")).ToHashSet();
            Assert.Equal(screenParams.Order(), printParams.Order());
        }
    }

    private static string? Policy(Type controller, MethodInfo action) =>
        (action.GetCustomAttribute<AuthorizeAttribute>() ?? controller.GetCustomAttribute<AuthorizeAttribute>())?.Policy;

    // ---- R1 (D2): no combined value for a member limited to some branches ----------------------------------------------------------

    private static CurrentStockReportRowDto StockRow(Guid product, Guid? branch, string? group, decimal value) =>
        new(product, "SKU", "Rice", null, "kg", 10m, 1m, value, 2m, value * 2, Sellora.Domain.Stock.StockStatus.Normal, BranchId: branch, BranchCode: branch is null ? null : "B" + value, ScopeGroup: group);

    [Fact]
    public void CurrentStock_BranchWiseWithoutATotalRow_PrintsNoCombinedValue()
    {
        var p = Guid.NewGuid();
        var rows = new[] { StockRow(p, Guid.NewGuid(), "Branch", 100m), StockRow(p, Guid.NewGuid(), "Branch", 30m) };

        var r = ReportPrintMappers.CurrentStock(new PagedResult<CurrentStockReportRowDto>(rows, 2, 1, 2), Frame());

        Assert.Null(r.Tables.Single().Totals);
        Assert.Single(r.Summary); // product count only
        Assert.Contains(r.Notes, n => n.Contains("no combined total"));
    }

    [Fact]
    public void CurrentStock_BranchWiseWithATotalRow_TotalsTheBranchRowsOnce()
    {
        var p = Guid.NewGuid();
        var rows = new[] { StockRow(p, Guid.NewGuid(), "Branch", 100m), StockRow(p, Guid.NewGuid(), "Branch", 30m), StockRow(p, null, "Total", 130m) };

        var r = ReportPrintMappers.CurrentStock(new PagedResult<CurrentStockReportRowDto>(rows, 3, 1, 3), Frame());

        Assert.Equal(130m, r.Tables.Single().Totals!["stockValue"]);
    }

    // ---- R1b: accounts and trade prints per branch for a member limited to some branches ------------------------------------------

    [Fact]
    public void Payments_PerBranch_RowsWithABranchColumn_HeadlineFiguresPerBranch_NoCombinedNet()
    {
        var cur = new BaseCurrencyDto("INR", "₹", 2);
        PaymentReportRowDto Row(string branch) =>
            new(Guid.NewGuid(), Sep1, PaymentEntryKind.Payment, "Party", Guid.NewGuid(), "D-1", PaymentMethod.Cash, 10m, "INR", 1m, 10m, PaymentStatus.Paid, null, null, BranchCode: branch);
        PaymentReportDto Totals(decimal net) => new([], 1, 1, 1, net, 0m, 0m, net, cur);
        var dto = new PaymentReportDto([Row("BLR"), Row("MAIN")], 2, 1, 2, 0m, 0m, 0m, 0m, cur,
            [new(Guid.NewGuid(), "BLR", "Bengaluru", Totals(30m)), new(Guid.NewGuid(), "MAIN", "Main", Totals(100m))], IncludesTotal: false);

        var r = ReportPrintMappers.Payments(dto, Frame(), purchases: false);

        var table = r.Tables.Single();
        Assert.Equal("branch", table.Columns[0].Key);
        Assert.Equal(["BLR", "MAIN"], table.Rows.Select(x => x.Cells["branch"]));
        Assert.Contains(r.Summary, x => x.Label == "BLR: Net");
        Assert.Contains(r.Summary, x => x.Label == "MAIN: Net");
        Assert.DoesNotContain(r.Summary, x => x.Label == "Net");
        Assert.Contains(ReportPrintMappers.PerBranchNote, r.Notes);
    }

    [Fact]
    public void Sales_PerBranch_HeadlineFiguresPerBranch_NoTableTotal()
    {
        SalesReportRowDto Row(string branch, decimal total) => new(Guid.NewGuid(), "INV-" + branch, Sep1, "C", total, 0m, 0m, total, total, 0m, SalesStatus.Completed, Guid.NewGuid(), branch, branch);
        var all = new PagedResult<SalesReportRowDto>([Row("MAIN", 100m), Row("BLR", 30m), Row("BLR", 20m)], 3, 1, 3);

        var split = ReportPrintMappers.Sales(all, Frame(), perBranch: true);
        var whole = ReportPrintMappers.Sales(all, Frame());

        Assert.Null(split.Tables.Single().Totals);
        Assert.Equal(["BLR: Invoices", "BLR: Total", "BLR: Paid", "BLR: Due", "MAIN: Invoices", "MAIN: Total", "MAIN: Paid", "MAIN: Due"], split.Summary.Select(x => x.Label));
        Assert.Equal(150m, whole.Tables.Single().Totals!["grandTotal"]); // unchanged for everyone else
    }
}
