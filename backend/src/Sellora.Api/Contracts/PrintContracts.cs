using System.ComponentModel.DataAnnotations;
using Sellora.Domain.Printing;

namespace Sellora.Api.Contracts;

/// <summary><c>Preview</c> true builds the model without writing a log row (PD-D31); the PDF endpoint ignores it and always logs.</summary>
public record PrintRequest([Required] PrintFormat? Format, [Range(1, 3)] int? Copies = null, bool? Preview = null);

public record PrintDocumentTypeSettingDto(PrintDocumentType DocumentType, PrintFormat? DefaultFormat, short? Copies, bool? CopyLabelsEnabled);

/// <summary>Raw stored row; every null means "inherit". <c>Id</c> is null for a level that has no row yet.</summary>
public record PrintSettingsDto(
    Guid? Id, Guid? BranchId, string? HeaderLines, string? FooterText, string? TermsText, string? SignatureLabel,
    string? BankAccountName, string? BankName, string? BankAccountNumber, string? BankIfsc, string? BankBranchName,
    Guid? UpiFinancialAccountId, Guid? LogoId, string? LogoSha256,
    bool? ShowLogo, bool? ShowBankDetails, bool? ShowUpiQr, bool? ShowHsn, bool? ShowDiscount, bool? ShowYouSaved, bool? ShowSignature, bool? ShowTerms, bool? ChallanShowValue,
    DateTimeOffset? UpdatedAt, IReadOnlyList<PrintDocumentTypeSettingDto> DocumentTypes, bool? ShowPoweredBy = null, string? UpdatedByName = null, bool? ShowMrp = null, bool? ShowPriceLevel = null);

public record PrintSettingsListDto(PrintSettingsDto Company, IReadOnlyList<PrintSettingsDto> Branches);

public record PrintSettingsRequest(
    [MaxLength(500)] string? HeaderLines, [MaxLength(1000)] string? FooterText, [MaxLength(2000)] string? TermsText, [MaxLength(100)] string? SignatureLabel,
    [MaxLength(150)] string? BankAccountName, [MaxLength(100)] string? BankName, [MaxLength(40)] string? BankAccountNumber, [MaxLength(20)] string? BankIfsc, [MaxLength(100)] string? BankBranchName,
    Guid? UpiFinancialAccountId,
    bool? ShowLogo, bool? ShowBankDetails, bool? ShowUpiQr, bool? ShowHsn, bool? ShowDiscount, bool? ShowYouSaved, bool? ShowSignature, bool? ShowTerms, bool? ChallanShowValue,
    IReadOnlyList<PrintDocumentTypeSettingDto>? DocumentTypes, bool? ShowPoweredBy = null,
    [MaxLength(3)] IReadOnlyList<AiAssistedFieldRequest>? AiAssistedFields = null,
    bool? ShowMrp = null, // R3a: null = inherit (default on)
    bool? ShowPriceLevel = null); // R3b: null = inherit (default off)

/// <summary>Preview of the unsaved settings of one level (<c>BranchId</c> null = company) on a built-in sample document. Nothing is saved or logged.</summary>
public record PrintSettingsPreviewRequest(Guid? BranchId, [Required] PrintDocumentType? DocumentType, [Required] PrintFormat? Format, [Required] PrintSettingsRequest? Settings);

public record PrintLogoDto(Guid LogoId, string Sha256);
