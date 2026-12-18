using Microsoft.AspNetCore.Authorization;
using Sellora.Api.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Reports;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

[ApiController]
[Route("api/v1/reports")]
[CompanyScopeRead]
public class ReportsController(SelloraDbContext db, IEffectivePermissionService effectivePermissions) : ControllerBase
{
    [HttpGet("current-stock")]
    [Authorize(Policy = "Reports.Stock")]
    public async Task<ActionResult<PagedResult<CurrentStockReportRowDto>>> CurrentStock(
        [FromQuery] string? search, [FromQuery] string? category, [FromQuery] StockStatus? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] Guid? stockLocationId = null, CancellationToken ct = default,
        [FromQuery] Guid? categoryId = null, [FromQuery] Guid? subcategoryId = null)
    {
        var visibility = await StockVisibility.LoadForBalancesAsync(db, effectivePermissions, "Reports.Stock", ct);
        if (visibility.DenyUnlessVisible(this, stockLocationId) is { } denied) return denied;
        var filter = new StockReportFilter(search, category, categoryId, subcategoryId, status, stockLocationId);
        return Ok(await new StockReportQueries(db).CurrentStockAsync(visibility, filter, ReportPaging.Screen(page, pageSize), ct));
    }

    [HttpGet("current-stock/categories")]
    [Authorize(Policy = "Reports.Stock")]
    public async Task<ActionResult<IReadOnlyList<string>>> CurrentStockCategories(CancellationToken ct)
    {
        var categories = await db.ProductCategories
            .Where(c => c.IsActive)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => c.Name)
            .ToListAsync(ct);
        return Ok(categories);
    }

    [HttpGet("stock-movement")]
    [Authorize(Policy = "Reports.Movement")]
    public async Task<ActionResult<PagedResult<StockMovementReportRowDto>>> StockMovement(
        [FromQuery] string? search, [FromQuery] StockMovementType? type,
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] Guid? stockLocationId = null, CancellationToken ct = default)
    {
        var visibility = await StockVisibility.LoadForBalancesAsync(db, effectivePermissions, "Reports.Movement", ct);
        if (visibility.DenyUnlessVisible(this, stockLocationId) is { } denied) return denied;
        var filter = new StockMovementReportFilter(search, type, dateFrom, dateTo, stockLocationId);
        return Ok(await new StockReportQueries(db).StockMovementAsync(visibility, filter, ReportPaging.Screen(page, pageSize), ct));
    }

    [HttpGet("purchases")]
    [Authorize(Policy = "Reports.Purchase")]
    public async Task<ActionResult<PagedResult<PurchaseReportRowDto>>> Purchases(
        [FromQuery] string? search, [FromQuery] Guid? supplierId,
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] Guid? branchId = null, CancellationToken ct = default)
    {
        if (await this.DenyUnlessAllowedAsync(db, branchId, ct) is { } denied) return denied;
        return Ok(await new TradeReportQueries(db).PurchasesAsync(new PurchaseReportFilter(search, supplierId, dateFrom, dateTo, branchId), ReportPaging.Screen(page, pageSize), ct));
    }

    [HttpGet("sales")]
    [Authorize(Policy = "Reports.Sales")]
    public async Task<ActionResult<PagedResult<SalesReportRowDto>>> Sales(
        [FromQuery] string? search, [FromQuery] PaymentMethod? paymentMethod,
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] Guid? branchId = null, CancellationToken ct = default)
    {
        if (await this.DenyUnlessAllowedAsync(db, branchId, ct) is { } denied) return denied;
        return Ok(await new TradeReportQueries(db).SalesAsync(new SalesReportFilter(search, paymentMethod, dateFrom, dateTo, branchId), ReportPaging.Screen(page, pageSize), ct));
    }

    /// <summary>R3a: sales lines saved above their MRP (exception report). Same permission and branch scoping as the sales report.</summary>
    [HttpGet("above-mrp-sales")]
    [Authorize(Policy = "Reports.Sales")]
    public async Task<ActionResult<PagedResult<AboveMrpSalesRowDto>>> AboveMrpSales(
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, [FromQuery] Guid? branchId, [FromQuery] Guid? userId, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        if (await this.DenyUnlessAllowedAsync(db, branchId, ct) is { } denied) return denied;
        return Ok(await new TradeReportQueries(db).AboveMrpSalesAsync(new AboveMrpReportFilter(search, userId, dateFrom, dateTo, branchId), ReportPaging.Screen(page, pageSize), ct));
    }

    [HttpGet("profit-summary")]
    [Authorize(Policy = "Reports.Profit")]
    public async Task<ActionResult<ProfitSummaryDto>> ProfitSummary(
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, [FromQuery] Guid? branchId, CancellationToken ct)
    {
        if (await this.DenyUnlessAllowedAsync(db, branchId, ct) is { } denied) return denied;
        return Ok(await new TradeReportQueries(db).ProfitAsync(new ProfitReportFilter(dateFrom, dateTo, branchId), ct));
    }

    /// <summary>R3c: every selling-price change (replacement or clear) in a date range of at most 92 days (DQ7), newest first. Needs Inventory.Price; company rows only with company-level access,
    /// branch rows only for branches the caller may price (Q11, BR21).</summary>
    [HttpGet("price-changes")]
    [Authorize(Policy = "Inventory.Price")]
    public async Task<ActionResult<PagedResult<PriceChangeRowDto>>> PriceChanges(
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, [FromQuery] Guid? productId, [FromQuery] Guid? categoryId, [FromQuery] Guid? subcategoryId,
        [FromQuery] PriceLevel? level, [FromQuery] Guid? branchId, [FromQuery] string? priceScope, [FromQuery] Guid? userId, [FromQuery] string? source, [FromQuery] Guid? batchId,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        try
        {
            MarginReportQueries.ValidateRange(dateFrom, dateTo);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
        if (level is { } l && !Enum.IsDefined(l)) return BadField("level", "Select a valid price level.");
        if (priceScope is not null && priceScope is not ("company" or "branch")) return BadField("priceScope", "Use company or branch.");
        if (source is not null && source is not ("Manual" or "Bulk" or "Rule")) return BadField("source", "Use Manual, Bulk or Rule.");

        var set = await effectivePermissions.GetCurrentAsync(ct);
        if (branchId is { } branch)
        {
            if (await this.DenyUnlessAllowedAsync(db, branch, ct) is { } denied) return denied;
            if (!set.HasAtBranch("Inventory.Price", branch)) return Problem(statusCode: 403, title: "You are not allowed to see prices for this branch.");
        }
        var permitted = set.PermittedBranches("Inventory.Price");
        var allowed = db.BranchContext.AllowedBranchIds;
        var visible = (permitted is null ? allowed : allowed is null ? permitted : permitted.Intersect(allowed).ToHashSet())?.ToList();

        var filter = new PriceChangeReportFilter(dateFrom!.Value, dateTo!.Value, productId, categoryId, subcategoryId, level, branchId, priceScope, userId, source, batchId);
        return Ok(await new MarginReportQueries(db).PriceChangesAsync(filter, set.HasCompanyLevel("Inventory.Price"), visible, Math.Max(page, 1), Math.Clamp(pageSize, 1, 100), ct));
    }

    /// <summary>R3c: cost variances (landed-cost write-offs and reversals, return gaps) with their total. Same permission and branch scoping as the profit summary.</summary>
    [HttpGet("cost-variances")]
    [Authorize(Policy = "Reports.Profit")]
    public async Task<ActionResult<CostVarianceReportDto>> CostVariances(
        [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, [FromQuery] Guid? branchId, [FromQuery] Guid? productId, [FromQuery] CostVarianceSourceType? sourceType,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        if (await this.DenyUnlessAllowedAsync(db, branchId, ct) is { } denied) return denied;
        return Ok(await new MarginReportQueries(db).CostVariancesAsync(
            new CostVarianceReportFilter(dateFrom, dateTo, branchId, productId, sourceType), Math.Max(page, 1), Math.Clamp(pageSize, 1, 100), ct));
    }

    private ActionResult BadField(string field, string message)
    {
        ModelState.AddModelError(field, message);
        return ValidationProblem(ModelState);
    }
}
