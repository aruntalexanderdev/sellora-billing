using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Sellora.Api.Ai;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;

namespace Sellora.Api.Controllers;

/// <summary>
/// AI text assist for company users (BR1-BR10, D4). The browser never talks to a provider: every call goes through here. Nothing is saved by these
/// endpoints (BR1); the form saves the accepted text through its own endpoint.
/// </summary>
[ApiController]
[Route("api/v1/ai")]
[Authorize]
public class AiController(IAiAssistService assist, IEffectivePermissionService permissions) : ControllerBase
{
    public const string AssistPermission = "Ai.Assist";

    /// <summary>Fails closed: the response always says whether the icons may be shown and why not.</summary>
    [HttpGet("capabilities")]
    public async Task<ActionResult<AiCapabilitiesDto>> Capabilities(CancellationToken ct)
    {
        AiCapabilities c;
        try
        {
            var set = await permissions.GetCurrentAsync(ct);
            var hasPermission = set.HasCompanyLevel(AssistPermission) || set.BranchCodes.Values.Any(codes => codes.Contains(AssistPermission));
            c = await assist.GetCapabilitiesAsync(hasPermission, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fails closed (BR3, D6): a permission lookup problem never breaks the form.
            c = new AiCapabilities(false, AiVoiceMode.Off, [], [], 0, AiUnavailableReasons.NotConfigured);
        }
        return Ok(new AiCapabilitiesDto(c.TextAssist, c.VoiceMode, c.Languages, c.Modes, c.MaxInputLength, c.UnavailableReason));
    }

    [HttpPost("text/improve")]
    [Authorize(Policy = AssistPermission)]
    [EnableRateLimiting(AiRateLimit.PolicyName)]
    public async Task<ActionResult<ImproveTextResponse>> Improve(ImproveTextRequest request, CancellationToken ct)
    {
        if (request.Mode is null) throw new DomainValidationException("mode", "Choose what AI should do.");
        var result = await assist.ImproveAsync(new AiImproveInput(request.Text ?? string.Empty, request.Mode.Value, request.SourceLanguage, request.MaxLength), ct);
        return Ok(new ImproveTextResponse(result.Suggestion, result.Changed, result.Warnings, result.DetectedLanguage));
    }
}
