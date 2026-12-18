using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

/// <summary>R3c-DQ10: purchase charge types. Anyone who can view purchases reads them (the purchase form's charge picker); writes need Masters.Edit. <c>Other</c> is fixed.</summary>
[ApiController]
[Route("api/v1/purchase-charge-types")]
public class PurchaseChargeTypesController(SelloraDbContext db, IPurchaseChargeTypeService service) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = "Purchase.View")]
    public async Task<ActionResult<IReadOnlyList<PurchaseChargeTypeDto>>> List([FromQuery] bool includeInactive = false, CancellationToken ct = default)
    {
        var rows = await db.PurchaseChargeTypes.AsNoTracking().Where(t => includeInactive || t.IsActive).OrderBy(t => t.SortOrder).ThenBy(t => t.Name).ToListAsync(ct);
        return Ok(rows.Select(ToDto).ToList());
    }

    [HttpPost]
    [Authorize(Policy = "Masters.Edit")]
    public async Task<ActionResult<PurchaseChargeTypeDto>> Create(SavePurchaseChargeTypeRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        try
        {
            var type = await service.CreateAsync(request.Code, request.Name, request.SortOrder, ct);
            return Created($"api/v1/purchase-charge-types/{type.Id}", ToDto(type));
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "Masters.Edit")]
    public async Task<ActionResult<PurchaseChargeTypeDto>> Update(Guid id, SavePurchaseChargeTypeRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        try
        {
            var type = await service.UpdateAsync(id, request.Code, request.Name, request.IsActive, request.SortOrder, ct);
            return type is null ? NotFound() : Ok(ToDto(type));
        }
        catch (DomainValidationException ex)
        {
            return Invalid(ex);
        }
    }

    private ActionResult Invalid(DomainValidationException ex)
    {
        foreach (var error in ex.Errors) ModelState.AddModelError(error.Field, error.Message);
        return ValidationProblem(ModelState);
    }

    private static PurchaseChargeTypeDto ToDto(PurchaseChargeType t) => new(t.Id, t.Code, t.Name, t.IsSystem, t.IsActive, t.SortOrder);
}
