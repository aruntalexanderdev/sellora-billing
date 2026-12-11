using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services.Printing.Builders;

namespace Sellora.Infrastructure.Services.Printing;

/// <summary>
/// Print settings preview. The draft replaces the stored row of its level (logo kept, it has its own endpoint), is merged with the other level by
/// <see cref="PrintSettingsResolver.Merge"/> exactly as a real print, and is applied to <see cref="PrintSampleDocument"/>. Reads settings, business header and the
/// UPI account only: no document, no lock, no print log.
/// </summary>
public sealed class PrintPreviewService(SelloraDbContext db, IPrintPdfRenderer pdf) : IPrintPreviewService
{
    public async Task<PrintDocumentDto?> BuildAsync(PrintPreviewInput input, CancellationToken ct = default)
    {
        if (!PrintFormats.IsPrintableNow(input.DocumentType) || !Enum.IsDefined(input.DocumentType))
            throw new DomainValidationException("documentType", "This document type cannot be previewed.");
        if (!PrintFormats.IsAllowed(input.DocumentType, input.Format))
            throw new DomainValidationException("format", $"{input.Format} is not available for this document. Allowed: {string.Join(", ", PrintFormats.Allowed(input.DocumentType))}.");
        if (input.BranchId is { } id && !await db.Branches.AnyAsync(b => b.Id == id, ct)) return null;

        var (company, branch) = await LoadRowsAsync(input.BranchId, ct);
        var draft = Draft(input.BranchId is null ? company : branch, input.Settings);
        var settings = input.BranchId is null ? PrintSettingsResolver.Merge(null, draft) : PrintSettingsResolver.Merge(draft, company);

        var effective = settings.For(input.DocumentType);
        IReadOnlyList<string> labels = effective.CopyLabelsEnabled ? PrintDefaults.CopyLabelsFor(input.DocumentType).Take(effective.Copies).ToList() : [];
        var ctx = await PrintBuilderCommon.LoadSellerContextAsync(db, input.BranchId, [], ct);

        PrintUpiDto? upi = null;
        if (input.DocumentType == PrintDocumentType.SalesInvoice && settings.ShowUpiQr && settings.UpiFinancialAccountId is { } accountId)
        {
            // Same account rule as the sales invoice builder: active, and company-wide or of the previewed branch.
            var account = await db.FinancialAccounts.AsNoTracking()
                .Where(a => a.Id == accountId && a.IsActive && (a.BranchId == null || a.BranchId == input.BranchId))
                .Select(a => new { a.UpiVpa, a.UpiPayeeName }).FirstOrDefaultAsync(ct);
            if (account is { UpiVpa: { Length: > 0 } vpa }) upi = new PrintUpiDto(vpa, PrintBuilderCommon.Clean(account.UpiPayeeName) ?? ctx.Settings.BusinessName, 0m);
        }

        return PrintSampleDocument.Build(input.DocumentType, new PrintBuildContext(input.Format, 1, labels, settings), ctx,
            due => upi is null || due <= 0 ? null : upi with { Amount = due });
    }

    public async Task<PrintPdfResult?> PdfAsync(PrintPreviewInput input, CancellationToken ct = default)
    {
        var document = await BuildAsync(input, ct);
        if (document is null) return null;
        byte[]? logo = document.Seller.LogoId is { } logoId
            ? await db.PrintLogos.AsNoTracking().Where(l => l.Id == logoId).Select(l => l.Content).FirstOrDefaultAsync(ct)
            : null;
        var bytes = await PdfRenderGate.RunAsync(() => pdf.Render(document, logo), ct);
        return new PrintPdfResult(bytes, $"print-preview-{PrintFormats.ToSlug(input.DocumentType)}-{input.Format}.pdf");
    }

    public async Task<EffectivePrintSettings?> InheritedAsync(Guid? branchId, CancellationToken ct = default)
    {
        if (branchId is null) return PrintSettingsResolver.Merge(null, null);
        if (!await db.Branches.AnyAsync(b => b.Id == branchId, ct)) return null;
        var (company, _) = await LoadRowsAsync(null, ct);
        return PrintSettingsResolver.Merge(null, company);
    }

    private async Task<(PrintSettings? Company, PrintSettings? Branch)> LoadRowsAsync(Guid? branchId, CancellationToken ct)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        var rows = await db.PrintSettings.AsNoTracking().Include(p => p.DocumentTypes)
            .Where(p => p.CompanyId == companyId && (p.BranchId == null || p.BranchId == branchId))
            .ToListAsync(ct);
        return (rows.FirstOrDefault(r => r.BranchId == null), branchId is null ? null : rows.FirstOrDefault(r => r.BranchId == branchId));
    }

    /// <summary>An in-memory row (never attached) holding the draft; the stored logo of the level is kept. Unknown or repeated document types are ignored.</summary>
    private static PrintSettings Draft(PrintSettings? stored, PrintSettingsInput input)
    {
        var row = new PrintSettings { LogoId = stored?.LogoId };
        PrintSettingsService.ApplyFields(row, input);
        foreach (var t in (input.DocumentTypes ?? []).Where(t => Enum.IsDefined(t.DocumentType)).DistinctBy(t => t.DocumentType))
        {
            row.DocumentTypes.Add(new PrintDocumentTypeSettings { DocumentType = t.DocumentType, DefaultFormat = t.DefaultFormat, Copies = t.Copies, CopyLabelsEnabled = t.CopyLabelsEnabled });
        }
        return row;
    }
}
