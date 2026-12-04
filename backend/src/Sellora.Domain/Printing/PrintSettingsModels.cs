using Sellora.Domain.Entities;

namespace Sellora.Domain.Printing;

/// <summary>Every field is nullable: null inherits (branch from company, company from <see cref="PrintDefaults"/>). The PUT replaces the whole row, including the listed document types.</summary>
public sealed record PrintSettingsInput(
    string? HeaderLines, string? FooterText, string? TermsText, string? SignatureLabel,
    string? BankAccountName, string? BankName, string? BankAccountNumber, string? BankIfsc, string? BankBranchName,
    Guid? UpiFinancialAccountId,
    bool? ShowLogo, bool? ShowBankDetails, bool? ShowUpiQr, bool? ShowHsn, bool? ShowDiscount, bool? ShowYouSaved, bool? ShowSignature, bool? ShowTerms, bool? ChallanShowValue,
    IReadOnlyList<PrintDocumentTypeSettingInput>? DocumentTypes);

public sealed record PrintDocumentTypeSettingInput(PrintDocumentType DocumentType, PrintFormat? DefaultFormat, short? Copies, bool? CopyLabelsEnabled);

public sealed record PrintLogoResult(Guid LogoId, string Sha256);

public interface IPrintSettingsService
{
    /// <summary>Creates or replaces the company row (<paramref name="branchId"/> null) or a branch row. Null = branch not found (404). Throws <see cref="DomainValidationException"/> / <see cref="PrintForbiddenException"/>.</summary>
    Task<PrintSettings?> UpsertAsync(Guid? branchId, PrintSettingsInput input, Guid userId, CancellationToken ct = default);

    /// <summary>Removes a branch's overrides (inherit all). False when the branch has no row or does not exist.</summary>
    Task<bool> DeleteBranchAsync(Guid branchId, CancellationToken ct = default);

    /// <summary>PNG/JPEG up to 512 KB, sniffed by magic bytes. Replaces the previous logo of that level and deletes it when no other row uses it, in one transaction. Null = branch not found.</summary>
    Task<PrintLogoResult?> SetLogoAsync(Guid? branchId, byte[] content, Guid userId, CancellationToken ct = default);

    /// <summary>False when the level has no logo.</summary>
    Task<bool> RemoveLogoAsync(Guid? branchId, CancellationToken ct = default);
}
