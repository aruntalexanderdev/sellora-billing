using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.Api.BranchApiWorld;

namespace Sellora.IntegrationTests.Api;

/// <summary>
/// print-documents P4a on real PostgreSQL (docs/features/print-documents.md "P4 design", AC41..AC45, PD-D48..PD-D55): the five report print endpoints over HTTP. The report queries moved out of the controllers into
/// shared <c>*ReportQueries</c> classes and the goldens only proved them on EF InMemory, so here the print DTO (every row, totals over the full filter) is compared with the screen endpoint paged to the end, the PDFs
/// are fetched, authorisation is compared with the screen's status for the same caller and query, the row cap is lowered by configuration, and no <c>PrintLogs</c> row appears.
/// </summary>
[Collection(PostgresCollection.Name)]
public class ReportPrintApiTests(PostgresFixture postgres)
{
    private static readonly string[] Keys = ["sales", "current-stock", "profit", "gst-summary", "customer-outstanding"];

    private static string Period => $"dateFrom={Today.AddDays(-30):yyyy-MM-dd}&dateTo={Today.AddDays(1):yyyy-MM-dd}";

    /// <summary>The screen route and the print route of a key with the same query; gst-summary needs the period, the others take it optionally.</summary>
    private static (string Screen, string Print) Routes(string key, Guid? branch, string extra = "") => key switch
    {
        "sales" => ($"/api/v1/reports/sales?{Branch(branch)}{extra}", $"/api/v1/reports/print/sales?{Branch(branch)}{extra}"),
        "current-stock" => ($"/api/v1/reports/current-stock?{extra}", $"/api/v1/reports/print/current-stock?{extra}"),
        "profit" => ($"/api/v1/reports/profit-summary?{Branch(branch)}{extra}", $"/api/v1/reports/print/profit?{Branch(branch)}{extra}"),
        "gst-summary" => ($"/api/v1/reports/tax/gst-summary?{Period}&{Branch(branch)}{extra}", $"/api/v1/reports/print/gst-summary?{Period}&{Branch(branch)}{extra}"),
        _ => ($"/api/v1/reports/accounts/customer-outstanding?{extra}", $"/api/v1/reports/print/customer-outstanding?{extra}"),
    };

    private static string Branch(Guid? branch) => branch is { } b ? $"branchId={b}&" : "";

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
    private static decimal Cell(JsonElement row, string key) => row.GetProperty("cells").GetProperty(key).GetDecimal();
    private static decimal Total(JsonElement print, string key) => print.GetProperty("tables")[0].GetProperty("totals").GetProperty(key).GetDecimal();
    private static decimal Sum(IEnumerable<JsonElement> items, string property) => items.Sum(i => i.GetProperty(property).GetDecimal());

    /// <summary>A fresh branch with five sales (so a page size of 2 gives three pages) and one purchase, differing in quantity and paid amount.</summary>
    private static async Task<Guid> BranchWithTradeAsync(BranchApiWorld w)
    {
        var (branch, _) = await w.NewBranchAsync();
        decimal[] quantities = [1m, 2m, 3m, 4m, 5m];
        for (var i = 0; i < quantities.Length; i++) Check(await w.SaleAsync(branch, quantities[i], paid: i * 10m), "sale " + i);
        Check(await w.PurchaseAsync(branch, qty: 3m, paid: 5m), "purchase");
        return branch;
    }

    private static async Task<int> PrintLogCountAsync(BranchApiWorld w)
    {
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        return await db.PrintLogs.CountAsync();
    }

    // ---- AC41: print = the whole filter, equal to the screen's data -------------------------------------------------------------------

    [Fact]
    public async Task Sales_PrintRowsAndTotals_EqualTheScreenPagedToTheEnd_OnPostgres()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var branch = await BranchWithTradeAsync(w);
        var (screen, print) = Routes("sales", branch, Period);

        var (items, pages, _) = await AllPagesAsync(w, screen, branch);
        var report = await OkAsync(w, print, branch);

        Assert.True(pages >= 3, "the screen data should span three pages");
        Assert.Equal(5, items.Count);
        Assert.Equal(items.Count, report.GetProperty("rowCount").GetInt32());
        Assert.Equal(items.Select(i => i.GetProperty("invoiceNo").GetString()).Order(), Rows(report).Select(r => r.GetProperty("cells").GetProperty("invoiceNo").GetString()).Order());
        Assert.Equal(Sum(items, "grandTotal"), Total(report, "grandTotal"));
        Assert.Equal(Sum(items, "paidAmount"), Total(report, "paid"));
        Assert.Equal(Sum(items, "dueAmount"), Total(report, "due"));
        Assert.Equal(Sum(items, "taxTotal"), Total(report, "tax"));
        Assert.Equal(Sum(items, "taxableTotal"), Total(report, "taxable"));
        Assert.Equal(Sum(items, "discountTotal"), Total(report, "discount"));
        Assert.Equal("sales", report.GetProperty("reportKey").GetString());
    }

    [Fact]
    public async Task CurrentStock_PrintRowsAndTotals_EqualTheScreenPagedToTheEnd_OnPostgres()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var (screen, print) = Routes("current-stock", null);

        var (items, _, _) = await AllPagesAsync(w, screen, null, pageSize: 1);
        var report = await OkAsync(w, print);

        Assert.True(items.Count >= 1);
        Assert.Equal(items.Count, report.GetProperty("rowCount").GetInt32());
        Assert.Equal(items.Select(i => i.GetProperty("sku").GetString()).Order(), Rows(report).Select(r => r.GetProperty("cells").GetProperty("sku").GetString()).Order());
        Assert.Equal(Sum(items, "stockValue"), Total(report, "stockValue"));
        Assert.Equal(items.Sum(i => i.TryGetProperty("sellingValue", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0m), Total(report, "sellingValue"));
        Assert.False(report.GetProperty("tables")[0].GetProperty("totals").TryGetProperty("quantity", out _), "quantities are never totalled (AC42)");
        Assert.All(Rows(report), r => Assert.True(r.GetProperty("decimalsOverride").TryGetProperty("quantity", out _)));
    }

    [Fact]
    public async Task Profit_PrintSummary_EqualsTheScreen_OnPostgres()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var branch = await BranchWithTradeAsync(w);
        var (screen, print) = Routes("profit", branch, Period);

        var profit = await OkAsync(w, screen, branch);
        var report = await OkAsync(w, print, branch);

        var decimals = report.GetProperty("currency").GetProperty("decimals").GetInt32();
        string Summary(string label) => report.GetProperty("summary").EnumerateArray().Single(s => s.GetProperty("label").GetString() == label).GetProperty("value").GetString()!;
        Assert.Equal(0, report.GetProperty("tables").GetArrayLength());
        Assert.Equal(ReportFormat.Int(profit.GetProperty("invoiceCount").GetInt32()), Summary("Invoices"));
        Assert.Equal(ReportFormat.Money(profit.GetProperty("salesRevenue").GetDecimal(), decimals), Summary("Sales revenue"));
        Assert.Equal(ReportFormat.Money(profit.GetProperty("costOfGoodsSold").GetDecimal(), decimals), Summary("Cost of goods sold"));
        Assert.Equal(ReportFormat.Money(profit.GetProperty("grossProfit").GetDecimal(), decimals), Summary("Gross profit"));
        Assert.Equal(5, profit.GetProperty("invoiceCount").GetInt32());
    }

    [Fact]
    public async Task GstSummary_PrintRowsAndGroupSubtotals_EqualTheScreen_OnPostgres()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var branch = await BranchWithTradeAsync(w);
        var (screen, print) = Routes("gst-summary", branch);

        var gst = await OkAsync(w, screen, branch);
        var report = await OkAsync(w, print, branch);

        var screenRows = gst.GetProperty("rows").EnumerateArray().ToList();
        Assert.NotEmpty(screenRows);
        Assert.Equal(screenRows.Count, Rows(report).Count);
        Assert.Equal(screenRows.Sum(r => r.GetProperty("taxableValue").GetDecimal()), Rows(report).Sum(r => Cell(r, "taxable")));
        Assert.Equal(screenRows.Sum(r => r.GetProperty("cgst").GetDecimal() + r.GetProperty("sgstUtgst").GetDecimal() + r.GetProperty("igst").GetDecimal()),
            Rows(report).Sum(r => Cell(r, "cgst") + Cell(r, "sgstUtgst") + Cell(r, "igst")));
        var groups = report.GetProperty("tables")[0].GetProperty("groups").EnumerateArray().ToList();
        Assert.Equal(screenRows.Sum(r => r.GetProperty("taxableValue").GetDecimal()), groups.Sum(g => g.GetProperty("subtotals").GetProperty("taxable").GetDecimal()));
        Assert.All(groups, g => Assert.False(g.GetProperty("subtotals").TryGetProperty("documents", out _), "document counts are not subtotalled"));
    }

    [Fact]
    public async Task CustomerOutstanding_PrintRowsAndTotals_EqualTheScreenPagedToTheEnd_OnPostgres()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        await BranchWithTradeAsync(w); // the world's customer now owes for several invoices
        var (screen, print) = Routes("customer-outstanding", null);

        var (items, _, first) = await AllPagesAsync(w, screen, null, pageSize: 1);
        var report = await OkAsync(w, print);

        Assert.True(items.Count >= 1);
        Assert.Equal(first.GetProperty("total").GetInt32(), report.GetProperty("rowCount").GetInt32());
        Assert.Equal(items.Count, Rows(report).Count);
        Assert.Equal(first.GetProperty("totalNet").GetDecimal(), Total(report, "net"));
        Assert.Equal(first.GetProperty("totalPaid").GetDecimal(), Total(report, "paid"));
        Assert.Equal(first.GetProperty("totalOutstanding").GetDecimal(), Total(report, "outstanding"));
        Assert.Equal(first.GetProperty("totalCredit").GetDecimal(), Total(report, "credit"));
        Assert.Equal(Sum(items, "outstanding"), Rows(report).Sum(r => Cell(r, "outstanding")));
    }

    // ---- PDF, header facts, empty filter, no PrintLogs --------------------------------------------------------------------------------

    [Fact]
    public async Task EveryReport_Pdf_IsApplicationPdf_AndNoReportPrintWritesAPrintLogsRow()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var branch = await BranchWithTradeAsync(w);
        var before = await PrintLogCountAsync(w);

        foreach (var key in Keys)
        {
            var (_, print) = Routes(key, branch, key is "gst-summary" ? "" : Period);
            var json = await w.SendAsync(HttpMethod.Get, print, branch: branch);
            Assert.True(json.IsSuccessStatusCode, $"{key}: {(int)json.StatusCode} {await json.Content.ReadAsStringAsync()}");

            var pdfRoute = print.Contains('?') ? print.Replace("?", "/pdf?") : print + "/pdf";
            var pdf = await w.SendAsync(HttpMethod.Get, pdfRoute, branch: branch);
            Assert.True(pdf.IsSuccessStatusCode, $"{key} pdf: {(int)pdf.StatusCode} {await pdf.Content.ReadAsStringAsync()}");
            Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString((await pdf.Content.ReadAsByteArrayAsync()).AsSpan(0, 4)));
        }

        Assert.Equal(before, await PrintLogCountAsync(w)); // PD-D53 / AC45
    }

    [Fact]
    public async Task Sales_ZeroRowFilter_PrintsWithRowCountZero_AndStillRendersAPdf()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var (empty, _) = await w.NewBranchAsync();

        var report = await OkAsync(w, $"/api/v1/reports/print/sales?branchId={empty}", empty);
        var pdf = await w.SendAsync(HttpMethod.Get, $"/api/v1/reports/print/sales/pdf?branchId={empty}", branch: empty);

        Assert.Equal(0, report.GetProperty("rowCount").GetInt32());
        Assert.Empty(Rows(report));
        Assert.Equal(0m, Total(report, "grandTotal"));
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
    }

    // ---- AC44: the row cap ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ReportMaxRows_LoweredByConfiguration_IsA400ReportTooLarge_ForBrowserAndPdf()
    {
        await using var host = await ApiHost.StartAsync(postgres, new Dictionary<string, string> { ["Printing:ReportMaxRows"] = "1" });
        var admin = await host.LoginClientAsync();
        var screen = await RestrictedUserWorld.JsonOkAsync(await admin.GetAsync("/api/v1/reports/current-stock?pageSize=1"));
        var products = screen.GetProperty("total").GetInt32();
        Assert.True(products > 1, "the seeded company should list more than one product");

        foreach (var route in new[] { "/api/v1/reports/print/current-stock", "/api/v1/reports/print/current-stock/pdf" })
        {
            var response = await admin.GetAsync(route);
            var body = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.EndsWith("report_too_large", body.GetProperty("type").GetString());
            Assert.Equal("report_too_large", body.GetProperty("code").GetString());
            Assert.Equal(products, body.GetProperty("rowCount").GetInt32());
            Assert.Equal(1, body.GetProperty("maxRows").GetInt32());
        }
    }

    // ---- AC43: authorisation = the screen's -------------------------------------------------------------------------------------------

    [Fact]
    public async Task UserWithoutTheReportPolicy_Gets403OnPrintAndPdf_LikeTheScreen()
    {
        var w = await BranchApiWorld.GetAsync(postgres);
        var screens = new Dictionary<string, string> { ["sales"] = "Reports.Sales", ["current-stock"] = "Reports.Stock", ["profit"] = "Reports.Profit", ["gst-summary"] = "Reports.Tax", ["customer-outstanding"] = "Reports.Accounts" };

        foreach (var (key, policy) in screens)
        {
            var others = screens.Values.Where(p => p != policy).ToArray();
            var client = await w.Host.LimitedClientAsync(w.Admin, others); // everything except this report's policy
            var (screenRoute, print) = Routes(key, null, "");
            var pdf = print.Contains('?') ? print.Replace("?", "/pdf?") : print + "/pdf";

            var screenStatus = (await w.SendAsync(HttpMethod.Get, screenRoute, client: client)).StatusCode;
            Assert.Equal(HttpStatusCode.Forbidden, screenStatus);
            Assert.Equal(screenStatus, (await w.SendAsync(HttpMethod.Get, print, client: client)).StatusCode);
            Assert.Equal(screenStatus, (await w.SendAsync(HttpMethod.Get, pdf, client: client)).StatusCode);
        }
    }

    [Fact]
    public async Task BranchFilterOutsideTheCallersBranches_HasTheScreensStatus_OnPrintAndPdf()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (mine, _) = await w.NewBranchAsync();
        var (hidden, _) = await w.NewBranchAsync();
        var user = await r.CreateAtAsync(mine);

        foreach (var key in new[] { "sales", "profit", "gst-summary" })
        {
            var (screen, print) = Routes(key, hidden, "");
            var pdf = print.Replace("?", "/pdf?");

            var expected = (await w.SendAsync(HttpMethod.Get, screen, branch: mine, client: user.Client)).StatusCode;
            Assert.Equal(HttpStatusCode.Forbidden, expected);
            Assert.Equal(expected, (await w.SendAsync(HttpMethod.Get, print, branch: mine, client: user.Client)).StatusCode);
            Assert.Equal(expected, (await w.SendAsync(HttpMethod.Get, pdf, branch: mine, client: user.Client)).StatusCode);
        }
    }

    [Fact]
    public async Task CompanyScope_WithoutACompanyLevelGrant_HasTheScreensStatus_OnPrintAndPdf()
    {
        var r = await RestrictedUserWorld.GetWorldAsync(postgres); var w = r.World;
        var (mine, _) = await w.NewBranchAsync();
        // The report permissions are held by a BRANCH-scoped role only (company role = harmless Sales.View), so ?scope=company has no
        // company-level grant: branch-eligible reports answer 403 company_scope_denied, company-only ones (profit, accounts) 403 on policy.
        var user = await r.CreateAsync("rpc", await RoleAsync(w, ["Sales.View"]), CompanyAccessScope.AssignedBranches, [mine], mine);
        Check(await w.SendAsync(HttpMethod.Post, $"/api/v1/users/{user.Id}/roles",
            new AssignRoleRequest(await RoleAsync(w, ["Reports.Sales", "Reports.Stock", "Reports.Tax", "Inventory.View"], RoleScope.Branch, mine), null)), "assign branch role");

        foreach (var key in Keys)
        {
            var (screen, print) = Routes(key, null, "scope=company");
            var pdf = print.Replace("?", "/pdf?");

            var expected = (await w.SendAsync(HttpMethod.Get, screen, branch: mine, client: user.Client)).StatusCode;
            Assert.Equal(HttpStatusCode.Forbidden, expected);
            Assert.Equal(expected, (await w.SendAsync(HttpMethod.Get, print, branch: mine, client: user.Client)).StatusCode);
            Assert.Equal(expected, (await w.SendAsync(HttpMethod.Get, pdf, branch: mine, client: user.Client)).StatusCode);
        }
    }

    private static async Task<Guid> RoleAsync(BranchApiWorld w, string[] codes, RoleScope? scope = null, Guid? branch = null)
    {
        var response = await w.SendAsync(HttpMethod.Post, "/api/v1/roles", new CreateRoleRequest("RPC " + Guid.NewGuid().ToString("N")[..10], null, codes, scope, branch));
        Check(response, "create role");
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }
}
