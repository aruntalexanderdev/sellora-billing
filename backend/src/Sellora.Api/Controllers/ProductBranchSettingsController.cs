using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Api.Controllers;

/// <summary>R3b: per-branch settings of a product (the reorder level). Reads need Inventory.View, writes Inventory.Edit at that branch.</summary>
[ApiController]
[Route("api/v1/products/{productId:guid}/branch-settings")]
public class ProductBranchSettingsController(SelloraDbContext db, IProductBranchSettingService service, IEffectivePermissionService effectivePermissions) : ControllerBase
{
    /// <summary>The accessible, active branches with their own level (null = inherits) and the level the alerts use.</summary>
    [HttpGet]
    [Authorize(Policy = "Inventory.View")]
    public async Task<ActionResult<IReadOnlyList<ProductBranchSettingDto>>> List(Guid productId, CancellationToken ct)
    {
        var product = await db.Products.AsNoTracking().Where(p => p.Id == productId).Select(p => new { p.ReorderLevel }).SingleOrDefaultAsync(ct);
        if (product is null) return NotFound();

        var set = await effectivePermissions.GetCurrentAsync(ct);
        // Only branches the caller can use AND holds Inventory.View at (null = company-wide grant / every allowed branch).
        var visible = set.PermittedBranches("Inventory.View");
        var accessible = db.BranchContext.AllowedBranchIds;
        var allowed = (visible is null ? accessible : accessible is null ? visible : visible.Intersect(accessible).ToHashSet())?.ToList();
        var branches = await db.Branches.AsNoTracking().Where(b => b.IsActive && (allowed == null || allowed.Contains(b.Id)))
            .OrderByDescending(b => b.IsDefault).ThenBy(b => b.Name).Select(b => new { b.Id, b.Code, b.Name }).ToListAsync(ct);
        var settings = await db.ProductBranchSettings.AsNoTracking().Where(s => s.ProductId == productId).ToDictionaryAsync(s => s.BranchId, s => s.ReorderLevel, ct);

        return Ok(branches.Select(b =>
        {
            var own = settings.GetValueOrDefault(b.Id);
            return new ProductBranchSettingDto(b.Id, b.Code, b.Name, own, own ?? product.ReorderLevel, set.HasAtBranch("Inventory.Edit", b.Id));
        }).ToList());
    }

    [HttpPut("{branchId:guid}")]
    [Authorize(Policy = "Inventory.Edit")]
    public async Task<IActionResult> Set(Guid productId, Guid branchId, SetProductBranchSettingRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        try
        {
            // 400 on branchId first (unknown, foreign, inaccessible, inactive), then 403 when usable but without Inventory.Edit there; the service repeats both.
            await BranchRules.EnsureCanUseAsync(db, branchId, requireActive: true, "branchId", ct);
            if (!(await effectivePermissions.GetCurrentAsync(ct)).HasAtBranch("Inventory.Edit", branchId))
            {
                return Problem(statusCode: 403, title: "You are not allowed to change settings for this branch.");
            }
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
            return await service.SetReorderLevelAsync(productId, branchId, request.ReorderLevel, userId, ct) is null ? NotFound() : NoContent();
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
        catch (ProductBranchSettingForbiddenException ex)
        {
            return Problem(statusCode: 403, title: ex.Message);
        }
    }
}
