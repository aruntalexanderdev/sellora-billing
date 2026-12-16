using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Sellora.Api.Payments;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Payments;

namespace Sellora.Api.Controllers;

/// <summary>
/// The gateway webhook (rule 11, PG-D13). Anonymous and unversioned on purpose (the URL is registered in the gateway's dashboard); the signature over the raw body
/// is the authentication. The body is read raw before anything parses it, capped at 256 KB. 200 applied / duplicate / unmatched / ignored; 400 bad signature (audited);
/// 404 unknown connection or provider; any other failure is a 500 so the gateway redelivers and the job re-processes the stored event.
/// </summary>
[ApiController]
[Route("api/payments/webhooks")]
[AllowAnonymous]
public class PaymentWebhooksController(IGatewayWebhookService webhooks, ILogger<PaymentWebhooksController> logger) : ControllerBase
{
    public const int MaxBodyBytes = 256 * 1024;

    [HttpPost("{provider}/{connectionId:guid}")]
    [EnableRateLimiting(WebhookRateLimit.PolicyName)]
    [RequestSizeLimit(MaxBodyBytes)]
    public async Task<IActionResult> Receive(string provider, Guid connectionId, CancellationToken ct)
    {
        if (Request.ContentLength is > MaxBodyBytes) return StatusCode(StatusCodes.Status413PayloadTooLarge);

        // Raw bytes first: the signature covers exactly what was sent.
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await Request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes) return StatusCode(StatusCodes.Status413PayloadTooLarge);
            buffer.Write(chunk, 0, read);
        }

        var signature = Request.Headers[RazorpayGateway.SignatureHeader].ToString();
        var eventId = Request.Headers[RazorpayGateway.EventIdHeader].ToString();
        try
        {
            var result = await webhooks.HandleAsync(provider, connectionId, buffer.ToArray(),
                string.IsNullOrWhiteSpace(signature) ? null : signature, string.IsNullOrWhiteSpace(eventId) ? null : eventId, ct);
            return Ok(new { status = result.Status });
        }
        catch (WebhookTargetNotFoundException)
        {
            logger.LogWarning("Webhook for unknown connection {ConnectionId} / provider {Provider}.", connectionId, provider);
            return NotFound();
        }
        catch (WebhookSignatureException)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The webhook signature is not valid.");
        }
    }
}
