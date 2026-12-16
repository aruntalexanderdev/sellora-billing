using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Validation;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

// UPI QR payment attempts of a sale (docs/features/upi-qr-payments.md). UPI-D16: Sales.Receive only. Attempts carry no BranchId, so
// every read goes through the branch-filtered invoice.
public partial class SalesController
{
    // Payment gateway endpoints live in SalesController.Gateway.cs.
    private IUpiPaymentService Upi => upiPayments ?? HttpContext.RequestServices.GetRequiredService<IUpiPaymentService>();

    [HttpPost("{id:guid}/upi-attempts")]
    [Authorize(Policy = "Sales.Receive")]
    public async Task<ActionResult<UpiPaymentAttemptDto>> CreateUpiAttempt(Guid id, CreateUpiAttemptRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);

        try
        {
            var attempt = await Upi.CreateAttemptAsync(id, new CreateUpiAttemptInput(request.AccountId!.Value, request.Amount, request.ExpectedDue, key), CurrentUserId(), ct);
            if (attempt is null) return NotFound();

            var dto = (await AttemptDtosAsync(id, [attempt.Id], null, ct)).Single();
            return StatusCode(StatusCodes.Status201Created, dto);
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

    /// <summary>The sale's attempts, newest first. A Pending attempt past its expiry is shown as Expired (computed, not written).</summary>
    [HttpGet("{id:guid}/upi-attempts")]
    [Authorize(Policy = "Sales.Receive")]
    public async Task<ActionResult<IReadOnlyList<UpiPaymentAttemptDto>>> ListUpiAttempts(Guid id, [FromQuery] UpiPaymentAttemptStatus? status, CancellationToken ct)
    {
        if (!await db.SalesInvoices.AnyAsync(i => i.Id == id, ct)) return NotFound();
        return Ok(await AttemptDtosAsync(id, null, status, ct));
    }

    [HttpGet("{id:guid}/upi-attempts/{attemptId:guid}")]
    [Authorize(Policy = "Sales.Receive")]
    public async Task<ActionResult<UpiPaymentAttemptDto>> GetUpiAttempt(Guid id, Guid attemptId, CancellationToken ct)
    {
        if (!await db.SalesInvoices.AnyAsync(i => i.Id == id, ct)) return NotFound();
        // Payment gateway: the POS polls this endpoint, so a due status check runs here too (confirmation works even if the background job is asleep).
        var due = await db.UpiPaymentAttempts.AsNoTracking()
            .AnyAsync(a => a.Id == attemptId && a.SalesInvoiceId == id && a.Provider != PaymentProvider.Manual && a.Status == UpiPaymentAttemptStatus.Pending
                && a.NextCheckAt != null && a.NextCheckAt <= DateTimeOffset.UtcNow, ct);
        if (due)
        {
            try { await HttpContext.RequestServices.GetRequiredService<IPaymentGatewayService>().CheckAttemptAsync(attemptId, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { /* the job and the next poll retry */ }
        }
        var dtos = await AttemptDtosAsync(id, [attemptId], null, ct);
        return dtos.Count == 0 ? NotFound() : Ok(dtos[0]);
    }

    [HttpPost("{id:guid}/upi-attempts/{attemptId:guid}/confirm")]
    [Authorize(Policy = "Sales.Receive")]
    public async Task<ActionResult<SalesInvoiceDetailDto>> ConfirmUpiAttempt(Guid id, Guid attemptId, ConfirmUpiAttemptRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);

        try
        {
            var invoice = await Upi.ConfirmAttemptAsync(id, attemptId, new ConfirmUpiAttemptInput(request.Utr, key), CurrentUserId(), ct);
            if (invoice is null) return NotFound();

            return await Get(id, ct);
        }
        catch (UpiAttemptConflictException ex)
        {
            return Problem(statusCode: 409, title: ex.Message);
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

    [HttpPost("{id:guid}/upi-attempts/{attemptId:guid}/cancel")]
    [Authorize(Policy = "Sales.Receive")]
    public async Task<ActionResult<UpiPaymentAttemptDto>> CancelUpiAttempt(Guid id, Guid attemptId, CancellationToken ct)
    {
        try
        {
            var attempt = await Upi.CancelAttemptAsync(id, attemptId, CurrentUserId(), ct);
            if (attempt is null) return NotFound();

            return Ok((await AttemptDtosAsync(id, [attempt.Id], null, ct)).Single());
        }
        catch (UpiAttemptConflictException ex)
        {
            return Problem(statusCode: 409, title: ex.Message);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    // Reads attempts of one (visible) sale as DTOs. The status is computed: Pending past ExpiresAt is Expired (UPI-D9, GET never writes).
    private async Task<List<UpiPaymentAttemptDto>> AttemptDtosAsync(Guid salesInvoiceId, Guid[]? ids, UpiPaymentAttemptStatus? status, CancellationToken ct)
    {
        var invoiceNo = await db.SalesInvoices.Where(i => i.Id == salesInvoiceId).Select(i => i.InvoiceNo).SingleAsync(ct);
        var query = db.UpiPaymentAttempts.AsNoTracking().Where(a => a.SalesInvoiceId == salesInvoiceId);
        if (ids is not null) query = query.Where(a => ids.Contains(a.Id));
        var attempts = await query.OrderByDescending(a => a.CreatedAt).ToListAsync(ct);

        // Documented "Branch"-filter bypass (D7): the account of an attempt may since be outside the reader's branch scope; its name is only a label.
        var accountIds = attempts.Select(a => a.AccountId).Distinct().ToList();
        var names = await db.FinancialAccounts.IgnoreQueryFilters([BranchQueryFilter.Name])
            .Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);

        var now = TimeProvider.System.GetUtcNow();
        return attempts
            .Select(a => new UpiPaymentAttemptDto(
                a.Id, a.SalesInvoiceId, invoiceNo,
                // Only a manual QR expires lazily; a gateway QR stays Pending until its final check settles it (PG-D4).
                a.Provider == PaymentProvider.Manual && a.Status == UpiPaymentAttemptStatus.Pending && now >= a.ExpiresAt ? UpiPaymentAttemptStatus.Expired : a.Status,
                a.Provider, a.Amount, a.AccountId, names.GetValueOrDefault(a.AccountId) ?? "", a.PayeeVpa, a.PayeeName, a.ExpiresAt, a.CreatedAt, now,
                a.PayeeVpa is not null && a.PayeeName is not null ? UpiIntentUri.Build(a.PayeeVpa, a.PayeeName, a.Amount, invoiceNo) : null, a.ConfirmedSalesPaymentId,
                a.QrImageUrl, a.QrPayload, CheckState(a), a.LastCheckedAt))
            .Where(d => status is null || d.Status == status)
            .ToList();
    }

    // Gateway QR: where the automatic check stands. Null for a manual QR and once the attempt has finished.
    private static string? CheckState(UpiPaymentAttempt a) => a.Provider == PaymentProvider.Manual ? null : a.Status switch
    {
        UpiPaymentAttemptStatus.NeedsReview => "needs_review",
        UpiPaymentAttemptStatus.Pending => a.CheckFailures > 0 ? "delayed" : "checking",
        _ => null,
    };
}
