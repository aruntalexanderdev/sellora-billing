using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

/// <summary>
/// Generic print endpoints (PD-D22/PD-D23). The document type is a kebab slug (<c>sales-invoice</c>); view permission and branch scope are checked in
/// <see cref="IPrintService"/> (403 / 404 before any log). Other document types answer 400 until their part ships.
/// </summary>
[ApiController]
[Route("api/v1/print")]
[Authorize]
public class PrintController(IPrintService print, SelloraDbContext db) : ControllerBase
{
    [HttpGet("{docType}/{id:guid}/options")]
    public async Task<ActionResult<PrintOptionsDto>> Options(string docType, Guid id, CancellationToken ct)
    {
        var type = ParseType(docType);
        var options = await print.GetOptionsAsync(type, id, ct);
        return options is null ? NotFound() : Ok(options);
    }

    [HttpPost("{docType}/{id:guid}")]
    public async Task<ActionResult<PrintDocumentDto>> Print(string docType, Guid id, PrintRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        var document = await print.PrintAsync(ParseType(docType), id, ToInput(request), CurrentUserId(), ct);
        return document is null ? NotFound() : Ok(document);
    }

    [HttpPost("{docType}/{id:guid}/pdf")]
    [Produces("application/pdf")]
    public async Task<IActionResult> Pdf(string docType, Guid id, PrintRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        var result = await print.PrintPdfAsync(ParseType(docType), id, ToInput(request), CurrentUserId(), ct);
        return result is null ? NotFound() : File(result.Content, "application/pdf", result.FileName);
    }

    [HttpGet("logs")]
    public async Task<ActionResult<IReadOnlyList<PrintLogDto>>> Logs([FromQuery] string docType, [FromQuery] Guid documentId, CancellationToken ct)
    {
        var logs = await print.GetLogsAsync(ParseType(docType), documentId, ct);
        return logs is null ? NotFound() : Ok(logs);
    }

    /// <summary>The company's logo for the print page (PD-D21): authenticated, company-filtered, cached by its sha256 ETag.</summary>
    [HttpGet("logos/{logoId:guid}")]
    public async Task<IActionResult> Logo(Guid logoId, CancellationToken ct)
    {
        var logo = await db.PrintLogos.AsNoTracking().Where(l => l.Id == logoId).FirstOrDefaultAsync(ct);
        if (logo is null) return NotFound();
        var etag = $"\"{logo.Sha256}\"";
        Response.Headers.CacheControl = "private, max-age=86400";
        if (Request.Headers.IfNoneMatch.Any(v => v == etag)) return StatusCode(StatusCodes.Status304NotModified);
        Response.Headers.ETag = etag;
        return File(logo.Content, logo.ContentType);
    }

    private static PrintDocumentType ParseType(string slug) =>
        PrintFormats.TryParseSlug(slug, out var type) ? type : throw new DomainValidationException("docType", "Unknown document type.");

    private static PrintInput ToInput(PrintRequest r) => new(r.Format!.Value, r.Copies, r.Preview ?? false);

    private Guid CurrentUserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
}
