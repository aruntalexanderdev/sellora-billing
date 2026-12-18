using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

/// <summary>Print settings page API (BR4, PD-D23): company defaults plus per-branch overrides, logos. Company-only permission <c>PrintSettings.Manage</c>.</summary>
[ApiController]
[Route("api/v1/print-settings")]
[Authorize(Policy = "PrintSettings.Manage")]
public class PrintSettingsController(SelloraDbContext db, IPrintSettingsService settings, IPrintSettingsResolver resolver, IPrintPreviewService preview) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PrintSettingsListDto>> Get(CancellationToken ct)
    {
        var rows = await db.PrintSettings.AsNoTracking().Include(p => p.DocumentTypes).ToListAsync(ct);
        var logoHashes = await LogoHashesAsync(rows, ct);
        var editors = await EditorNamesAsync(rows, ct);
        var company = rows.FirstOrDefault(r => r.BranchId == null);
        return Ok(new PrintSettingsListDto(
            company is null ? EmptyRow(null) : ToDto(company, logoHashes, editors),
            rows.Where(r => r.BranchId != null).OrderBy(r => r.BranchId).Select(r => ToDto(r, logoHashes, editors)).ToList()));
    }

    /// <summary>What the level inherits: system defaults for the company (no branchId), the company's effective settings for a branch. Labels "Default (A4)" on the page.</summary>
    [HttpGet("inherited")]
    public async Task<ActionResult<EffectivePrintSettings>> Inherited([FromQuery] Guid? branchId, CancellationToken ct) =>
        await preview.InheritedAsync(branchId, ct) is { } inherited ? Ok(inherited) : NotFound();

    /// <summary>The unsaved settings applied to a built-in sample document (browser print model). Saves nothing, logs nothing, reads no real document.</summary>
    [HttpPost("preview")]
    public async Task<ActionResult<PrintDocumentDto>> Preview(PrintSettingsPreviewRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        return await preview.BuildAsync(ToPreviewInput(request), ct) is { } document ? Ok(document) : NotFound();
    }

    /// <summary>The same sample rendered server-side as PDF (the PDF templates differ slightly from the browser ones).</summary>
    [HttpPost("preview/pdf")]
    public async Task<IActionResult> PreviewPdf(PrintSettingsPreviewRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        var result = await preview.PdfAsync(ToPreviewInput(request), ct);
        return result is null ? NotFound() : File(result.Content, "application/pdf", result.FileName);
    }

    [HttpGet("effective")]
    public async Task<ActionResult<EffectivePrintSettings>> Effective([FromQuery] Guid? branchId, CancellationToken ct)
    {
        if (branchId is { } id && !await db.Branches.AnyAsync(b => b.Id == id, ct)) return NotFound();
        return Ok(await resolver.ResolveAsync(branchId, ct));
    }

    [HttpPut("company")]
    public Task<ActionResult<PrintSettingsDto>> PutCompany(PrintSettingsRequest request, CancellationToken ct) => Upsert(null, request, ct);

    [HttpPut("branches/{branchId:guid}")]
    public Task<ActionResult<PrintSettingsDto>> PutBranch(Guid branchId, PrintSettingsRequest request, CancellationToken ct) => Upsert(branchId, request, ct);

    [HttpDelete("branches/{branchId:guid}")]
    public async Task<IActionResult> DeleteBranch(Guid branchId, CancellationToken ct) =>
        await settings.DeleteBranchAsync(branchId, ct) ? NoContent() : NotFound();

    /// <summary>Multipart PNG/JPEG up to 512 KB (400 on field <c>Logo</c>; a body far above the limit is refused with 413).</summary>
    [HttpPost("logo")]
    [RequestSizeLimit(1_048_576)]
    [Consumes("multipart/form-data")]
    public async Task<ActionResult<PrintLogoDto>> UploadLogo(IFormFile? file, [FromQuery] Guid? branchId, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
        {
            ModelState.AddModelError("Logo", "Choose a PNG or JPEG image.");
            return ValidationProblem(ModelState);
        }
        if (file.Length > PrintSettingsServiceLimits.MaxLogoBytes)
        {
            ModelState.AddModelError("Logo", "The logo must be 512 KB or smaller.");
            return ValidationProblem(ModelState);
        }
        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream((int)file.Length);
        await stream.CopyToAsync(buffer, ct);
        var result = await settings.SetLogoAsync(branchId, buffer.ToArray(), CurrentUserId(), ct);
        return result is null ? NotFound() : Ok(new PrintLogoDto(result.LogoId, result.Sha256));
    }

    [HttpDelete("logo")]
    public async Task<IActionResult> DeleteLogo([FromQuery] Guid? branchId, CancellationToken ct) =>
        await settings.RemoveLogoAsync(branchId, ct) ? NoContent() : NotFound();

    private async Task<ActionResult<PrintSettingsDto>> Upsert(Guid? branchId, PrintSettingsRequest r, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        var row = await settings.UpsertAsync(branchId, ToInput(r), CurrentUserId(), r.AiAssistedFields.ToDomain(), HttpContext.TraceIdentifier, ct);
        if (row is null) return NotFound();
        return Ok(ToDto(row, await LogoHashesAsync([row], ct), await EditorNamesAsync([row], ct)));
    }

    private static PrintSettingsInput ToInput(PrintSettingsRequest r) =>
        new(r.HeaderLines, r.FooterText, r.TermsText, r.SignatureLabel, r.BankAccountName, r.BankName, r.BankAccountNumber, r.BankIfsc, r.BankBranchName,
            r.UpiFinancialAccountId, r.ShowLogo, r.ShowBankDetails, r.ShowUpiQr, r.ShowHsn, r.ShowDiscount, r.ShowYouSaved, r.ShowSignature, r.ShowTerms, r.ChallanShowValue,
            r.DocumentTypes?.Select(t => new PrintDocumentTypeSettingInput(t.DocumentType, t.DefaultFormat, t.Copies, t.CopyLabelsEnabled)).ToList(), r.ShowPoweredBy, r.ShowMrp, r.ShowPriceLevel);

    private static PrintPreviewInput ToPreviewInput(PrintSettingsPreviewRequest r) =>
        new(r.BranchId, r.DocumentType!.Value, r.Format!.Value, ToInput(r.Settings!));

    private async Task<Dictionary<Guid, string>> EditorNamesAsync(IEnumerable<PrintSettings> rows, CancellationToken ct)
    {
        var ids = rows.Where(r => r.UpdatedByUserId != null).Select(r => r.UpdatedByUserId!.Value).Distinct().ToList();
        if (ids.Count == 0) return [];
        return await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => (u.FirstName + " " + u.LastName).Trim(), ct);
    }

    private async Task<Dictionary<Guid, string>> LogoHashesAsync(IEnumerable<PrintSettings> rows, CancellationToken ct)
    {
        var ids = rows.Where(r => r.LogoId != null).Select(r => r.LogoId!.Value).Distinct().ToList();
        return await db.PrintLogos.AsNoTracking().Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Sha256, ct);
    }

    private static PrintSettingsDto EmptyRow(Guid? branchId) =>
        new(null, branchId, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, []);

    private static PrintSettingsDto ToDto(PrintSettings p, IReadOnlyDictionary<Guid, string> hashes, IReadOnlyDictionary<Guid, string> editors) =>
        new(p.Id, p.BranchId, p.HeaderLines, p.FooterText, p.TermsText, p.SignatureLabel, p.BankAccountName, p.BankName, p.BankAccountNumber, p.BankIfsc, p.BankBranchName,
            p.UpiFinancialAccountId, p.LogoId, p.LogoId is { } l && hashes.TryGetValue(l, out var h) ? h : null,
            p.ShowLogo, p.ShowBankDetails, p.ShowUpiQr, p.ShowHsn, p.ShowDiscount, p.ShowYouSaved, p.ShowSignature, p.ShowTerms, p.ChallanShowValue, p.UpdatedAt,
            p.DocumentTypes.OrderBy(d => d.DocumentType).Select(d => new PrintDocumentTypeSettingDto(d.DocumentType, d.DefaultFormat, d.Copies, d.CopyLabelsEnabled)).ToList(),
            p.ShowPoweredBy, p.UpdatedByUserId is { } u && editors.TryGetValue(u, out var name) ? name : null, p.ShowMrp, p.ShowPriceLevel);

    private Guid CurrentUserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
}

internal static class PrintSettingsServiceLimits
{
    public const int MaxLogoBytes = Sellora.Infrastructure.Services.Printing.PrintSettingsService.MaxLogoBytes;
}
