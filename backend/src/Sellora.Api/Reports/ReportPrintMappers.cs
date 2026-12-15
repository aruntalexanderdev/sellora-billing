using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Services.Printing.Builders;

namespace Sellora.Api.Reports;

/// <summary>Everything a mapper needs besides the report data: the shared header facts of <see cref="ReportPrintDto"/> (PD-D50).</summary>
internal sealed record ReportPrintFrame(
    string Key, string Title, PrintFormat Orientation, ReportPrintHeader Header, IReadOnlyList<ReportPrintFilter> Filters, ReportPrintPeriod Period,
    string GeneratedBy, DateTimeOffset GeneratedAt, string GeneratedAtText, ReportPrintCurrency Currency)
{
    /// <summary>#80: the business zone of the header branch (else the company) for printed timestamps.</summary>
    public TimeZoneInfo TimeZone { get; init; } = Sellora.Domain.Time.BusinessTime.DefaultTimeZone;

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

    /// <param name="perBranch">R1b: Company view of a member limited to some branches: totals per branch, no combined total.</param>
    public static ReportPrintDto Sales(PagedResult<SalesReportRowDto> all, ReportPrintFrame f, bool perBranch = false) => perBranch
        ? RowsPerBranch(SalesRows(all.Items, f), all.Items.GroupBy(r => r.BranchCode ?? r.BranchName ?? "Branch"), g => SalesRows(g, f), f)
        : SalesRows(all.Items, f);

    private static ReportPrintDto SalesRows(IReadOnlyList<SalesReportRowDto> rows, ReportPrintFrame f)
    {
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
        // R1 (D2): Company view rows are per branch; the "All branches" rows repeat the branch rows, so they are left out of the value totals.
        var branchWise = rows.Any(r => r.ScopeGroup is not null);
        var summed = rows.Where(r => r.ScopeGroup != "Total").ToList();
        // A combined value is printed only where the screen has one: the "All branches" rows (all-branch members) or a single group.
        // A member limited to some branches gets per-branch rows only, so no cross-branch value total (owner rule, R1).
        var hasTotal = !branchWise || rows.Any(r => r.ScopeGroup == "Total") || summed.Select(r => (r.ScopeGroup, r.BranchId)).Distinct().Count() <= 1;
        var columns = new List<ReportPrintColumn>
        {
            Col("sku", "SKU", ReportColumnKinds.Text, 2), Col("name", "Product", ReportColumnKinds.Text, 5), Col("category", "Category", ReportColumnKinds.Text, 3),
        };
        if (branchWise) columns.Add(Col("branch", "Branch", ReportColumnKinds.Text, 2));
        columns.AddRange(
        [
            Col("unit", "Unit", ReportColumnKinds.Text, 1), Col("quantity", "Quantity", ReportColumnKinds.Qty, 2),
            Col("averageCost", "Avg cost", ReportColumnKinds.Money, 2), Col("stockValue", "Stock value", ReportColumnKinds.Money, 2),
            Col("sellingValue", "Sale value", ReportColumnKinds.Money, 2), Col("status", "Status", ReportColumnKinds.Text, 2),
        ]);
        var table = new ReportPrintTable(null, columns, rows.Select(r => new ReportPrintRow(new Dictionary<string, object?>
        {
            ["sku"] = r.Sku, ["name"] = r.Name, ["category"] = r.Category, ["branch"] = ScopeLabel(r.ScopeGroup, r.BranchCode, r.BranchName), ["unit"] = r.BaseUnitLabel, ["quantity"] = r.QuantityOnHand,
            ["averageCost"] = r.AverageCost, ["stockValue"] = r.StockValue, ["sellingValue"] = r.SellingValue, ["status"] = r.Status.ToString(),
        }, null, new Dictionary<string, int> { ["quantity"] = r.BaseDecimalPlaces })).ToList(), [], hasTotal ? new Dictionary<string, decimal>
        {
            ["stockValue"] = summed.Sum(r => r.StockValue), ["sellingValue"] = summed.Sum(r => r.SellingValue ?? 0m),
        } : null);
        var summary = new List<ReportPrintSummary> { Count("Products", rows.Select(r => r.ProductId).Distinct().Count()) };
        if (hasTotal) summary.AddRange([Money("Stock value", table.Totals!["stockValue"], f.Currency), Money("Sale value", table.Totals["sellingValue"], f.Currency)]);
        var notes = new List<string> { "Quantities are in each product's base unit and are not totalled across products." };
        if (hasTotal && summed.Any(r => r.SellingValue is null)) notes.Add("Sale value excludes products without a selling price.");
        if (!hasTotal) notes.Add("Values are shown per branch; there is no combined total for your branches.");
        return f.ToDto(summary, [table], notes);
    }

    /// <summary>R1 (D2): the Branch cell of a Company view row: the branch code (name when it has none), or the company / all-branch group label.</summary>
    internal static string? ScopeLabel(string? scopeGroup, string? branchCode, string? branchName) => scopeGroup switch
    {
        null => null,
        "Company" => "Company locations",
        "Total" => "All branches",
        _ => branchCode ?? branchName,
    };

    // ------------------------------------------------------------------ profit

    public static ReportPrintDto Profit(ProfitSummaryDto p, ReportPrintFrame f)
    {
        const string note = "Completed invoices only; revenue is the taxable value net of discount and returns, cost is the FIFO cost recorded on each sale.";
        var summary = p.IncludesTotal
            ? new List<ReportPrintSummary>
            {
                Count("Invoices", p.InvoiceCount), Money("Sales revenue", p.SalesRevenue, f.Currency), Money("Cost of goods sold", p.CostOfGoodsSold, f.Currency),
                Money("Gross profit", p.GrossProfit, f.Currency),
                new("Gross margin", p.GrossMarginPercent is { } m ? ReportFormat.Percent(m) : "-", ReportColumnKinds.Percent),
            }
            : [];
        if (p.Branches is not { } branches) return f.ToDto(summary, [], [note]);

        // R1 (D2): Company view, one row per branch.
        var columns = new[]
        {
            Col("branch", "Branch", ReportColumnKinds.Text, 3), Col("invoices", "Invoices", ReportColumnKinds.Int, 1),
            Col("revenue", "Sales revenue", ReportColumnKinds.Money, 2), Col("cogs", "Cost of goods sold", ReportColumnKinds.Money, 2),
            Col("profit", "Gross profit", ReportColumnKinds.Money, 2), Col("margin", "Gross margin", ReportColumnKinds.Percent, 1),
        };
        var table = new ReportPrintTable("By branch", columns, branches.Select(b => new ReportPrintRow(new Dictionary<string, object?>
        {
            ["branch"] = b.BranchCode is null ? b.BranchName : $"{b.BranchCode} - {b.BranchName}", ["invoices"] = b.InvoiceCount,
            ["revenue"] = b.SalesRevenue, ["cogs"] = b.CostOfGoodsSold, ["profit"] = b.GrossProfit, ["margin"] = b.GrossMarginPercent,
        }, null, null)).ToList(), [], null);
        return f.ToDto(summary, [table], [note]);
    }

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

    public static ReportPrintDto CustomerOutstanding(OutstandingReportDto o, ReportPrintFrame f) => Outstanding(o, f, "Customer");

    public static ReportPrintDto SupplierOutstanding(OutstandingReportDto o, ReportPrintFrame f) => Outstanding(o, f, "Supplier");

    private static ReportPrintDto Outstanding(OutstandingReportDto o, ReportPrintFrame f, string partyLabel)
    {
        if (!o.IncludesTotal && o.Branches is { } branches)
            return PerBranchTotals(OutstandingRows(o, f, partyLabel, branchColumn: true), branches, b => OutstandingRows(b, f, partyLabel, branchColumn: false), f);
        return OutstandingRows(o, f, partyLabel, branchColumn: false);
    }

    private static ReportPrintDto OutstandingRows(OutstandingReportDto o, ReportPrintFrame f, string partyLabel, bool branchColumn)
    {
        var columns = new[]
        {
            Col("party", partyLabel, ReportColumnKinds.Text, 5), Col("documents", "Documents", ReportColumnKinds.Int, 1), Col("total", "Total", ReportColumnKinds.Money, 2),
            Col("returned", "Returned", ReportColumnKinds.Money, 2), Col("net", "Net", ReportColumnKinds.Money, 2), Col("paid", "Paid", ReportColumnKinds.Money, 2),
            Col("outstanding", "Outstanding", ReportColumnKinds.Money, 2), Col("credit", "Credit", ReportColumnKinds.Money, 2),
        };
        var table = new ReportPrintTable(null, WithBranchColumn(columns, branchColumn), o.Items.Select(r => new ReportPrintRow(WithBranchCell(new Dictionary<string, object?>
        {
            ["party"] = r.PartyName, ["documents"] = r.DocumentCount, ["total"] = r.Total, ["returned"] = r.Returned, ["net"] = r.Net, ["paid"] = r.Paid,
            ["outstanding"] = r.Outstanding, ["credit"] = r.CreditBalance,
        }, branchColumn, r.BranchCode ?? r.BranchName), null, null)).ToList(), [], new Dictionary<string, decimal>
        {
            ["net"] = o.TotalNet, ["paid"] = o.TotalPaid, ["outstanding"] = o.TotalOutstanding, ["credit"] = o.TotalCredit,
        });
        return f.ToDto([Count(partyLabel + "s", o.Total), Money("Net", o.TotalNet, f.Currency), Money("Paid", o.TotalPaid, f.Currency), Money("Outstanding", o.TotalOutstanding, f.Currency), Money("Credit", o.TotalCredit, f.Currency)], [table], []);
    }

    // ------------------------------------------------------------------ purchases (P4b)

    public static ReportPrintDto Purchases(PagedResult<PurchaseReportRowDto> all, ReportPrintFrame f, bool perBranch = false) => perBranch
        ? RowsPerBranch(PurchaseRows(all.Items, f), all.Items.GroupBy(r => r.BranchCode ?? r.BranchName ?? "Branch"), g => PurchaseRows(g, f), f)
        : PurchaseRows(all.Items, f);

    private static ReportPrintDto PurchaseRows(IReadOnlyList<PurchaseReportRowDto> rows, ReportPrintFrame f)
    {
        var columns = new[]
        {
            Col("purchaseNo", "Purchase", ReportColumnKinds.Text, 2), Col("date", "Date", ReportColumnKinds.Date, 2), Col("supplier", "Supplier", ReportColumnKinds.Text, 4),
            Col("branch", "Branch", ReportColumnKinds.Text, 2), Col("status", "Status", ReportColumnKinds.Text, 2),
            Col("taxable", "Taxable", ReportColumnKinds.Money, 2), Col("tax", "Tax", ReportColumnKinds.Money, 2), Col("otherCharges", "Other charges", ReportColumnKinds.Money, 2),
            Col("grandTotal", "Total", ReportColumnKinds.Money, 2), Col("paid", "Paid", ReportColumnKinds.Money, 2), Col("due", "Due", ReportColumnKinds.Money, 2),
        };
        var table = new ReportPrintTable(null, columns, rows.Select(r => new ReportPrintRow(new Dictionary<string, object?>
        {
            ["purchaseNo"] = r.PurchaseNo, ["date"] = Day(r.PurchaseDate), ["supplier"] = r.SupplierName, ["branch"] = r.BranchName, ["status"] = r.Status.ToString(),
            ["taxable"] = r.TaxableTotal, ["tax"] = r.TaxTotal, ["otherCharges"] = r.OtherChargesTotal, ["grandTotal"] = r.GrandTotal, ["paid"] = r.PaidAmount, ["due"] = r.DueAmount,
        }, null, null)).ToList(), [], new Dictionary<string, decimal>
        {
            ["taxable"] = rows.Sum(r => r.TaxableTotal), ["tax"] = rows.Sum(r => r.TaxTotal), ["otherCharges"] = rows.Sum(r => r.OtherChargesTotal),
            ["grandTotal"] = rows.Sum(r => r.GrandTotal), ["paid"] = rows.Sum(r => r.PaidAmount), ["due"] = rows.Sum(r => r.DueAmount),
        });
        var notes = new List<string>();
        var cancelled = rows.Count(r => r.Status == PurchaseStatus.Cancelled);
        if (cancelled > 0) notes.Add($"Totals include {cancelled} cancelled purchase(s), as on the screen.");
        if (rows.Any(r => !string.Equals(r.CurrencyCode, f.Currency.Code, StringComparison.OrdinalIgnoreCase))) notes.Add($"All amounts are in {f.Currency.Code}; foreign-currency purchases are converted at the rate recorded on each purchase.");
        return f.ToDto([Count("Purchases", rows.Count), Money("Total", table.Totals!["grandTotal"], f.Currency), Money("Paid", table.Totals["paid"], f.Currency), Money("Due", table.Totals["due"], f.Currency)], [table], notes);
    }

    // ------------------------------------------------------------------ stock movement (P4b)

    private static string QtyText(decimal v, int dp) => v.ToString("F" + Math.Clamp(dp, 0, 6), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Quantities are signed base-unit amounts with the product's own decimals; nothing is totalled (BR12). Times are IST (PD-D44).</summary>
    public static ReportPrintDto StockMovement(PagedResult<StockMovementReportRowDto> all, ReportPrintFrame f)
    {
        var rows = all.Items;
        var columns = new[]
        {
            Col("occurredAt", "Date / time (IST)", ReportColumnKinds.DateTime, 2), Col("product", "Product", ReportColumnKinds.Text, 4), Col("sku", "SKU", ReportColumnKinds.Text, 2),
            Col("branch", "Branch", ReportColumnKinds.Text, 2),
            Col("location", "Location", ReportColumnKinds.Text, 2), Col("type", "Type", ReportColumnKinds.Text, 2), Col("reason", "Reason", ReportColumnKinds.Text, 2),
            Col("reference", "Reference", ReportColumnKinds.Text, 2), Col("user", "User", ReportColumnKinds.Text, 2),
            Col("quantity", "Quantity", ReportColumnKinds.Qty, 2), Col("unit", "Unit", ReportColumnKinds.Text, 1), Col("entered", "Entered as", ReportColumnKinds.Text, 2, align: ReportColumnKinds.Right),
        };
        var table = new ReportPrintTable(null, columns, rows.Select(r => new ReportPrintRow(new Dictionary<string, object?>
        {
            ["occurredAt"] = PrintBuilderCommon.LocalDateTime(r.OccurredAt, f.TimeZone).ToString("yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            ["product"] = r.ProductName, ["sku"] = r.Sku, ["branch"] = r.BranchCode ?? (r.StockLocationId is null ? null : "Company"), ["location"] = r.StockLocationName, ["type"] = r.Type.ToString(), ["reason"] = r.ReasonCode?.ToString(),
            ["reference"] = r.ReferenceNo, ["user"] = r.UserName, ["quantity"] = r.QuantityBaseUnits, ["unit"] = r.BaseUnitLabel,
            ["entered"] = r.EnteredQuantity is { } q ? $"{(r.EnteredDecimalPlaces is { } edp ? QtyText(q, edp) : q.ToString("G29", System.Globalization.CultureInfo.InvariantCulture))} {r.EnteredUnitCode}".TrimEnd() : null,
        }, null, new Dictionary<string, int> { ["quantity"] = r.BaseDecimalPlaces })).ToList(), [], null);
        return f.ToDto([Count("Movements", rows.Count)], [table], ["Quantities are signed, in each product's base unit, and are not totalled."]);
    }

    // ------------------------------------------------------------------ HSN summary (P4b)

    /// <summary>Quantity is per HSN x unit (UQC) x rate row, in that unit's decimals, and is never totalled across rows; only value columns are.</summary>
    public static ReportPrintDto HsnSummary(HsnSummaryDto h, ReportPrintFrame f)
    {
        var showLegacy = h.Rows.Any(r => r.LegacyTax != 0m);
        var columns = new List<ReportPrintColumn>
        {
            Col("hsn", "HSN", ReportColumnKinds.Text, 2), Col("uqc", "UQC", ReportColumnKinds.Text, 1), Col("rate", "Rate", ReportColumnKinds.Percent, 1), Col("quantity", "Quantity", ReportColumnKinds.Qty, 2),
            Col("taxable", "Taxable", ReportColumnKinds.Money, 2), Col("cgst", "CGST", ReportColumnKinds.Money, 2), Col("sgstUtgst", "SGST/UTGST", ReportColumnKinds.Money, 2),
            Col("igst", "IGST", ReportColumnKinds.Money, 2), Col("cess", "Cess", ReportColumnKinds.Money, 2),
        };
        if (showLegacy) columns.Add(Col("legacyTax", "Tax (history)", ReportColumnKinds.Money, 2));
        columns.Add(Col("totalValue", "Total value", ReportColumnKinds.Money, 2));

        var rows = h.Rows.Select(r => new ReportPrintRow(new Dictionary<string, object?>
        {
            ["hsn"] = r.HsnCode ?? "Not recorded", ["uqc"] = r.Uqc, ["rate"] = r.RatePercent, ["quantity"] = r.BaseQty, ["taxable"] = r.TaxableValue, ["cgst"] = r.Cgst, ["sgstUtgst"] = r.SgstUtgst,
            ["igst"] = r.Igst, ["cess"] = r.Cess, ["legacyTax"] = r.LegacyTax, ["totalValue"] = r.TotalValue,
        }, null, new Dictionary<string, int> { ["quantity"] = r.DecimalPlaces })).ToList();
        var totals = new Dictionary<string, decimal>
        {
            ["taxable"] = h.Rows.Sum(r => r.TaxableValue), ["cgst"] = h.Rows.Sum(r => r.Cgst), ["sgstUtgst"] = h.Rows.Sum(r => r.SgstUtgst), ["igst"] = h.Rows.Sum(r => r.Igst), ["cess"] = h.Rows.Sum(r => r.Cess),
        };
        if (showLegacy) totals["legacyTax"] = h.Rows.Sum(r => r.LegacyTax);
        totals["totalValue"] = h.Rows.Sum(r => r.TotalValue);
        var notes = new List<string> { "Quantity is per HSN, unit and rate row (net of returns) and is not totalled." };
        notes.AddRange(h.Limitations.Select(l => l.Message));
        return f.ToDto([Money("Taxable value", h.Totals.TaxableValue, f.Currency), Money("Total tax", h.Totals.TotalTax, f.Currency), Money("Total value", h.Totals.TotalValue, f.Currency)],
            [new ReportPrintTable(null, columns, rows, [], totals)], notes);
    }

    // ------------------------------------------------------------------ VAT summary (P4b)

    private static string VatSectionLabel(VatReportSection s) => s switch
    {
        VatReportSection.Output => "Output VAT (sales)",
        VatReportSection.OutputReturn => "Output VAT returns (sales returns)",
        VatReportSection.Input => "Input VAT (purchases)",
        _ => "Input VAT returns (purchase returns)",
    };

    private static string VatCategoryLabel(VatCategory c) => c switch
    {
        VatCategory.StandardRated => "Standard rated",
        VatCategory.ZeroRated => "Zero rated",
        VatCategory.Exempt => "Exempt",
        VatCategory.OutOfScope => "Out of scope",
        _ => "History",
    };

    public static ReportPrintDto VatSummary(VatSummaryDto v, ReportPrintFrame f)
    {
        var columns = new[]
        {
            Col("category", "Category", ReportColumnKinds.Text, 3), Col("region", "Region", ReportColumnKinds.Text, 3), Col("rate", "Rate", ReportColumnKinds.Percent, 1),
            Col("taxable", "Taxable", ReportColumnKinds.Money, 2), Col("vat", "VAT", ReportColumnKinds.Money, 2), Col("documents", "Documents", ReportColumnKinds.Int, 1),
        };
        var rows = v.Rows.Select(r => new ReportPrintRow(new Dictionary<string, object?>
        {
            ["category"] = VatCategoryLabel(r.Category), ["region"] = r.RegionName, ["rate"] = r.RatePercent, ["taxable"] = r.TaxableValue, ["vat"] = r.VatAmount, ["documents"] = r.DocumentCount,
        }, r.Section.ToString(), null)).ToList();
        var groups = v.Rows.Select(r => r.Section).Distinct().Select(s =>
        {
            var section = v.Sections.Single(t => t.Section == s);
            return new ReportPrintGroup(s.ToString(), VatSectionLabel(s), new Dictionary<string, decimal> { ["taxable"] = section.TaxableValue, ["vat"] = section.VatAmount });
        }).ToList();
        return f.ToDto(
            [Money("Net output VAT (sales less returns)", v.OutputVat.VatAmount, f.Currency), Money("Net input VAT (purchases less returns)", v.InputVat.VatAmount, f.Currency)],
            [new ReportPrintTable(null, columns, rows, groups, null)], v.Limitations.Select(l => l.Message).ToList());
    }

    // ------------------------------------------------------------------ payment ledgers (P4b)

    /// <summary>Per-row amounts are in the document's currency, so the table has no totals; the summary is in the base currency over the whole filter.</summary>
    public static ReportPrintDto Payments(PaymentReportDto p, ReportPrintFrame f, bool purchases)
    {
        if (!p.IncludesTotal && p.Branches is { } branches)
            return PerBranchTotals(PaymentRows(p, f, purchases, branchColumn: true), branches, b => PaymentRows(b, f, purchases, branchColumn: false), f);
        return PaymentRows(p, f, purchases, branchColumn: false);
    }

    private static ReportPrintDto PaymentRows(PaymentReportDto p, ReportPrintFrame f, bool purchases, bool branchColumn)
    {
        var columns = new[]
        {
            Col("date", "Date", ReportColumnKinds.Date, 2), Col("kind", "Type", ReportColumnKinds.Text, 2), Col("party", purchases ? "Supplier" : "Customer", ReportColumnKinds.Text, 4),
            Col("document", purchases ? "Purchase" : "Invoice", ReportColumnKinds.Text, 2), Col("method", "Method", ReportColumnKinds.Text, 2), Col("account", "Account", ReportColumnKinds.Text, 3),
            Col("reference", "Reference", ReportColumnKinds.Text, 3), Col("reason", "Reason", ReportColumnKinds.Text, 3), Col("currency", "Currency", ReportColumnKinds.Text, 1),
            Col("amount", "Amount", ReportColumnKinds.Money, 2), Col("baseAmount", "In " + f.Currency.Code, ReportColumnKinds.Money, 2), Col("status", "Document status", ReportColumnKinds.Text, 2),
        };
        string? Reference(PaymentReportRowDto r) => r.CardLast4 is { } last4
            ? string.Join(" / ", new[] { r.Reference, $"{r.CardNetwork?.ToString() ?? "Card"} ****{last4}" }.Where(x => !string.IsNullOrWhiteSpace(x)))
            : r.Reference;
        var table = new ReportPrintTable(null, WithBranchColumn(columns, branchColumn), p.Items.Select(r => new ReportPrintRow(WithBranchCell(new Dictionary<string, object?>
        {
            ["date"] = Day(r.PaymentDate), ["kind"] = r.Kind.ToString(), ["party"] = r.Party, ["document"] = r.DocumentNo, ["method"] = r.PaymentMethod.ToString(), ["account"] = r.AccountName,
            ["reference"] = Reference(r), ["reason"] = r.Reason, ["currency"] = r.CurrencyCode, ["amount"] = r.Amount, ["baseAmount"] = r.BaseAmount, ["status"] = r.DocumentPaymentStatus.ToString(),
        }, branchColumn, r.BranchCode), null, null)).ToList(), [], null);
        var notes = new List<string>();
        if (p.Items.Any(r => !string.Equals(r.CurrencyCode, f.Currency.Code, StringComparison.OrdinalIgnoreCase))) notes.Add($"Amounts are in each document's currency and are not totalled; the totals above are in {f.Currency.Code}.");
        return f.ToDto([Count("Entries", p.Total), Money("Payments", p.Payments, f.Currency), Money("Refunds", p.Refunds, f.Currency), Money("Reversals", p.Reversals, f.Currency), Money("Net", p.Net, f.Currency)], [table], notes);
    }

    // ------------------------------------------------------------------ expenses (P4b)

    public static ReportPrintDto Expenses(ExpenseReportDto e, ReportPrintFrame f)
    {
        if (!e.IncludesTotal && e.Branches is { } branches)
            return PerBranchTotals(ExpenseRows(e, f, branchColumn: true), branches, b => ExpenseRows(b, f, branchColumn: false), f);
        return ExpenseRows(e, f, branchColumn: false);
    }

    private static ReportPrintDto ExpenseRows(ExpenseReportDto e, ReportPrintFrame f, bool branchColumn)
    {
        var columns = new[]
        {
            Col("expenseNo", "Expense", ReportColumnKinds.Text, 2), Col("date", "Date", ReportColumnKinds.Date, 2), Col("category", "Category", ReportColumnKinds.Text, 3),
            Col("reference", "Reference", ReportColumnKinds.Text, 3), Col("method", "Method", ReportColumnKinds.Text, 2), Col("account", "Account", ReportColumnKinds.Text, 3),
            Col("status", "Status", ReportColumnKinds.Text, 2), Col("currency", "Currency", ReportColumnKinds.Text, 1), Col("amount", "Amount", ReportColumnKinds.Money, 2),
            Col("baseAmount", "In " + f.Currency.Code, ReportColumnKinds.Money, 2),
        };
        var table = new ReportPrintTable(null, WithBranchColumn(columns, branchColumn), e.Items.Select(r => new ReportPrintRow(WithBranchCell(new Dictionary<string, object?>
        {
            ["expenseNo"] = r.ExpenseNo, ["date"] = Day(r.ExpenseDate), ["category"] = r.Category, ["reference"] = r.Reference, ["method"] = r.PaymentMethod.ToString(), ["account"] = r.AccountName,
            ["status"] = r.Status.ToString(), ["currency"] = r.CurrencyCode, ["amount"] = r.Amount, ["baseAmount"] = r.BaseAmount,
        }, branchColumn, r.BranchCode), null, null)).ToList(), [], new Dictionary<string, decimal> { ["baseAmount"] = e.TotalBase }); // active expenses only, as on the screen
        var summary = new List<ReportPrintSummary> { Count("Expenses", e.Total), Money("Total (active)", e.TotalBase, f.Currency) };
        summary.AddRange(e.ByCategory.Select(c => Money($"{c.Category} ({c.Count})", c.BaseTotal, f.Currency)));
        var notes = new List<string>();
        if (e.Items.Any(r => r.Status == ExpenseStatus.Cancelled)) notes.Add("Cancelled expenses are listed but not included in the total.");
        if (e.Items.Any(r => !string.Equals(r.CurrencyCode, f.Currency.Code, StringComparison.OrdinalIgnoreCase))) notes.Add($"The total is in {f.Currency.Code}; per-row amounts are in each expense's currency.");
        return f.ToDto(summary, [table], notes);
    }

    // ------------------------------------------------------------------ cash flow (P4b)

    public static ReportPrintDto CashFlow(CashFlowReportDto c, ReportPrintFrame f)
    {
        if (!c.IncludesTotal && c.Branches is { } branches) return PerBranch(branches, f, x => CashFlow(x, f));
        var columns = new[]
        {
            Col("period", "Month", ReportColumnKinds.Text, 2), Col("moneyIn", "Money in", ReportColumnKinds.Money, 2), Col("moneyOut", "Money out", ReportColumnKinds.Money, 2), Col("net", "Net", ReportColumnKinds.Money, 2),
            Col("received", "Received", ReportColumnKinds.Money, 2), Col("paid", "Paid to suppliers", ReportColumnKinds.Money, 2), Col("expenses", "Expenses", ReportColumnKinds.Money, 2),
            Col("refunds", "Refunds (net)", ReportColumnKinds.Money, 2),
        };
        var table = new ReportPrintTable("By month", columns, c.Months.Select(m => new ReportPrintRow(new Dictionary<string, object?>
        {
            ["period"] = m.Period, ["moneyIn"] = m.MoneyIn, ["moneyOut"] = m.MoneyOut, ["net"] = m.Net, ["received"] = m.Received, ["paid"] = m.PaidToSuppliers, ["expenses"] = m.Expenses, ["refunds"] = m.Refunds,
        }, null, null)).ToList(), [], null);
        var summary = new List<ReportPrintSummary>
        {
            Money("Received from customers", c.ReceivedFromCustomers, f.Currency), Money("Paid to suppliers", c.PaidToSuppliers, f.Currency), Money("Expenses", c.Expenses, f.Currency),
            Money("Customer refunds", c.CustomerRefunds, f.Currency), Money("Supplier refunds", c.SupplierRefunds, f.Currency),
            Money("Reversals in", c.ReversalsIn, f.Currency), Money("Reversals out", c.ReversalsOut, f.Currency),
            Money("Money in", c.MoneyIn, f.Currency), Money("Money out", c.MoneyOut, f.Currency), Money("Net", c.Net, f.Currency),
            Money("Transfers in", c.TransfersIn, f.Currency), Money("Transfers out", c.TransfersOut, f.Currency),
        };
        summary.AddRange(c.FundingBySource.Select(s => Money($"Funding: {s.Source}", s.Amount, f.Currency)));
        summary.Add(Money("Funding total", c.FundingTotal, f.Currency));
        return f.ToDto(summary, [table],
        [
            "Transfers between the business's own accounts and funding are shown for completeness and are not part of Net.",
            "Monthly rows leave out transfers, funding and reversals of manual entries, so they need not add up to the totals above.",
        ]);
    }

    // ------------------------------------------------------------------ cash & bank (P4b)

    /// <summary>Figures the screen hides (company-level accounts for a reader without company-level access, FI-D12) print as an em dash and stay out of the totals.</summary>
    public const string Hidden = "\u2014";

    public static ReportPrintDto CashBank(CashBankReportDto b, ReportPrintFrame f)
    {
        if (!b.IncludesTotal && b.Branches is { } branches) return PerBranch(branches, f, x => CashBank(x, f));
        var columns = new[]
        {
            Col("account", "Account", ReportColumnKinds.Text, 4), Col("kind", "Type", ReportColumnKinds.Text, 1), Col("opening", "Opening", ReportColumnKinds.Money, 2), Col("moneyIn", "Money in", ReportColumnKinds.Money, 2),
            Col("moneyOut", "Money out", ReportColumnKinds.Money, 2), Col("transfersIn", "Transfers in", ReportColumnKinds.Money, 2), Col("transfersOut", "Transfers out", ReportColumnKinds.Money, 2),
            Col("closing", "Closing", ReportColumnKinds.Money, 2), Col("unreconciled", "Unreconciled", ReportColumnKinds.Int, 1),
        };
        static object? Figure(decimal? v) => v is { } d ? d : Hidden;
        var table = new ReportPrintTable(null, columns, b.Items.Select(r => new ReportPrintRow(new Dictionary<string, object?>
        {
            ["account"] = r.IsActive ? r.AccountName : $"{r.AccountName} (inactive)", ["kind"] = r.Kind.ToString(), ["opening"] = Figure(r.Opening), ["moneyIn"] = Figure(r.MoneyIn), ["moneyOut"] = Figure(r.MoneyOut),
            ["transfersIn"] = Figure(r.TransfersIn), ["transfersOut"] = Figure(r.TransfersOut), ["closing"] = Figure(r.Closing),
            ["unreconciled"] = r.Closing is null ? Hidden : r.UnreconciledCount, // a hidden account's count is not a real figure (the screen shows 0)
        }, null, null)).ToList(), [], new Dictionary<string, decimal>
        {
            ["opening"] = b.Opening, ["moneyIn"] = b.MoneyIn, ["moneyOut"] = b.MoneyOut, ["transfersIn"] = b.TransfersIn, ["transfersOut"] = b.TransfersOut, ["closing"] = b.Closing,
        });
        var notes = new List<string> { "Closing = opening + money in - money out + transfers in - transfers out." };
        if (b.Items.Any(r => r.Closing is null)) notes.Add($"Accounts shown as {Hidden} are company-level accounts whose figures you do not have access to; they are left out of the totals.");
        return f.ToDto([Money("Opening", b.Opening, f.Currency), Money("Money in", b.MoneyIn, f.Currency), Money("Money out", b.MoneyOut, f.Currency), Money("Closing", b.Closing, f.Currency)], [table], notes);
    }

    // ------------------------------------------------------------------ payment methods (P4b)

    public static ReportPrintDto PaymentMethods(PaymentMethodSummaryDto m, ReportPrintFrame f)
    {
        if (!m.IncludesTotal && m.Branches is { } branches) return PerBranch(branches, f, x => PaymentMethods(x, f));
        var columns = new[]
        {
            Col("method", "Payment method", ReportColumnKinds.Text, 4), Col("transactions", "Transactions", ReportColumnKinds.Int, 2), Col("received", "Received", ReportColumnKinds.Money, 2),
            Col("paid", "Paid", ReportColumnKinds.Money, 2), Col("net", "Net", ReportColumnKinds.Money, 2),
        };
        var table = new ReportPrintTable(null, columns, m.Items.Select(r => new ReportPrintRow(new Dictionary<string, object?>
        {
            ["method"] = r.PaymentMethod.ToString(), ["transactions"] = r.Transactions, ["received"] = r.Received, ["paid"] = r.Paid, ["net"] = r.Net,
        }, null, null)).ToList(), [], new Dictionary<string, decimal> { ["received"] = m.TotalReceived, ["paid"] = m.TotalPaid, ["net"] = m.TotalNet });
        return f.ToDto([Money("Received", m.TotalReceived, f.Currency), Money("Paid", m.TotalPaid, f.Currency), Money("Net", m.TotalNet, f.Currency)], [table],
            ["Payments, refunds and expenses only; opening balances, transfers, funding and reversals of manual entries are not counted."]);
    }

    // ------------------------------------------------------------------ R1b: per-branch figures for a member limited to some branches

    internal const string PerBranchNote = "Figures are shown per branch; there is no combined total for your branches.";

    private static string BranchLabel<T>(BranchSection<T> b) => b.BranchCode ?? b.BranchName ?? "Branch";

    /// <summary>A summary report printed once per branch: each branch's headline figures and tables, labelled with the branch.</summary>
    private static ReportPrintDto PerBranch<T>(IReadOnlyList<BranchSection<T>> branches, ReportPrintFrame f, Func<T, ReportPrintDto> map)
    {
        var parts = branches.Select(b => (Label: BranchLabel(b), Dto: map(b.Report))).ToList();
        return f.ToDto(
            parts.SelectMany(p => p.Dto.Summary.Select(x => x with { Label = $"{p.Label}: {x.Label}" })).ToList(),
            parts.SelectMany(p => p.Dto.Tables.Select(t => t with { Title = t.Title is null ? p.Label : $"{p.Label}: {t.Title}" })).ToList(),
            parts.SelectMany(p => p.Dto.Notes).Distinct().Append(PerBranchNote).ToList());
    }

    /// <summary>A list report: every row (each belongs to one branch, Branch column), no table total, and the headline figures of each branch.</summary>
    private static ReportPrintDto PerBranchTotals<T>(ReportPrintDto rows, IReadOnlyList<BranchSection<T>> branches, Func<T, ReportPrintDto> map, ReportPrintFrame f) =>
        f.ToDto(
            branches.SelectMany(b => map(b.Report).Summary.Select(x => x with { Label = $"{BranchLabel(b)}: {x.Label}" })).ToList(),
            rows.Tables.Select(t => t with { Totals = null }).ToList(),
            rows.Notes.Append(PerBranchNote).ToList());

    private static ReportPrintColumn[] WithBranchColumn(ReportPrintColumn[] columns, bool branchColumn) =>
        branchColumn ? [Col("branch", "Branch", ReportColumnKinds.Text, 2), .. columns] : columns;

    private static Dictionary<string, object?> WithBranchCell(Dictionary<string, object?> cells, bool branchColumn, string? branch)
    {
        if (branchColumn) cells["branch"] = branch;
        return cells;
    }

    /// <summary>R1b: rows of several branches with each branch's own headline figures, and no table total across them.</summary>
    private static ReportPrintDto RowsPerBranch<TRow>(ReportPrintDto rows, IEnumerable<IGrouping<string, TRow>> byBranch, Func<IReadOnlyList<TRow>, ReportPrintDto> map, ReportPrintFrame f) =>
        f.ToDto(
            byBranch.OrderBy(g => g.Key, StringComparer.Ordinal).SelectMany(g => map(g.ToList()).Summary.Select(x => x with { Label = $"{g.Key}: {x.Label}" })).ToList(),
            rows.Tables.Select(t => t with { Totals = null }).ToList(),
            rows.Notes.Append(PerBranchNote).ToList());
}
