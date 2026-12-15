using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Api.Validation;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;

namespace Sellora.Api.Controllers;

// Payment gateway endpoints of a sale (docs/features/payment-gateway.md, API contract). Creating things needs Sales.Receive (UPI-D16) and the PaymentGateway
// feature; refunds need Sales.Refund (PG-D24). Reads and cancels stay available with the feature off (PG-D16). Provider errors surface as
// GatewayProblemException (409 / 502 / 400 gateway_unavailable), mapped by the global handler.
public partial class SalesController
{
    private IPaymentGatewayService Gateway => HttpContext.RequestServices.GetRequiredService<IPaymentGatewayService>();

    private IGatewayRefundService GatewayRefunds => HttpContext.RequestServices.GetRequiredService<IGatewayRefundService>();

    // ---------------------------------------------------------------- availability, excess (absolute routes under /payments)

    /// <summary>Whether and how the gateway can be used right now (fails closed). Any signed-in user: the POS and sale detail decide what to show from it.</summary>
    [HttpGet("~/api/v1/payments/gateway/availability")]
    [Authorize]
    public async Task<ActionResult<GatewayAvailabilityDto>> GatewayAvailability(CancellationToken ct)
    {
        var a = await Gateway.GetAvailabilityAsync(ct);
        return Ok(new GatewayAvailabilityDto(a.Available, a.Provider, a.UpiAtPos, a.PaymentLinks, a.Cards, a.QrValidityMinutes, a.MinAmount, a.MaxAmount, a.UnavailableReason));
    }

    /// <summary>Gateway payments with money waiting for a decision (PG-D5). Branch-filtered through the invoice.</summary>
    [HttpGet("~/api/v1/payments/gateway-excess")]
    [Authorize(Policy = "Sales.Receive")]
    public async Task<ActionResult<PagedResult<GatewayExcessRowDto>>> GatewayExcess(
        [FromQuery] GatewayReviewStatus status = GatewayReviewStatus.Open, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = from g in db.GatewayPayments.AsNoTracking()
                    join i in db.SalesInvoices.AsNoTracking() on g.SalesInvoiceId equals i.Id
                    where g.ReviewStatus == status
                    select new { g, i.InvoiceNo, i.CustomerId, CustomerName = i.Customer.Name };
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(x => x.g.PaidAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var matched = rows.Where(r => r.g.MatchedSalesPaymentId != null).Select(r => r.g.MatchedSalesPaymentId!.Value).ToList();
        var amounts = matched.Count == 0 ? new Dictionary<Guid, decimal>()
            : await db.SalesPayments.AsNoTracking().Where(p => matched.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Amount, ct);
        var items = rows.Select(r => new GatewayExcessRowDto(
            r.g.Id, r.g.SalesInvoiceId, r.InvoiceNo, r.CustomerId, r.CustomerName,
            GatewayPaymentMath.Excess(r.g, r.g.MatchedSalesPaymentId is { } m ? Math.Min(r.g.Amount, amounts.GetValueOrDefault(m)) : 0m), r.g.PaidAt, r.g.ReviewStatus)).ToList();
        return Ok(new PagedResult<GatewayExcessRowDto>(items, total, page, pageSize));
    }

    /// <summary>"Apply to this / another invoice's due" (PG-D14): books the excess as a payment on the chosen invoice of the same customer. Returns that invoice's detail.</summary>
    [HttpPost("~/api/v1/payments/gateway-payments/{gatewayPaymentId:guid}/apply")]
    [Authorize(Policy = "Sales.Receive")]
    public async Task<ActionResult<SalesInvoiceDetailDto>> ApplyGatewayExcess(Guid gatewayPaymentId, ApplyGatewayExcessRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        try
        {
            var invoice = await Gateway.ApplyExcessAsync(gatewayPaymentId, new ApplyExcessInput(request.SalesInvoiceId!.Value, request.Amount, request.Reason, key), CurrentUserId(), ct);
            if (invoice is null) return NotFound();
            return await Get(invoice.Id, ct);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    // ---------------------------------------------------------------- gateway QR

    [HttpPost("{id:guid}/gateway-qr")]
    [Authorize(Policy = "Sales.Receive")]
    [RequireCompanyFeature("PaymentGateway")]
    public async Task<ActionResult<UpiPaymentAttemptDto>> CreateGatewayQr(Guid id, CreateGatewayQrRequest? request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        try
        {
            var attempt = await Gateway.CreateQrAsync(id, new CreateGatewayQrInput(request?.ExpectedDue, key), CurrentUserId(), ct);
            if (attempt is null) return NotFound();
            return StatusCode(StatusCodes.Status201Created, (await AttemptDtosAsync(id, [attempt.Id], null, ct)).Single());
        }
        catch (DomainValidationException ex) when (ex.Field == "Status")
        {
            return Problem(statusCode: 400, title: ex.Message);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    // ---------------------------------------------------------------- payment links

    [HttpPost("{id:guid}/payment-links")]
    [Authorize(Policy = "Sales.Receive")]
    [RequireCompanyFeature("PaymentGateway")]
    public async Task<ActionResult<PaymentLinkDto>> CreatePaymentLink(Guid id, CreatePaymentLinkRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        try
        {
            var link = await Gateway.CreateLinkAsync(id, new CreatePaymentLinkInput(request.Amount, request.ExpectedDue, key), CurrentUserId(), ct);
            if (link is null) return NotFound();
            return StatusCode(StatusCodes.Status201Created, (await LinkDtosAsync(id, [link.Id], ct)).Single());
        }
        catch (DomainValidationException ex) when (ex.Field == "Status")
        {
            return Problem(statusCode: 400, title: ex.Message);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    [HttpGet("{id:guid}/payment-links")]
    [Authorize(Policy = "Sales.Receive")]
    public async Task<ActionResult<IReadOnlyList<PaymentLinkDto>>> ListPaymentLinks(Guid id, CancellationToken ct)
    {
        if (!await db.SalesInvoices.AnyAsync(i => i.Id == id, ct)) return NotFound();
        return Ok(await LinkDtosAsync(id, null, ct));
    }

    [HttpPost("{id:guid}/payment-links/{linkId:guid}/cancel")]
    [Authorize(Policy = "Sales.Receive")]
    public async Task<ActionResult<PaymentLinkDto>> CancelPaymentLink(Guid id, Guid linkId, CancellationToken ct)
    {
        var link = await Gateway.CancelLinkAsync(id, linkId, CurrentUserId(), ct);
        if (link is null) return NotFound();
        return Ok((await LinkDtosAsync(id, [link.Id], ct)).Single());
    }

    private async Task<List<PaymentLinkDto>> LinkDtosAsync(Guid salesInvoiceId, Guid[]? ids, CancellationToken ct)
    {
        var query = db.PaymentLinks.AsNoTracking().Where(l => l.SalesInvoiceId == salesInvoiceId);
        if (ids is not null) query = query.Where(l => ids.Contains(l.Id));
        var links = await query.OrderByDescending(l => l.CreatedAt).ToListAsync(ct);
        var userIds = links.Select(l => l.CreatedByUserId).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.FirstName, u.LastName }).ToListAsync(ct);
        return links.Select(l =>
        {
            var u = names.FirstOrDefault(x => x.Id == l.CreatedByUserId);
            return new PaymentLinkDto(l.Id, l.Status, l.Amount, l.ShortUrl, l.ExpiresAt, l.AllowedMethods, l.CreatedAt, u is null ? "" : $"{u.FirstName} {u.LastName}".Trim());
        }).ToList();
    }

    // ---------------------------------------------------------------- gateway payments and refunds

    [HttpGet("{id:guid}/gateway-payments")]
    [Authorize(Policy = "Sales.View")]
    public async Task<ActionResult<IReadOnlyList<GatewayPaymentDto>>> ListGatewayPayments(Guid id, CancellationToken ct)
    {
        if (!await db.SalesInvoices.AnyAsync(i => i.Id == id, ct)) return NotFound();
        var rows = await db.GatewayPayments.AsNoTracking().Where(g => g.SalesInvoiceId == id).OrderByDescending(g => g.PaidAt).ToListAsync(ct);
        var matched = rows.Where(g => g.MatchedSalesPaymentId != null).Select(g => g.MatchedSalesPaymentId!.Value).ToList();
        var matchedAmounts = matched.Count == 0 ? new Dictionary<Guid, decimal>()
            : await db.SalesPayments.AsNoTracking().Where(p => matched.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Amount, ct);
        return Ok(rows.Select(g =>
        {
            var covered = g.MatchedSalesPaymentId is { } m ? Math.Min(g.Amount, matchedAmounts.GetValueOrDefault(m)) : 0m;
            return new GatewayPaymentDto(g.Id, g.ProviderPaymentId, g.Method, g.Amount, g.AppliedAmount, GatewayPaymentMath.Excess(g, covered), g.RefundedAmount,
                GatewayPaymentMath.Refundable(g), g.Utr, g.ReviewStatus, g.MatchedSalesPaymentId is not null, g.PaidAt);
        }).ToList());
    }

    [HttpPost("{id:guid}/gateway-refunds")]
    [Authorize(Policy = "Sales.Refund")]
    public async Task<ActionResult<GatewayRefundDto>> CreateGatewayRefund(Guid id, CreateGatewayRefundRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        try
        {
            var refund = await GatewayRefunds.RequestAsync(id,
                new RequestGatewayRefundInput(request.GatewayPaymentId!.Value, request.Amount, request.Purpose, request.SalesReturnId, request.Reason!, request.ExpectedRefundable, key), CurrentUserId(), ct);
            if (refund is null) return NotFound();
            return RefundResult(refund);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    [HttpGet("{id:guid}/gateway-refunds")]
    [Authorize(Policy = "Sales.View")]
    public async Task<ActionResult<IReadOnlyList<GatewayRefundDto>>> ListGatewayRefunds(Guid id, CancellationToken ct)
    {
        if (!await db.SalesInvoices.AnyAsync(i => i.Id == id, ct)) return NotFound();
        var rows = await db.GatewayRefunds.AsNoTracking().Where(r => r.SalesInvoiceId == id).OrderByDescending(r => r.RequestedAt).ToListAsync(ct);
        return Ok(rows.Select(ToRefundDto).ToList());
    }

    [HttpPost("{id:guid}/gateway-refunds/{refundId:guid}/retry")]
    [Authorize(Policy = "Sales.Refund")]
    public async Task<ActionResult<GatewayRefundDto>> RetryGatewayRefund(Guid id, Guid refundId, CancellationToken ct)
    {
        try
        {
            var refund = await GatewayRefunds.RetryAsync(id, refundId, CurrentUserId(), ct);
            return refund is null ? NotFound() : RefundResult(refund);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    [HttpPost("{id:guid}/gateway-refunds/{refundId:guid}/record-manual")]
    [Authorize(Policy = "Sales.Refund")]
    public async Task<ActionResult<SalesInvoiceDetailDto>> RecordManualGatewayRefund(Guid id, Guid refundId, RecordManualGatewayRefundRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        try
        {
            var invoice = await GatewayRefunds.RecordManualAsync(id, refundId, new RecordManualRefundInput(request.AccountId!.Value, request.PaymentMethod, request.Note!), CurrentUserId(), ct);
            if (invoice is null) return NotFound();
            return await Get(id, ct);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    // Accepted (202) with the refund, except a refund the gateway rejected: 502 with the reason, books unchanged (AC28); retry or record manually follows.
    private ActionResult<GatewayRefundDto> RefundResult(GatewayRefund refund)
    {
        if (refund.Status == GatewayRefundStatus.Failed)
        {
            return Problem(statusCode: StatusCodes.Status502BadGateway, title: refund.FailureMessage ?? "The payment gateway did not accept the refund.",
                extensions: new Dictionary<string, object?> { ["code"] = GatewayCodes.GatewayError, ["refundId"] = refund.Id });
        }
        return StatusCode(StatusCodes.Status202Accepted, ToRefundDto(refund));
    }

    internal static GatewayRefundDto ToRefundDto(GatewayRefund r) => new(
        r.Id, r.GatewayPaymentId, r.SalesInvoiceId, r.Purpose, r.Amount, r.Status, r.FailureMessage, r.ManualNote, r.RefundSalesPaymentId, r.SalesReturnId, r.Reason, r.RequestedAt, r.ProcessedAt);
}
