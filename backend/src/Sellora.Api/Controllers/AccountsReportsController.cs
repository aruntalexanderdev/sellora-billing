using Microsoft.AspNetCore.Authorization;
using Sellora.Api.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Reports;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Api.Controllers;

/// <summary>
/// The Accounts reports. They read the same records the screens do — the purchase and sales payment ledgers,
/// expenses, and the financial transaction ledger — and never keep figures of their own. Everything is presented in
/// the business base currency, using the rate snapshotted on each record, so historical figures never move when
/// exchange rates change.
/// </summary>
[ApiController]
[Route("api/v1/reports/accounts")]
[Authorize(Policy = "Reports.Accounts")]
[CompanyScopeRead]
public class AccountsReportsController(SelloraDbContext db, IEffectivePermissionService effectivePermissions) : ControllerBase
{
    private AccountsReportQueries Queries => new(db);

    // ------------------------------------------------------------------ payment reports

    [HttpGet("purchase-payments")]
    public async Task<ActionResult<PaymentReportDto>> PurchasePayments(
        [FromQuery] string? search, [FromQuery] PaymentMethod? paymentMethod, [FromQuery] PaymentEntryKind? kind, [FromQuery] Guid? supplierId,
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        Ok(await Queries.PurchasePaymentsAsync(new PaymentReportFilter(search, paymentMethod, kind, supplierId, dateFrom, dateTo), ReportPaging.Screen(page, pageSize), ct));

    [HttpGet("sales-payments")]
    public async Task<ActionResult<PaymentReportDto>> SalesPayments(
        [FromQuery] string? search, [FromQuery] PaymentMethod? paymentMethod, [FromQuery] PaymentEntryKind? kind, [FromQuery] Guid? customerId,
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        Ok(await Queries.SalesPaymentsAsync(new PaymentReportFilter(search, paymentMethod, kind, customerId, dateFrom, dateTo), ReportPaging.Screen(page, pageSize), ct));

    // ------------------------------------------------------------------ outstanding

    [HttpGet("supplier-outstanding")]
    public async Task<ActionResult<OutstandingReportDto>> SupplierOutstanding(
        [FromQuery] string? search, [FromQuery] bool onlyOutstanding, [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        Ok(await Queries.SupplierOutstandingAsync(new OutstandingReportFilter(search, onlyOutstanding, dateFrom, dateTo), ReportPaging.Screen(page, pageSize), ct));

    [HttpGet("customer-outstanding")]
    public async Task<ActionResult<OutstandingReportDto>> CustomerOutstanding(
        [FromQuery] string? search, [FromQuery] bool onlyOutstanding, [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        Ok(await Queries.CustomerOutstandingAsync(new OutstandingReportFilter(search, onlyOutstanding, dateFrom, dateTo), ReportPaging.Screen(page, pageSize), ct));

    // ------------------------------------------------------------------ expenses

    [HttpGet("expenses")]
    public async Task<ActionResult<ExpenseReportDto>> Expenses(
        [FromQuery] string? search, [FromQuery] Guid? categoryId, [FromQuery] PaymentMethod? paymentMethod, [FromQuery] bool includeCancelled,
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        Ok(await Queries.ExpensesAsync(new ExpenseReportFilter(search, categoryId, paymentMethod, includeCancelled, dateFrom, dateTo), ReportPaging.Screen(page, pageSize), ct));

    // ------------------------------------------------------------------ cash flow, cash & bank, payment methods

    [HttpGet("cash-flow")]
    public async Task<ActionResult<CashFlowReportDto>> CashFlow([FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, CancellationToken ct = default) =>
        Ok(await Queries.CashFlowAsync(dateFrom, dateTo, ct));

    [HttpGet("cash-bank")]
    public async Task<ActionResult<CashBankReportDto>> CashBank([FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, CancellationToken ct = default) =>
        Ok(await Queries.CashBankAsync(dateFrom, dateTo, await AccountsReportQueries.SharedAccountsVisibleAsync(db, effectivePermissions, ct), ct));

    [HttpGet("payment-methods")]
    public async Task<ActionResult<PaymentMethodSummaryDto>> PaymentMethods([FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, CancellationToken ct = default) =>
        Ok(await Queries.PaymentMethodsAsync(dateFrom, dateTo, ct));
}
