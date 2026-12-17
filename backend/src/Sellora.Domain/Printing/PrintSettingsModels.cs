using Sellora.Domain.Entities;

namespace Sellora.Domain.Printing;

/// <summary>Every field is nullable: null inherits (branch from company, company from <see cref="PrintDefaults"/>). The PUT replaces the whole row, including the listed document types.</summary>
public sealed record PrintSettingsInput(
    string? HeaderLines, string? FooterText, string? TermsText, string? SignatureLabel,
    string? BankAccountName, string? BankName, string? BankAccountNumber, string? BankIfsc, string? BankBranchName,
    Guid? UpiFinancialAccountId,
    bool? ShowLogo, bool? ShowBankDetails, bool? ShowUpiQr, bool? ShowHsn, bool? ShowDiscount, bool? ShowYouSaved, bool? ShowSignature, bool? ShowTerms, bool? ChallanShowValue,
    IReadOnlyList<PrintDocumentTypeSettingInput>? DocumentTypes, bool? ShowPoweredBy = null, bool? ShowMrp = null, bool? ShowPriceLevel = null);

public sealed record PrintDocumentTypeSettingInput(PrintDocumentType DocumentType, PrintFormat? DefaultFormat, short? Copies, bool? CopyLabelsEnabled);

public sealed record PrintLogoResult(Guid LogoId, string Sha256);

public interface IPrintSettingsService
{
    /// <summary>Creates or replaces the company row (<paramref name="branchId"/> null) or a branch row. Null = branch not found (404). Throws <see cref="DomainValidationException"/> / <see cref="PrintForbiddenException"/>.</summary>
    /// <remarks><paramref name="aiAssistedFields"/> is the AI-assist audit marker (D16): allowed fields <c>headerLines</c>, <c>footerText</c>, <c>termsText</c>.</remarks>
    Task<PrintSettings?> UpsertAsync(Guid? branchId, PrintSettingsInput input, Guid userId, IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? aiAssistedFields = null, string? correlationId = null, CancellationToken ct = default);

    /// <summary>Removes a branch's overrides (inherit all). False when the branch has no row or does not exist.</summary>
    Task<bool> DeleteBranchAsync(Guid branchId, CancellationToken ct = default);

    /// <summary>PNG/JPEG up to 512 KB, sniffed by magic bytes. Replaces the previous logo of that level and deletes it when no other row uses it, in one transaction. Null = branch not found.</summary>
    Task<PrintLogoResult?> SetLogoAsync(Guid? branchId, byte[] content, Guid userId, CancellationToken ct = default);

    /// <summary>False when the level has no logo.</summary>
    Task<bool> RemoveLogoAsync(Guid? branchId, CancellationToken ct = default);
}

/// <summary>Unsaved settings of one level (<paramref name="BranchId"/> null = company) previewed on a built-in sample document of <paramref name="DocumentType"/>.</summary>
public sealed record PrintPreviewInput(Guid? BranchId, PrintDocumentType DocumentType, PrintFormat Format, PrintSettingsInput Settings);

/// <summary>Print settings preview: the draft is merged with the stored levels the same way as a real print, then a fixed sample document is built through the same
/// builder helpers. Nothing is saved and no print log row is written; no real document data is read.</summary>
public interface IPrintPreviewService
{
    /// <summary>Null = branch not found (404). Throws <see cref="DomainValidationException"/> for a type that cannot be previewed or a format it does not allow.</summary>
    Task<PrintDocumentDto?> BuildAsync(PrintPreviewInput input, CancellationToken ct = default);

    /// <summary>The same sample rendered to PDF. Null = branch not found.</summary>
    Task<PrintPdfResult?> PdfAsync(PrintPreviewInput input, CancellationToken ct = default);

    /// <summary>What a level inherits: the system defaults for the company level, the company's effective settings for a branch. Null = branch not found.</summary>
    Task<EffectivePrintSettings?> InheritedAsync(Guid? branchId, CancellationToken ct = default);
}
