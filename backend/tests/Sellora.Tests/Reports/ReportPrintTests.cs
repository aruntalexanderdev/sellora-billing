using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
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

/// <summary>P4a report print (print-documents "P4 design", PD-D48..PD-D55): the five reports' mappers, row cap, authorization parity with the screen actions, PDFs and the absence of PrintLogs rows.</summary>
public class ReportPrintTests
{
    private static Guid G(int block, int n) => new($"{block:x8}-0000-4000-8000-{n:D12}");
    private static readonly Guid Blr = G(0xb0, 1);
    private static readonly Guid UserId = G(0x01, 1);
    private static readonly DateOnly Sep1 = new(2026, 9, 1);
    private static readonly DateOnly Sep30 = new(2026, 9, 30);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static readonly string[] AllReports = ["Reports.Sales", "Reports.Stock", "Reports.Profit", "Reports.Tax", "Reports.Accounts"];
    private static readonly FakeEffectivePermissions Everything = new(AllReports);

    private sealed class World
    {
        public required DbContextOptions<SelloraDbContext> Options { get; init; }
        public required Guid CategoryId { get; init; }
        public required Guid RiceId { get; init; }

        public SelloraDbContext Db(IBranchContext? branch = null) => new(Options, TestCompany.Context, branch ?? TestCompany.Branch);
    }

    /// <summary>Three sales (two Main, one Bengaluru), rice 50.5 kg and pens 7 pc, customers with outstanding balances.</summary>
    private static async Task<World> SeedAsync()
    {
        var options = new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = TestCompany.NewDb(options);

        var inr = new Currency { Id = G(0x02, 1), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        var role = new Role { Id = G(0x03, 1), Name = "Administrator", IsSystem = true };
        var user = new User { Id = UserId, FirstName = "Ravi", LastName = "Krishnan", Username = "admin", Email = "admin@selloramart.in", PasswordHash = "x", RoleId = role.Id, Role = role };
        db.AddRange(inr, role, user, new BusinessSettings { Id = G(0x04, 1), BusinessName = "Sellora Mart", AddressLine = "1 Main St", City = "Kochi", Gstin = "32AAACS1234A1Z9", InvoicePrefix = "INV", BaseCurrencyId = inr.Id });
        db.Branches.Add(new Branch { Id = Blr, CompanyId = DefaultTenant.CompanyId, Code = "BLR", Name = "Bengaluru", IsActive = true });

        var kavitha = new Customer { Id = G(0x30, 2), Name = "Kavitha Stores" };
        var mumbai = new Customer { Id = G(0x30, 3), Name = "Mumbai Traders" };
        db.AddRange(kavitha, mumbai);

        SalesInvoice Invoice(int n, string no, DateOnly date, Guid branch, Customer c, PaymentMethod m, decimal subtotal, decimal tax, decimal grand, decimal paid, decimal cogs)
        {
            var inv = new SalesInvoice
            {
                Id = G(0x20, n), InvoiceNo = no, InvoiceDate = date, BranchId = branch, StockLocationId = DefaultTenant.MainStoreLocationId, CustomerId = c.Id, Customer = c, PaymentMethod = m,
                Status = SalesStatus.Completed, Subtotal = subtotal, TaxTotal = tax, GrandTotal = grand, PaidAmount = paid, TaxableTotal = subtotal, CreatedByUserId = UserId,
                CreatedAt = new DateTimeOffset(date.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero),
            };
            inv.Lines.Add(new SalesInvoiceLine { Id = G(0x21, n), SalesInvoiceId = inv.Id, ProductId = G(0x10, 1), TaxId = G(0x11, 1), Qty = 1m, BaseQty = 1m, TaxableValue = subtotal, TaxAmount = tax, LineTotal = grand, CostOfGoodsSold = cogs });
            return inv;
        }
        db.SalesInvoices.AddRange(
            Invoice(1, "INV-0001", Sep1, DefaultTenant.BranchId, kavitha, PaymentMethod.Cash, 1000m, 50m, 1050m, 1050m, 600m),
            Invoice(2, "INV-0002", new DateOnly(2026, 9, 5), DefaultTenant.BranchId, mumbai, PaymentMethod.Upi, 2000m, 100m, 2100m, 500m, 1200m),
            Invoice(3, "INV-0003", new DateOnly(2026, 9, 5), Blr, kavitha, PaymentMethod.Cash, 500m, 25m, 525m, 0m, 300m));

        var category = new ProductCategory { Id = G(0x50, 1), Code = "GRN", Name = "Grains" };
        var (kg, pc) = (TestUnits.Kilogram(), TestUnits.Piece());
        var rice = new ProductBuilder().WithSku("RICE").WithName("Rice").WithBaseUnit(kg).WithReorderLevel(10).WithBaseUnitRow().Build();
        rice.CategoryId = category.Id;
        var pen = new ProductBuilder().WithSku("PEN").WithName("Pen").WithBaseUnit(pc).WithReorderLevel(2).WithBaseUnitRow().Build();
        db.AddRange(category, kg, pc, rice, pen,
            new StockItem { StockLocationId = DefaultTenant.MainStoreLocationId, ProductId = rice.Id, QuantityOnHand = 50.5m, AverageCost = 40m },
            new StockItem { StockLocationId = DefaultTenant.MainStoreLocationId, ProductId = pen.Id, QuantityOnHand = 7m, AverageCost = 10m });
        await db.SaveChangesAsync();
        return new World { Options = options, CategoryId = category.Id, RiceId = rice.Id };
    }

    private static ReportPrintController Print(SelloraDbContext db, IEffectivePermissionService? permissions = null, int maxRows = 5000, DateTimeOffset? now = null, string? query = null)
    {
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, UserId.ToString())], "test")) };
        if (query is not null) http.Request.QueryString = new QueryString(query);
        return new ReportPrintController(db, permissions ?? Everything, new PrintSettingsResolver(db), new ReportPdfRenderer(), Options.Create(new PrintingOptions { ReportMaxRows = maxRows }),
            NullLogger<ReportPrintController>.Instance, new FixedClock(now ?? new DateTimeOffset(2026, 9, 20, 20, 15, 0, TimeSpan.Zero)))
        { ControllerContext = new ControllerContext { HttpContext = http } };
    }

    private static ReportsController Screen(SelloraDbContext db, IEffectivePermissionService? permissions = null) =>
        new(db, permissions ?? Everything) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };

    private static ReportPrintDto Report(IActionResult result) => Assert.IsType<ReportPrintDto>(Assert.IsType<OkObjectResult>(result).Value);
    private static ObjectResult Denied(IActionResult result) => Assert.IsAssignableFrom<ObjectResult>(result);

    private static void AssertPdf(IActionResult result)
    {
        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("application/pdf", file.ContentType);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(file.FileContents, 0, 4));
    }

    private static decimal Total(ReportPrintDto r, string key) => r.Tables.Single().Totals![key];

    // ------------------------------------------------------------------ sales

    [Fact]
    public async Task Sales_PrintsEveryRowWithTotalsOverTheFullFilter_AndTheHeaderFacts()
    {
        var w = await SeedAsync();
        await using var db = w.Db();

        var r = Report(await Print(db).Sales(null, null, null, null, null, null));

        Assert.Equal("sales", r.ReportKey);
        Assert.Equal(PrintFormat.A4Landscape, r.Orientation);
        Assert.Equal(3, r.RowCount);
        Assert.Equal(3, r.Tables.Single().Rows.Count);
        Assert.Equal(3675m, Total(r, "grandTotal"));       // 1050 + 2100 + 525: the whole filter, not a 20-row page
        Assert.Equal(3500m, Total(r, "taxable"));
        Assert.Equal(175m, Total(r, "tax"));
        Assert.Equal(1550m, Total(r, "paid"));        // 1050 + 500 + 0
        Assert.Equal("Ravi Krishnan", r.GeneratedBy);
        Assert.Equal("21-09-2026 01:45 IST", r.GeneratedAtText); // 20:15 UTC is 01:45 IST the next day (PD-D44)
        Assert.Equal("INR", r.Currency.Code);
        Assert.Equal(2, r.Currency.Decimals);
        Assert.Equal("Sellora Mart", r.Header.Seller.Name);
    }

    [Fact]
    public async Task Sales_Filters_AreResolvedToNames_AndNarrowTheTotals()
    {
        var w = await SeedAsync();
        await using var db = w.Db();

        var r = Report(await Print(db).Sales("inv", PaymentMethod.Cash, Sep1, Sep30, Blr, null));

        Assert.Equal(["Search=inv", "Payment method=Cash", "Branch=Bengaluru"], r.Filters.Select(f => $"{f.Label}={f.Value}"));
        Assert.DoesNotContain(r.Filters, f => f.Value == Blr.ToString());
        Assert.Equal(new ReportPrintPeriod("2026-09-01", "2026-09-30"), r.Period);
        Assert.Equal(525m, Total(r, "grandTotal"));
        Assert.Equal("Bengaluru", r.Header.ScopeLabel);
    }

    [Fact]
    public async Task Sales_OverTheRowCap_IsA400ReportTooLarge_ForBrowserAndPdf_AndNeverTruncates()
    {
        var w = await SeedAsync();
        await using var db = w.Db();

        foreach (var result in new[] { await Print(db, maxRows: 2).Sales(null, null, null, null, null, null), await Print(db, maxRows: 2).SalesPdf(null, null, null, null, null, null) })
        {
            var problem = Assert.IsType<ProblemDetails>(Denied(result).Value);
            Assert.EndsWith("report_too_large", problem.Type);
            Assert.Equal("report_too_large", problem.Extensions["code"]);
            Assert.Equal(3, problem.Extensions["rowCount"]);
            Assert.Equal(2, problem.Extensions["maxRows"]);
        }

        Assert.Equal(3, Report(await Print(db, maxRows: 3).Sales(null, null, null, null, null, null)).RowCount); // exactly at the cap still prints
    }

    // ------------------------------------------------------------------ current stock

    [Fact]
    public async Task CurrentStock_QuantitiesCarryTheirOwnDp_AndOnlyValuesAreTotalled()
    {
        var w = await SeedAsync();
        await using var db = w.Db();

        var r = Report(await Print(db).CurrentStock(null, null, null, null, null, null, null));

        var table = r.Tables.Single();
        Assert.Equal(["Pen", "Rice"], table.Rows.Select(x => (string)x.Cells["name"]!)); // ordered by name, as the screen
        Assert.Equal(0, table.Rows[0].DecimalsOverride!["quantity"]);   // piece base: 0 dp
        Assert.Equal(3, table.Rows[1].DecimalsOverride!["quantity"]);   // kg base: 3 dp
        Assert.Equal(["stockValue", "sellingValue"], table.Totals!.Keys);
        Assert.DoesNotContain("quantity", table.Totals.Keys);
        Assert.Equal(2020m + 70m, table.Totals["stockValue"]);
        Assert.Equal(ReportColumnKinds.Qty, table.Columns.Single(c => c.Key == "quantity").Kind);
        Assert.Null(r.Period.From);
    }

    [Fact]
    public async Task CurrentStock_CategoryAndLocationFilters_AreResolvedToNames()
    {
        var w = await SeedAsync();
        await using var db = w.Db();

        var r = Report(await Print(db).CurrentStock(null, null, null, DefaultTenant.MainStoreLocationId, w.CategoryId, null, null));

        Assert.Equal("Rice", Assert.Single(r.Tables.Single().Rows).Cells["name"]);
        Assert.Contains(r.Filters, f => f.Label == "Category" && f.Value == "Grains");
        Assert.Contains(r.Filters, f => f.Label == "Stock location" && f.Value.Length > 0 && f.Value != DefaultTenant.MainStoreLocationId.ToString());
    }

    [Fact]
    public async Task CurrentStock_UnknownLocation_Is403_LikeTheScreen()
    {
        var w = await SeedAsync();
        await using var db = w.Db();
        var location = Guid.NewGuid();

        var screen = Denied((await Screen(db).CurrentStock(null, null, null, 1, 20, location)).Result!);
        var print = Denied(await Print(db).CurrentStock(null, null, null, location, null, null, null));
        var pdf = Denied(await Print(db).CurrentStockPdf(null, null, null, location, null, null, null));

        Assert.Equal(403, screen.StatusCode);
        Assert.Equal(screen.StatusCode, print.StatusCode);
        Assert.Equal(screen.StatusCode, pdf.StatusCode);
        Assert.Equal(((ProblemDetails)screen.Value!).Extensions["code"], ((ProblemDetails)print.Value!).Extensions["code"]);
    }

    // ------------------------------------------------------------------ branch checks, header rules

    [Fact]
    public async Task Branch_OutsideTheCallersBranches_Is403_LikeTheScreen_ForEveryBranchReport()
    {
        var w = await SeedAsync();
        var mainOnly = new BranchContext();
        mainOnly.Set(null, new HashSet<Guid> { DefaultTenant.BranchId }, null, DefaultTenant.BranchId);
        await using var db = w.Db(mainOnly);

        var screen = Denied((await Screen(db).Sales(null, null, null, null, 1, 20, Blr)).Result!);
        Assert.Equal(403, screen.StatusCode);
        foreach (var result in new[]
        {
            await Print(db).Sales(null, null, null, null, Blr, null), await Print(db).SalesPdf(null, null, null, null, Blr, null),
            await Print(db).Profit(null, null, Blr, null), await Print(db).ProfitPdf(null, null, Blr, null),
            await Print(db).GstSummary(Sep1, Sep30, Blr, null), await Print(db).GstSummaryPdf(Sep1, Sep30, Blr, null),
        })
        {
            Assert.Equal(403, Denied(result).StatusCode);
        }
    }

    [Fact]
    public async Task HeaderBranch_FilterThenActiveBranch_ElseTheCompanyAllBranches()
    {
        var w = await SeedAsync();
        var active = new BranchContext();
        active.Set(null, null, null, DefaultTenant.BranchId);
        await using var activeDb = w.Db(active);
        await using var companyDb = w.Db(); // unrestricted scope: no active branch
        var widened = new BranchContext();
        widened.Set(null, null, null, DefaultTenant.BranchId);
        widened.WidenToCompanyScope();
        await using var widenedDb = w.Db(widened);

        Assert.Equal("Main", Report(await Print(activeDb).Profit(null, null, null, null)).Header.ScopeLabel);                 // active branch
        Assert.Equal("Bengaluru", Report(await Print(widenedDb).Sales(null, null, null, null, Blr, null)).Header.ScopeLabel);    // the branch filter wins over the scope
        Assert.Equal("All branches", Report(await Print(companyDb).Profit(null, null, null, null)).Header.ScopeLabel);
        Assert.Equal("All branches", Report(await Print(widenedDb).Profit(null, null, null, null)).Header.ScopeLabel);          // ?scope=company
    }

    // ------------------------------------------------------------------ profit, gst, outstanding

    [Fact]
    public async Task Profit_CompanyView_SummaryPlusByBranchTable_PortraitByDefault()
    {
        var w = await SeedAsync();
        await using var db = w.Db();

        var r = Report(await Print(db).Profit(null, null, null, null));

        // R1 (D2): the company view (all-branch context) prints the totals and a one-row-per-branch table.
        Assert.Equal(PrintFormat.A4Portrait, r.Orientation);
        var byBranch = Assert.Single(r.Tables);
        Assert.Equal("By branch", byBranch.Title);
        Assert.NotEmpty(byBranch.Rows);
        Assert.Equal(["Invoices", "Sales revenue", "Cost of goods sold", "Gross profit", "Gross margin"], r.Summary.Select(s => s.Label));
        Assert.Equal("3", r.Summary[0].Value);
        Assert.Equal("3,500.00", r.Summary[1].Value);
        Assert.Equal("1,400.00", r.Summary[3].Value);   // 3500 - 2100
        Assert.Equal("40.00%", r.Summary[4].Value);
        Assert.Equal(PrintFormat.A4Landscape, Report(await Print(db).Profit(null, null, null, "A4Landscape")).Orientation);
        await Assert.ThrowsAsync<DomainValidationException>(() => Print(db).Profit(null, null, null, "A5"));
    }

    [Fact]
    public async Task CustomerOutstanding_TotalsCoverEveryCustomer_AndOnlyOutstandingNarrowsThem()
    {
        var w = await SeedAsync();
        await using var db = w.Db();

        var r = Report(await Print(db).CustomerOutstanding(null, false, null, null, null));

        var table = r.Tables.Single();
        Assert.Equal(["Mumbai Traders", "Kavitha Stores"], table.Rows.Select(x => (string)x.Cells["party"]!)); // outstanding desc, as the screen
        Assert.Equal(1600m + 525m, table.Totals!["outstanding"]);   // 1600 (Mumbai) + 525 (Kavitha, INV-0003 unpaid)
        Assert.Equal(["net", "paid", "outstanding", "credit"], table.Totals.Keys);

        var only = Report(await Print(db).CustomerOutstanding("kav", true, null, null, null));
        Assert.Single(only.Tables.Single().Rows);
        Assert.Contains(only.Filters, f => f.Label == "Only outstanding" && f.Value == "Yes");
        Assert.Equal(525m, only.Tables.Single().Totals!["outstanding"]);
    }

    [Fact]
    public async Task GstSummary_RequiresThePeriod_LikeTheScreen()
    {
        var w = await SeedAsync();
        await using var db = w.Db();

        var result = Denied(await Print(db).GstSummary(null, Sep30, null, null));

        var problem = Assert.IsType<ValidationProblemDetails>(result.Value);
        Assert.Contains("dateFrom", problem.Errors.Keys);
    }

    [Fact]
    public void GstSummary_MapsGroupsPerSectionAndGstin_WithSubtotalsThatSkipDocumentCounts()
    {
        GstSummaryRowDto Row(GstReportSection s, string? gstin, decimal rate, decimal taxable, decimal cgst, decimal sgst) =>
            new(s, gstin, null, "Karnataka", "29", PlaceOfSupply.IntraState, TaxTreatment.Taxable, rate, false, taxable, cgst, sgst, 0m, 0m, 0m, 2);
        var dto = new GstSummaryDto(Sep1, Sep30, null, "INR",
            [Row(GstReportSection.Outward, "29AAA", 5m, 1000m, 25m, 25m), Row(GstReportSection.Outward, "29AAA", 12m, 500m, 30m, 30m), Row(GstReportSection.Inward, null, 5m, 200m, 5m, 5m)],
            [new GstGstinBlockDto("29AAA", [], new TaxReportAmountsDto(1500m, 55m, 55m, 0m, 0m, 0m, 110m), new TaxReportAmountsDto(0m, 0m, 0m, 0m, 0m, 0m, 0m))],
            [new TaxReportLimitationDto("NoPartyGstin", "All B2C.")]);
        var frame = new ReportPrintFrame("gst-summary", "GST Summary", PrintFormat.A4Landscape, new ReportPrintHeader(new PrintSellerDto("S", [], null, null, null, "Regular", null), "All branches"), [],
            new ReportPrintPeriod("2026-09-01", "2026-09-30"), "u", DateTimeOffset.UnixEpoch, "x", new ReportPrintCurrency("INR", "₹", 2));

        var r = ReportPrintMappers.GstSummary(dto, frame);

        var table = r.Tables.Single();
        Assert.Equal(2, table.Groups.Count);
        var outward = table.Groups.Single(g => g.Key == "Outward|29AAA");
        Assert.Equal(1500m, outward.Subtotals["taxable"]);
        Assert.Equal(55m, outward.Subtotals["cgst"]);
        Assert.DoesNotContain("documents", outward.Subtotals.Keys);
        Assert.Contains("GSTIN not recorded", table.Groups.Single(g => g.Key == "Inward|").Label);
        Assert.All(table.Rows, row => Assert.NotNull(row.Group));
        Assert.Null(table.Totals);
        Assert.Equal(["All B2C."], r.Notes);
        Assert.DoesNotContain(table.Columns, c => c.Key == "legacyTax"); // no history rows: no column
    }

    // ------------------------------------------------------------------ PDF, empty, no logs

    [Fact]
    public async Task EveryReport_RendersAPdf_InBothOrientations()
    {
        var w = await SeedAsync();
        await using var db = w.Db();

        foreach (var orientation in new[] { "A4Portrait", "A4Landscape" })
        {
            AssertPdf(await Print(db).SalesPdf(null, null, null, null, null, orientation));
            AssertPdf(await Print(db).CurrentStockPdf(null, null, null, null, null, null, orientation));
            AssertPdf(await Print(db).ProfitPdf(null, null, null, orientation));
            AssertPdf(await Print(db).GstSummaryPdf(Sep1, Sep30, null, orientation));
            AssertPdf(await Print(db).CustomerOutstandingPdf(null, false, null, null, orientation));
        }
    }

    [Fact]
    public async Task EmptyReport_PrintsTheHeaderAndAnEmptyTable_AndStillRendersAPdf()
    {
        var w = await SeedAsync();
        await using var db = w.Db();

        var r = Report(await Print(db).Sales("no-such-invoice", null, null, null, null, null));

        Assert.Equal(0, r.RowCount);
        Assert.Empty(r.Tables.Single().Rows);
        Assert.NotEmpty(r.Tables.Single().Columns);
        Assert.Equal("Sellora Mart", r.Header.Seller.Name);
        Assert.Equal("Search", Assert.Single(r.Filters).Label);
        AssertPdf(await Print(db).SalesPdf("no-such-invoice", null, null, null, null, null));
        Assert.Equal("No data", ReportTemplate.NoData);
        AssertPdf(await Print(db).GstSummaryPdf(Sep1, Sep30, null, null)); // no GST rows at all
    }

    [Fact]
    public async Task ReportPrints_WriteNoPrintLogsRow()
    {
        var w = await SeedAsync();
        await using var db = w.Db();

        Report(await Print(db).Sales(null, null, null, null, null, null));
        AssertPdf(await Print(db).SalesPdf(null, null, null, null, null, null));
        AssertPdf(await Print(db).CurrentStockPdf(null, null, null, null, null, null, null));

        Assert.Empty(await db.PrintLogs.IgnoreQueryFilters().ToListAsync());
    }

    // ------------------------------------------------------------------ authorization parity with the screen actions

    [Theory]
    [InlineData(typeof(ReportsController), nameof(ReportsController.Sales), nameof(ReportPrintController.Sales), "page,pageSize")]
    [InlineData(typeof(ReportsController), nameof(ReportsController.CurrentStock), nameof(ReportPrintController.CurrentStock), "page,pageSize")]
    [InlineData(typeof(ReportsController), nameof(ReportsController.ProfitSummary), nameof(ReportPrintController.Profit), "")]
    [InlineData(typeof(TaxReportsController), nameof(TaxReportsController.GstSummary), nameof(ReportPrintController.GstSummary), "")]
    [InlineData(typeof(AccountsReportsController), nameof(AccountsReportsController.CustomerOutstanding), nameof(ReportPrintController.CustomerOutstanding), "page,pageSize")]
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

    // ------------------------------------------------------------------ formatting (same rules as report-print.format.ts)

    [Theory]
    [InlineData(1234567.5, 2, "12,34,567.50")]
    [InlineData(305, 2, "305.00")]
    [InlineData(-1234.567, 2, "-1,234.57")]
    [InlineData(0.004, 2, "0.00")]
    [InlineData(1000, 0, "1,000")]
    public void Money_UsesIndianGrouping_AtTheCurrencyDecimals(double value, int decimals, string expected) =>
        Assert.Equal(expected, ReportFormat.Money((decimal)value, decimals));

    [Fact]
    public void Cell_QuantityUsesTheRowOverride_ThenTheColumn_AndNeverRoundsWithoutDecimals()
    {
        var column = new ReportPrintColumn("q", "Qty", "right", ReportColumnKinds.Qty, null, null);
        var currency = new ReportPrintCurrency("INR", "₹", 2);
        var row = new ReportPrintRow(new Dictionary<string, object?>(), null, new Dictionary<string, int> { ["q"] = 3 });

        Assert.Equal("50.500", ReportFormat.Cell(50.5m, column, currency, row));
        Assert.Equal("50.5", ReportFormat.Cell(50.5m, column, currency));
        Assert.Equal("12.00", ReportFormat.Cell(12m, column with { Decimals = 2 }, currency));
        Assert.Equal("20-09-2026", ReportFormat.Cell("2026-09-20", column with { Kind = ReportColumnKinds.Date }, currency));
        Assert.Equal("", ReportFormat.Cell(null, column, currency));
    }
}
