using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services.Printing;
using Sellora.Infrastructure.Services.Printing.Builders;

namespace Sellora.Api.Reports;

/// <summary>PD-D51: the report has more rows than <c>Printing:ReportMaxRows</c>; the print is refused, never truncated.</summary>
internal sealed class ReportTooLargeException(int rowCount, int maxRows) : Exception($"The report has {rowCount} rows; the print limit is {maxRows}.")
{
    public int RowCount { get; } = rowCount;
    public int MaxRows { get; } = maxRows;
}

/// <summary>
/// Builds the <see cref="ReportPrintDto"/> of the P4a reports (PD-D48..D53): authorisation has already happened in the controller (same checks as the screen action); this counts, applies the row cap,
/// loads every row of the filter through the shared <c>*ReportQueries</c>, resolves the filters to names, builds the header and maps. Writes nothing (no <c>PrintLogs</c> row, PD-D53).
/// </summary>
internal sealed class ReportPrintRunner(SelloraDbContext db, IPrintSettingsResolver resolver, IOptions<PrintingOptions> options, TimeProvider clock)
{
    public const string AllBranches = "All branches";

    public int MaxRows => options.Value.ReportMaxRows > 0 ? options.Value.ReportMaxRows : PrintingOptions.DefaultReportMaxRows;

    public void EnsureWithinCap(int rowCount)
    {
        if (rowCount > MaxRows) throw new ReportTooLargeException(rowCount, MaxRows);
    }

    public async Task<ReportPrintDto> SalesAsync(SalesReportFilter f, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var queries = new TradeReportQueries(db);
        EnsureWithinCap(await queries.CountSalesAsync(f, ct));
        var all = await queries.SalesAsync(f, ReportPaging.EveryRow, ct);
        var filters = new FilterList().Add("Search", f.Search).Add("Payment method", f.PaymentMethod?.ToString()).Add("Branch", await BranchNameAsync(f.BranchId, ct));
        var frame = await FrameAsync("sales", "Sales Report", orientation, f.BranchId, filters, ReportPrintMappers.Period(f.DateFrom, f.DateTo), userId, ct);
        return ReportPrintMappers.Sales(all, frame, perBranch: BranchSplit.Branches(db) is not null);
    }

    public async Task<ReportPrintDto> CurrentStockAsync(StockVisibility visibility, StockReportFilter f, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var queries = new StockReportQueries(db);
        EnsureWithinCap(await queries.CountAsync(visibility, f, ct));
        var all = await queries.CurrentStockAsync(visibility, f, ReportPaging.EveryRow, ct);
        var filters = new FilterList().Add("Search", f.Search).Add("Category", f.Category)
            .Add("Category", f.CategoryId is { } c ? await db.ProductCategories.Where(x => x.Id == c).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? Unknown : null)
            .Add("Subcategory", f.SubcategoryId is { } s ? await db.ProductSubcategories.Where(x => x.Id == s).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? Unknown : null)
            .Add("Status", f.Status?.ToString()).Add("Stock location", f.StockLocationId is { } l ? visibility.Name(l) : null);
        var frame = await FrameAsync("current-stock", "Current Stock Report", orientation, null, filters, new ReportPrintPeriod(null, null), userId, ct);
        return ReportPrintMappers.CurrentStock(all, frame);
    }

    public async Task<ReportPrintDto> ProfitAsync(ProfitReportFilter f, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var profit = await new TradeReportQueries(db).ProfitAsync(f, ct);
        var filters = new FilterList().Add("Branch", await BranchNameAsync(f.BranchId, ct));
        var frame = await FrameAsync("profit", "Profit Summary", orientation, f.BranchId, filters, ReportPrintMappers.Period(f.DateFrom, f.DateTo), userId, ct);
        return ReportPrintMappers.Profit(profit, frame);
    }

    public async Task<ReportPrintDto> GstSummaryAsync(DateOnly from, DateOnly to, Guid? branchId, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var gst = await TaxReportQueries.GstSummaryAsync(db, from, to, branchId, ct);
        EnsureWithinCap(gst.Rows.Count);
        var filters = new FilterList().Add("Branch", await BranchNameAsync(branchId, ct));
        var frame = await FrameAsync("gst-summary", "GST Summary", orientation, branchId, filters, ReportPrintMappers.Period(from, to), userId, ct);
        return ReportPrintMappers.GstSummary(gst, frame);
    }

    public async Task<ReportPrintDto> CustomerOutstandingAsync(OutstandingReportFilter f, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var report = await new AccountsReportQueries(db).CustomerOutstandingAsync(f, ReportPaging.EveryRow, ct);
        EnsureWithinCap(report.Total);
        var filters = new FilterList().Add("Search", f.Search).Add("Only outstanding", f.OnlyOutstanding ? "Yes" : null);
        var frame = await FrameAsync("customer-outstanding", "Customer Outstanding", orientation, null, filters, ReportPrintMappers.Period(f.DateFrom, f.DateTo), userId, ct);
        return ReportPrintMappers.CustomerOutstanding(report, frame);
    }

    // ------------------------------------------------------------------ P4b reports

    public async Task<ReportPrintDto> PurchasesAsync(PurchaseReportFilter f, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var queries = new TradeReportQueries(db);
        EnsureWithinCap(await queries.CountPurchasesAsync(f, ct));
        var all = await queries.PurchasesAsync(f, ReportPaging.EveryRow, ct);
        var filters = new FilterList().Add("Search", f.Search)
            .Add("Supplier", f.SupplierId is { } sid ? await db.Suppliers.AsNoTracking().Where(x => x.Id == sid).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? Unknown : null)
            .Add("Branch", await BranchNameAsync(f.BranchId, ct));
        var frame = await FrameAsync("purchases", "Purchase Report", orientation, f.BranchId, filters, ReportPrintMappers.Period(f.DateFrom, f.DateTo), userId, ct);
        return ReportPrintMappers.Purchases(all, frame, perBranch: BranchSplit.Branches(db) is not null);
    }

    public async Task<ReportPrintDto> StockMovementAsync(StockVisibility visibility, StockMovementReportFilter f, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var queries = new StockReportQueries(db);
        EnsureWithinCap(await queries.CountMovementsAsync(visibility, f, ct));
        var all = await queries.StockMovementAsync(visibility, f, ReportPaging.EveryRow, ct);
        var filters = new FilterList().Add("Search", f.Search).Add("Type", f.Type?.ToString()).Add("Stock location", f.StockLocationId is { } l ? visibility.Name(l) : null);
        var frame = await FrameAsync("stock-movement", "Stock Movement Report", orientation, null, filters, ReportPrintMappers.Period(f.DateFrom, f.DateTo), userId, ct);
        return ReportPrintMappers.StockMovement(all, frame);
    }

    public async Task<ReportPrintDto> HsnSummaryAsync(DateOnly from, DateOnly to, HsnDirection direction, Guid? branchId, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        // The rows are grouped (HSN x unit x rate) inside SQL, so the cap can only be checked on the grouped result: it is small whatever the document volume.
        var hsn = await TaxReportQueries.HsnSummaryAsync(db, from, to, direction, branchId, ct);
        EnsureWithinCap(hsn.Rows.Count);
        var filters = new FilterList().Add("Direction", direction.ToString()).Add("Branch", await BranchNameAsync(branchId, ct));
        var frame = await FrameAsync("hsn-summary", "HSN Summary", orientation, branchId, filters, ReportPrintMappers.Period(from, to), userId, ct);
        return ReportPrintMappers.HsnSummary(hsn, frame);
    }

    public async Task<ReportPrintDto> VatSummaryAsync(DateOnly from, DateOnly to, Guid? branchId, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var vat = await TaxReportQueries.VatSummaryAsync(db, from, to, branchId, ct); // grouped in SQL, like the GST summary
        EnsureWithinCap(vat.Rows.Count);
        var filters = new FilterList().Add("Branch", await BranchNameAsync(branchId, ct));
        var frame = await FrameAsync("vat-summary", "VAT Summary", orientation, branchId, filters, ReportPrintMappers.Period(from, to), userId, ct);
        return ReportPrintMappers.VatSummary(vat, frame);
    }

    public async Task<ReportPrintDto> PurchasePaymentsAsync(PaymentReportFilter f, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var queries = new AccountsReportQueries(db);
        EnsureWithinCap(await queries.CountPurchasePaymentsAsync(f, ct));
        var report = await queries.PurchasePaymentsAsync(f, ReportPaging.EveryRow, ct);
        var filters = PaymentFilters(f).Add("Supplier", f.PartyId is { } id ? await db.Suppliers.AsNoTracking().Where(x => x.Id == id).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? Unknown : null);
        var frame = await FrameAsync("purchase-payments", "Purchase Payments", orientation, null, filters, ReportPrintMappers.Period(f.DateFrom, f.DateTo), userId, ct);
        return ReportPrintMappers.Payments(report, frame, purchases: true);
    }

    public async Task<ReportPrintDto> SalesPaymentsAsync(PaymentReportFilter f, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var queries = new AccountsReportQueries(db);
        EnsureWithinCap(await queries.CountSalesPaymentsAsync(f, ct));
        var report = await queries.SalesPaymentsAsync(f, ReportPaging.EveryRow, ct);
        var filters = PaymentFilters(f).Add("Customer", f.PartyId is { } id ? await db.Customers.AsNoTracking().Where(x => x.Id == id).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? Unknown : null);
        var frame = await FrameAsync("sales-payments", "Sales Payments", orientation, null, filters, ReportPrintMappers.Period(f.DateFrom, f.DateTo), userId, ct);
        return ReportPrintMappers.Payments(report, frame, purchases: false);
    }

    private static FilterList PaymentFilters(PaymentReportFilter f) =>
        new FilterList().Add("Search", f.Search).Add("Payment method", f.PaymentMethod?.ToString()).Add("Type", f.Kind?.ToString());

    public async Task<ReportPrintDto> SupplierOutstandingAsync(OutstandingReportFilter f, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var report = await new AccountsReportQueries(db).SupplierOutstandingAsync(f, ReportPaging.EveryRow, ct); // grouped per supplier in SQL; cap on the number of suppliers
        EnsureWithinCap(report.Total);
        var filters = new FilterList().Add("Search", f.Search).Add("Only outstanding", f.OnlyOutstanding ? "Yes" : null);
        var frame = await FrameAsync("supplier-outstanding", "Supplier Outstanding", orientation, null, filters, ReportPrintMappers.Period(f.DateFrom, f.DateTo), userId, ct);
        return ReportPrintMappers.SupplierOutstanding(report, frame);
    }

    public async Task<ReportPrintDto> ExpensesAsync(ExpenseReportFilter f, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var queries = new AccountsReportQueries(db);
        EnsureWithinCap(await queries.CountExpensesAsync(f, ct));
        var report = await queries.ExpensesAsync(f, ReportPaging.EveryRow, ct);
        var filters = new FilterList().Add("Search", f.Search)
            .Add("Category", f.CategoryId is { } c ? await db.ExpenseCategories.AsNoTracking().Where(x => x.Id == c).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? Unknown : null)
            .Add("Payment method", f.PaymentMethod?.ToString()).Add("Include cancelled", f.IncludeCancelled ? "Yes" : null);
        var frame = await FrameAsync("expenses", "Expense Report", orientation, null, filters, ReportPrintMappers.Period(f.DateFrom, f.DateTo), userId, ct);
        return ReportPrintMappers.Expenses(report, frame);
    }

    public async Task<ReportPrintDto> CashFlowAsync(DateOnly? from, DateOnly? to, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var report = await new AccountsReportQueries(db).CashFlowAsync(from, to, ct); // a handful of month rows
        EnsureWithinCap(report.Months.Count);
        var frame = await FrameAsync("cash-flow", "Cash Flow", orientation, null, new FilterList(), ReportPrintMappers.Period(from, to), userId, ct);
        return ReportPrintMappers.CashFlow(report, frame);
    }

    public async Task<ReportPrintDto> CashBankAsync(DateOnly? from, DateOnly? to, bool sharedVisible, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var report = await new AccountsReportQueries(db).CashBankAsync(from, to, sharedVisible, ct); // one row per account
        EnsureWithinCap(report.Items.Count);
        var frame = await FrameAsync("cash-bank", "Cash & Bank", orientation, null, new FilterList(), ReportPrintMappers.Period(from, to), userId, ct);
        return ReportPrintMappers.CashBank(report, frame);
    }

    public async Task<ReportPrintDto> PaymentMethodsAsync(DateOnly? from, DateOnly? to, PrintFormat orientation, Guid userId, CancellationToken ct)
    {
        var report = await new AccountsReportQueries(db).PaymentMethodsAsync(from, to, ct); // one row per payment method
        EnsureWithinCap(report.Items.Count);
        var frame = await FrameAsync("payment-methods", "Payment Methods", orientation, null, new FilterList(), ReportPrintMappers.Period(from, to), userId, ct);
        return ReportPrintMappers.PaymentMethods(report, frame);
    }

    // ------------------------------------------------------------------ frame

    /// <summary>PD-D52: header branch = the branch filter, else the active branch, else the company ("All branches") - and always the company under <c>?scope=company</c>.</summary>
    public Guid? HeaderBranch(Guid? branchFilter) => branchFilter ?? (db.BranchContext.IsCompanyScope ? null : db.BranchContext.ActiveBranchId);

    private async Task<ReportPrintFrame> FrameAsync(string key, string title, PrintFormat orientation, Guid? branchFilter, FilterList filters, ReportPrintPeriod period, Guid userId, CancellationToken ct)
    {
        var branchId = HeaderBranch(branchFilter);
        var ctx = await PrintBuilderCommon.LoadSellerContextAsync(db, branchId, [], ct);
        var settings = await resolver.ResolveAsync(branchId, ct); // logo and header lines only: no footer, terms, bank, UPI or signature on reports
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => (u.FirstName + " " + u.LastName).Trim()).FirstOrDefaultAsync(ct);
        var now = clock.GetUtcNow();
        var currency = ctx.BaseCurrency;
        return new ReportPrintFrame(
            key, title, orientation, new ReportPrintHeader(PrintBuilderCommon.BuildSeller(ctx, settings), ctx.Branch?.Name ?? AllBranches), filters.Items, period,
            string.IsNullOrWhiteSpace(user) ? "-" : user, now, PrintBuilderCommon.LocalDateTimeText(now, ctx.TimeZone), new ReportPrintCurrency(currency.Code, currency.Symbol, currency.DecimalPrecision))
        { TimeZone = ctx.TimeZone };
    }

    private async Task<string?> BranchNameAsync(Guid? id, CancellationToken ct) =>
        id is { } b ? await db.Branches.AsNoTracking().Where(x => x.Id == b).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? Unknown : null;

    /// <summary>A filter id that resolves to no visible name still filtered the rows, so the header must still show that a filter applied.</summary>
    private const string Unknown = "(unknown)";

    private sealed class FilterList
    {
        private readonly List<ReportPrintFilter> _items = [];
        public IReadOnlyList<ReportPrintFilter> Items => _items;
        public FilterList Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) _items.Add(new ReportPrintFilter(label, value.Trim()));
            return this;
        }
    }
}
