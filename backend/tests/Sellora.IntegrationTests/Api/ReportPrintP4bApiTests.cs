using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Services;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.Api.BranchApiWorld;

namespace Sellora.IntegrationTests.Api;

/// <summary>
/// print-documents P4b on real PostgreSQL (docs/features/print-documents.md "P4 design", PD-D48..PD-D55): the eleven further report print endpoints over HTTP (purchases, stock-movement, hsn-summary, vat-summary,
/// purchase-payments, sales-payments, supplier-outstanding, expenses, cash-flow, cash-bank, payment-methods). The queries moved into shared <c>*ReportQueries</c> classes (and profit was rewritten from in-memory sums to
/// SQL sums), and the goldens only proved them on EF InMemory, so here every print DTO (every row, totals over the whole filter) is compared with the screen endpoint paged to the end, the profit sums are compared with
/// hand-computed values, the HSN quantities are shown never to be totalled, hidden shared-account figures print as an em dash and stay out of the totals (FI-D12), the row cap is lowered by configuration, every key
/// renders a PDF without a <c>PrintLogs</c> row, and authorisation is compared with the screen's status for the same caller and query.
/// </summary>
[Collection(PostgresCollection.Name)]
public class ReportPrintP4bApiTests(PostgresFixture postgres)
{
    private static readonly string[] Keys =
    [
        "purchases", "stock-movement", "hsn-summary", "vat-summary", "purchase-payments", "sales-payments", "supplier-outstanding", "expenses", "cash-flow", "cash-bank", "payment-methods",
    ];

    private static readonly Dictionary<string, string> Policies = new()
    {
        ["purchases"] = "Reports.Purchase", ["stock-movement"] = "Reports.Movement", ["hsn-summary"] = "Reports.Tax", ["vat-summary"] = "Reports.Tax",
        ["purchase-payments"] = "Reports.Accounts", ["sales-payments"] = "Reports.Accounts", ["supplier-outstanding"] = "Reports.Accounts", ["expenses"] = "Reports.Accounts",
        ["cash-flow"] = "Reports.Accounts", ["cash-bank"] = "Reports.Accounts", ["payment-methods"] = "Reports.Accounts",
    };

    /// <summary>The unicode em dash a hidden figure prints as (ReportPrintMappers.Hidden).</summary>
    private const string Hidden = "—";

    private static string Period => $"dateFrom={Today.AddDays(-30):yyyy-MM-dd}&dateTo={Today.AddDays(1):yyyy-MM-dd}";

    private static string PrintPath(string key) => $"/api/v1/reports/print/{key}";

    private static string ScreenPath(string key) => key switch
    {
        "purchases" => "/api/v1/reports/purchases",
        "stock-movement" => "/api/v1/reports/stock-movement",
        "hsn-summary" => "/api/v1/reports/tax/hsn-summary",
        "vat-summary" => "/api/v1/reports/tax/vat-summary",
        _ => $"/api/v1/reports/accounts/{key}",
    };

    /// <summary>A route with the period (every P4b report takes dateFrom/dateTo), then an optional branch filter and extra query text. Always carries a '?', so a page can be appended with '&amp;'.</summary>
    private static string RouteOf(string path, Guid? branchId = null, string extra = "") =>
        $"{path}?{Period}{(branchId is { } b ? $"&branchId={b}" : "")}{(extra.Length > 0 ? "&" + extra : "")}";

    private static string PdfOf(string printRoute) => printRoute.Replace("?", "/pdf?");

    private static async Task<JsonElement> OkAsync(BranchApiWorld w, string route, Guid? branch = null, HttpClient? client = null)
    {
        var response = await w.SendAsync(HttpMethod.Get, route, branch: branch, client: client);
        Assert.True(response.IsSuccessStatusCode, $"{route}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return await JsonAsync(response);
    }

    /// <summary>Every item of a paged screen endpoint, page after page (page size 2, so the data spans several pages).</summary>
    private static async Task<(List<JsonElement> Items, int Pages, JsonElement First)> AllPagesAsync(BranchApiWorld w, string route, Guid? branch, int pageSize = 2)
    {
        var items = new List<JsonElement>();
        JsonElement first = default;
        var pages = 0;
        for (var page = 1; ; page++)
        {
            var body = await OkAsync(w, $"{route}&page={page}&pageSize={pageSize}", branch);
            if (page == 1) first = body;
            var batch = body.GetProperty("items").EnumerateArray().ToList();
            if (batch.Count == 0) break;
            pages++;
            items.AddRange(batch);
            if (items.Count >= body.GetProperty("total").GetInt32()) break;
        }
        return (items, pages, first);
    }

    private static List<JsonElement> Rows(JsonElement print) => print.GetProperty("tables")[0].GetProperty("rows").EnumerateArray().ToList();
    private static JsonElement CellOf(JsonElement row, string key) => row.GetProperty("cells").GetProperty(key);
    private static decimal Cell(JsonElement row, string key) => CellOf(row, key).GetDecimal();
    private static string? CellText(JsonElement row, string key) => CellOf(row, key) is { ValueKind: not JsonValueKind.Null } c ? c.GetString() : null;
    private static decimal Sum(IEnumerable<JsonElement> items, string property) => items.Sum(i => i.GetProperty(property).GetDecimal());
    private static decimal Dec(JsonElement e, string property) => e.GetProperty(property).GetDecimal();

    /// <summary>The totals object of the first table, or null when the report prints none (PD-D50: amounts in mixed currencies and quantities are never totalled).</summary>
    private static JsonElement? TotalsOf(JsonElement print) =>
        print.GetProperty("tables")[0].TryGetProperty("totals", out var t) && t.ValueKind == JsonValueKind.Object ? t : null;

    private static decimal Total(JsonElement print, string key) => TotalsOf(print)!.Value.GetProperty(key).GetDecimal();

    private static string SummaryOf(JsonElement print, string label) =>
        print.GetProperty("summary").EnumerateArray().Single(s => s.GetProperty("label").GetString() == label).GetProperty("value").GetString()!;

    private static int Decimals(JsonElement print) => print.GetProperty("currency").GetProperty("decimals").GetInt32();

    private static string Money(JsonElement print, decimal value) => ReportFormat.Money(value, Decimals(print));

    private static bool AnyNote(JsonElement print, string fragment) =>
        print.GetProperty("notes").EnumerateArray().Any(n => n.GetString()!.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    private static async Task<JsonElement> CreatedAsync(HttpResponseMessage response, string what)
    {
        Check(response, what);
        return await JsonAsync(response);
    }

    private static async Task<int> PrintLogCountAsync(BranchApiWorld w)
    {
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        return await db.PrintLogs.CountAsync();
    }

    // ---- the seeded world ----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// One fresh branch, hand-countable: five purchases of Pen (qty 1..5, paid 1..5), a two-piece purchase of another product (a different base unit, nothing paid), a seven-piece Pen purchase that is cancelled,
    /// five Pen sales (qty 1..5, paid 0,10,20,30,40) with two pieces of the last one returned, six expenses of 10 with the last one cancelled.
    /// </summary>
    /// <summary><paramref name="ExpenseCategory"/>: the expense report is company-wide and the world is shared, so the expense tests filter on their own category.</summary>
    private sealed record Trade(Guid Branch, Guid ExpenseCategory)
    {
        public const decimal PurchasesPaid = 1m + 2m + 3m + 4m + 5m;
        public const decimal SalesPaid = 0m + 10m + 20m + 30m + 40m;
        public const int Purchases = 7;           // 5 + the other product + the cancelled one
        public const int Expenses = 6;
        public const decimal ActiveExpensesTotal = 5 * 10m;
        public const decimal PenSoldNet = 1m + 2m + 3m + 4m + 5m - 2m;
        public const decimal PenPurchased = 1m + 2m + 3m + 4m + 5m;   // the cancelled purchase is left out of the tax reports
        public const decimal OtherPurchased = 2m;
    }

    private static readonly SemaphoreSlim TradeGate = new(1, 1);
    private static Trade? _trade;

    /// <summary>The trade branch is seeded once per run: no test here changes it.</summary>
    private static async Task<Trade> TradeAsync(BranchApiWorld w)
    {
        await TradeGate.WaitAsync();
        try { return _trade ??= await SeedTradeAsync(w); }
        finally { TradeGate.Release(); }
    }

    /// <summary>A product whose base unit differs from Pen's, so an HSN summary has two (HSN, unit, rate) rows.</summary>
    private static async Task<(Guid ProductId, Guid ProductUnitId)> OtherProductAsync(BranchApiWorld w)
    {
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        var penUnit = await db.ProductUnits.Where(u => u.ProductId == w.ProductId && u.IsBaseUnit).Select(u => u.UnitId).SingleAsync();
        var pick = await db.ProductUnits
            .Where(u => u.IsBaseUnit && u.IsActive && u.IsPurchasable && u.UnitId != penUnit && u.Product.IsActive)
            .OrderBy(u => u.Product.Sku).Select(u => new { u.ProductId, u.Id }).FirstAsync();
        return (pick.ProductId, pick.Id);
    }

    private static Task<HttpResponseMessage> PurchaseOfAsync(BranchApiWorld w, Guid? branch, Guid product, Guid unit, decimal qty) =>
        w.SendAsync(HttpMethod.Post, "/api/v1/purchases",
            new CreatePurchaseRequest(w.SupplierId, Today, null, null, PaymentMethod.Cash, 0m, [new CreatePurchaseLineRequest(product, unit, qty, 5m, 0, 0)], null), branch);

    private static async Task<Trade> SeedTradeAsync(BranchApiWorld w)
    {
        var (branch, _) = await w.NewBranchAsync();
        var (other, otherUnit) = await OtherProductAsync(w);

        for (var i = 1; i <= 5; i++) Check(await w.PurchaseAsync(branch, qty: i, paid: i), "purchase " + i);
        Check(await PurchaseOfAsync(w, branch, other, otherUnit, Trade.OtherPurchased), "purchase of the other product");
        var doomed = await CreatedAsync(await w.PurchaseAsync(branch, qty: 7m), "purchase to cancel");
        Check(await w.SendAsync(HttpMethod.Post, $"/api/v1/purchases/{doomed.GetProperty("id").GetGuid()}/cancel", null, branch), "cancel the purchase");

        JsonElement last = default;
        for (var i = 0; i < 5; i++) last = await CreatedAsync(await w.SaleAsync(branch, i + 1, paid: i * 10m), "sale " + i);
        Check(await w.SendAsync(HttpMethod.Post, "/api/v1/sales-returns",
            new CreateSaleReturnRequest(last.GetProperty("id").GetGuid(), Today, null, [new SaleReturnLineRequest(last.GetProperty("lines")[0].GetProperty("id").GetGuid(), null, 2m)]), branch), "sales return");

        var category = (await CreatedAsync(await w.SendAsync(HttpMethod.Post, "/api/v1/expense-categories",
            new UpsertExpenseCategoryRequest("RP4b " + Guid.NewGuid().ToString("N")[..10])), "expense category")).GetProperty("id").GetGuid();
        Guid lastExpense = default;
        for (var i = 0; i < Trade.Expenses; i++)
            lastExpense = (await CreatedAsync(await w.SendAsync(HttpMethod.Post, "/api/v1/expenses",
                new CreateExpenseRequest(category, Today, w.CurrencyId, 10m, PaymentMethod.Cash, null, null, null, branch)), "expense " + i)).GetProperty("id").GetGuid();
        Check(await w.SendAsync(HttpMethod.Post, $"/api/v1/expenses/{lastExpense}/cancel", new CancelExpenseRequest("report test")), "cancel the expense");
        return new Trade(branch, category);
    }

    // ---- AC41: print = the whole filter, equal to the screen's data (paged reports) ------------------------------------------------

    [Fact]
    public async Task Purchases_PrintRowsAndTotals_EqualTheScreenPagedToTheEnd_OnPostgres()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var t = await TradeAsync(w);
        var screen = RouteOf(ScreenPath("purchases"), t.Branch);

        var (items, pages, _) = await AllPagesAsync(w, screen, t.Branch);
        var report = await OkAsync(w, RouteOf(PrintPath("purchases"), t.Branch), t.Branch);

        Assert.True(pages >= 4, "the screen data should span four pages of two");
        Assert.Equal(Trade.Purchases, items.Count);
        Assert.Equal(items.Count, report.GetProperty("rowCount").GetInt32());
        Assert.Equal(items.Select(i => i.GetProperty("purchaseNo").GetString()).Order(StringComparer.Ordinal), Rows(report).Select(r => CellText(r, "purchaseNo")).Order(StringComparer.Ordinal));
        Assert.Equal(Sum(items, "taxableTotal"), Total(report, "taxable"));
        Assert.Equal(Sum(items, "taxTotal"), Total(report, "tax"));
        Assert.Equal(Sum(items, "otherChargesTotal"), Total(report, "otherCharges"));
        Assert.Equal(Sum(items, "grandTotal"), Total(report, "grandTotal"));
        Assert.Equal(Sum(items, "paidAmount"), Total(report, "paid"));
        Assert.Equal(Sum(items, "dueAmount"), Total(report, "due"));
        Assert.Equal(Trade.PurchasesPaid, Total(report, "paid"));
        Assert.True(AnyNote(report, "1 cancelled"), "the totals include the cancelled purchase, as the screen does, and the print says so");
        Assert.Equal("purchases", report.GetProperty("reportKey").GetString());
    }

    [Fact]
    public async Task StockMovement_PrintRowsEqualTheScreenPagedToTheEnd_QuantitiesAreNeverTotalled_OnPostgres()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var t = await TradeAsync(w);

        var (items, pages, _) = await AllPagesAsync(w, RouteOf(ScreenPath("stock-movement")), t.Branch);
        var report = await OkAsync(w, RouteOf(PrintPath("stock-movement")), t.Branch);

        string Key(string reference, decimal qty) => $"{reference}|{qty.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)}";
        Assert.True(pages >= 3, "the screen data should span several pages of two");
        Assert.True(items.Count >= 12, "purchases, the cancellation, sales and the return each moved stock");
        Assert.Equal(items.Count, report.GetProperty("rowCount").GetInt32());
        Assert.Equal(items.Select(i => Key(i.GetProperty("referenceNo").GetString()!, Dec(i, "quantityBaseUnits"))).Order(StringComparer.Ordinal),
            Rows(report).Select(r => Key(CellText(r, "reference")!, Cell(r, "quantity"))).Order(StringComparer.Ordinal));
        Assert.Equal(items.Select(i => i.GetProperty("baseDecimalPlaces").GetInt32()).Distinct().Order(),
            Rows(report).Select(r => r.GetProperty("decimalsOverride").GetProperty("quantity").GetInt32()).Distinct().Order());
        Assert.Null(TotalsOf(report));
        Assert.True(AnyNote(report, "not totalled"));
    }

    [Fact]
    public async Task Expenses_PrintRowsAndTotals_EqualTheScreenPagedToTheEnd_ActiveOnlyInTheTotal_OnPostgres()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var t = await TradeAsync(w);

        foreach (var (extra, rows) in new[] { ($"categoryId={t.ExpenseCategory}&includeCancelled=true", Trade.Expenses), ($"categoryId={t.ExpenseCategory}", Trade.Expenses - 1) })
        {
            var (items, _, first) = await AllPagesAsync(w, RouteOf(ScreenPath("expenses"), null, extra), t.Branch);
            var report = await OkAsync(w, RouteOf(PrintPath("expenses"), null, extra), t.Branch);

            Assert.Equal(rows, items.Count);
            Assert.Equal(rows, report.GetProperty("rowCount").GetInt32());
            Assert.Equal(items.Select(i => i.GetProperty("expenseNo").GetString()).Order(StringComparer.Ordinal), Rows(report).Select(r => CellText(r, "expenseNo")).Order(StringComparer.Ordinal));
            Assert.Equal(Dec(first, "totalBase"), Total(report, "baseAmount"));
            Assert.Equal(Trade.ActiveExpensesTotal, Total(report, "baseAmount")); // the cancelled expense is listed but never totalled
            Assert.Equal(Trade.ActiveExpensesTotal, items.Where(i => i.GetProperty("status").GetString() == "Active").Sum(i => Dec(i, "baseAmount")));
            Assert.Equal(rows == Trade.Expenses, AnyNote(report, "Cancelled expenses are listed"));
            foreach (var category in first.GetProperty("byCategory").EnumerateArray())
                Assert.Equal(Money(report, Dec(category, "baseTotal")), SummaryOf(report, $"{category.GetProperty("category").GetString()} ({category.GetProperty("count").GetInt32()})"));
        }
    }

    [Theory]
    [InlineData("purchase-payments", 15, 5)]   // paid 1+2+3+4+5 in five entries
    [InlineData("sales-payments", 100, 4)]     // paid 0+10+20+30+40: the first sale paid nothing, so four entries
    public async Task PaymentLedgers_PrintRowsAndSummary_EqualTheScreenPagedToTheEnd_OnPostgres(string key, int paid, int entries)
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var t = await TradeAsync(w);

        foreach (var extra in new[] { "", "kind=Payment&paymentMethod=Cash" })
        {
            var (items, _, first) = await AllPagesAsync(w, RouteOf(ScreenPath(key), null, extra), t.Branch);
            var report = await OkAsync(w, RouteOf(PrintPath(key), null, extra), t.Branch);

            Assert.Equal(entries, items.Count);
            Assert.Equal(first.GetProperty("total").GetInt32(), report.GetProperty("rowCount").GetInt32());
            Assert.Equal(items.Select(i => i.GetProperty("documentNo").GetString()).Order(StringComparer.Ordinal), Rows(report).Select(r => CellText(r, "document")).Order(StringComparer.Ordinal));
            Assert.Equal(Sum(items, "baseAmount"), Rows(report).Sum(r => Cell(r, "baseAmount")));
            Assert.Equal(Money(report, Dec(first, "payments")), SummaryOf(report, "Payments"));
            Assert.Equal(Money(report, Dec(first, "refunds")), SummaryOf(report, "Refunds"));
            Assert.Equal(Money(report, Dec(first, "reversals")), SummaryOf(report, "Reversals"));
            Assert.Equal(Money(report, Dec(first, "net")), SummaryOf(report, "Net"));
            Assert.Equal((decimal)paid, Dec(first, "payments"));
            Assert.Null(TotalsOf(report)); // per-row amounts are in the document's currency: no column totals
        }
    }

    [Fact]
    public async Task SupplierOutstanding_PrintRowsAndTotals_EqualTheScreenPagedToTheEnd_OnPostgres()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var t = await TradeAsync(w);

        var (items, _, first) = await AllPagesAsync(w, RouteOf(ScreenPath("supplier-outstanding")), t.Branch, pageSize: 1);
        var report = await OkAsync(w, RouteOf(PrintPath("supplier-outstanding")), t.Branch);

        Assert.True(items.Count >= 1);
        Assert.Equal(first.GetProperty("total").GetInt32(), report.GetProperty("rowCount").GetInt32());
        Assert.Equal(items.Count, Rows(report).Count);
        Assert.Equal(Dec(first, "totalNet"), Total(report, "net"));
        Assert.Equal(Dec(first, "totalPaid"), Total(report, "paid"));
        Assert.Equal(Dec(first, "totalOutstanding"), Total(report, "outstanding"));
        Assert.Equal(Dec(first, "totalCredit"), Total(report, "credit"));
        Assert.Equal(Sum(items, "outstanding"), Rows(report).Sum(r => Cell(r, "outstanding")));
        Assert.Equal(Trade.PurchasesPaid, Total(report, "paid")); // the cancelled purchase held nothing
    }

    // ---- grouped reports -------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Sales")]
    [InlineData("Purchases")]
    public async Task HsnSummary_PrintRowsEqualTheScreen_QuantityIsPerHsnUnitRateRowAndNeverTotalled_OnPostgres(string direction)
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var t = await TradeAsync(w);
        var extra = $"direction={direction}";

        var hsn = await OkAsync(w, RouteOf(ScreenPath("hsn-summary"), t.Branch, extra), t.Branch);
        var report = await OkAsync(w, RouteOf(PrintPath("hsn-summary"), t.Branch, extra), t.Branch);

        var screenRows = hsn.GetProperty("rows").EnumerateArray().ToList();
        var printRows = Rows(report);
        Assert.Equal(screenRows.Count, printRows.Count);
        Assert.Equal(screenRows.Count, report.GetProperty("rowCount").GetInt32());
        for (var i = 0; i < screenRows.Count; i++)
        {
            var (s, p) = (screenRows[i], printRows[i]);
            Assert.Equal(Dec(s, "baseQty"), Cell(p, "quantity"));
            Assert.Equal(s.GetProperty("decimalPlaces").GetInt32(), p.GetProperty("decimalsOverride").GetProperty("quantity").GetInt32());
            Assert.Equal(s.GetProperty("uqc").GetString(), CellText(p, "uqc"));
            Assert.Equal(s.GetProperty("hsnCode").ValueKind == JsonValueKind.Null ? "Not recorded" : s.GetProperty("hsnCode").GetString(), CellText(p, "hsn"));
            Assert.Equal(Dec(s, "ratePercent"), Cell(p, "rate"));
            Assert.Equal(Dec(s, "taxableValue"), Cell(p, "taxable"));
            Assert.Equal(Dec(s, "totalValue"), Cell(p, "totalValue"));
        }
        Assert.Equal(Sum(screenRows, "taxableValue"), Total(report, "taxable"));
        Assert.Equal(Sum(screenRows, "cgst"), Total(report, "cgst"));
        Assert.Equal(Sum(screenRows, "sgstUtgst"), Total(report, "sgstUtgst"));
        Assert.Equal(Sum(screenRows, "igst"), Total(report, "igst"));
        Assert.Equal(Sum(screenRows, "cess"), Total(report, "cess"));
        Assert.Equal(Sum(screenRows, "totalValue"), Total(report, "totalValue"));
        Assert.Equal(Dec(hsn.GetProperty("totals"), "totalValue"), Total(report, "totalValue"));
        Assert.False(TotalsOf(report)!.Value.TryGetProperty("quantity", out _), "quantities are never totalled (BR12)");

        // Hand-computed: Pen sold 1+2+3+4+5 less the 2 returned; Pen bought 1+2+3+4+5 (the cancelled purchase is left out) next to 2 of a product with another base unit.
        var quantities = printRows.Select(r => Cell(r, "quantity")).Order().ToArray();
        if (direction == "Sales") Assert.Equal(new[] { Trade.PenSoldNet }, quantities);
        else Assert.Equal(new[] { Trade.OtherPurchased, Trade.PenPurchased }, quantities);
        Assert.DoesNotContain(Trade.OtherPurchased + Trade.PenPurchased, quantities); // a sum across the two units would be meaningless
    }

    [Fact]
    public async Task VatSummary_PrintRowsAndSectionSubtotals_EqualTheScreen_ForAUaeCompany_OnPostgres()
    {
        var w = await CreateDedicatedAsync(postgres);
        await using var disposeHost = w.Host;
        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId))
        {
            var uae = await db.Countries.SingleAsync(c => c.Code == "AE");
            var settings = await db.BusinessSettings.SingleAsync();
            settings.CountryId = uae.Id;
            settings.StateId = null;
            settings.SellingPricesIncludeTax = false;
            await db.SaveChangesAsync();
            await TaxSeeder.SeedCompanyAsync(db, w.CompanyId, uae.Id);
            await db.SaveChangesAsync();
        }
        var sale = await CreatedAsync(await w.SaleAsync(null, 10m), "VAT sale");
        Check(await w.SendAsync(HttpMethod.Post, "/api/v1/sales-returns",
            new CreateSaleReturnRequest(sale.GetProperty("id").GetGuid(), Today, null, [new SaleReturnLineRequest(sale.GetProperty("lines")[0].GetProperty("id").GetGuid(), null, 4m)])), "VAT return");

        var vat = await OkAsync(w, RouteOf(ScreenPath("vat-summary")));
        var report = await OkAsync(w, RouteOf(PrintPath("vat-summary")));

        var screenRows = vat.GetProperty("rows").EnumerateArray().ToList();
        var printRows = Rows(report);
        Assert.Equal(screenRows.Count, printRows.Count);
        Assert.Equal(screenRows.Count, report.GetProperty("rowCount").GetInt32());
        for (var i = 0; i < screenRows.Count; i++)
        {
            Assert.Equal(screenRows[i].GetProperty("section").GetString(), printRows[i].GetProperty("group").GetString());
            Assert.Equal(Dec(screenRows[i], "taxableValue"), Cell(printRows[i], "taxable"));
            Assert.Equal(Dec(screenRows[i], "vatAmount"), Cell(printRows[i], "vat"));
            Assert.Equal(Dec(screenRows[i], "ratePercent"), Cell(printRows[i], "rate"));
            Assert.Equal(screenRows[i].GetProperty("documentCount").GetInt32(), (int)Cell(printRows[i], "documents"));
        }

        var groups = report.GetProperty("tables")[0].GetProperty("groups").EnumerateArray().ToList();
        foreach (var section in vat.GetProperty("sections").EnumerateArray().Where(s => screenRows.Any(r => r.GetProperty("section").GetString() == s.GetProperty("section").GetString())))
        {
            var group = groups.Single(g => g.GetProperty("key").GetString() == section.GetProperty("section").GetString());
            Assert.Equal(Dec(section, "taxableValue"), group.GetProperty("subtotals").GetProperty("taxable").GetDecimal());
            Assert.Equal(Dec(section, "vatAmount"), group.GetProperty("subtotals").GetProperty("vat").GetDecimal());
            Assert.False(group.GetProperty("subtotals").TryGetProperty("documents", out _), "document counts are not subtotalled");
        }
        Assert.Null(TotalsOf(report));
        Assert.Equal(Money(report, Dec(vat.GetProperty("outputVat"), "vatAmount")), SummaryOf(report, "Net output VAT (sales less returns)"));
        Assert.Equal(Money(report, Dec(vat.GetProperty("inputVat"), "vatAmount")), SummaryOf(report, "Net input VAT (purchases less returns)"));

        // Hand-computed: 10 pieces at 20 taxed at 5 percent, 4 pieces returned.
        var output = screenRows.Single(r => r.GetProperty("section").GetString() == "Output");
        var outputReturn = screenRows.Single(r => r.GetProperty("section").GetString() == "OutputReturn");
        Assert.Equal((200m, 10m, 1), (Dec(output, "taxableValue"), Dec(output, "vatAmount"), output.GetProperty("documentCount").GetInt32()));
        Assert.Equal((80m, 4m), (Dec(outputReturn, "taxableValue"), Dec(outputReturn, "vatAmount")));
        Assert.Equal((120m, 6m), (Dec(vat.GetProperty("outputVat"), "taxableValue"), Dec(vat.GetProperty("outputVat"), "vatAmount")));
    }

    [Fact]
    public async Task PaymentMethods_PrintRowsAndTotals_EqualTheScreen_OnPostgres()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var t = await TradeAsync(w);

        var methods = await OkAsync(w, RouteOf(ScreenPath("payment-methods")), t.Branch);
        var report = await OkAsync(w, RouteOf(PrintPath("payment-methods")), t.Branch);

        var screenRows = methods.GetProperty("items").EnumerateArray().ToList();
        var printRows = Rows(report);
        Assert.NotEmpty(screenRows);
        Assert.Equal(screenRows.Count, printRows.Count);
        Assert.Equal(screenRows.Count, report.GetProperty("rowCount").GetInt32());
        for (var i = 0; i < screenRows.Count; i++)
        {
            Assert.Equal(screenRows[i].GetProperty("paymentMethod").GetString(), CellText(printRows[i], "method"));
            Assert.Equal(screenRows[i].GetProperty("transactions").GetInt32(), (int)Cell(printRows[i], "transactions"));
            Assert.Equal(Dec(screenRows[i], "received"), Cell(printRows[i], "received"));
            Assert.Equal(Dec(screenRows[i], "paid"), Cell(printRows[i], "paid"));
            Assert.Equal(Dec(screenRows[i], "net"), Cell(printRows[i], "net"));
        }
        Assert.Equal(Dec(methods, "totalReceived"), Total(report, "received"));
        Assert.Equal(Dec(methods, "totalPaid"), Total(report, "paid"));
        Assert.Equal(Dec(methods, "totalNet"), Total(report, "net"));
        Assert.Equal(Sum(screenRows, "received"), Total(report, "received"));
        Assert.Equal(Money(report, Dec(methods, "totalNet")), SummaryOf(report, "Net"));
        Assert.True(Dec(methods, "totalReceived") >= Trade.SalesPaid, "the cash taken at the sales is money received");
    }

    [Fact]
    public async Task CashFlow_PrintSummaryAndMonthRows_EqualTheScreen_OnPostgres()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var t = await TradeAsync(w);

        var flow = await OkAsync(w, RouteOf(ScreenPath("cash-flow")), t.Branch);
        var report = await OkAsync(w, RouteOf(PrintPath("cash-flow")), t.Branch);

        var months = flow.GetProperty("months").EnumerateArray().ToList();
        var printRows = Rows(report);
        Assert.NotEmpty(months);
        Assert.Equal(months.Count, printRows.Count);
        Assert.Equal(months.Count, report.GetProperty("rowCount").GetInt32());
        for (var i = 0; i < months.Count; i++)
        {
            Assert.Equal(months[i].GetProperty("period").GetString(), CellText(printRows[i], "period"));
            Assert.Equal(Dec(months[i], "moneyIn"), Cell(printRows[i], "moneyIn"));
            Assert.Equal(Dec(months[i], "moneyOut"), Cell(printRows[i], "moneyOut"));
            Assert.Equal(Dec(months[i], "net"), Cell(printRows[i], "net"));
            Assert.Equal(Dec(months[i], "received"), Cell(printRows[i], "received"));
            Assert.Equal(Dec(months[i], "paidToSuppliers"), Cell(printRows[i], "paid"));
            Assert.Equal(Dec(months[i], "expenses"), Cell(printRows[i], "expenses"));
            Assert.Equal(Dec(months[i], "refunds"), Cell(printRows[i], "refunds"));
        }
        foreach (var (label, property) in new[]
        {
            ("Received from customers", "receivedFromCustomers"), ("Paid to suppliers", "paidToSuppliers"), ("Expenses", "expenses"), ("Customer refunds", "customerRefunds"),
            ("Supplier refunds", "supplierRefunds"), ("Reversals in", "reversalsIn"), ("Reversals out", "reversalsOut"), ("Money in", "moneyIn"), ("Money out", "moneyOut"), ("Net", "net"),
            ("Transfers in", "transfersIn"), ("Transfers out", "transfersOut"), ("Funding total", "fundingTotal"),
        })
            Assert.Equal(Money(report, Dec(flow, property)), SummaryOf(report, label));
        foreach (var source in flow.GetProperty("fundingBySource").EnumerateArray())
            Assert.Equal(Money(report, Dec(source, "amount")), SummaryOf(report, $"Funding: {source.GetProperty("source").GetString()}"));
        Assert.Null(TotalsOf(report)); // the monthly rows deliberately leave out transfers, funding and reversals, so they are not totalled
        Assert.True(Dec(flow, "receivedFromCustomers") >= Trade.SalesPaid && Dec(flow, "paidToSuppliers") >= Trade.PurchasesPaid && Dec(flow, "expenses") >= Trade.ActiveExpensesTotal);
    }

    [Fact]
    public async Task CashBank_PrintRowsAndTotals_EqualTheScreen_OnPostgres()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var (branch, _) = await w.NewBranchAsync();
        var account = await w.NewAccountAsync("CB " + Guid.NewGuid().ToString("N")[..8], branch);
        Check(await w.SaleAsync(branch, 2m, paid: 30m, account: account), "sale paid into the account");

        var bank = await OkAsync(w, RouteOf(ScreenPath("cash-bank")), branch);
        var report = await OkAsync(w, RouteOf(PrintPath("cash-bank")), branch);

        var screenRows = bank.GetProperty("items").EnumerateArray().ToList();
        var printRows = Rows(report);
        Assert.NotEmpty(screenRows);
        Assert.Equal(screenRows.Count, printRows.Count);
        Assert.Equal(screenRows.Count, report.GetProperty("rowCount").GetInt32());
        for (var i = 0; i < screenRows.Count; i++)
        {
            foreach (var (cell, property) in new[] { ("opening", "opening"), ("moneyIn", "moneyIn"), ("moneyOut", "moneyOut"), ("transfersIn", "transfersIn"), ("transfersOut", "transfersOut"), ("closing", "closing") })
                Assert.Equal(Dec(screenRows[i], property), Cell(printRows[i], cell));
            Assert.Equal(screenRows[i].GetProperty("unreconciledCount").GetInt32(), (int)Cell(printRows[i], "unreconciled"));
        }
        Assert.Equal(Dec(bank, "opening"), Total(report, "opening"));
        Assert.Equal(Dec(bank, "moneyIn"), Total(report, "moneyIn"));
        Assert.Equal(Dec(bank, "moneyOut"), Total(report, "moneyOut"));
        Assert.Equal(Dec(bank, "transfersIn"), Total(report, "transfersIn"));
        Assert.Equal(Dec(bank, "transfersOut"), Total(report, "transfersOut"));
        Assert.Equal(Dec(bank, "closing"), Total(report, "closing"));

        var mine = screenRows.Single(r => r.GetProperty("accountId").GetGuid() == account);
        Assert.Equal((30m, 30m), (Dec(mine, "moneyIn"), Dec(mine, "closing"))); // hand-computed: the 30 paid at the sale
    }

    // ---- BR12 / FI-D12: hidden shared-account figures --------------------------------------------------------------------------------

    [Fact]
    public async Task CashBank_HiddenSharedAccountFigures_PrintAnEmDashAndStayOutOfTheTotals_ForABranchLimitedReader_OnPostgres()
    {
        // FI-D12 (amended): a member limited to some branches who holds Reports.Accounts through a company role gets null figures for company-level accounts on the screen
        // (ActiveBranchScopeApiTests.CompanyAccountBalance_...); the print must show exactly that: an em dash per figure, and no hidden amount in the totals.
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (x, _) = await w.NewBranchAsync();
        var sharedName = "Shared " + Guid.NewGuid().ToString("N")[..8];
        var ownName = "Own " + Guid.NewGuid().ToString("N")[..8];
        var shared = await w.NewAccountAsync(sharedName, null, opening: 100m);
        var own = await w.NewAccountAsync(ownName, x, opening: 50m);
        var reader = await r.CreateAtAsync(x);

        var screen = await OkAsync(w, RouteOf(ScreenPath("cash-bank")), x, reader.Client);
        var report = await OkAsync(w, RouteOf(PrintPath("cash-bank")), x, reader.Client);

        var screenRows = screen.GetProperty("items").EnumerateArray().ToList();
        var hiddenScreen = screenRows.Single(i => i.GetProperty("accountId").GetGuid() == shared);
        var ownScreen = screenRows.Single(i => i.GetProperty("accountId").GetGuid() == own);
        Assert.Equal(JsonValueKind.Null, hiddenScreen.GetProperty("closing").ValueKind);
        Assert.Equal(50m, Dec(ownScreen, "closing"));

        var printRows = Rows(report);
        var hidden = printRows.Single(p => CellText(p, "account") == sharedName);
        foreach (var cell in new[] { "opening", "moneyIn", "moneyOut", "transfersIn", "transfersOut", "closing", "unreconciled" })
            Assert.Equal(Hidden, CellText(hidden, cell));
        var visible = printRows.Single(p => CellText(p, "account") == ownName);
        Assert.Equal(50m, Cell(visible, "closing"));

        // The totals cover the visible rows only: the screen's totals, which are the sum of the non-null figures, never the hidden 100.
        var visibleClosing = screenRows.Where(i => i.GetProperty("closing").ValueKind != JsonValueKind.Null).Sum(i => Dec(i, "closing"));
        Assert.Equal(visibleClosing, Dec(screen, "closing"));
        Assert.Equal(Dec(screen, "closing"), Total(report, "closing"));
        Assert.Equal(screenRows.Sum(i => i.GetProperty("opening").ValueKind == JsonValueKind.Null ? 0m : Dec(i, "opening")), Total(report, "opening"));
        Assert.Equal(Money(report, Dec(screen, "closing")), SummaryOf(report, "Closing"));
        Assert.True(AnyNote(report, "company-level accounts"), "the print explains the dashes");

        // The unrestricted admin sees the same account with its figures, and its total includes them.
        var adminScreen = await OkAsync(w, RouteOf(ScreenPath("cash-bank")));
        var adminReport = await OkAsync(w, RouteOf(PrintPath("cash-bank")));
        var adminShared = Rows(adminReport).Single(p => CellText(p, "account") == sharedName);
        Assert.Equal(100m, Cell(adminShared, "closing"));
        Assert.Equal(Dec(adminScreen, "closing"), Total(adminReport, "closing"));
        Assert.False(AnyNote(adminReport, "company-level accounts"));
    }

    // ---- profit: SQL sums equal hand-computed values -------------------------------------------------------------------------------------

    [Fact]
    public async Task Profit_SqlSums_EqualTheHandComputedValues_WithAReturnAndACancelledInvoice_OnScreenAndPrint()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var (branch, _) = await w.NewBranchAsync();
        // Pen is sold at 20 (tax-exclusive) and costs 5 per piece (FIFO batch). Completed: 4 + 10 + 6 pieces; the 3-piece invoice is cancelled; 2 of the 6 are returned.
        Check(await w.SaleAsync(branch, 4m), "sale 4");
        Check(await w.SaleAsync(branch, 10m), "sale 10");
        var cancelled = await CreatedAsync(await w.SaleAsync(branch, 3m), "sale 3");
        Check(await w.SendAsync(HttpMethod.Post, $"/api/v1/sales/{cancelled.GetProperty("id").GetGuid()}/cancel", null, branch), "cancel sale 3");
        var six = await CreatedAsync(await w.SaleAsync(branch, 6m), "sale 6");
        Check(await w.SendAsync(HttpMethod.Post, "/api/v1/sales-returns",
            new CreateSaleReturnRequest(six.GetProperty("id").GetGuid(), Today, null, [new SaleReturnLineRequest(six.GetProperty("lines")[0].GetProperty("id").GetGuid(), null, 2m)]), branch), "return 2");
        const decimal revenue = (4m + 10m + 6m - 2m) * 20m;   // 360
        const decimal cogs = (4m + 10m + 6m - 2m) * 5m;       // 90

        var profit = await OkAsync(w, $"/api/v1/reports/profit-summary?{Period}&branchId={branch}", branch);
        var report = await OkAsync(w, $"/api/v1/reports/print/profit?{Period}&branchId={branch}", branch);

        Assert.Equal(3, profit.GetProperty("invoiceCount").GetInt32());
        Assert.Equal(revenue, Dec(profit, "salesRevenue"));
        Assert.Equal(cogs, Dec(profit, "costOfGoodsSold"));
        Assert.Equal(revenue - cogs, Dec(profit, "grossProfit"));
        Assert.Equal(75m, profit.GetProperty("grossMarginPercent").GetDecimal());
        Assert.Equal(ReportFormat.Int(3), SummaryOf(report, "Invoices"));
        Assert.Equal(Money(report, revenue), SummaryOf(report, "Sales revenue"));
        Assert.Equal(Money(report, cogs), SummaryOf(report, "Cost of goods sold"));
        Assert.Equal(Money(report, revenue - cogs), SummaryOf(report, "Gross profit"));

        // A period that holds none of the invoices sums to zero (the SQL sums of an empty set must not throw or return null).
        var none = await OkAsync(w, $"/api/v1/reports/profit-summary?dateFrom={Today.AddDays(-40):yyyy-MM-dd}&dateTo={Today.AddDays(-35):yyyy-MM-dd}&branchId={branch}", branch);
        Assert.Equal((0, 0m, 0m, 0m), (none.GetProperty("invoiceCount").GetInt32(), Dec(none, "salesRevenue"), Dec(none, "costOfGoodsSold"), Dec(none, "grossProfit")));
        Assert.Equal(JsonValueKind.Null, none.GetProperty("grossMarginPercent").ValueKind);
    }

    // ---- PDF and PrintLogs -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task EveryP4bReport_Pdf_IsApplicationPdf_AndNoReportPrintWritesAPrintLogsRow()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var t = await TradeAsync(w);
        var before = await PrintLogCountAsync(w);

        foreach (var key in Keys)
        {
            var print = RouteOf(PrintPath(key));
            var json = await w.SendAsync(HttpMethod.Get, print, branch: t.Branch);
            Assert.True(json.IsSuccessStatusCode, $"{key}: {(int)json.StatusCode} {await json.Content.ReadAsStringAsync()}");
            Assert.Equal(key, (await JsonAsync(json)).GetProperty("reportKey").GetString());

            var pdf = await w.SendAsync(HttpMethod.Get, PdfOf(print), branch: t.Branch);
            Assert.True(pdf.IsSuccessStatusCode, $"{key} pdf: {(int)pdf.StatusCode} {await pdf.Content.ReadAsStringAsync()}");
            Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString((await pdf.Content.ReadAsByteArrayAsync()).AsSpan(0, 4)));
        }

        Assert.Equal(before, await PrintLogCountAsync(w)); // PD-D53 / AC45
    }

    // ---- AC44: the row cap ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ReportMaxRows_LoweredByConfiguration_IsA400ReportTooLarge_ForACountFirstKeyAndAGroupedKey_BrowserAndPdf()
    {
        await using var host = await ApiHost.StartAsync(postgres, new Dictionary<string, string> { ["Printing:ReportMaxRows"] = "1" });
        var admin = await host.LoginClientAsync();
        Guid supplier;
        List<(Guid Product, Guid Unit)> picks;
        await using (var db = host.Database.CreateDbContext())
        {
            supplier = await db.Suppliers.Where(s => s.Currency.Code == "INR").OrderBy(s => s.Name).Select(s => s.Id).FirstAsync();
            var bases = await db.ProductUnits.Where(u => u.IsBaseUnit && u.IsActive && u.IsPurchasable && u.Product.IsActive)
                .OrderBy(u => u.Product.Sku).Select(u => new { u.ProductId, u.Id, u.UnitId }).ToListAsync();
            picks = bases.GroupBy(b => b.UnitId).Select(g => (g.First().ProductId, g.First().Id)).Take(2).ToList(); // two base units = two HSN rows
        }
        Assert.Equal(2, picks.Count);
        foreach (var (product, unit) in picks)
        {
            var created = await admin.PostAsJsonAsync("/api/v1/purchases",
                new CreatePurchaseRequest(supplier, Today, null, null, PaymentMethod.Cash, 0m, [new CreatePurchaseLineRequest(product, unit, 1m, 5m, 0, 0)], null), ApiHost.Json);
            Check(created, "seed purchase");
        }

        var purchases = await RestrictedUserWorld.JsonOkAsync(await admin.GetAsync($"/api/v1/reports/purchases?{Period}&pageSize=1"));
        var hsn = await RestrictedUserWorld.JsonOkAsync(await admin.GetAsync($"/api/v1/reports/tax/hsn-summary?{Period}&direction=Purchases"));
        var purchaseCount = purchases.GetProperty("total").GetInt32();
        var hsnRows = hsn.GetProperty("rows").GetArrayLength();
        Assert.True(purchaseCount > 1, "more purchases than the cap");
        Assert.True(hsnRows > 1, "more grouped HSN rows than the cap");

        foreach (var (route, rowCount) in new[]
        {
            ($"/api/v1/reports/print/purchases?{Period}", purchaseCount),
            ($"/api/v1/reports/print/hsn-summary?{Period}&direction=Purchases", hsnRows),
        })
            foreach (var path in new[] { route, PdfOf(route) })
            {
                var response = await admin.GetAsync(path);
                var body = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());

                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
                Assert.Equal("report_too_large", body.GetProperty("code").GetString());
                Assert.Equal(rowCount, body.GetProperty("rowCount").GetInt32());
                Assert.Equal(1, body.GetProperty("maxRows").GetInt32());
            }
    }

    // ---- AC43: authorisation = the screen's ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task UserWithoutTheReportPolicy_Gets403OnPrintAndPdf_LikeTheScreen_ForEveryP4bKey()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var every = Policies.Values.Distinct().ToArray();
        var clients = new Dictionary<string, HttpClient>();
        foreach (var policy in every) clients[policy] = await w.Host.LimitedClientAsync(w.Admin, every.Where(p => p != policy).ToArray()); // everything except this report's policy

        foreach (var key in Keys)
        {
            var client = clients[Policies[key]];
            var print = RouteOf(PrintPath(key));

            var screenStatus = (await w.SendAsync(HttpMethod.Get, RouteOf(ScreenPath(key)), client: client)).StatusCode;
            Assert.True(screenStatus == HttpStatusCode.Forbidden, $"{key}: the screen answered {(int)screenStatus}");
            Assert.Equal(screenStatus, (await w.SendAsync(HttpMethod.Get, print, client: client)).StatusCode);
            Assert.Equal(screenStatus, (await w.SendAsync(HttpMethod.Get, PdfOf(print), client: client)).StatusCode);
        }
    }

    [Fact]
    public async Task BranchOrLocationFilterOutsideTheCallersBranches_HasTheScreensStatus_OnPrintAndPdf()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (mine, _) = await w.NewBranchAsync();
        var (hidden, _) = await w.NewBranchAsync();
        Guid hiddenStore;
        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId)) hiddenStore = await Sellora.IntegrationTests.TestData.StockSeed.StoreOfAsync(db, hidden);
        var user = await r.CreateAtAsync(mine);

        var cases = new (string Key, string Screen, string Print)[]
        {
            ("purchases", RouteOf(ScreenPath("purchases"), hidden), RouteOf(PrintPath("purchases"), hidden)),
            ("hsn-summary", RouteOf(ScreenPath("hsn-summary"), hidden), RouteOf(PrintPath("hsn-summary"), hidden)),
            ("vat-summary", RouteOf(ScreenPath("vat-summary"), hidden), RouteOf(PrintPath("vat-summary"), hidden)),
            ("stock-movement", RouteOf(ScreenPath("stock-movement"), null, $"stockLocationId={hiddenStore}"), RouteOf(PrintPath("stock-movement"), null, $"stockLocationId={hiddenStore}")),
        };
        foreach (var (key, screen, print) in cases)
        {
            var expected = (await w.SendAsync(HttpMethod.Get, screen, branch: mine, client: user.Client)).StatusCode;
            Assert.True(expected is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"{key}: the screen answered {(int)expected}");
            Assert.Equal(expected, (await w.SendAsync(HttpMethod.Get, print, branch: mine, client: user.Client)).StatusCode);
            Assert.Equal(expected, (await w.SendAsync(HttpMethod.Get, PdfOf(print), branch: mine, client: user.Client)).StatusCode);
        }
    }

    // Only branch-eligible permissions can be held at branch level (Reports.Accounts is company-only), so the scope=company denial is checked on these four keys.
    [Fact]
    public async Task CompanyScope_WithoutACompanyLevelGrant_HasTheScreensStatus_OnPrintAndPdf_ForTheBranchEligibleKeys()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (mine, _) = await w.NewBranchAsync();
        var user = await BranchReaderAsync(r, mine, "Reports.Purchase", "Reports.Movement", "Reports.Tax"); // all held at the branch only

        foreach (var key in new[] { "purchases", "stock-movement", "hsn-summary", "vat-summary" })
        {
            var print = RouteOf(PrintPath(key), null, "scope=company");
            var plain = await w.SendAsync(HttpMethod.Get, RouteOf(ScreenPath(key)), branch: mine, client: user.Client);
            var screen = await w.SendAsync(HttpMethod.Get, RouteOf(ScreenPath(key), null, "scope=company"), branch: mine, client: user.Client);
            var printed = await w.SendAsync(HttpMethod.Get, print, branch: mine, client: user.Client);
            var pdf = await w.SendAsync(HttpMethod.Get, PdfOf(print), branch: mine, client: user.Client);

            Assert.True(plain.StatusCode == HttpStatusCode.OK, $"{key}: the branch-level reader should read the screen at its own branch, got {(int)plain.StatusCode}");
            Assert.Equal(HttpStatusCode.Forbidden, screen.StatusCode);
            Assert.Equal(screen.StatusCode, printed.StatusCode);
            Assert.Equal(screen.StatusCode, pdf.StatusCode);
            Assert.Equal("company_scope_denied", await screen.ProblemCodeAsync());
            Assert.Equal("company_scope_denied", await printed.ProblemCodeAsync());
            Assert.Equal("company_scope_denied", await pdf.ProblemCodeAsync());
        }
    }

    private static async Task<Guid> RoleAsync(BranchApiWorld w, string[] codes, RoleScope? scope = null, Guid? branch = null)
    {
        var response = await w.SendAsync(HttpMethod.Post, "/api/v1/roles", new CreateRoleRequest("P4b " + Guid.NewGuid().ToString("N")[..10], null, codes, scope, branch));
        Check(response, "create role");
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    /// <summary>A user at <paramref name="branch"/> whose <paramref name="codes"/> (branch-eligible ones only) are held by a BRANCH-scoped role only (the company role is the harmless Sales.View).</summary>
    private static async Task<RestrictedUser> BranchReaderAsync(RestrictedUserWorld r, Guid branch, params string[] codes)
    {
        var user = await r.CreateAsync("br", await RoleAsync(r.World, ["Sales.View"]), CompanyAccessScope.AssignedBranches, [branch], branch);
        var assigned = await r.World.SendAsync(HttpMethod.Post, $"/api/v1/users/{user.Id}/roles", new AssignRoleRequest(await RoleAsync(r.World, codes, RoleScope.Branch, branch), null));
        Check(assigned, "assign branch role");
        return user;
    }
}
