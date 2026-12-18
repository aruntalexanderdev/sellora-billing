using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Api.Validation;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Purchasing;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

/// <summary>
/// R3c late landed cost on a received purchase. Posting needs Purchase.Edit at the purchase's branch and reversing needs Purchase.Cancel there (R3c-DQ1, 403); reading needs Purchase.View.
/// Business-rule errors are 400 ProblemDetails with the request field name.
/// </summary>
[ApiController]
[Route("api/v1")]
public class PurchaseCostAdjustmentsController(SelloraDbContext db, IPurchaseCostAdjustmentService service, IEffectivePermissionService effectivePermissions) : ControllerBase
{
    [HttpPost("purchases/{id:guid}/cost-adjustments/preview")]
    [Authorize(Policy = "Purchase.Edit")]
    public async Task<ActionResult<CostAdjustmentPreviewDto>> Preview(Guid id, CostAdjustmentRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (await DenyUnlessAtBranchAsync(await PurchaseBranchAsync(id, ct), "Purchase.Edit", ct) is { } denied) return denied;
        try
        {
            var preview = await service.PreviewAsync(id, ToInput(request, null), ct);
            if (preview is null) return NotFound();
            return Ok(new CostAdjustmentPreviewDto(preview.Total, preview.Capitalised, preview.Variance, preview.Lines.Select(l => new CostAdjustmentPreviewLineDto(
                l.PurchaseOrderLineId, l.ProductId, l.ProductName, l.PurchaseBatchId, l.InternalBatchNo, l.Allocated, l.PurchasedBaseQty, l.RemainingBaseQty,
                l.UnitCostBefore, l.Increment, l.Capitalised, l.Variance)).ToList()));
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }
    }

    [HttpPost("purchases/{id:guid}/cost-adjustments")]
    [Authorize(Policy = "Purchase.Edit")]
    public async Task<ActionResult<CostAdjustmentDetailDto>> Create(Guid id, CostAdjustmentRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        if (await DenyUnlessAtBranchAsync(await PurchaseBranchAsync(id, ct), "Purchase.Edit", ct) is { } denied) return denied;
        try
        {
            var adjustment = await service.CreateAsync(id, ToInput(request, key ?? request.IdempotencyKey), CurrentUserId(), ct);
            if (adjustment is null) return NotFound();
            return Created($"api/v1/purchase-cost-adjustments/{adjustment.Id}", await LoadDetailAsync(adjustment.Id, ct));
        }
        catch (DomainValidationException ex) when (ex.Field == "Status")
        {
            return Problem(statusCode: 400, title: ex.Message);
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }
    }

    [HttpGet("purchases/{id:guid}/cost-adjustments")]
    [Authorize(Policy = "Purchase.View")]
    [CompanyScopeRead]
    public async Task<ActionResult<IReadOnlyList<CostAdjustmentListItemDto>>> ListForPurchase(Guid id, CancellationToken ct)
    {
        if (await PurchaseBranchAsync(id, ct) is null) return NotFound();
        return Ok((await ListAsync(new CostAdjustmentFilter(id, null, null, null, null), 1, 100, ct)).Items);
    }

    [HttpGet("purchase-cost-adjustments")]
    [Authorize(Policy = "Purchase.View")]
    [CompanyScopeRead]
    public async Task<ActionResult<PagedResult<CostAdjustmentListItemDto>>> List(
        [FromQuery] Guid? purchaseId, [FromQuery] DateOnly? dateFrom, [FromQuery] DateOnly? dateTo, [FromQuery] PurchaseCostAdjustmentKind? kind, [FromQuery] Guid? branchId,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        if (await this.DenyUnlessAllowedAsync(db, branchId, ct) is { } denied) return denied;
        return Ok(await ListAsync(new CostAdjustmentFilter(purchaseId, dateFrom, dateTo, kind, branchId), Math.Max(page, 1), Math.Clamp(pageSize, 1, 100), ct));
    }

    [HttpGet("purchase-cost-adjustments/{adjId:guid}")]
    [Authorize(Policy = "Purchase.View")]
    [CompanyScopeRead]
    public async Task<ActionResult<CostAdjustmentDetailDto>> Get(Guid adjId, CancellationToken ct)
    {
        var detail = await LoadDetailAsync(adjId, ct);
        return detail is null ? NotFound() : Ok(detail);
    }

    [HttpPost("purchase-cost-adjustments/{adjId:guid}/reverse")]
    [Authorize(Policy = "Purchase.Cancel")]
    public async Task<ActionResult<CostAdjustmentDetailDto>> Reverse(Guid adjId, ReverseCostAdjustmentRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        var branchId = await db.PurchaseCostAdjustments.AsNoTracking().Where(a => a.Id == adjId).Select(a => (Guid?)a.BranchId).SingleOrDefaultAsync(ct);
        if (await DenyUnlessAtBranchAsync(branchId, "Purchase.Cancel", ct) is { } denied) return denied;
        try
        {
            var reversal = await service.ReverseAsync(adjId, request.Reason, CurrentUserId(), ct);
            if (reversal is null) return NotFound();
            return Created($"api/v1/purchase-cost-adjustments/{reversal.Id}", await LoadDetailAsync(reversal.Id, ct));
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }
    }

    private sealed record CostAdjustmentFilter(Guid? PurchaseId, DateOnly? DateFrom, DateOnly? DateTo, PurchaseCostAdjustmentKind? Kind, Guid? BranchId);

    private IQueryable<PurchaseCostAdjustment> Scoped()
    {
        var query = db.PurchaseCostAdjustments.AsNoTracking().AsQueryable();
        if (db.BranchContext.ReadBranchIds is { } read)
        {
            var ids = read.ToList();
            query = query.Where(a => ids.Contains(a.BranchId));
        }
        return query;
    }

    private async Task<PagedResult<CostAdjustmentListItemDto>> ListAsync(CostAdjustmentFilter f, int page, int pageSize, CancellationToken ct)
    {
        var query = Scoped();
        if (f.PurchaseId is { } purchaseId) query = query.Where(a => a.PurchaseOrderId == purchaseId);
        if (f.BranchId is { } branchId) query = query.Where(a => a.BranchId == branchId);
        if (f.Kind is { } kind) query = query.Where(a => a.Kind == kind);
        if (f.DateFrom is { } from) query = query.Where(a => a.AdjustmentDate >= from);
        if (f.DateTo is { } to) query = query.Where(a => a.AdjustmentDate <= to);

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.AdjustmentNo).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(a => new
            {
                a.Id, a.AdjustmentNo, a.Kind, a.PurchaseOrderId, a.AdjustmentDate, a.Reason, a.TotalAmount, a.CapitalisedAmount, a.VarianceAmount, a.ReversesAdjustmentId, a.ReversedAt,
                a.BranchId, a.CreatedAt, a.CreatedByUserId,
            }).ToListAsync(ct);
        var purchaseNos = await PurchaseNosAsync(rows.Select(r => r.PurchaseOrderId).Distinct().ToList(), ct);
        var users = await UserNamesAsync(rows.Select(r => r.CreatedByUserId).Distinct().ToList(), ct);
        var items = rows.Select(r => new CostAdjustmentListItemDto(
            r.Id, r.AdjustmentNo, r.Kind, r.PurchaseOrderId, purchaseNos.GetValueOrDefault(r.PurchaseOrderId) ?? "", r.AdjustmentDate, r.Reason, r.TotalAmount, r.CapitalisedAmount,
            r.VarianceAmount, r.ReversesAdjustmentId, r.ReversedAt, r.BranchId, users.GetValueOrDefault(r.CreatedByUserId) ?? "", r.CreatedAt)).ToList();
        return new PagedResult<CostAdjustmentListItemDto>(items, total, page, pageSize);
    }

    private async Task<CostAdjustmentDetailDto?> LoadDetailAsync(Guid id, CancellationToken ct)
    {
        var adjustment = await Scoped().Include(a => a.Lines).SingleOrDefaultAsync(a => a.Id == id, ct);
        if (adjustment is null) return null;

        var purchaseNo = (await PurchaseNosAsync([adjustment.PurchaseOrderId], ct)).GetValueOrDefault(adjustment.PurchaseOrderId) ?? "";
        var users = await UserNamesAsync([adjustment.CreatedByUserId], ct);
        var batchIds = adjustment.Lines.Select(l => l.PurchaseBatchId).Distinct().ToList();
        var batchNos = (await db.PurchaseBatches.IgnoreQueryFilters([BranchQueryFilter.Name]).AsNoTracking().Where(b => batchIds.Contains(b.Id)).Select(b => new { b.Id, b.BatchSequence }).ToListAsync(ct))
            .ToDictionary(b => b.Id, b => PurchaseBatch.FormatInternalBatchNo(b.BatchSequence));
        var productIds = adjustment.Lines.Select(l => l.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var charges = await db.PurchaseCharges.AsNoTracking().Include(c => c.Allocations).Where(c => c.CostAdjustmentId == id).OrderBy(c => c.SortOrder).ToListAsync(ct);

        return new CostAdjustmentDetailDto(
            adjustment.Id, adjustment.AdjustmentNo, adjustment.Kind, adjustment.PurchaseOrderId, purchaseNo, adjustment.AdjustmentDate, adjustment.Reason, adjustment.TotalAmount,
            adjustment.CapitalisedAmount, adjustment.VarianceAmount, adjustment.ReversesAdjustmentId, adjustment.ReversedAt, adjustment.BranchId,
            users.GetValueOrDefault(adjustment.CreatedByUserId) ?? "", adjustment.CreatedAt,
            charges.Select(c => new PurchaseChargeDto(c.Id, c.ChargeTypeId, c.ChargeTypeName, c.Amount, c.OriginalAmount, c.AllocationBasis, c.SupplierBillRef, adjustment.Id, adjustment.AdjustmentNo,
                c.Allocations.Select(a => new PurchaseChargeAllocationDto(a.PurchaseOrderLineId, a.Amount, a.OriginalAmount)).ToList())).ToList(),
            adjustment.Lines.OrderBy(l => l.PurchaseBatchId).ThenBy(l => l.StockLocationId == null).Select(l => new CostAdjustmentLineDto(
                l.Id, l.PurchaseOrderLineId, l.PurchaseBatchId, batchNos.GetValueOrDefault(l.PurchaseBatchId), l.ProductId, products.GetValueOrDefault(l.ProductId) ?? "", l.StockLocationId,
                l.AllocatedAmount, l.BaseQty, l.UnitCostBefore, l.UnitCostAfter, l.ValueChange)).ToList());
    }

    private async Task<Dictionary<Guid, string>> PurchaseNosAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        await db.PurchaseOrders.IgnoreQueryFilters([BranchQueryFilter.Name]).AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.PurchaseNo, ct);

    private async Task<Dictionary<Guid, string>> UserNamesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        (await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.FirstName, u.LastName }).ToListAsync(ct))
            .ToDictionary(u => u.Id, u => $"{u.FirstName} {u.LastName}");

    private async Task<Guid?> PurchaseBranchAsync(Guid purchaseId, CancellationToken ct) =>
        await db.PurchaseOrders.AsNoTracking().Where(p => p.Id == purchaseId).Select(p => (Guid?)p.BranchId).SingleOrDefaultAsync(ct);

    // DQ1: the permission is checked at the document's branch, not just at the working branch. An unknown purchase is left to the service (404).
    private async Task<ActionResult?> DenyUnlessAtBranchAsync(Guid? branchId, string code, CancellationToken ct)
    {
        if (branchId is not { } branch) return null;
        var set = await effectivePermissions.GetCurrentAsync(ct);
        return set.HasAtBranch(code, branch) ? null : Problem(statusCode: 403, title: $"You need the {code} permission at this purchase's branch.");
    }

    private static CostAdjustmentInput ToInput(CostAdjustmentRequest r, string? key) =>
        new(r.AdjustmentDate, r.Reason, (r.Charges ?? []).Select(c => new CostAdjustmentChargeInput(c.ChargeTypeId ?? Guid.Empty, c.Amount, c.AllocationBasis, c.SupplierBillRef)).ToList(), key);

    private ActionResult Invalid(DomainValidationException ex)
    {
        foreach (var error in ex.Errors) ModelState.AddModelError(error.Field, error.Message);
        return ValidationProblem(ModelState);
    }

    private Guid CurrentUserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
}
