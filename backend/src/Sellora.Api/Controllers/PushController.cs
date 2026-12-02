using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Services;

namespace Sellora.Api.Controllers;

/// <summary>
/// Web Push registration (N5). Authenticated users only: a subscription always belongs to the caller (BR24), so there is no permission. Everything is
/// company-scoped by the query filter. Without Push:* settings the public key answers 404 and the frontend hides the opt-in.
/// </summary>
[ApiController]
[Route("api/v1/push")]
[Authorize]
public class PushController(IPushSubscriptionService subscriptions, INotificationPushDispatcher push, IOptions<PushOptions> options) : ControllerBase
{
    [HttpGet("vapid-public-key")]
    public ActionResult<VapidPublicKeyDto> VapidPublicKey() =>
        push.IsEnabled && !string.IsNullOrWhiteSpace(options.Value.VapidPublicKey) ? new VapidPublicKeyDto(options.Value.VapidPublicKey.Trim()) : NotFound();

    [HttpPut("subscriptions")]
    public async Task<IActionResult> Upsert([FromBody] PushSubscriptionRequest request, CancellationToken ct)
    {
        await subscriptions.UpsertAsync(new PushSubscriptionInput(request.Endpoint, request.P256dh, request.Auth, request.UserAgent), ct);
        return NoContent();
    }

    /// <summary>Own rows only. Deleting an endpoint that is unknown or belongs to someone else is a 204 too, so the call cannot probe other users' endpoints.</summary>
    [HttpDelete("subscriptions")]
    public async Task<IActionResult> Delete([FromQuery] string? endpoint, CancellationToken ct)
    {
        await subscriptions.DeleteAsync(endpoint, ct);
        return NoContent();
    }
}
