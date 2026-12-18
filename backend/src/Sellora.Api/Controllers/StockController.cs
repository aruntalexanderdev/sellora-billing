using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Api.Reports;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Api.Controllers;

[ApiController]
[Route("api/v1/stock")]
[Authorize(Policy = "Inventory.View")]
public class StockController(SelloraDbContext db, IEffectivePermissionService effectivePermissions, ITaxResolver taxResolver) : ControllerBase
{
    [HttpGet("overview")]
    [CompanyScopeRead]
    public async Task<ActionResult<PagedResult<StockOverviewItemDto>>> Overview(
        [FromQuery] string? search, [FromQuery] string? category, [FromQuery] Guid? unitId, [FromQuery] StockStatus? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] Guid? stockLocationId = null, CancellationToken ct = default,
        [FromQuery] Guid? categoryId = null, [FromQuery] Guid? subcategoryId = null)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        // Phase 8: quantities are summed per product over the visible locations (or the one requested); value is the sum of qty x average cost.
        // R1: balance visibility (own branch only; company-level locations only in an all-branch member's Company view), and the Company view
        // is branch-wise (one row per product and branch, StockReportQueries).
        var visibility = await StockVisibility.LoadForBalancesAsync(db, effectivePermissions, "Inventory.View", ct);
        if (visibility.DenyUnlessVisible(this, stockLocationId) is { } denied) return denied;
        var filter = new StockReportFilter(search, category, categoryId, subcategoryId, status, stockLocationId, unitId);
        return Ok(await new StockReportQueries(db).OverviewAsync(visibility, filter, page, pageSize, ct));
    }

    /// <summary>R3a (OQ11): audited correction of a batch's MRP. Saved invoices keep their snapshot. Returns the batch as Stock Details shows it.</summary>
    [HttpPut("batches/{batchId:guid}/mrp")]
    [Authorize(Policy = "Inventory.Price")]
    public async Task<ActionResult<StockBatchDto>> CorrectBatchMrp(Guid batchId, CorrectBatchMrpRequest request, [FromServices] IStockAdjustmentService adjustments, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        // The batch must live (origin or remaining balance) in a location the caller may see; otherwise 404 (no existence leak).
        var visibility = await StockVisibility.LoadAsync(db, effectivePermissions, "Inventory.View", ct);
        var visibleIds = visibility.Ids.ToList();
        var visible = await db.PurchaseBatches.AsNoTracking().Where(b => b.Id == batchId
                && (visibleIds.Contains(b.OriginStockLocationId)
                    || db.BatchLocationBalances.Any(x => x.PurchaseBatchId == b.Id && visibleIds.Contains(x.StockLocationId))))
            .Select(b => (Guid?)b.ProductId).SingleOrDefaultAsync(ct);
        if (visible is not { } productId) return NotFound();

        try
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
            if (await adjustments.CorrectBatchMrpAsync(batchId, new CorrectBatchMrpInput(request.ProductUnitId!.Value, request.Mrp, request.Reason), userId, HttpContext.TraceIdentifier, ct) is null) return NotFound();
        }
        catch (DomainValidationException ex)
        {
            foreach (var error in ex.Errors) ModelState.AddModelError(error.Field, error.Message);
            return ValidationProblem(ModelState);
        }

        var dto = (await LoadBatchDtosAsync(productId, visibility, visibleIds, batchId, ct)).SingleOrDefault();
        return dto is null ? NotFound() : Ok(dto);
    }

    /// <summary>Which sales drew stock from this batch, and how much. Needs Sales.View as well, since it lists invoices.</summary>
    [HttpGet("batches/{batchId:guid}/consumptions")]
    [Authorize(Policy = "Sales.View")]
    public async Task<ActionResult<IReadOnlyList<BatchConsumptionDto>>> BatchConsumptions(Guid batchId, CancellationToken ct)
    {
        // Phase 01 (G6): the batch must live (origin or remaining balance) in a location the caller may see; otherwise 404 (no existence leak).
        var visibility = await StockVisibility.LoadAsync(db, effectivePermissions, "Inventory.View", ct);
        var visibleIds = visibility.Ids.ToList();
        var batchVisible = await db.PurchaseBatches.AnyAsync(b => b.Id == batchId
            && (visibleIds.Contains(b.OriginStockLocationId)
                || db.BatchLocationBalances.Any(x => x.PurchaseBatchId == b.Id && visibleIds.Contains(x.StockLocationId))), ct);
        if (!batchVisible) return NotFound();

        var rows = await db.SalesInvoiceLineBatchConsumptions
            .Where(c => c.PurchaseBatchId == batchId)
            .OrderBy(c => c.SalesInvoiceLine.SalesInvoice.CreatedAt)
            .Select(c => new BatchConsumptionDto(
                c.SalesInvoiceLine.SalesInvoiceId, c.SalesInvoiceLine.SalesInvoice.InvoiceNo, c.SalesInvoiceLine.SalesInvoice.InvoiceDate,
                c.SalesInvoiceLine.SalesInvoice.Status, c.SalesInvoiceLine.Product.Name,
                c.QtyBaseUnits, c.ReturnedQtyBaseUnits, c.UnitCost))
            .ToListAsync(ct);
        return Ok(rows);
    }

    [HttpGet("{productId:guid}")]
    public async Task<ActionResult<StockDetailDto>> Detail(Guid productId, CancellationToken ct = default, [FromQuery] Guid? stockLocationId = null)
    {
        var product = await db.Products.Include(p => p.BaseUnit)
            .SingleOrDefaultAsync(p => p.Id == productId, ct);
        if (product is null) return NotFound();

        var visibility = await StockVisibility.LoadForBalancesAsync(db, effectivePermissions, "Inventory.View", ct);
        if (visibility.DenyUnlessVisible(this, stockLocationId) is { } denied) return denied;
        var scope = visibility.Scope(stockLocationId);

        // Phase 8: one row per (location, product). Total = sum of this one product's quantity over the scope; per-location rows alongside.
        var locationRows = (await visibility.BalancesAsync(db, [productId], scope, ct)).GetValueOrDefault(productId) ?? [];
        var qty = locationRows.Sum(r => r.Qty);
        var stockValue = locationRows.Sum(r => r.Value);
        var avgCost = StockVisibility.WeightedAverage(qty, stockValue, locationRows.Count == 0 ? 0m : locationRows.Max(r => r.AvgCost));

        var movementRows = await db.StockMovements.Include(m => m.User)
            .Where(m => m.ProductId == productId && scope.Contains(m.StockLocationId))
            .OrderByDescending(m => m.OccurredAt)
            .Select(m => new
            {
                m.Id, m.OccurredAt, m.Type, m.QuantityBaseUnits, m.StockLocationId, m.ReferenceId, m.ReferenceType, m.ReferenceNo,
                UserName = m.User.FirstName + " " + m.User.LastName, m.Notes,
                m.PurchaseBatchId, BatchSequence = m.PurchaseBatch != null ? m.PurchaseBatch.BatchSequence : (long?)null,
                m.ReasonCode, m.EnteredQuantity, m.EnteredProductUnitId, m.EnteredUnitCode, m.ConversionFactorSnapshot,
                EnteredDecimalPlaces = m.EnteredProductUnit != null ? m.EnteredProductUnit.Unit.DecimalPlaces : (int?)null,
            })
            .ToListAsync(ct);
        var movements = movementRows.Select(m => new StockMovementDto(
            m.Id, m.OccurredAt, m.Type, m.QuantityBaseUnits, m.ReferenceType, m.ReferenceNo, m.UserName, m.Notes,
            m.PurchaseBatchId, m.BatchSequence is { } seq ? PurchaseBatch.FormatInternalBatchNo(seq) : null,
            m.ReasonCode, m.EnteredQuantity, m.EnteredProductUnitId, m.EnteredUnitCode, m.ConversionFactorSnapshot, m.EnteredDecimalPlaces, product.BaseUnit.DecimalPlaces,
            m.StockLocationId, visibility.Code(m.StockLocationId), visibility.Name(m.StockLocationId), m.ReferenceId)).ToList();

        var batches = await LoadBatchDtosAsync(productId, visibility, scope, null, ct);

        var breakdown = (await BreakdownUnits.LoadAsync(db, [productId], ct)).GetValueOrDefault(productId) ?? [];
        var subcategoryName = product.SubcategoryId is { } subId
            ? await db.ProductSubcategories.Where(s => s.Id == subId).Select(s => s.Name).FirstOrDefaultAsync(ct)
            : null;

        var taxes = await SalesTaxLookup.ForCompanyAsync(db, taxResolver, [product.Id], ct);

        // R3b: in a single-branch view the status uses the active branch's own level when it has one; the Company view (all branches) keeps the product level (DQ4).
        var reorderLevel = product.ReorderLevel;
        var reorderSource = ReorderLevelSource.Company;
        if (!db.BranchContext.IsCompanyScope && db.BranchContext.ActiveBranchId is { } levelBranch
            && await db.ProductBranchSettings.AsNoTracking().Where(s => s.ProductId == productId && s.BranchId == levelBranch).Select(s => s.ReorderLevel).FirstOrDefaultAsync(ct) is { } branchLevel)
        {
            reorderLevel = branchLevel;
            reorderSource = ReorderLevelSource.Branch;
        }

        return Ok(new StockDetailDto(
            product.Id, product.Sku, product.Name, product.Category, product.BaseUnit.ShortCode, SalesTaxLookup.Label(taxes, product.Id),
            qty, avgCost, stockValue, reorderLevel, StockStatusCalculator.Calculate(qty, reorderLevel),
            movements, batches, locationRows, product.BaseUnit.DecimalPlaces, breakdown,
            product.CategoryId, subcategoryName, reorderSource));
    }

    private async Task<List<StockBatchDto>> LoadBatchDtosAsync(Guid productId, StockVisibility visibility, List<Guid> scope, Guid? onlyBatchId, CancellationToken ct)
    {
        // Documented "Branch"-filter bypass (D7): the batch's source reference (PO / adjustment number) is company-internal
        // traceability; a batch bought at another branch must not turn into a null/"Adjustment" label for a restricted user.
        var batchRows = await db.PurchaseBatches.IgnoreQueryFilters([BranchQueryFilter.Name])
            .Where(b => b.ProductId == productId && (onlyBatchId == null || b.Id == onlyBatchId)
                && (scope.Contains(b.OriginStockLocationId) || db.BatchLocationBalances.Any(x => x.PurchaseBatchId == b.Id && scope.Contains(x.StockLocationId))))
            .OrderByDescending(b => b.CreatedAt)
            .Select(b => new
            {
                b.Id, b.CreatedAt, b.BatchSequence, b.SupplierBatchNumber, b.ReceivedDate,
                b.PurchasedBaseQty, b.RemainingBaseQty, b.UnitCost,
                IsPurchase = b.PurchaseOrderLineId != null,
                RefNo = b.PurchaseOrderLineId != null ? b.PurchaseOrderLine!.PurchaseOrder.PurchaseNo : b.StockAdjustment!.AdjustmentNo,
                PurchaseOrderId = b.PurchaseOrderLineId != null ? b.PurchaseOrderLine!.PurchaseOrderId : (Guid?)null,
                b.PurchaseOrderLineId,
                b.StockAdjustmentId,
                b.Mrp, b.MrpUnitFactor,
            })
            .ToListAsync(ct);

        // Per-batch remainders at the scoped locations (the batch total can span locations once stock moves between them).
        var balanceRows = await db.BatchLocationBalances.AsNoTracking()
            .Where(x => x.ProductId == productId && scope.Contains(x.StockLocationId))
            .Select(x => new { x.PurchaseBatchId, x.StockLocationId, x.RemainingBaseQty })
            .ToListAsync(ct);
        var balancesByBatch = balanceRows.GroupBy(x => x.PurchaseBatchId).ToDictionary(g => g.Key, g => g
            .Select(x => new StockBatchLocationDto(x.StockLocationId, visibility.Code(x.StockLocationId) ?? "", visibility.Name(x.StockLocationId) ?? "", x.RemainingBaseQty))
            .OrderBy(x => x.Code, StringComparer.Ordinal).ToList());

        return batchRows.Select(b => new StockBatchDto(
            b.Id, b.CreatedAt, b.IsPurchase ? "Purchase" : "Adjustment", b.RefNo,
            b.PurchasedBaseQty, balancesByBatch.TryGetValue(b.Id, out var at) ? at.Sum(x => x.Qty) : 0m, b.UnitCost,
            PurchaseBatch.FormatInternalBatchNo(b.BatchSequence), b.SupplierBatchNumber, b.ReceivedDate,
            b.PurchaseOrderId, b.PurchaseOrderLineId, b.StockAdjustmentId,
            balancesByBatch.GetValueOrDefault(b.Id), b.Mrp, b.MrpUnitFactor)).ToList();
    }
}
