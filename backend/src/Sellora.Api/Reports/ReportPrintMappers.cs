using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;

namespace Sellora.Api.Reports;

/// <summary>Everything a mapper needs besides the report data: the shared header facts of <see cref="ReportPrintDto"/> (PD-D50).</summary>
internal sealed record ReportPrintFrame(
    string Key, string Title, PrintFormat Orientation, ReportPrintHeader Header, IReadOnlyList<ReportPrintFilter> Filters, ReportPrintPeriod Period,
    string GeneratedBy, DateTimeOffset GeneratedAt, string GeneratedAtText, ReportPrintCurrency Currency)
{
    public ReportPrintDto ToDto(IReadOnlyList<ReportPrintSummary> summary, IReadOnlyList<ReportPrintTable> tables, IReadOnlyList<string> notes) =>
        new(Key, Title, Orientation, Header, Filters, Period, GeneratedBy, GeneratedAt, GeneratedAtText, Currency, summary, tables, notes, tables.Sum(t => t.Rows.Count));
}

/// <summary>
/// Per-key mappers from the screen DTO (every row of the filter, not a page) to <see cref="ReportPrintDto"/> (PD-D50). Totals and subtotals are sums of the rows they cover and
/// are money only: quantities carry their own decimal places per row and are never totalled across products (BR12).
/// </summary>
internal static class ReportPrintMappers
{
    private static ReportPrintColumn Col(string key, string label, string kind, int? width = null, int? decimals = null, string? align = null) =>
        new(key, label, align ?? (kind is ReportColumnKinds.Text or ReportColumnKinds.Date or ReportColumnKinds.DateTime ? ReportColumnKinds.Left : ReportColumnKinds.Right), kind, width, decimals);

    private static ReportPrintSummary Money(string label, decimal v, ReportPrintCurrency c) => new(label, ReportFormat.Money(v, c.Decimals), ReportColumnKinds.Money);
    private static ReportPrintSummary Count(string label, int v) => new(label, ReportFormat.Int(v), ReportColumnKinds.Int);
    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    private static string? Day(DateOnly? d) => d is { } v ? Day(v) : null;

    public static ReportPrintPeriod Period(DateOnly? from, DateOnly? to) => new(Day(from), Day(to));

    // ------------------------------------------------------------------ sales

    public static ReportPrintDto Sales(PagedResult<SalesReportRowDto> all, ReportPrintFrame f)
    {
        var rows = all.Items;
        var columns = new[]
        {
            Col("invoiceNo", "Invoice", ReportColumnKinds.Text, 2), Col("date", "Date", ReportColumnKinds.Date, 2), Col("customer", "Customer", ReportColumnKinds.Text, 4),
            Col("branch", "Branch", ReportColumnKinds.Text, 2), Col("status", "Status", ReportColumnKinds.Text, 2),
            Col("discount", "Discount", ReportColumnKinds.Money, 2), Col("taxable", "Taxable", ReportColumnKinds.Money, 2), Col("tax", "Tax", ReportColumnKinds.Money, 2),
            Col("grandTotal", "Total", ReportColumnKinds.Money, 2), Col("paid", "Paid", ReportColumnKinds.Money, 2), Col("due", "Due", ReportColumnKinds.Money, 2),
        };
        var table = new ReportPrintTable(null, columns, rows.Select(r => new ReportPrintRow(new Dictionary<string, object?>
        {
            ["invoiceNo"] = r.InvoiceNo, ["date"] = Day(r.InvoiceDate), ["customer"] = r.CustomerName, ["branch"] = r.BranchName, ["status"] = r.Status.ToString(),
            ["discount"] = r.DiscountTotal, ["taxable"] = r.TaxableTotal, ["tax"] = r.TaxTotal, ["grandTotal"] = r.GrandTotal, ["paid"] = r.PaidAmount, ["due"] = r.DueAmount,
        }, null, null)).ToList(), [], new Dictionary<string, decimal>
        {
            ["discount"] = rows.Sum(r => r.DiscountTotal), ["taxable"] = rows.Sum(r => r.TaxableTotal), ["tax"] = rows.Sum(r => r.TaxTotal),
            ["grandTotal"] = rows.Sum(r => r.GrandTotal), ["paid"] = rows.Sum(r => r.PaidAmount), ["due"] = rows.Sum(r => r.DueAmount),
        });
        var notes = rows.Any(r => r.Status == SalesStatus.Cancelled) ? new[] { $"Totals include {rows.Count(r => r.Status == SalesStatus.Cancelled)} cancelled invoice(s), as on the screen." } : [];
        return f.ToDto([Count("Invoices", rows.Count), Money("Total", table.Totals!["grandTotal"], f.Currency), Money("Paid", table.Totals["paid"], f.Currency), Money("Due", table.Totals["due"], f.Currency)], [table], notes);
    }

    // ------------------------------------------------------------------ current stock

    public static ReportPrintDto CurrentStock(PagedResult<CurrentStockReportRowDto> all, ReportPrintFrame f)
    {
        var rows = all.Items;
        var columns = new[]
        {
            Col("sku", "SKU", ReportColumnKinds.Text, 2), Col("name", "Product", ReportColumnKinds.Text, 5), Col("category", "Category", ReportColumnKinds.Text, 3),
            Col("unit", "Unit", ReportColumnKinds.Text, 1), Col("quantity", "Quantity", ReportColumnKinds.Qty, 2),
            Col("averageCost", "Avg cost", ReportColumnKinds.Money, 2), Col("stockValue", "Stock value", ReportColumnKinds.Money, 2),
            Col("sellingValue", "Sale value", ReportColumnKinds.Money, 2), Col("status", "Status", ReportColumnKinds.Text, 2),
        };
        var table = new ReportPrintTable(null, columns, rows.Select(r => new ReportPrintRow(new Dictionary<string, object?>
        {
            ["sku"] = r.Sku, ["name"] = r.Name, ["category"] = r.Category, ["unit"] = r.BaseUnitLabel, ["quantity"] = r.QuantityOnHand,
            ["averageCost"] = r.AverageCost, ["stockValue"] = r.StockValue, ["sellingValue"] = r.SellingValue, ["status"] = r.Status.ToString(),
        }, null, new Dictionary<string, int> { ["quantity"] = r.BaseDecimalPlaces })).ToList(), [], new Dictionary<string, decimal>
        {
            ["stockValue"] = rows.Sum(r => r.StockValue), ["sellingValue"] = rows.Sum(r => r.SellingValue ?? 0m),
        });
        return f.ToDto([Count("Products", rows.Count), Money("Stock value", table.Totals!["stockValue"], f.Currency), Money("Sale value", table.Totals["sellingValue"], f.Currency)], [table],
            rows.Any(r => r.SellingValue is null)
                ? ["Quantities are in each product's base unit and are not totalled across products.", "Sale value excludes products without a selling price."]
                : ["Quantities are in each product's base unit and are not totalled across products."]);
    }

    // ------------------------------------------------------------------ profit

    public static ReportPrintDto Profit(ProfitSummaryDto p, ReportPrintFrame f) => f.ToDto(
    [
        Count("Invoices", p.InvoiceCount), Money("Sales revenue", p.SalesRevenue, f.Currency), Money("Cost of goods sold", p.CostOfGoodsSold, f.Currency),
        Money("Gross profit", p.GrossProfit, f.Currency),
        new("Gross margin", p.GrossMarginPercent is { } m ? ReportFormat.Percent(m) : "-", ReportColumnKinds.Percent),
    ], [], ["Completed invoices only; revenue is the taxable value net of discount and returns, cost is the FIFO cost recorded on each sale."]);

    // ------------------------------------------------------------------ gst summary

    private static string SectionLabel(GstReportSection s) => s switch
    {
        GstReportSection.Outward => "Outward supplies",
        GstReportSection.OutwardReturn => "Outward returns",
        GstReportSection.Inward => "Inward supplies",
        _ => "Inward returns",
    };

    public static ReportPrintDto GstSummary(GstSummaryDto g, ReportPrintFrame f)
    {
        var showLegacy = g.Rows.Any(r => r.LegacyTax != 0m);
        var columns = new List<ReportPrintColumn>
        {
            Col("place", "Place of supply", ReportColumnKinds.Text, 3), Col("supplyType", "Supply", ReportColumnKinds.Text, 2), Col("treatment", "Treatment", ReportColumnKinds.Text, 2),
            Col("rate", "Rate", ReportColumnKinds.Percent, 1), Col("taxable", "Taxable", ReportColumnKinds.Money, 2), Col("cgst", "CGST", ReportColumnKinds.Money, 2),
            Col("sgstUtgst", "SGST/UTGST", ReportColumnKinds.Money, 2), Col("igst", "IGST", ReportColumnKinds.Money, 2), Col("cess", "Cess", ReportColumnKinds.Money, 2),
        };
        if (showLegacy) columns.Add(Col("legacyTax", "Tax (history)", ReportColumnKinds.Money, 2));
        columns.Add(Col("documents", "Documents", ReportColumnKinds.Int, 1));

        static string GroupKey(GstSummaryRowDto r) => $"{r.Section}|{r.Gstin}";
        var amountKeys = new List<string> { "taxable", "cgst", "sgstUtgst", "igst", "cess" };
        if (showLegacy) amountKeys.Add("legacyTax");

        var rows = g.Rows.Select(r => new ReportPrintRow(new Dictionary<string, object?>
        {
            ["place"] = r.PlaceOfSupplyStateName is null ? null : r.PlaceOfSupplyStateCode is null ? r.PlaceOfSupplyStateName : $"{r.PlaceOfSupplyStateName} ({r.PlaceOfSupplyStateCode})",
            ["supplyType"] = r.SupplyType?.ToString(), ["treatment"] = r.IsLegacy ? "History" : r.Treatment?.ToString(), ["rate"] = r.RatePercent,
            ["taxable"] = r.TaxableValue, ["cgst"] = r.Cgst, ["sgstUtgst"] = r.SgstUtgst, ["igst"] = r.Igst, ["cess"] = r.Cess, ["legacyTax"] = r.LegacyTax, ["documents"] = r.DocumentCount,
        }, GroupKey(r), null)).ToList();

        var groups = g.Rows.GroupBy(GroupKey).Select(grp =>
        {
            var first = grp.First();
            var subtotals = new Dictionary<string, decimal>
            {
                ["taxable"] = grp.Sum(r => r.TaxableValue), ["cgst"] = grp.Sum(r => r.Cgst), ["sgstUtgst"] = grp.Sum(r => r.SgstUtgst), ["igst"] = grp.Sum(r => r.Igst), ["cess"] = grp.Sum(r => r.Cess),
            };
            if (showLegacy) subtotals["legacyTax"] = grp.Sum(r => r.LegacyTax);
            return new ReportPrintGroup(grp.Key, $"{SectionLabel(first.Section)} - GSTIN {first.Gstin ?? "not recorded"}", subtotals);
        }).ToList();

        var summary = new List<ReportPrintSummary>();
        foreach (var b in g.Blocks)
        {
            var who = b.Gstin ?? "GSTIN not recorded";
            summary.Add(Money($"{who}: net outward tax", b.OutwardNet.TotalTax, f.Currency));
            summary.Add(Money($"{who}: net inward tax", b.InwardNet.TotalTax, f.Currency));
        }
        var table = new ReportPrintTable(null, columns, rows, groups, null);
        return f.ToDto(summary, [table], g.Limitations.Select(l => l.Message).ToList());
    }

    // ------------------------------------------------------------------ customer outstanding

    public static ReportPrintDto CustomerOutstanding(OutstandingReportDto o, ReportPrintFrame f)
    {
        var columns = new[]
        {
            Col("party", "Customer", ReportColumnKinds.Text, 5), Col("documents", "Documents", ReportColumnKinds.Int, 1), Col("total", "Total", ReportColumnKinds.Money, 2),
            Col("returned", "Returned", ReportColumnKinds.Money, 2), Col("net", "Net", ReportColumnKinds.Money, 2), Col("paid", "Paid", ReportColumnKinds.Money, 2),
            Col("outstanding", "Outstanding", ReportColumnKinds.Money, 2), Col("credit", "Credit", ReportColumnKinds.Money, 2),
        };
        var table = new ReportPrintTable(null, columns, o.Items.Select(r => new ReportPrintRow(new Dictionary<string, object?>
        {
            ["party"] = r.PartyName, ["documents"] = r.DocumentCount, ["total"] = r.Total, ["returned"] = r.Returned, ["net"] = r.Net, ["paid"] = r.Paid,
            ["outstanding"] = r.Outstanding, ["credit"] = r.CreditBalance,
        }, null, null)).ToList(), [], new Dictionary<string, decimal>
        {
            ["net"] = o.TotalNet, ["paid"] = o.TotalPaid, ["outstanding"] = o.TotalOutstanding, ["credit"] = o.TotalCredit,
        });
        return f.ToDto([Count("Customers", o.Total), Money("Net", o.TotalNet, f.Currency), Money("Paid", o.TotalPaid, f.Currency), Money("Outstanding", o.TotalOutstanding, f.Currency), Money("Credit", o.TotalCredit, f.Currency)], [table], []);
    }
}
