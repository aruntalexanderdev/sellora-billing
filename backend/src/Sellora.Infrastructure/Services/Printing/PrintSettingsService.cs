using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing;

/// <summary>Writes the print settings rows and logos (BR4: only the print settings page does). Strings are trimmed and blank becomes null (inherit).</summary>
public sealed class PrintSettingsService(SelloraDbContext db) : IPrintSettingsService
{
    public const int MaxLogoBytes = 524_288;

    public async Task<PrintSettings?> UpsertAsync(Guid? branchId, PrintSettingsInput input, Guid userId, IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? aiAssistedFields = null, string? correlationId = null, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(aiAssistedFields, AiAssistAudit.HeaderLines, AiAssistAudit.FooterText, AiAssistAudit.TermsText);
        if (!await BranchUsableAsync(branchId, ct)) return null;
        var companyId = db.CompanyContext.RequireCompanyId();

        var types = input.DocumentTypes ?? [];
        var errors = new List<FieldError>();
        if (types.GroupBy(t => t.DocumentType).Any(g => g.Count() > 1)) errors.Add(new FieldError("DocumentTypes", "List each document type once."));
        foreach (var t in types)
        {
            if (!Enum.IsDefined(t.DocumentType)) { errors.Add(new FieldError("DocumentTypes", "Unknown document type.")); continue; }
            if (t.DefaultFormat is { } f && !PrintFormats.IsAllowed(t.DocumentType, f))
                errors.Add(new FieldError("DefaultFormat", $"{f} is not available for {t.DocumentType}. Allowed: {string.Join(", ", PrintFormats.Allowed(t.DocumentType))}."));
            if (t.Copies is { } c && (c < 1 || c > PrintDefaults.MaxCopies))
                errors.Add(new FieldError("Copies", $"Copies must be between 1 and {PrintDefaults.MaxCopies}."));
        }
        if (input.UpiFinancialAccountId is { } accountId) await ValidateUpiAccountAsync(accountId, branchId, errors, ct);
        if (errors.Count > 0) throw new DomainValidationException(errors);

        var row = await LoadRowAsync(branchId, ct);
        if (row is null)
        {
            row = new PrintSettings { Id = Guid.NewGuid(), CompanyId = companyId, BranchId = branchId };
            db.PrintSettings.Add(row);
        }

        ApplyFields(row, input);
        row.UpdatedAt = DateTimeOffset.UtcNow;
        row.UpdatedByUserId = userId;

        // Full replace of the per-type rows: a type that is not listed inherits.
        foreach (var existing in row.DocumentTypes.ToList())
        {
            if (!types.Any(t => t.DocumentType == existing.DocumentType)) { db.PrintDocumentTypeSettings.Remove(existing); row.DocumentTypes.Remove(existing); }
        }
        foreach (var t in types)
        {
            var current = row.DocumentTypes.FirstOrDefault(d => d.DocumentType == t.DocumentType);
            if (current is null)
            {
                current = new PrintDocumentTypeSettings { Id = Guid.NewGuid(), CompanyId = companyId, PrintSettingsId = row.Id, PrintSettings = row, DocumentType = t.DocumentType };
                db.PrintDocumentTypeSettings.Add(current);
                row.DocumentTypes.Add(current);
            }
            current.DefaultFormat = t.DefaultFormat;
            current.Copies = t.Copies;
            current.CopyLabelsEnabled = t.CopyLabelsEnabled;
        }

        // Branch override: a null (inherited) value is blank and writes no row.
        AiAssistAudit.Append(db, userId, correlationId, aiAssistedFields, AuditTargets.PrintSettings, row.Id, f => f switch
        {
            AiAssistAudit.HeaderLines => row.HeaderLines,
            AiAssistAudit.FooterText => row.FooterText,
            _ => row.TermsText,
        });
        await db.SaveChangesAsync(ct);
        return row;
    }

    /// <summary>Copies the scalar settings of <paramref name="input"/> onto <paramref name="row"/>, trimmed (blank = inherit). Shared with the preview's unsaved draft row.</summary>
    internal static void ApplyFields(PrintSettings row, PrintSettingsInput input)
    {
        row.HeaderLines = Clean(input.HeaderLines);
        row.FooterText = Clean(input.FooterText);
        row.TermsText = Clean(input.TermsText);
        row.SignatureLabel = Clean(input.SignatureLabel);
        row.BankAccountName = Clean(input.BankAccountName);
        row.BankName = Clean(input.BankName);
        row.BankAccountNumber = Clean(input.BankAccountNumber);
        row.BankIfsc = Clean(input.BankIfsc)?.ToUpperInvariant();
        row.BankBranchName = Clean(input.BankBranchName);
        row.UpiFinancialAccountId = input.UpiFinancialAccountId;
        row.ShowLogo = input.ShowLogo;
        row.ShowBankDetails = input.ShowBankDetails;
        row.ShowUpiQr = input.ShowUpiQr;
        row.ShowHsn = input.ShowHsn;
        row.ShowDiscount = input.ShowDiscount;
        row.ShowYouSaved = input.ShowYouSaved;
        row.ShowSignature = input.ShowSignature;
        row.ShowTerms = input.ShowTerms;
        row.ChallanShowValue = input.ChallanShowValue;
        row.ShowPoweredBy = input.ShowPoweredBy;
        row.ShowMrp = input.ShowMrp;
        row.ShowPriceLevel = input.ShowPriceLevel;
    }

    public async Task<bool> DeleteBranchAsync(Guid branchId, CancellationToken ct = default)
    {
        if (!await BranchUsableAsync(branchId, ct)) return false;
        var row = await LoadRowAsync(branchId, ct);
        if (row is null) return false;
        await using var tx = await StockLocks.BeginAsync(db, ct);
        var logoId = row.LogoId;
        db.PrintSettings.Remove(row); // per-type rows cascade
        await db.SaveChangesAsync(ct);
        if (logoId is { } id) await DeleteLogoIfOrphanAsync(id, ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return true;
    }

    public async Task<PrintLogoResult?> SetLogoAsync(Guid? branchId, byte[] content, Guid userId, CancellationToken ct = default)
    {
        if (!await BranchUsableAsync(branchId, ct)) return null;
        if (content.Length == 0) throw new DomainValidationException("Logo", "Choose a PNG or JPEG image.");
        if (content.Length > MaxLogoBytes) throw new DomainValidationException("Logo", "The logo must be 512 KB or smaller.");
        var contentType = Sniff(content) ?? throw new DomainValidationException("Logo", "The logo must be a PNG or JPEG image.");

        var companyId = db.CompanyContext.RequireCompanyId();
        await using var tx = await StockLocks.BeginAsync(db, ct);
        var row = await LoadRowAsync(branchId, ct);
        if (row is null)
        {
            row = new PrintSettings { Id = Guid.NewGuid(), CompanyId = companyId, BranchId = branchId };
            db.PrintSettings.Add(row);
        }
        var previous = row.LogoId;
        var logo = new PrintLogo
        {
            Id = Guid.NewGuid(), CompanyId = companyId, ContentType = contentType, Content = content, SizeBytes = content.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(), UploadedAt = DateTimeOffset.UtcNow, UploadedByUserId = userId,
        };
        db.PrintLogos.Add(logo);
        row.LogoId = logo.Id;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        row.UpdatedByUserId = userId;
        await db.SaveChangesAsync(ct);
        if (previous is { } old) await DeleteLogoIfOrphanAsync(old, ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return new PrintLogoResult(logo.Id, logo.Sha256);
    }

    public async Task<bool> RemoveLogoAsync(Guid? branchId, CancellationToken ct = default)
    {
        if (!await BranchUsableAsync(branchId, ct)) return false;
        var row = await LoadRowAsync(branchId, ct);
        if (row?.LogoId is not { } logoId) return false;
        await using var tx = await StockLocks.BeginAsync(db, ct);
        row.LogoId = null;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await DeleteLogoIfOrphanAsync(logoId, ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>PNG or JPEG by magic bytes (the client's content type is never trusted); null otherwise.</summary>
    public static string? Sniff(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A) return "image/png";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        return null;
    }

    // Company level always usable; a branch row needs an existing branch of this company (company query filter) the caller may access.
    private async Task<bool> BranchUsableAsync(Guid? branchId, CancellationToken ct)
    {
        if (branchId is not { } id) return true;
        if (!await db.Branches.AnyAsync(b => b.Id == id, ct)) return false;
        if (!db.BranchContext.CanAccess(id)) throw new PrintForbiddenException("You do not have access to this branch.");
        return true;
    }

    private Task<PrintSettings?> LoadRowAsync(Guid? branchId, CancellationToken ct) =>
        db.PrintSettings.Include(p => p.DocumentTypes).Where(p => p.BranchId == branchId).SingleOrDefaultAsync(ct);

    private async Task DeleteLogoIfOrphanAsync(Guid logoId, CancellationToken ct)
    {
        if (await db.PrintSettings.AnyAsync(p => p.LogoId == logoId, ct)) return;
        var logo = await db.PrintLogos.SingleOrDefaultAsync(l => l.Id == logoId, ct);
        if (logo is null) return;
        db.PrintLogos.Remove(logo);
        await db.SaveChangesAsync(ct);
    }

    // UPI account scope (PD-D25): an active Bank account with a VPA; company settings need a company-wide account, a branch row one of that branch or company-wide.
    private async Task ValidateUpiAccountAsync(Guid accountId, Guid? branchId, List<FieldError> errors, CancellationToken ct)
    {
        const string field = "UpiFinancialAccountId";
        var account = await db.FinancialAccounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => new { a.IsActive, a.Kind, a.UpiVpa, a.BranchId }).FirstOrDefaultAsync(ct);
        if (account is null) errors.Add(new FieldError(field, "Select a valid account."));
        else if (!account.IsActive) errors.Add(new FieldError(field, "This account is inactive."));
        else if (account.Kind != FinancialAccountKind.Bank || string.IsNullOrWhiteSpace(account.UpiVpa)) errors.Add(new FieldError(field, "Select a bank account with a UPI ID."));
        else if (account.BranchId is { } accountBranch && accountBranch != branchId)
            errors.Add(new FieldError(field, branchId is null ? "Company print settings need a company-wide account, not a branch account." : "Select a company-wide account or an account of this branch."));
    }

    private static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
}
