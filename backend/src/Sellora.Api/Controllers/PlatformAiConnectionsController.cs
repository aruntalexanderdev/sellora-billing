using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;

namespace Sellora.Api.Controllers;

/// <summary>
/// Platform AI provider connections (D11, D14): provider, model, key, limits, test. Platform session + Platform.Admin only. The API key is accepted on
/// create/update and never returned (only <c>hasApiKey</c> and a 4-character hint).
/// </summary>
[ApiController]
[Route("api/v1/platform/ai")]
[PlatformEndpoint]
[Authorize(Policy = PlatformPolicies.Admin)]
public class PlatformAiConnectionsController(IAiConnectionService connections) : ControllerBase
{
    [HttpGet("status")]
    public ActionResult<AiPlatformStatusDto> Status()
    {
        var s = connections.GetStatus();
        return Ok(new AiPlatformStatusDto(s.DeploymentEnabled, s.AllowCustomEndpoints, s.KeyRingProtected));
    }

    [HttpGet("connections")]
    public async Task<ActionResult<IReadOnlyList<AiConnectionDto>>> List(CancellationToken ct) =>
        Ok((await connections.ListAsync(ct)).Select(ToDto).ToList());

    [HttpGet("connections/{id:guid}")]
    public async Task<ActionResult<AiConnectionDto>> Get(Guid id, CancellationToken ct) =>
        await connections.GetAsync(id, ct) is { } c ? Ok(ToDto(c)) : NotFound();

    [HttpPost("connections")]
    public async Task<ActionResult<AiConnectionDto>> Create(CreateAiConnectionRequest request, CancellationToken ct)
    {
        var created = await connections.CreateAsync(
            new UpsertAiConnectionInput(request.Name ?? string.Empty, request.ProviderType, request.Capability, request.EndpointUrl, request.ModelName ?? string.Empty,
                request.ApiKey, request.TimeoutSeconds, request.MaxConcurrentRequests, request.IsEnabled, request.IsDefault),
            ActorId(), HttpContext.TraceIdentifier, ct);
        return Created($"/api/v1/platform/ai/connections/{created.Id}", ToDto(created));
    }

    /// <summary>409 (via <c>DbUpdateConcurrencyException</c>) when <c>version</c> is stale.</summary>
    [HttpPut("connections/{id:guid}")]
    public async Task<ActionResult<AiConnectionDto>> Update(Guid id, UpdateAiConnectionRequest request, CancellationToken ct)
    {
        var updated = await connections.UpdateAsync(id,
            new UpsertAiConnectionInput(request.Name ?? string.Empty, request.ProviderType, request.Capability, request.EndpointUrl, request.ModelName ?? string.Empty,
                request.ApiKey, request.TimeoutSeconds, request.MaxConcurrentRequests, request.IsEnabled, request.IsDefault, request.Version),
            ActorId(), HttpContext.TraceIdentifier, ct);
        return updated is null ? NotFound() : Ok(ToDto(updated));
    }

    [HttpPost("connections/{id:guid}/test")]
    public async Task<ActionResult<AiConnectionTestDto>> Test(Guid id, CancellationToken ct) =>
        await connections.TestAsync(id, ActorId(), HttpContext.TraceIdentifier, ct) is { } r ? Ok(new AiConnectionTestDto(r.Ok, r.LatencyMs, r.Error)) : NotFound();

    private Guid ActorId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);

    private static AiConnectionDto ToDto(AiProviderConnection c) => new(
        c.Id, c.Name, c.ProviderType, c.Capability, c.EndpointUrl, c.ModelName, !string.IsNullOrEmpty(c.ApiKeyProtected), c.ApiKeyHint,
        c.TimeoutSeconds, c.MaxConcurrentRequests, c.IsEnabled, c.IsDefault, c.LastTestedAt, c.LastTestResult, c.LastLatencyMs, c.LastError, c.LastErrorAt,
        c.CreatedAt, c.UpdatedAt, c.Version);
}
