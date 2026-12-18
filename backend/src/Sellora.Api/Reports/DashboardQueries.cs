using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Api.Reports;

/// <summary>
/// The dashboard's per-widget queries (R4), shared by the deprecated <c>GET /api/v1/dashboard</c> and the widget endpoints so both return the same figures (BR-6).
/// The caller has already checked the widget's permission; each method narrows to the branches where that permission is held (null = company-level, no narrowing),
/// then the Branch query filter applies the active branch / company view as for every other read.
/// </summary>
internal sealed class DashboardQueries(SelloraDbContext db, EffectivePermissionSet set, IEffectivePermissionService effectivePermissions, IBusinessClock clock, Guid? working)
{
    private Guid[]? Branches(string code) => set.PermittedBranches(code)?.ToArray();

    /// <summary>#80: the working branch's (else the company's) business date.</summary>
    private Task<DateOnly> TodayAsync(CancellationToken ct) => clock.TodayAsync(working, ct);

    public async Task<DashboardSalesSummaryDto> TodaysSalesAsync(CancellationToken ct)
    {
        var branches = Branches("Sales.View");
        var today = await TodayAsync(ct);
        var todaysInvoices = await db.SalesInvoices
            .Where(i => branches == null || branches.Contains(i.BranchId))
            .Where(i => i.Status == SalesStatus.Completed && i.InvoiceDate == today)
            .Select(i => i.GrandTotal)
            .ToListAsync(ct);
        return new DashboardSalesSummaryDto(todaysInvoices.Sum(), todaysInvoices.Count);
    }

    public async Task<decimal> OutstandingCustomerDueAsync(CancellationToken ct)
    {
        var branches = Branches("Sales.View");
        return await db.SalesInvoices
            .Where(i => branches == null || branches.Contains(i.BranchId))
            .Where(i => i.Status == SalesStatus.Completed)
            .Select(i => i.GrandTotal - i.ReturnedAmount - i.PaidAmount < 0 ? 0 : i.GrandTotal - i.ReturnedAmount - i.PaidAmount)
            .SumAsync(ct);
    }

    public async Task<IReadOnlyList<DashboardRecentSaleDto>> RecentSalesAsync(CancellationToken ct)
    {
        var branches = Branches("Sales.View");
        return await db.SalesInvoices.Include(i => i.Customer)
            .Where(i => branches == null || branches.Contains(i.BranchId))
            .OrderByDescending(i => i.CreatedAt).Take(5)
            .Select(i => new DashboardRecentSaleDto(i.Id, i.InvoiceNo, i.Customer.Name, i.GrandTotal, i.Status, i.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task<DashboardPurchaseSummaryDto> TodaysPurchasesAsync(CancellationToken ct)
    {
        var branches = Branches("Purchase.View");
        var today = await TodayAsync(ct);
        var todaysOrders = await db.PurchaseOrders
            .Where(p => branches == null || branches.Contains(p.BranchId))
            .Where(p => p.Status == PurchaseStatus.Completed && p.PurchaseDate == today)
            .Select(p => p.GrandTotal)
            .ToListAsync(ct);
        return new DashboardPurchaseSummaryDto(todaysOrders.Sum(), todaysOrders.Count);
    }

    public async Task<IReadOnlyList<DashboardRecentPurchaseDto>> RecentPurchasesAsync(CancellationToken ct)
    {
        var branches = Branches("Purchase.View");
        return await db.PurchaseOrders.Include(p => p.Supplier)
            .Where(p => branches == null || branches.Contains(p.BranchId))
            .OrderByDescending(p => p.CreatedAt).Take(5)
            .Select(p => new DashboardRecentPurchaseDto(p.Id, p.PurchaseNo, p.Supplier.Name, p.GrandTotal, p.Status, p.CreatedAt))
            .ToListAsync(ct);
    }

    public async Task<decimal> CurrentStockValueAsync(CancellationToken ct)
    {
        // Phase 8: only locations visible under Inventory.View (branch access + permitted branches + company-level locations).
        var visibility = await StockVisibility.LoadForBalancesAsync(db, effectivePermissions, "Inventory.View", ct);
        var scope = visibility.Scope(null);
        return await db.StockItems.Where(s => scope.Contains(s.StockLocationId)).SumAsync(s => s.QuantityOnHand * s.AverageCost, ct);
    }

    public async Task<IReadOnlyList<DashboardLowStockItemDto>> LowStockAsync(CancellationToken ct)
    {
        var visibility = await StockVisibility.LoadForBalancesAsync(db, effectivePermissions, "Inventory.View", ct);

        // R3b: each row is compared with its own effective level: COALESCE(the branch's setting, the product level). Branch groups use their branch; the single-branch view the
        // active branch; "Company locations" the product level. The all-branches total is not listed (no sum of branches against one level, DQ4 / AC-19).
        var labels = await BranchLabels.LoadAsync(db, ct);
        var items = new List<DashboardLowStockItemDto>();
        foreach (var group in visibility.Groups(db, labels, null))
        {
            if (group.Kind == StockScopeGroupKind.Total) continue;
            var groupScope = group.LocationIds;
            Guid? levelBranch = group.Kind switch
            {
                StockScopeGroupKind.Branch => group.BranchId,
                StockScopeGroupKind.Ungrouped => db.BranchContext.ActiveBranchId,
                _ => null,
            };
            var products = db.Products.Where(p => p.IsActive);
            if (group.Kind is StockScopeGroupKind.Branch or StockScopeGroupKind.Company)
                products = products.Where(p => db.StockItems.Any(s => s.ProductId == p.Id && groupScope.Contains(s.StockLocationId)));

            var candidates = await products
                .Select(p => new
                {
                    p.Id,
                    p.Name,
                    ReorderLevel = levelBranch == null
                        ? p.ReorderLevel
                        : db.ProductBranchSettings.Where(b => b.ProductId == p.Id && b.BranchId == levelBranch).Select(b => b.ReorderLevel).FirstOrDefault() ?? p.ReorderLevel,
                    BaseUnitLabel = p.BaseUnit.ShortCode,
                    BaseDecimalPlaces = (int)p.BaseUnit.DecimalPlaces,
                    // Summed over this group's visible locations of ONE product; never across products.
                    QuantityOnHand = db.StockItems.Where(s => s.ProductId == p.Id && groupScope.Contains(s.StockLocationId)).Sum(s => s.QuantityOnHand),
                })
                .Where(p => p.QuantityOnHand < p.ReorderLevel)
                .ToListAsync(ct);

            items.AddRange(candidates.Select(p => new DashboardLowStockItemDto(
                p.Id, p.Name, p.BaseUnitLabel, p.QuantityOnHand, p.ReorderLevel,
                StockStatusCalculator.Calculate(p.QuantityOnHand, p.ReorderLevel), p.BaseDecimalPlaces,
                group.Kind == StockScopeGroupKind.Branch ? group.BranchId : null, group.Kind == StockScopeGroupKind.Branch ? group.BranchName : null)));
        }

        return items.OrderBy(p => p.QuantityOnHand - p.ReorderLevel).ThenBy(p => p.Name, StringComparer.Ordinal).Take(10).ToList();
    }

    /// <summary>R4-DQ3: today's Completed invoices (the basis of Today's sales); lines saved above MRP. Excess uses the expression of the R3a report (clamped at 0, price check price first).</summary>
    public async Task<DashboardAboveMrpSummaryDto> AboveMrpSalesTodayAsync(CancellationToken ct)
    {
        var branches = Branches("Reports.Sales");
        var today = await TodayAsync(ct);
        var lines = await db.SalesInvoices
            .Where(i => branches == null || branches.Contains(i.BranchId))
            .Where(i => i.Status == SalesStatus.Completed && i.InvoiceDate == today)
            .SelectMany(i => i.Lines.Where(l => l.AboveMrp), (i, l) => new { InvoiceId = i.Id, Price = l.MrpCheckUnitPrice ?? l.UnitPrice, Mrp = l.Mrp ?? 0m, l.Qty })
            .ToListAsync(ct);
        return new DashboardAboveMrpSummaryDto(
            lines.Count, lines.Select(l => l.InvoiceId).Distinct().Count(), lines.Sum(l => Math.Max(0m, l.Price - l.Mrp) * l.Qty));
    }

    /// <summary>R3c: the month's cost variances to date (net sum and count) in the caller's read scope, narrowed to the branches holding Reports.Profit.</summary>
    public async Task<DashboardCostVarianceSummaryDto> CostVarianceThisMonthAsync(CancellationToken ct)
    {
        var branches = Branches("Reports.Profit");
        var today = await TodayAsync(ct);
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var query = await new MarginReportQueries(db).VarianceQueryAsync(monthStart, today, null, ct);
        if (branches is not null) query = query.Where(v => branches.Contains(v.BranchId));
        var amount = await query.SumAsync(v => (decimal?)v.Amount, ct) ?? 0m;
        var count = await query.CountAsync(ct);
        return new DashboardCostVarianceSummaryDto(amount, count, monthStart, today);
    }
}
