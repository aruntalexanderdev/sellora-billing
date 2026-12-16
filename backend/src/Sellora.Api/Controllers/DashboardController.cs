using Sellora.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Auth;
using Sellora.Domain.Entities;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

[ApiController]
[Route("api/v1/dashboard")]
[Authorize]
public class DashboardController(SelloraDbContext db, IEffectivePermissionService effectivePermissions, BranchContext branchContext, IBusinessClock? businessClock = null) : ControllerBase
{
    private readonly IBusinessClock clock = businessClock ?? new BusinessClock(db);

    [HttpGet]
    [CompanyScopeRead(Permission = "Reports.Sales", RequireAllBranches = true)]
    public async Task<ActionResult<DashboardDto>> Get(CancellationToken ct)
    {
        // Phase 7: sections are shown by effective permission at the working branch. Branch-scoped holders see only their branch's documents:
        // the section's queries run through the Branch filter, which is narrowed to the branches where the code is held.
        var set = await effectivePermissions.GetCurrentAsync(ct);
        var working = branchContext.ActiveBranchId;
        bool Holds(string code) => set.HasCompanyLevel(code) || (working is { } w && set.HasAtBranch(code, w));
        var canViewSales = Holds("Sales.View");
        var canViewPurchases = Holds("Purchase.View");
        // null = company-level grant (no extra narrowing); otherwise only the branches whose roles hold the code.
        var salesBranches = set.PermittedBranches("Sales.View")?.ToArray();
        var purchaseBranches = set.PermittedBranches("Purchase.View")?.ToArray();
        var canViewInventory = Holds("Inventory.View");

        var today = await clock.TodayAsync(working, ct); // #80: the working branch's (else the company's) business date

        DashboardSalesSummaryDto? todaysSales = null;
        decimal? outstandingCustomerDue = null;
        IReadOnlyList<DashboardRecentSaleDto>? recentSales = null;

        if (canViewSales)
        {
            var todaysInvoices = await db.SalesInvoices
                .Where(i => salesBranches == null || salesBranches.Contains(i.BranchId))
                .Where(i => i.Status == SalesStatus.Completed && i.InvoiceDate == today)
                .Select(i => i.GrandTotal)
                .ToListAsync(ct);
            todaysSales = new DashboardSalesSummaryDto(todaysInvoices.Sum(), todaysInvoices.Count);

            outstandingCustomerDue = await db.SalesInvoices
                .Where(i => salesBranches == null || salesBranches.Contains(i.BranchId))
                .Where(i => i.Status == SalesStatus.Completed)
                .Select(i => i.GrandTotal - i.ReturnedAmount - i.PaidAmount < 0 ? 0 : i.GrandTotal - i.ReturnedAmount - i.PaidAmount)
                .SumAsync(ct);

            recentSales = await db.SalesInvoices.Include(i => i.Customer)
                .Where(i => salesBranches == null || salesBranches.Contains(i.BranchId))
                .OrderByDescending(i => i.CreatedAt).Take(5)
                .Select(i => new DashboardRecentSaleDto(i.Id, i.InvoiceNo, i.Customer.Name, i.GrandTotal, i.Status, i.CreatedAt))
                .ToListAsync(ct);
        }

        DashboardPurchaseSummaryDto? todaysPurchases = null;
        IReadOnlyList<DashboardRecentPurchaseDto>? recentPurchases = null;

        if (canViewPurchases)
        {
            var todaysOrders = await db.PurchaseOrders
                .Where(p => purchaseBranches == null || purchaseBranches.Contains(p.BranchId))
                .Where(p => p.Status == PurchaseStatus.Completed && p.PurchaseDate == today)
                .Select(p => p.GrandTotal)
                .ToListAsync(ct);
            todaysPurchases = new DashboardPurchaseSummaryDto(todaysOrders.Sum(), todaysOrders.Count);

            recentPurchases = await db.PurchaseOrders.Include(p => p.Supplier)
                .Where(p => purchaseBranches == null || purchaseBranches.Contains(p.BranchId))
                .OrderByDescending(p => p.CreatedAt).Take(5)
                .Select(p => new DashboardRecentPurchaseDto(p.Id, p.PurchaseNo, p.Supplier.Name, p.GrandTotal, p.Status, p.CreatedAt))
                .ToListAsync(ct);
        }

        decimal? currentStockValue = null;
        IReadOnlyList<DashboardLowStockItemDto>? lowStockItems = null;

        if (canViewInventory)
        {
            // Phase 8: only locations visible under Inventory.View (branch access + permitted branches + company-level locations).
            var visibility = await StockVisibility.LoadForBalancesAsync(db, effectivePermissions, "Inventory.View", ct);
            var scope = visibility.Scope(null);
            currentStockValue = await db.StockItems.Where(s => scope.Contains(s.StockLocationId)).SumAsync(s => s.QuantityOnHand * s.AverageCost, ct);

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

            lowStockItems = items.OrderBy(p => p.QuantityOnHand - p.ReorderLevel).ThenBy(p => p.Name, StringComparer.Ordinal).Take(10).ToList();
        }

        return Ok(new DashboardDto(todaysSales, todaysPurchases, currentStockValue, outstandingCustomerDue, lowStockItems, recentSales, recentPurchases));
    }
}
