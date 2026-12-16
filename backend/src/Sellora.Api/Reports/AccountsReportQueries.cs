using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Api.Reports;

internal sealed record PaymentReportFilter(string? Search, PaymentMethod? PaymentMethod, PaymentEntryKind? Kind, Guid? PartyId, DateOnly? DateFrom, DateOnly? DateTo);
internal sealed record ExpenseReportFilter(string? Search, Guid? CategoryId, PaymentMethod? PaymentMethod, bool IncludeCancelled, DateOnly? DateFrom, DateOnly? DateTo);
internal sealed record OutstandingReportFilter(string? Search, bool OnlyOutstanding, DateOnly? DateFrom, DateOnly? DateTo);

/// <summary>Accounts report queries (PD-D49), shared by the screen endpoint and the report print endpoint.</summary>
internal sealed class AccountsReportQueries(SelloraDbContext db)
{
    // ------------------------------------------------------------------ R1b: per-branch figures (see BranchSplit)
    // A member limited to some branches, in the Company view, gets the rows as they are (each belongs to one branch) but every total per branch only:
    // the top-level totals are zero, IncludesTotal = false and Branches holds the same report for each branch (rows left out: they are already above).
    // Outstanding (owner decision B2) is one row per party x branch. Everyone else gets the report unchanged.

    private static readonly ReportPaging TotalsOnly = new(1, 1);

    public async Task<PaymentReportDto> PurchasePaymentsAsync(PaymentReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var full = await PurchasePaymentsCoreAsync(f, paging, ct);
        return BranchSplit.Branches(db) is { } branches
            ? SplitTotals(full, await BranchSplit.RunAsync(db, branches, async () => (await PurchasePaymentsCoreAsync(f, TotalsOnly, ct)) with { Items = [] }, ct))
            : full;
    }

    public async Task<PaymentReportDto> SalesPaymentsAsync(PaymentReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var full = await SalesPaymentsCoreAsync(f, paging, ct);
        return BranchSplit.Branches(db) is { } branches
            ? SplitTotals(full, await BranchSplit.RunAsync(db, branches, async () => (await SalesPaymentsCoreAsync(f, TotalsOnly, ct)) with { Items = [] }, ct))
            : full;
    }

    private static PaymentReportDto SplitTotals(PaymentReportDto full, IReadOnlyList<BranchSection<PaymentReportDto>> branches) =>
        full with { Payments = 0m, Refunds = 0m, Reversals = 0m, Net = 0m, Branches = branches, IncludesTotal = false };

    public async Task<ExpenseReportDto> ExpensesAsync(ExpenseReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var full = await ExpensesCoreAsync(f, paging, ct);
        if (BranchSplit.Branches(db) is not { } branches) return full;
        var sections = await BranchSplit.RunAsync(db, branches, async () => (await ExpensesCoreAsync(f, TotalsOnly, ct)) with { Items = [] }, ct);
        return full with { TotalBase = 0m, ByCategory = [], Branches = sections, IncludesTotal = false };
    }

    public Task<OutstandingReportDto> CustomerOutstandingAsync(OutstandingReportFilter f, ReportPaging paging, CancellationToken ct) =>
        OutstandingAsync(f, paging, (p, c) => CustomerOutstandingCoreAsync(f, p, c), ct);

    public Task<OutstandingReportDto> SupplierOutstandingAsync(OutstandingReportFilter f, ReportPaging paging, CancellationToken ct) =>
        OutstandingAsync(f, paging, (p, c) => SupplierOutstandingCoreAsync(f, p, c), ct);

    private async Task<OutstandingReportDto> OutstandingAsync(
        OutstandingReportFilter f, ReportPaging paging, Func<ReportPaging, CancellationToken, Task<OutstandingReportDto>> core, CancellationToken ct)
    {
        if (BranchSplit.Branches(db) is not { } branches) return await core(paging, ct);
        var sections = await BranchSplit.RunAsync(db, branches, () => core(ReportPaging.EveryRow, ct), ct);
        var rows = sections.SelectMany(s => s.Report.Items.Select(r => r with { BranchId = s.BranchId, BranchCode = s.BranchCode, BranchName = s.BranchName })).ToList();
        var report = ToOutstandingReport(rows, f.OnlyOutstanding, paging, sections.Count > 0 ? sections[0].Report.BaseCurrency : await BaseCurrencyAsync(ct));
        return report with
        {
            TotalNet = 0m, TotalPaid = 0m, TotalOutstanding = 0m, TotalCredit = 0m, IncludesTotal = false,
            Branches = sections.Select(s => s with { Report = s.Report with { Items = [] } }).ToList(),
        };
    }

    public async Task<CashFlowReportDto> CashFlowAsync(DateOnly? dateFrom, DateOnly? dateTo, CancellationToken ct) =>
        BranchSplit.Branches(db) is { } branches
            ? (await BranchSplit.NoneAsync(db, () => CashFlowCoreAsync(dateFrom, dateTo, ct))) with
            {
                Branches = await BranchSplit.RunAsync(db, branches, () => CashFlowCoreAsync(dateFrom, dateTo, ct), ct), IncludesTotal = false,
            }
            : await CashFlowCoreAsync(dateFrom, dateTo, ct);

    public async Task<CashBankReportDto> CashBankAsync(DateOnly? dateFrom, DateOnly? dateTo, bool sharedVisible, CancellationToken ct) =>
        BranchSplit.Branches(db) is { } branches
            ? (await BranchSplit.NoneAsync(db, () => CashBankCoreAsync(dateFrom, dateTo, sharedVisible, ct))) with
            {
                Branches = await BranchSplit.RunAsync(db, branches, () => CashBankCoreAsync(dateFrom, dateTo, sharedVisible, ct), ct), IncludesTotal = false,
            }
            : await CashBankCoreAsync(dateFrom, dateTo, sharedVisible, ct);

    public async Task<PaymentMethodSummaryDto> PaymentMethodsAsync(DateOnly? dateFrom, DateOnly? dateTo, CancellationToken ct) =>
        BranchSplit.Branches(db) is { } branches
            ? (await BranchSplit.NoneAsync(db, () => PaymentMethodsCoreAsync(dateFrom, dateTo, ct))) with
            {
                Branches = await BranchSplit.RunAsync(db, branches, () => PaymentMethodsCoreAsync(dateFrom, dateTo, ct), ct), IncludesTotal = false,
            }
            : await PaymentMethodsCoreAsync(dateFrom, dateTo, ct);

    private async Task<List<PaymentReportRowDto>> WithBranchCodesAsync(List<PaymentReportRowDto> items, CancellationToken ct)
    {
        var labels = await Controllers.BranchLabels.LoadAsync(db, ct);
        return items.Select(i => i with { BranchCode = labels.Code(i.BranchId) }).ToList();
    }

    private async Task<OutstandingReportDto> CustomerOutstandingCoreAsync(OutstandingReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var docs = db.SalesInvoices.AsQueryable();
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim().ToLower();
            docs = docs.Where(i => i.Customer.Name.ToLower().Contains(s));
        }
        if (f.DateFrom is not null) docs = docs.Where(i => i.InvoiceDate >= f.DateFrom);
        if (f.DateTo is not null) docs = docs.Where(i => i.InvoiceDate <= f.DateTo);

        var rows = await docs
            .GroupBy(i => new { i.CustomerId, i.Customer.Name })
            .Select(g => new
            {
                g.Key.CustomerId,
                g.Key.Name,
                Count = g.Count(i => i.Status == SalesStatus.Completed),
                Total = g.Where(i => i.Status == SalesStatus.Completed).Sum(i => i.GrandTotal),
                Returned = g.Where(i => i.Status == SalesStatus.Completed).Sum(i => i.ReturnedAmount),
                Paid = g.Where(i => i.Status == SalesStatus.Completed).Sum(i => i.PaidAmount),
                Outstanding = g.Where(i => i.Status == SalesStatus.Completed).Sum(i =>
                    i.GrandTotal - i.ReturnedAmount - i.PaidAmount < 0m ? 0m : i.GrandTotal - i.ReturnedAmount - i.PaidAmount),
                Credit = g.Sum(i => i.Status == SalesStatus.Cancelled ? i.PaidAmount
                    : i.PaidAmount - (i.GrandTotal - i.ReturnedAmount) > 0m ? i.PaidAmount - (i.GrandTotal - i.ReturnedAmount) : 0m),
                Unpaid = g.Count(i => i.Status == SalesStatus.Completed && i.PaidAmount <= 0 && i.GrandTotal - i.ReturnedAmount > 0),
                Partial = g.Count(i => i.Status == SalesStatus.Completed && i.PaidAmount > 0 && i.PaidAmount < i.GrandTotal - i.ReturnedAmount),
            })
            .ToListAsync(ct);

        var c = await db.GetBaseCurrencyAsync(ct);
        return ToOutstandingReport(
            rows.Select(r => new OutstandingRowDto(r.CustomerId, r.Name, r.Count, r.Total, r.Returned, r.Total - r.Returned, r.Paid,
                r.Outstanding, r.Credit, r.Unpaid, r.Partial, r.Count - r.Unpaid - r.Partial)).ToList(),
            f.OnlyOutstanding, paging, new BaseCurrencyDto(c.Code, c.Symbol, c.DecimalPrecision));
    }

    // Parties are grouped in the database and paged here: the totals must cover every party, not just the page.
    public static OutstandingReportDto ToOutstandingReport(List<OutstandingRowDto> all, bool onlyOutstanding, ReportPaging paging, BaseCurrencyDto baseCurrency)
    {
        var shown = all.Where(r => r.DocumentCount > 0 || r.CreditBalance > 0);
        if (onlyOutstanding) shown = shown.Where(r => r.Outstanding > 0);
        var ordered = shown.OrderByDescending(r => r.Outstanding).ThenBy(r => r.PartyName).ToList();

        var items = paging.All ? ordered : ordered.Skip((paging.Page - 1) * paging.PageSize).Take(paging.PageSize).ToList();
        return new OutstandingReportDto(
            items, ordered.Count, paging.All ? 1 : paging.Page, paging.All ? ordered.Count : paging.PageSize,
            ordered.Sum(r => r.Net), ordered.Sum(r => r.Paid), ordered.Sum(r => r.Outstanding), ordered.Sum(r => r.CreditBalance), baseCurrency);
    }

    // ------------------------------------------------------------------ payment ledgers

    private IQueryable<PurchasePayment> PurchasePaymentsQuery(PaymentReportFilter f)
    {
        // Phase 5: only payments whose purchase order is visible (filter the root before aggregating/projecting).
        var query = db.PurchasePayments.Where(p => db.PurchaseOrders.Any(o => o.Id == p.PurchaseOrderId));
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim().ToLower();
            query = query.Where(p => p.PurchaseOrder.PurchaseNo.ToLower().Contains(s) || p.PurchaseOrder.Supplier.Name.ToLower().Contains(s)
                || (p.Reference != null && p.Reference.ToLower().Contains(s))); // CB-D9: the supplier payment reference
        }
        if (f.PaymentMethod is not null) query = query.Where(p => p.PaymentMethod == f.PaymentMethod);
        if (f.Kind is not null) query = query.Where(p => p.Kind == f.Kind);
        if (f.PartyId is not null) query = query.Where(p => p.PurchaseOrder.SupplierId == f.PartyId);
        if (f.DateFrom is not null) query = query.Where(p => p.PaymentDate >= f.DateFrom);
        if (f.DateTo is not null) query = query.Where(p => p.PaymentDate <= f.DateTo);
        return query;
    }

    public Task<int> CountPurchasePaymentsAsync(PaymentReportFilter f, CancellationToken ct) => PurchasePaymentsQuery(f).CountAsync(ct);

    private async Task<PaymentReportDto> PurchasePaymentsCoreAsync(PaymentReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var query = PurchasePaymentsQuery(f);
        var total = await query.CountAsync(ct);
        var sums = await query.GroupBy(p => p.Kind).Select(g => new { Kind = g.Key, Base = g.Sum(p => p.BaseAmount) }).ToListAsync(ct);

        IQueryable<PurchasePayment> ordered = query.OrderByDescending(p => p.PaymentDate).ThenByDescending(p => p.CreatedAt);
        if (!paging.All) ordered = ordered.Skip((paging.Page - 1) * paging.PageSize).Take(paging.PageSize);
        var items = await ordered
            .Select(p => new PaymentReportRowDto(
                p.Id, p.PaymentDate, p.Kind, p.PurchaseOrder.Supplier.Name, p.PurchaseOrderId, p.PurchaseOrder.PurchaseNo,
                p.PaymentMethod, p.Amount, p.PurchaseOrder.Currency.Code, p.ExchangeRateToBase, p.BaseAmount,
                p.PurchaseOrder.OriginalGrandTotal - p.PurchaseOrder.OriginalReturnedAmount <= 0
                    || p.PurchaseOrder.OriginalPaidAmount >= p.PurchaseOrder.OriginalGrandTotal - p.PurchaseOrder.OriginalReturnedAmount ? PaymentStatus.Paid
                    : p.PurchaseOrder.OriginalPaidAmount <= 0 ? PaymentStatus.Due : PaymentStatus.PartiallyPaid,
                db.FinancialTransactions.Where(t => t.PurchasePaymentId == p.Id).Select(t => t.Account!.Name).FirstOrDefault(),
                p.Reason, p.Reference, null, null, null, p.PurchaseOrder.BranchId))
            .ToListAsync(ct);

        items = await WithBranchCodesAsync(items, ct);
        return ToPaymentReport(items, total, paging, sums.ToDictionary(x => x.Kind, x => x.Base), await BaseCurrencyAsync(ct));
    }

    private IQueryable<SalesPayment> SalesPaymentsQuery(PaymentReportFilter f)
    {
        var query = db.SalesPayments.Where(p => db.SalesInvoices.Any(i => i.Id == p.SalesInvoiceId));
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim().ToLower();
            query = query.Where(p => p.SalesInvoice.InvoiceNo.ToLower().Contains(s) || p.SalesInvoice.Customer.Name.ToLower().Contains(s)
                || (p.Reference != null && p.Reference.ToLower().Contains(s)) // UPI-D11 / CB: the UTR, card approval code or refund reference
                || (p.GatewayPaymentId != null && db.GatewayPayments.Any(g => g.Id == p.GatewayPaymentId && (g.ProviderPaymentId.ToLower().Contains(s) || (g.Utr != null && g.Utr.ToLower().Contains(s))))));
        }
        if (f.PaymentMethod is not null) query = query.Where(p => p.PaymentMethod == f.PaymentMethod);
        if (f.Kind is not null) query = query.Where(p => p.Kind == f.Kind);
        if (f.PartyId is not null) query = query.Where(p => p.SalesInvoice.CustomerId == f.PartyId);
        if (f.DateFrom is not null) query = query.Where(p => p.PaymentDate >= f.DateFrom);
        if (f.DateTo is not null) query = query.Where(p => p.PaymentDate <= f.DateTo);
        return query;
    }

    public Task<int> CountSalesPaymentsAsync(PaymentReportFilter f, CancellationToken ct) => SalesPaymentsQuery(f).CountAsync(ct);

    private async Task<PaymentReportDto> SalesPaymentsCoreAsync(PaymentReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var baseCurrency = await BaseCurrencyAsync(ct);
        var query = SalesPaymentsQuery(f);
        var total = await query.CountAsync(ct);
        var sums = await query.GroupBy(p => p.Kind).Select(g => new { Kind = g.Key, Base = g.Sum(p => p.BaseAmount) }).ToListAsync(ct);

        IQueryable<SalesPayment> ordered = query.OrderByDescending(p => p.PaymentDate).ThenByDescending(p => p.CreatedAt);
        if (!paging.All) ordered = ordered.Skip((paging.Page - 1) * paging.PageSize).Take(paging.PageSize);
        var items = await ordered
            .Select(p => new PaymentReportRowDto(
                p.Id, p.PaymentDate, p.Kind, p.SalesInvoice.Customer.Name, p.SalesInvoiceId, p.SalesInvoice.InvoiceNo,
                p.PaymentMethod, p.Amount, baseCurrency.Code, p.ExchangeRateToBase, p.BaseAmount,
                p.SalesInvoice.GrandTotal - p.SalesInvoice.ReturnedAmount <= 0
                    || p.SalesInvoice.PaidAmount >= p.SalesInvoice.GrandTotal - p.SalesInvoice.ReturnedAmount ? PaymentStatus.Paid
                    : p.SalesInvoice.PaidAmount <= 0 ? PaymentStatus.Due : PaymentStatus.PartiallyPaid,
                db.FinancialTransactions.Where(t => t.SalesPaymentId == p.Id).Select(t => t.Account!.Name).FirstOrDefault(),
                p.Reason, p.Reference, p.CardLast4, p.CardNetwork, p.ReceivedOn, p.SalesInvoice.BranchId, null,
                p.Provider, p.GatewayPaymentId, db.GatewayPayments.Where(g => g.Id == p.GatewayPaymentId).Select(g => g.ProviderPaymentId).FirstOrDefault()))
            .ToListAsync(ct);

        items = await WithBranchCodesAsync(items, ct);
        return ToPaymentReport(items, total, paging, sums.ToDictionary(x => x.Kind, x => x.Base), baseCurrency);
    }

    private static PaymentReportDto ToPaymentReport(IReadOnlyList<PaymentReportRowDto> items, int total, ReportPaging paging, Dictionary<PaymentEntryKind, decimal> sums, BaseCurrencyDto baseCurrency)
    {
        var payments = sums.GetValueOrDefault(PaymentEntryKind.Payment);
        var refunds = sums.GetValueOrDefault(PaymentEntryKind.Refund);
        var reversals = sums.GetValueOrDefault(PaymentEntryKind.Reversal);
        return new PaymentReportDto(items, total, paging.All ? 1 : paging.Page, paging.All ? total : paging.PageSize, payments, refunds, reversals, payments - refunds - reversals, baseCurrency);
    }

    // ------------------------------------------------------------------ supplier outstanding

    private async Task<OutstandingReportDto> SupplierOutstandingCoreAsync(OutstandingReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var docs = db.PurchaseOrders.AsQueryable();
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim().ToLower();
            docs = docs.Where(p => p.Supplier.Name.ToLower().Contains(s));
        }
        if (f.DateFrom is not null) docs = docs.Where(p => p.PurchaseDate >= f.DateFrom);
        if (f.DateTo is not null) docs = docs.Where(p => p.PurchaseDate <= f.DateTo);

        // Live documents carry the totals; money paid on a cancelled purchase is held by the supplier, so it only
        // counts toward the credit balance. A purchase is owed nothing once its transaction-currency due is zero, so
        // rounding on a foreign purchase never leaves a stray paisa outstanding.
        var rows = await docs
            .GroupBy(p => new { p.SupplierId, p.Supplier.Name })
            .Select(g => new
            {
                g.Key.SupplierId,
                g.Key.Name,
                Count = g.Count(p => p.Status == PurchaseStatus.Completed),
                Total = g.Where(p => p.Status == PurchaseStatus.Completed).Sum(p => p.GrandTotal),
                Returned = g.Where(p => p.Status == PurchaseStatus.Completed).Sum(p => p.ReturnedAmount),
                Paid = g.Where(p => p.Status == PurchaseStatus.Completed).Sum(p => p.PaidAmount),
                Outstanding = g.Where(p => p.Status == PurchaseStatus.Completed).Sum(p =>
                    p.OriginalGrandTotal - p.OriginalReturnedAmount - p.OriginalPaidAmount <= 0 ? 0m
                    : p.GrandTotal - p.ReturnedAmount - p.PaidAmount < 0m ? 0m : p.GrandTotal - p.ReturnedAmount - p.PaidAmount),
                Credit = g.Sum(p => p.Status == PurchaseStatus.Cancelled ? p.PaidAmount
                    : p.PaidAmount - (p.GrandTotal - p.ReturnedAmount) > 0m ? p.PaidAmount - (p.GrandTotal - p.ReturnedAmount) : 0m),
                Unpaid = g.Count(p => p.Status == PurchaseStatus.Completed && p.OriginalPaidAmount <= 0 && p.OriginalGrandTotal - p.OriginalReturnedAmount > 0),
                Partial = g.Count(p => p.Status == PurchaseStatus.Completed && p.OriginalPaidAmount > 0 && p.OriginalPaidAmount < p.OriginalGrandTotal - p.OriginalReturnedAmount),
            })
            .ToListAsync(ct);

        return ToOutstandingReport(
            rows.Select(r => new OutstandingRowDto(r.SupplierId, r.Name, r.Count, r.Total, r.Returned, r.Total - r.Returned, r.Paid,
                r.Outstanding, r.Credit, r.Unpaid, r.Partial, r.Count - r.Unpaid - r.Partial)).ToList(),
            f.OnlyOutstanding, paging, await BaseCurrencyAsync(ct));
    }

    // ------------------------------------------------------------------ expenses

    private IQueryable<Expense> ExpensesQuery(ExpenseReportFilter f)
    {
        var query = db.Expenses.AsQueryable();
        if (!f.IncludeCancelled) query = query.Where(e => e.Status == ExpenseStatus.Active);
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim().ToLower();
            query = query.Where(e => e.ExpenseNo.ToLower().Contains(s) || e.Category.Name.ToLower().Contains(s)
                || (e.Reference != null && e.Reference.ToLower().Contains(s)));
        }
        if (f.CategoryId is not null) query = query.Where(e => e.CategoryId == f.CategoryId);
        if (f.PaymentMethod is not null) query = query.Where(e => e.PaymentMethod == f.PaymentMethod);
        if (f.DateFrom is not null) query = query.Where(e => e.ExpenseDate >= f.DateFrom);
        if (f.DateTo is not null) query = query.Where(e => e.ExpenseDate <= f.DateTo);

        return query;
    }

    public Task<int> CountExpensesAsync(ExpenseReportFilter f, CancellationToken ct) => ExpensesQuery(f).CountAsync(ct);

    private async Task<ExpenseReportDto> ExpensesCoreAsync(ExpenseReportFilter f, ReportPaging paging, CancellationToken ct)
    {
        var query = ExpensesQuery(f);
        var total = await query.CountAsync(ct);
        var byCategory = await query.Where(e => e.Status == ExpenseStatus.Active)
            .GroupBy(e => e.Category.Name)
            .Select(g => new ExpenseCategoryTotalDto(g.Key, g.Count(), g.Sum(e => e.BaseAmount)))
            .ToListAsync(ct);

        IQueryable<Expense> ordered = query.OrderByDescending(e => e.ExpenseDate).ThenByDescending(e => e.ExpenseNo);
        if (!paging.All) ordered = ordered.Skip((paging.Page - 1) * paging.PageSize).Take(paging.PageSize);
        var items = await ordered
            .Select(e => new ExpenseReportRowDto(
                e.Id, e.ExpenseNo, e.ExpenseDate, e.Category.Name, e.Reference, e.PaymentMethod,
                e.Amount, e.Currency.Code, e.ExchangeRateToBase, e.BaseAmount, e.Status,
                db.FinancialTransactions.Where(t => t.ExpenseId == e.Id).Select(t => t.Account!.Name).FirstOrDefault(), e.BranchId, null))
            .ToListAsync(ct);

        var labels = await Controllers.BranchLabels.LoadAsync(db, ct);
        items = items.Select(i => i with { BranchCode = labels.Code(i.BranchId) }).ToList();
        return new ExpenseReportDto(items, total, paging.All ? 1 : paging.Page, paging.All ? total : paging.PageSize, byCategory.Sum(c => c.BaseTotal),
            byCategory.OrderByDescending(c => c.BaseTotal).ToList(), await BaseCurrencyAsync(ct));
    }

    // ------------------------------------------------------------------ cash flow

    private async Task<CashFlowReportDto> CashFlowCoreAsync(DateOnly? dateFrom, DateOnly? dateTo, CancellationToken ct)
    {
        // Opening balances are not money movement; everything else is, active only.
        var query = db.FinancialTransactions.VisibleTo(db).Where(t => t.Status == FinancialTransactionStatus.Active && t.Type != FinancialTransactionType.OpeningBalance);
        if (dateFrom is not null) query = query.Where(t => t.TransactionDate >= dateFrom);
        if (dateTo is not null) query = query.Where(t => t.TransactionDate <= dateTo);

        var byType = await query
            .GroupBy(t => new { t.Type, t.Direction })
            .Select(g => new { g.Key.Type, g.Key.Direction, Sum = g.Sum(t => t.BaseAmount) })
            .ToListAsync(ct);
        decimal Sum(FinancialTransactionType type, MoneyDirection direction) =>
            byType.Where(x => x.Type == type && x.Direction == direction).Sum(x => x.Sum);

        var received = Sum(FinancialTransactionType.CustomerPayment, MoneyDirection.In);
        var paid = Sum(FinancialTransactionType.SupplierPayment, MoneyDirection.Out);
        var expenses = Sum(FinancialTransactionType.ExpensePayment, MoneyDirection.Out);
        var customerRefunds = Sum(FinancialTransactionType.CustomerRefund, MoneyDirection.Out);
        var supplierRefunds = Sum(FinancialTransactionType.SupplierRefund, MoneyDirection.In);
        var reversalsIn = Sum(FinancialTransactionType.PaymentReversal, MoneyDirection.In);
        var reversalsOut = Sum(FinancialTransactionType.PaymentReversal, MoneyDirection.Out);
        var transfersIn = Sum(FinancialTransactionType.Transfer, MoneyDirection.In);
        var transfersOut = Sum(FinancialTransactionType.Transfer, MoneyDirection.Out);

        // Phase 07: funding is not trading cash - it has its own lines. A reversal nets against what it reverses (a reversed funding lowers its source,
        // a reversed transfer lowers the transfer totals, a reversed opening balance is not movement); it never lands in the trading totals.
        var funding = await query.Where(t => t.Type == FinancialTransactionType.Funding)
            .Select(t => new { Source = t.FundingSource!.Value, t.BaseAmount }).ToListAsync(ct);
        var reversals = await query.Where(t => t.Type == FinancialTransactionType.Reversal)
            .Select(t => new
            {
                t.Direction, t.BaseAmount,
                OriginalType = db.FinancialTransactions.Where(o => o.Id == t.ReversalOfTransactionId).Select(o => o.Type).FirstOrDefault(),
                OriginalSource = db.FinancialTransactions.Where(o => o.Id == t.ReversalOfTransactionId).Select(o => o.FundingSource).FirstOrDefault(),
            }).ToListAsync(ct);
        // Reversing an Out leg credits the account (In), so it nets against transfers out, and vice versa.
        transfersIn -= reversals.Where(r => r.OriginalType == FinancialTransactionType.Transfer && r.Direction == MoneyDirection.Out).Sum(r => r.BaseAmount);
        transfersOut -= reversals.Where(r => r.OriginalType == FinancialTransactionType.Transfer && r.Direction == MoneyDirection.In).Sum(r => r.BaseAmount);
        var fundingBySource = funding.Select(f => (f.Source, Amount: f.BaseAmount))
            .Concat(reversals.Where(r => r.OriginalType == FinancialTransactionType.Funding && r.OriginalSource is not null)
                .Select(r => (Source: r.OriginalSource!.Value, Amount: -r.BaseAmount)))
            .GroupBy(x => x.Source).OrderBy(g => g.Key)
            .Select(g => new FundingSourceTotalDto(g.Key, g.Sum(x => x.Amount))).ToList();

        var moneyIn = received + supplierRefunds + reversalsIn;
        var moneyOut = paid + expenses + customerRefunds + reversalsOut;

        var months = await query.Where(t => t.Type != FinancialTransactionType.Transfer && t.Type != FinancialTransactionType.Funding && t.Type != FinancialTransactionType.Reversal)
            .GroupBy(t => new { t.TransactionDate.Year, t.TransactionDate.Month })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                In = g.Where(t => t.Direction == MoneyDirection.In).Sum(t => t.BaseAmount),
                Out = g.Where(t => t.Direction == MoneyDirection.Out).Sum(t => t.BaseAmount),
                Received = g.Where(t => t.Type == FinancialTransactionType.CustomerPayment).Sum(t => t.BaseAmount),
                Paid = g.Where(t => t.Type == FinancialTransactionType.SupplierPayment).Sum(t => t.BaseAmount),
                Expenses = g.Where(t => t.Type == FinancialTransactionType.ExpensePayment).Sum(t => t.BaseAmount),
                CustomerRefunds = g.Where(t => t.Type == FinancialTransactionType.CustomerRefund).Sum(t => t.BaseAmount),
                SupplierRefunds = g.Where(t => t.Type == FinancialTransactionType.SupplierRefund).Sum(t => t.BaseAmount),
            })
            .OrderBy(m => m.Year).ThenBy(m => m.Month)
            .ToListAsync(ct);

        return new CashFlowReportDto(
            dateFrom, dateTo, received, paid, expenses, customerRefunds, supplierRefunds, customerRefunds - supplierRefunds,
            reversalsIn, reversalsOut, transfersIn, transfersOut, moneyIn, moneyOut, moneyIn - moneyOut,
            months.Select(m => new CashFlowPeriodDto($"{m.Year:D4}-{m.Month:D2}", m.In, m.Out, m.In - m.Out,
                m.Received, m.Paid, m.Expenses, m.CustomerRefunds - m.SupplierRefunds)).ToList(),
            await BaseCurrencyAsync(ct), fundingBySource, fundingBySource.Sum(f => f.Amount));
    }

    // ------------------------------------------------------------------ cash & bank

    /// <summary>FI-D12 (as amended): shared (company-level) account figures are visible only to a reader whose membership covers every branch and who holds Reports.Accounts company-level.</summary>
    public static async Task<bool> SharedAccountsVisibleAsync(SelloraDbContext db, IEffectivePermissionService effectivePermissions, CancellationToken ct) =>
        db.BranchContext.AllowedBranchIds is null && (await effectivePermissions.GetCurrentAsync(ct)).PermittedBranches("Reports.Accounts") is null;

    private async Task<CashBankReportDto> CashBankCoreAsync(DateOnly? dateFrom, DateOnly? dateTo, bool sharedVisible, CancellationToken ct)
    {
        // Balances as at the end of the period: everything dated on or before it.
        var query = db.FinancialTransactions.Where(t => t.AccountId != null && t.Status == FinancialTransactionStatus.Active);
        if (dateTo is not null) query = query.Where(t => t.TransactionDate <= dateTo);

        var balances = await query
            .GroupBy(t => t.AccountId!.Value)
            .Select(g => new CashBankFigures
            {
                AccountId = g.Key,
                // The balance before the period starts, plus an opening balance entered during it.
                Before = dateFrom == null ? 0m : g.Where(t => t.TransactionDate < dateFrom).Sum(t => t.Direction == MoneyDirection.In ? t.BaseAmount : -t.BaseAmount),
                OpeningInPeriod = g.Where(t => t.Type == FinancialTransactionType.OpeningBalance && (dateFrom == null || t.TransactionDate >= dateFrom)).Sum(t => t.BaseAmount),
                In = g.Where(t => (dateFrom == null || t.TransactionDate >= dateFrom) && t.Direction == MoneyDirection.In
                    && t.Type != FinancialTransactionType.OpeningBalance && t.Type != FinancialTransactionType.Transfer).Sum(t => t.BaseAmount),
                Out = g.Where(t => (dateFrom == null || t.TransactionDate >= dateFrom) && t.Direction == MoneyDirection.Out
                    && t.Type != FinancialTransactionType.OpeningBalance && t.Type != FinancialTransactionType.Transfer).Sum(t => t.BaseAmount),
                TransfersIn = g.Where(t => (dateFrom == null || t.TransactionDate >= dateFrom) && t.Type == FinancialTransactionType.Transfer && t.Direction == MoneyDirection.In).Sum(t => t.BaseAmount),
                TransfersOut = g.Where(t => (dateFrom == null || t.TransactionDate >= dateFrom) && t.Type == FinancialTransactionType.Transfer && t.Direction == MoneyDirection.Out).Sum(t => t.BaseAmount),
                Closing = g.Sum(t => t.Direction == MoneyDirection.In ? t.BaseAmount : -t.BaseAmount),
                Unreconciled = g.Count(t => t.ReconciledAt == null),
            })
            .ToDictionaryAsync(b => b.AccountId, ct);

        // Phase 07: a reversal of a transfer leg nets against the transfer figures instead of showing as ordinary money in/out (closing is unchanged).
        var transferReversals = await query.Where(t => t.Type == FinancialTransactionType.Reversal && (dateFrom == null || t.TransactionDate >= dateFrom)
                && db.FinancialTransactions.Any(o => o.Id == t.ReversalOfTransactionId && o.Type == FinancialTransactionType.Transfer))
            .Select(t => new { AccountId = t.AccountId!.Value, t.Direction, t.BaseAmount }).ToListAsync(ct);
        foreach (var r in transferReversals)
        {
            var figures = balances[r.AccountId];
            if (r.Direction == MoneyDirection.In) { figures.In -= r.BaseAmount; figures.TransfersOut -= r.BaseAmount; }
            else { figures.Out -= r.BaseAmount; figures.TransfersIn -= r.BaseAmount; }
        }

        var accounts = await db.FinancialAccounts.OrderBy(a => a.Kind).ThenBy(a => a.Name).ToListAsync(ct);
        // FI-D12: figures of company-level accounts (BranchId null) only when `sharedVisible` (see SharedAccountsVisibleAsync); others get null figures.
        var rows = accounts
            // An inactive account with no balance and no activity in the period is noise.
            .Where(a => a.IsActive || balances.ContainsKey(a.Id))
            .Select(a => new { Account = a, Hidden = a.BranchId is null && !sharedVisible, B = balances.GetValueOrDefault(a.Id) })
            .Where(x => x.Hidden || x.Account.IsActive || (x.B is { } b0
                && ((b0.Before + b0.OpeningInPeriod) != 0 || b0.In != 0 || b0.Out != 0 || b0.TransfersIn != 0 || b0.TransfersOut != 0 || b0.Closing != 0)))
            .Select(x => x.Hidden
                ? new CashBankReportRowDto(x.Account.Id, x.Account.Name, x.Account.Kind, x.Account.IsActive, null, null, null, null, null, null, 0)
                : new CashBankReportRowDto(x.Account.Id, x.Account.Name, x.Account.Kind, x.Account.IsActive,
                    (x.B?.Before ?? 0m) + (x.B?.OpeningInPeriod ?? 0m), x.B?.In ?? 0m, x.B?.Out ?? 0m, x.B?.TransfersIn ?? 0m, x.B?.TransfersOut ?? 0m,
                    x.B?.Closing ?? 0m, x.B?.Unreconciled ?? 0))
            .ToList();

        // Totals cover the rows whose figures are visible to the reader.
        return new CashBankReportDto(dateFrom, dateTo, rows,
            rows.Sum(r => r.Opening ?? 0m), rows.Sum(r => r.MoneyIn ?? 0m), rows.Sum(r => r.MoneyOut ?? 0m),
            rows.Sum(r => r.TransfersIn ?? 0m), rows.Sum(r => r.TransfersOut ?? 0m), rows.Sum(r => r.Closing ?? 0m), await BaseCurrencyAsync(ct));
    }

    // ------------------------------------------------------------------ payment methods

    private async Task<PaymentMethodSummaryDto> PaymentMethodsCoreAsync(DateOnly? dateFrom, DateOnly? dateTo, CancellationToken ct)
    {
        // Only movements that came from a payment, refund or expense have a real method; opening balances, transfers between
        // accounts, funding and the reversals of manual entries do not.
        var query = db.FinancialTransactions.VisibleTo(db).Where(t => t.Status == FinancialTransactionStatus.Active
            && t.Type != FinancialTransactionType.OpeningBalance && t.Type != FinancialTransactionType.Transfer
            && t.Type != FinancialTransactionType.Funding && t.Type != FinancialTransactionType.Reversal);
        if (dateFrom is not null) query = query.Where(t => t.TransactionDate >= dateFrom);
        if (dateTo is not null) query = query.Where(t => t.TransactionDate <= dateTo);

        var rows = await query.GroupBy(t => t.PaymentMethod)
            .Select(g => new
            {
                Method = g.Key,
                Count = g.Count(),
                Received = g.Where(t => t.Direction == MoneyDirection.In).Sum(t => t.BaseAmount),
                Paid = g.Where(t => t.Direction == MoneyDirection.Out).Sum(t => t.BaseAmount),
            })
            .ToListAsync(ct);

        var items = rows.OrderBy(r => r.Method).Select(r => new PaymentMethodSummaryRowDto(r.Method, r.Count, r.Received, r.Paid, r.Received - r.Paid)).ToList();
        return new PaymentMethodSummaryDto(dateFrom, dateTo, items,
            items.Sum(r => r.Received), items.Sum(r => r.Paid), items.Sum(r => r.Net), await BaseCurrencyAsync(ct));
    }

    private sealed class CashBankFigures
    {
        public Guid AccountId { get; init; }
        public decimal Before { get; init; }
        public decimal OpeningInPeriod { get; init; }
        public decimal In { get; set; }
        public decimal Out { get; set; }
        public decimal TransfersIn { get; set; }
        public decimal TransfersOut { get; set; }
        public decimal Closing { get; init; }
        public int Unreconciled { get; init; }
    }

    private async Task<BaseCurrencyDto> BaseCurrencyAsync(CancellationToken ct)
    {
        var c = await db.GetBaseCurrencyAsync(ct);
        return new BaseCurrencyDto(c.Code, c.Symbol, c.DecimalPrecision);
    }
}
