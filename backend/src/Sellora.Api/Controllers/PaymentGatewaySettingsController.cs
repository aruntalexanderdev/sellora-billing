using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Payments;

namespace Sellora.Api.Controllers;

/// <summary>
/// Settings > Payment gateway (rules 3-6, PG-D12). Only holders of <c>Payments.GatewayManage</c> (Administrator by default) with the company feature on; a platform
/// admin has no company session here and cannot read or write keys. No response carries a key or secret value, only last-4 hints.
/// </summary>
[ApiController]
[Route("api/v1/settings/payment-gateway")]
[Authorize(Policy = "Payments.GatewayManage")]
[RequireCompanyFeature("PaymentGateway")]
public class PaymentGatewaySettingsController(IPaymentGatewayConnectionService connection) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<GatewayConnectionDto>> Get(CancellationToken ct)
    {
        var view = await connection.GetAsync(ct);
        return view is null ? NotFound() : Ok(ToDto(view));
    }

    /// <summary>A blank KeyId / KeySecret / WebhookSecret keeps the stored value. 409 <c>open_items</c> when keys, mode or gateway change while payments are open (PG-D30); 409 on a stale version.</summary>
    [HttpPut]
    public async Task<ActionResult<GatewayConnectionDto>> Save(SaveGatewayConnectionRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        try
        {
            var view = await connection.SaveAsync(new SaveGatewayConnectionInput(request.Provider, request.Mode, request.KeyId, request.KeySecret, request.WebhookSecret,
                request.SettlementAccountId, request.QrValidityMinutes, request.UseForPosUpi, request.UseForPaymentLinks, request.UseForCards, request.Version),
                ActorId(), HttpContext.TraceIdentifier, ct);
            return Ok(ToDto(view));
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    [HttpPost("test")]
    public async Task<ActionResult<GatewayTestResultDto>> Test(CancellationToken ct)
    {
        try
        {
            var result = await connection.TestAsync(ActorId(), HttpContext.TraceIdentifier, ct);
            return Ok(new GatewayTestResultDto(result.Ok, result.LatencyMs, result.Error));
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    [HttpPost("enable")]
    public async Task<ActionResult<GatewayConnectionDto>> Enable(CancellationToken ct)
    {
        try
        {
            return Ok(ToDto(await connection.EnableAsync(ActorId(), HttpContext.TraceIdentifier, ct)));
        }
        catch (DomainValidationException ex) when (ex.Field == "Status")
        {
            return Problem(statusCode: 400, title: ex.Message);
        }
    }

    /// <summary>Always allowed (PG-D30).</summary>
    [HttpPost("disable")]
    public async Task<ActionResult<GatewayConnectionDto>> Disable(CancellationToken ct)
    {
        try
        {
            return Ok(ToDto(await connection.DisableAsync(ActorId(), HttpContext.TraceIdentifier, ct)));
        }
        catch (DomainValidationException ex) when (ex.Field == "Status")
        {
            return Problem(statusCode: 400, title: ex.Message);
        }
    }

    /// <summary>PG-D20: a labelled QR for setup, Test mode only; never reaches the books.</summary>
    [HttpPost("test-qr")]
    public async Task<ActionResult<GatewayTestQrDto>> CreateTestQr(CancellationToken ct)
    {
        try
        {
            var v = await connection.CreateTestQrAsync(ActorId(), ct);
            return Ok(new GatewayTestQrDto(v.QrPayload, v.QrImageUrl, v.Status, v.Label));
        }
        catch (DomainValidationException ex)
        {
            return Problem(statusCode: 400, title: ex.Message);
        }
    }

    [HttpGet("test-qr")]
    public async Task<ActionResult<GatewayTestQrDto>> GetTestQr(CancellationToken ct)
    {
        try
        {
            var v = await connection.GetTestQrAsync(ct);
            return Ok(new GatewayTestQrDto(v.QrPayload, v.QrImageUrl, v.Status, v.Label));
        }
        catch (DomainValidationException ex)
        {
            return Problem(statusCode: 400, title: ex.Message);
        }
    }

    private static GatewayConnectionDto ToDto(GatewayConnectionView v) => new(
        v.Id, v.Provider, v.Mode, v.Status, v.KeyIdHint, v.KeySecretHint, v.WebhookSecretHint, v.HasKeys, v.WebhookUrl, v.WebhookUrlConfigured,
        v.SettlementAccountId, v.QrValidityMinutes, v.UseForPosUpi, v.UseForPaymentLinks, v.UseForCards,
        v.LastTestedAt, v.LastTestResult, v.LastTestLatencyMs, v.LastTestError, v.LastWebhookAt, v.LastWebhookFailedAt, v.LastWebhookError,
        v.OpenItems, v.OfferedProviders, v.Version);

    private Guid ActorId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
}
