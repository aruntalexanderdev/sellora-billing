using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Api.Reports;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Auth;
using Sellora.Domain.Dashboard;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Api.Controllers;

/// <summary>
/// The dashboard. R4: one endpoint per widget (each checks its own permission with <c>Holds</c>, 403 if missing, and narrows to the permitted branches exactly as the
/// old single endpoint did, R4-DQ1) plus the caller's own layout. <c>GET /api/v1/dashboard</c> is deprecated and kept for one release.
/// </summary>
[ApiController]
[Route("api/v1/dashboard")]
[Authorize]
public class DashboardController(SelloraDbContext db, IEffectivePermissionService effectivePermissions, BranchContext branchContext, IBusinessClock? businessClock = null, IDashboardLayoutService? layoutService = null) : ControllerBase
{
    private readonly IBusinessClock clock = businessClock ?? new BusinessClock(db);
    private IDashboardLayoutService layouts => layoutService ?? throw new InvalidOperationException("IDashboardLayoutService is not registered.");

    private async Task<(EffectivePermissionSet Set, Func<string?, bool> Holds, DashboardQueries Queries)> OpenAsync(CancellationToken ct)
    {
        var set = await effectivePermissions.GetCurrentAsync(ct);
        var working = branchContext.ActiveBranchId;
        // Company-level, or held at the working branch (same rule as before R4).
        bool Holds(string? code) => code is null || set.HasCompanyLevel(code) || (working is { } w && set.HasAtBranch(code, w));
        return (set, Holds, new DashboardQueries(db, set, effectivePermissions, clock, working));
    }

    private ObjectResult Forbidden() => Problem(statusCode: StatusCodes.Status403Forbidden, title: "You do not have access to this dashboard widget.");

    private async Task<ActionResult<T>> WidgetAsync<T>(string permission, Func<DashboardQueries, Task<T>> run, CancellationToken ct)
    {
        var (_, holds, queries) = await OpenAsync(ct);
        if (!holds(permission)) return Forbidden();
        return Ok(await run(queries));
    }

    private Guid CurrentUserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);

    // ---- deprecated single endpoint ------------------------------------------------------------------------------------------------

    /// <summary>Deprecated (R4): kept for one release; use the widget endpoints.</summary>
    [HttpGet]
    [CompanyScopeRead(Permission = "Reports.Sales", RequireAllBranches = true)]
    public async Task<ActionResult<DashboardDto>> Get(CancellationToken ct)
    {
        if (HttpContext is not null) Response.Headers["Deprecation"] = "true";
        // Phase 7: sections are shown by effective permission at the working branch. Branch-scoped holders see only their branch's documents.
        var (_, holds, q) = await OpenAsync(ct);

        DashboardSalesSummaryDto? todaysSales = null;
        decimal? outstandingCustomerDue = null;
        IReadOnlyList<DashboardRecentSaleDto>? recentSales = null;
        if (holds("Sales.View"))
        {
            todaysSales = await q.TodaysSalesAsync(ct);
            outstandingCustomerDue = await q.OutstandingCustomerDueAsync(ct);
            recentSales = await q.RecentSalesAsync(ct);
        }

        DashboardPurchaseSummaryDto? todaysPurchases = null;
        IReadOnlyList<DashboardRecentPurchaseDto>? recentPurchases = null;
        if (holds("Purchase.View"))
        {
            todaysPurchases = await q.TodaysPurchasesAsync(ct);
            recentPurchases = await q.RecentPurchasesAsync(ct);
        }

        decimal? currentStockValue = null;
        IReadOnlyList<DashboardLowStockItemDto>? lowStockItems = null;
        if (holds("Inventory.View"))
        {
            currentStockValue = await q.CurrentStockValueAsync(ct);
            lowStockItems = await q.LowStockAsync(ct);
        }

        return Ok(new DashboardDto(todaysSales, todaysPurchases, currentStockValue, outstandingCustomerDue, lowStockItems, recentSales, recentPurchases));
    }

    // ---- layout (own layout only; user from the token, company from the request context) ---------------------------------------------

    [HttpGet("layout")]
    public async Task<ActionResult<DashboardLayoutDto>> GetLayout(CancellationToken ct)
    {
        var permitted = await PermittedKeysAsync(ct);
        return ToDto(await layouts.GetAsync(CurrentUserId(), permitted, ct));
    }

    [HttpPut("layout")]
    public async Task<ActionResult<DashboardLayoutDto>> SaveLayout([FromBody] SaveDashboardLayoutRequest request, CancellationToken ct)
    {
        var permitted = await PermittedKeysAsync(ct);
        var input = new SaveDashboardLayoutInput(request.Version, request.Widgets?.Select(w => new DashboardWidgetPlacement(w.Key, w.Size, w.Settings)).ToList());
        return ToDto(await layouts.SaveAsync(CurrentUserId(), input, permitted, ct));
    }

    [HttpDelete("layout")]
    public async Task<IActionResult> ResetLayout(CancellationToken ct)
    {
        await layouts.ResetAsync(CurrentUserId(), ct);
        return NoContent();
    }

    private async Task<IReadOnlySet<string>> PermittedKeysAsync(CancellationToken ct)
    {
        var (_, holds, _) = await OpenAsync(ct);
        return DashboardWidgetCatalog.All.Where(w => holds(w.PermissionCode)).Select(w => w.Key).ToHashSet(StringComparer.Ordinal);
    }

    private static DashboardLayoutDto ToDto(DashboardLayoutResult r) => new(
        r.IsDefault, r.Version, r.Widgets.Select(w => new DashboardWidgetPlacementDto(w.Key, w.Size, w.Settings)).ToList(),
        r.Catalogue.Select(c => new DashboardWidgetDefinitionDto(c.Key, c.Label, c.AllowedSizes, c.DefaultSize, c.SupportsCompanyView)).ToList());

    // ---- widgets -----------------------------------------------------------------------------------------------------------------------

    [HttpGet("widgets/today-sales")]
    [CompanyScopeRead(Permission = "Reports.Sales", RequireAllBranches = true)]
    public Task<ActionResult<DashboardSalesSummaryDto>> TodaySales(CancellationToken ct) => WidgetAsync("Sales.View", q => q.TodaysSalesAsync(ct), ct);

    [HttpGet("widgets/today-purchases")]
    [CompanyScopeRead(Permission = "Reports.Sales", RequireAllBranches = true)]
    public Task<ActionResult<DashboardPurchaseSummaryDto>> TodayPurchases(CancellationToken ct) => WidgetAsync("Purchase.View", q => q.TodaysPurchasesAsync(ct), ct);

    [HttpGet("widgets/stock-value")]
    [CompanyScopeRead(Permission = "Reports.Sales", RequireAllBranches = true)]
    public Task<ActionResult<DashboardAmountDto>> StockValue(CancellationToken ct) =>
        WidgetAsync("Inventory.View", async q => new DashboardAmountDto(await q.CurrentStockValueAsync(ct)), ct);

    [HttpGet("widgets/customer-due")]
    [CompanyScopeRead(Permission = "Reports.Sales", RequireAllBranches = true)]
    public Task<ActionResult<DashboardAmountDto>> CustomerDue(CancellationToken ct) =>
        WidgetAsync("Sales.View", async q => new DashboardAmountDto(await q.OutstandingCustomerDueAsync(ct)), ct);

    [HttpGet("widgets/low-stock")]
    [CompanyScopeRead(Permission = "Reports.Sales", RequireAllBranches = true)]
    public Task<ActionResult<IReadOnlyList<DashboardLowStockItemDto>>> LowStock(CancellationToken ct) => WidgetAsync("Inventory.View", q => q.LowStockAsync(ct), ct);

    [HttpGet("widgets/recent-sales")]
    [CompanyScopeRead(Permission = "Reports.Sales", RequireAllBranches = true)]
    public Task<ActionResult<IReadOnlyList<DashboardRecentSaleDto>>> RecentSales(CancellationToken ct) => WidgetAsync("Sales.View", q => q.RecentSalesAsync(ct), ct);

    [HttpGet("widgets/recent-purchases")]
    [CompanyScopeRead(Permission = "Reports.Sales", RequireAllBranches = true)]
    public Task<ActionResult<IReadOnlyList<DashboardRecentPurchaseDto>>> RecentPurchases(CancellationToken ct) => WidgetAsync("Purchase.View", q => q.RecentPurchasesAsync(ct), ct);

    [HttpGet("widgets/above-mrp-sales")]
    [CompanyScopeRead(Permission = "Reports.Sales", RequireAllBranches = true)]
    public Task<ActionResult<DashboardAboveMrpSummaryDto>> AboveMrpSales(CancellationToken ct) => WidgetAsync("Reports.Sales", q => q.AboveMrpSalesTodayAsync(ct), ct);

    [HttpGet("widgets/cost-variance")]
    [CompanyScopeRead(Permission = "Reports.Sales", RequireAllBranches = true)]
    public Task<ActionResult<DashboardCostVarianceSummaryDto>> CostVariance(CancellationToken ct) => WidgetAsync("Reports.Profit", q => q.CostVarianceThisMonthAsync(ct), ct);
}
