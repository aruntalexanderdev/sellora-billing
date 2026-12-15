using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;

namespace Sellora.Api.Controllers;

/// <summary>Platform console "Payment gateways" (PG-D12, AC1-AC3): which gateways are offered and the per-company overview. Platform session + Platform.Admin only; never sees merchant keys (the per-company switch is PUT /platform/companies/{id}/features/PaymentGateway).</summary>
[ApiController]
[Route("api/v1/platform/payment-gateways")]
[PlatformEndpoint]
[Authorize(Policy = PlatformPolicies.Admin)]
public class PlatformPaymentGatewaysController(IPaymentGatewayPlatformService gateways) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PlatformGatewayDto>>> List(CancellationToken ct) =>
        Ok((await gateways.ListCatalogAsync(ct)).Select(r => new PlatformGatewayDto(r.Provider, r.Label, r.IsOffered, r.IsPlanned)).ToList());

    /// <summary>400 <c>Provider</c> for a planned or unknown gateway, <c>Reason</c> when blank. Audited in PlatformAuditEvents; an unchanged value writes nothing.</summary>
    [HttpPut("{provider}")]
    public async Task<IActionResult> SetOffered(string provider, SetGatewayOfferedRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!Enum.TryParse<Sellora.Domain.Entities.PaymentProvider>(provider, ignoreCase: true, out var parsed))
        {
            ModelState.AddModelError("Provider", "Unknown gateway.");
            return ValidationProblem(ModelState);
        }
        try
        {
            await gateways.SetOfferedAsync(parsed, request.IsOffered, request.Reason ?? "", ActorId(), HttpContext.TraceIdentifier, ct);
            return NoContent();
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    [HttpGet("companies")]
    public async Task<ActionResult<IReadOnlyList<PlatformGatewayCompanyDto>>> Companies([FromQuery] string? search, CancellationToken ct) =>
        Ok((await gateways.ListCompaniesAsync(search, ct)).Select(r => new PlatformGatewayCompanyDto(
            r.CompanyId, r.Name, r.FeatureEnabled, r.Provider, r.Mode, r.Status, r.LastWebhookAt, r.LastWebhookFailed, r.PaymentsThisMonth, r.OpenItems)).ToList());

    private Guid ActorId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
}
