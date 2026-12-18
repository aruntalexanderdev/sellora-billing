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

/// <summary>R3c markup rules (company level). Reads need Inventory.Price; writes need it company-wide and membership of every branch (R3b-DQ1, enforced by the service: 403).</summary>
[ApiController]
[Route("api/v1/markup-rules")]
[Authorize(Policy = "Inventory.Price")]
public class MarkupRulesController(SelloraDbContext db, IMarkupRuleService service) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<MarkupRuleDto>>> List([FromQuery] Guid? categoryId = null, [FromQuery] bool? active = null, CancellationToken ct = default)
    {
        var query = db.MarkupRules.AsNoTracking().AsQueryable();
        if (categoryId is { } category) query = query.Where(r => r.CategoryId == category);
        if (active is { } isActive) query = query.Where(r => r.IsActive == isActive);
        var rules = await query.OrderBy(r => r.CategoryId).ToListAsync(ct);
        return Ok(await ToDtosAsync(rules, ct));
    }

    [HttpPost]
    public async Task<ActionResult<MarkupRuleDto>> Create(SaveMarkupRuleRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        try
        {
            var rule = await service.CreateAsync(ToInput(request), CurrentUserId(), ct);
            return Created($"api/v1/markup-rules/{rule.Id}", (await ToDtosAsync([rule], ct))[0]);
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

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<MarkupRuleDto>> Update(Guid id, SaveMarkupRuleRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        try
        {
            var rule = await service.UpdateAsync(id, ToInput(request), CurrentUserId(), ct);
            return rule is null ? NotFound() : Ok((await ToDtosAsync([rule], ct))[0]);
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

    /// <summary>Deactivates the rule (rules are never deleted, so audit and history stay).</summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct)
    {
        try
        {
            return await service.DeactivateAsync(id, CurrentUserId(), ct) ? NoContent() : NotFound();
        }
        catch (PriceAccessForbiddenException ex)
        {
            return Problem(statusCode: 403, title: ex.Message);
        }
    }

    private async Task<List<MarkupRuleDto>> ToDtosAsync(IReadOnlyCollection<MarkupRule> rules, CancellationToken ct)
    {
        var categoryIds = rules.Select(r => r.CategoryId).Distinct().ToList();
        var subIds = rules.Where(r => r.SubcategoryId != null).Select(r => r.SubcategoryId!.Value).Distinct().ToList();
        var categories = await db.ProductCategories.AsNoTracking().Where(c => categoryIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var subs = await db.ProductSubcategories.AsNoTracking().Where(s => subIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return rules
            .OrderBy(r => categories.GetValueOrDefault(r.CategoryId), StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.SubcategoryId is null ? "" : subs.GetValueOrDefault(r.SubcategoryId.Value), StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.PriceLevel is null ? -1 : (int)r.PriceLevel)
            .Select(r => new MarkupRuleDto(
                r.Id, r.CategoryId, categories.GetValueOrDefault(r.CategoryId) ?? "", r.SubcategoryId, r.SubcategoryId is { } s ? subs.GetValueOrDefault(s) : null, r.PriceLevel,
                r.MarkupPercent, r.CostBasis, r.RoundingMode, r.RoundingDirection, r.IsActive, r.UpdatedAt))
            .ToList();
    }

    private static MarkupRuleInput ToInput(SaveMarkupRuleRequest r) =>
        new(r.CategoryId!.Value, r.SubcategoryId, r.PriceLevel, r.MarkupPercent, r.RoundingMode, r.RoundingDirection);

    private ActionResult Invalid(DomainValidationException ex)
    {
        foreach (var error in ex.Errors) ModelState.AddModelError(error.Field, error.Message);
        return ValidationProblem(ModelState);
    }

    private Guid CurrentUserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
}
