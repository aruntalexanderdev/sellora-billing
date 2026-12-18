using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Pricing;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

/// <summary>
/// R3c bulk price runs. Preview saves the run (no price is written); only its creator reads its lines and applies it. The scope of a run (company, or one branch) is checked again at
/// preview and at apply: a company run needs company-wide Inventory.Price and membership of every branch, a branch run needs it at that branch (403).
/// </summary>
[ApiController]
[Route("api/v1/pricing/bulk")]
[Authorize(Policy = "Inventory.Price")]
public class PricingBulkController(SelloraDbContext db, IBulkPriceService service, IEffectivePermissionService effectivePermissions) : ControllerBase
{
    private const int MaxPageSize = 100;

    [HttpPost("previews")]
    public async Task<ActionResult<BulkPreviewDto>> Preview(BulkPreviewRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        var f = request.Filters!;
        var input = new BulkPreviewInput(
            request.Level, request.BranchId, request.Method, request.Percent, request.RoundingMode, request.RoundingDirection,
            new BulkFilters(f.CategoryId, f.SubcategoryId, f.Uncategorised, f.SupplierId, f.Search, f.ProductIds), request.Reason);
        try
        {
            var batch = await service.PreviewAsync(input, CurrentUserId(), ct);
            var (counts, flags) = await CountsAsync(batch, ct);
            var page = await LinesAsync(batch.Id, null, null, 1, MaxPageSize, ct);
            return Created($"api/v1/pricing/bulk/{batch.Id}", new BulkPreviewDto(batch.Id, batch.ExpiresAt, counts, flags, page));
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }
        catch (PriceAccessForbiddenException ex)
        {
            return Problem(statusCode: 403, title: ex.Message);
        }
    }

    [HttpGet("previews/{batchId:guid}/lines")]
    public async Task<ActionResult<PagedResult<BulkLineDto>>> Lines(
        Guid batchId, [FromQuery] PriceChangeLineStatus? status, [FromQuery] string? flag, [FromQuery] int page = 1, [FromQuery] int pageSize = MaxPageSize, CancellationToken ct = default)
    {
        if (flag is not null && flag is not ("capped" or "belowCost")) return BadField("flag", "Use capped or belowCost.");
        if (!await db.PriceChangeBatches.AsNoTracking().AnyAsync(b => b.Id == batchId && b.CreatedByUserId == CurrentUserId(), ct)) return NotFound();
        return Ok(await LinesAsync(batchId, status, flag, Math.Max(page, 1), Math.Clamp(pageSize, 1, MaxPageSize), ct));
    }

    [HttpPost("{batchId:guid}/apply")]
    public async Task<ActionResult<BulkApplyResultDto>> Apply(Guid batchId, BulkApplyRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        try
        {
            var result = await service.ApplyAsync(batchId, request.AcknowledgeBelowCost, CurrentUserId(), ct);
            return result is null
                ? NotFound()
                : Ok(new BulkApplyResultDto(result.Applied, result.Stale, result.Unchanged, result.Skipped, result.Failed.Select(f => new BulkFailureDto(f.ProductUnitId, f.Message)).ToList()));
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }
        catch (PriceAccessForbiddenException ex)
        {
            return Problem(statusCode: 403, title: ex.Message);
        }
    }

    /// <summary>The runs the caller may see (company runs need company-wide price access, branch runs access at that branch), newest first.</summary>
    [HttpGet]
    public async Task<ActionResult<PagedResult<BulkBatchDto>>> List([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var query = await VisibleAsync(ct);
        var total = await query.CountAsync(ct);
        var batches = await query.OrderByDescending(b => b.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var users = await UserNamesAsync(batches.Select(b => b.CreatedByUserId).Distinct().ToList(), ct);
        var items = new List<BulkBatchDto>(batches.Count);
        foreach (var b in batches) items.Add(await ToDtoAsync(b, users, ct));
        return Ok(new PagedResult<BulkBatchDto>(items, total, page, pageSize));
    }

    [HttpGet("{batchId:guid}")]
    public async Task<ActionResult<BulkBatchDto>> Get(Guid batchId, CancellationToken ct)
    {
        var batch = await (await VisibleAsync(ct)).SingleOrDefaultAsync(b => b.Id == batchId, ct);
        if (batch is null) return NotFound();
        return Ok(await ToDtoAsync(batch, await UserNamesAsync([batch.CreatedByUserId], ct), ct));
    }

    private async Task<IQueryable<PriceChangeBatch>> VisibleAsync(CancellationToken ct)
    {
        var set = await effectivePermissions.GetCurrentAsync(ct);
        var company = set.HasCompanyLevel("Inventory.Price") && db.BranchContext.AllowedBranchIds is null;
        var permitted = set.PermittedBranches("Inventory.Price"); // null = every branch
        var branches = permitted is null ? null : permitted.ToList();
        var query = db.PriceChangeBatches.AsNoTracking().AsQueryable();
        if (!company) query = query.Where(b => b.BranchId != null);
        if (branches is not null) query = query.Where(b => b.BranchId == null || branches.Contains(b.BranchId.Value));
        return query;
    }

    private async Task<(BulkCountsDto Counts, BulkFlagsDto Flags)> CountsAsync(PriceChangeBatch batch, CancellationToken ct)
    {
        var flags = await db.PriceChangeBatchLines.AsNoTracking().Where(l => l.BatchId == batch.Id)
            .GroupBy(_ => 1).Select(g => new { Capped = g.Count(l => l.CappedAtMrp), Below = g.Count(l => l.BelowCost) }).FirstOrDefaultAsync(ct);
        return (new BulkCountsDto(batch.TotalCount, batch.ChangedCount, batch.UnchangedCount, batch.SkippedCount, batch.AppliedCount, batch.StaleCount, batch.FailedCount),
            new BulkFlagsDto(flags?.Capped ?? 0, flags?.Below ?? 0));
    }

    private async Task<BulkBatchDto> ToDtoAsync(PriceChangeBatch b, IReadOnlyDictionary<Guid, string> users, CancellationToken ct)
    {
        var (counts, flags) = await CountsAsync(b, ct);
        return new BulkBatchDto(b.Id, b.Status, b.Method, b.Percent, b.RoundingMode, b.RoundingDirection, b.PriceLevel, b.BranchId, b.Reason, b.CreatedAt, b.ExpiresAt, b.AppliedAt,
            b.AcknowledgedBelowCost, users.GetValueOrDefault(b.CreatedByUserId) ?? "", counts, flags);
    }

    private async Task<PagedResult<BulkLineDto>> LinesAsync(Guid batchId, PriceChangeLineStatus? status, string? flag, int page, int pageSize, CancellationToken ct)
    {
        var query = db.PriceChangeBatchLines.AsNoTracking().Where(l => l.BatchId == batchId);
        if (status is { } s) query = query.Where(l => l.Status == s);
        if (flag == "capped") query = query.Where(l => l.CappedAtMrp);
        if (flag == "belowCost") query = query.Where(l => l.BelowCost);

        var total = await query.CountAsync(ct);
        var rows = await query
            .Join(db.ProductUnits.AsNoTracking(), l => l.ProductUnitId, u => u.Id, (l, u) => new { Line = l, Unit = u })
            .OrderBy(x => x.Unit.Product.Name).ThenBy(x => x.Unit.ProductId).ThenBy(x => x.Unit.SortOrder)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new
            {
                x.Line.Id, x.Line.ProductId, x.Unit.Product.Sku, x.Unit.Product.Name, x.Line.ProductUnitId, UnitLabel = x.Unit.Label ?? x.Unit.Unit.Name,
                x.Line.OldPrice, x.Line.NewPrice, x.Line.CostPerUnit, x.Line.Mrp, x.Line.MarginPercent, x.Line.CappedAtMrp, x.Line.BelowCost, x.Line.Status, x.Line.Reason,
            }).ToListAsync(ct);
        var items = rows.Select(r => new BulkLineDto(r.Id, r.ProductId, r.Sku, r.Name, r.ProductUnitId, r.UnitLabel, r.OldPrice, r.NewPrice, r.CostPerUnit, r.Mrp, r.MarginPercent,
            r.CappedAtMrp, r.BelowCost, r.Status, r.Reason)).ToList();
        return new PagedResult<BulkLineDto>(items, total, page, pageSize);
    }

    private async Task<Dictionary<Guid, string>> UserNamesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        (await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.FirstName, u.LastName }).ToListAsync(ct))
            .ToDictionary(u => u.Id, u => $"{u.FirstName} {u.LastName}");

    private ActionResult Invalid(DomainValidationException ex)
    {
        foreach (var error in ex.Errors) ModelState.AddModelError(error.Field, error.Message);
        return ValidationProblem(ModelState);
    }

    private ActionResult BadField(string field, string message)
    {
        ModelState.AddModelError(field, message);
        return ValidationProblem(ModelState);
    }

    private Guid CurrentUserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
}
