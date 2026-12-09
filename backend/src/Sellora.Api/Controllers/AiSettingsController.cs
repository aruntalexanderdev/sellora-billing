using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

/// <summary>Company AI switch (BR9, BR10, D12, D14): on/off with consent, voice mode, optional monthly caps. Companies cannot pick or create connections.</summary>
[ApiController]
[Route("api/v1/settings/ai")]
[Authorize(Policy = "Masters.View")]
public class AiSettingsController(IAiSettingsService settings, SelloraDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<AiSettingsDto>> Get(CancellationToken ct) => Ok(await ToDtoAsync(await settings.GetAsync(ct), ct));

    [HttpPut]
    [Authorize(Policy = "Masters.Edit")]
    public async Task<ActionResult<AiSettingsDto>> Update(UpdateAiSettingsRequest request, CancellationToken ct)
    {
        var actor = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
        var view = await settings.UpdateAsync(
            new UpdateAiSettingsInput(request.IsEnabled, request.VoiceMode, request.MonthlyRequestCap, request.MonthlyTokenCap, request.ConsentAccepted),
            actor, HttpContext.TraceIdentifier, ct);
        return Ok(await ToDtoAsync(view, ct));
    }

    private async Task<AiSettingsDto> ToDtoAsync(AiSettingsView v, CancellationToken ct)
    {
        string? name = null;
        if (v.EnabledByUserId is { } uid)
        {
            var u = await db.Users.AsNoTracking().Where(x => x.Id == uid).Select(x => new { x.FirstName, x.LastName }).SingleOrDefaultAsync(ct);
            name = u is null ? null : $"{u.FirstName} {u.LastName}".Trim();
        }
        return new AiSettingsDto(v.IsEnabled, v.VoiceMode, v.MonthlyRequestCap, v.MonthlyTokenCap, v.EnabledAt, name, v.RequestsThisMonth, v.ProviderConfigured, v.DeploymentEnabled);
    }
}
