namespace Sellora.Domain.Printing;

// ---- The print model (PD-D5): built from saved snapshots only, rendered identically by browser print and PDF (BR2). camelCase on the wire. ----

public sealed record PrintDocumentDto(
    string DocumentType, PrintFormat Format, string Title, IReadOnlyList<string> CopyLabels, int CopyNo, bool IsReprint, bool IsCancelled,
    PrintSellerDto Seller, PrintPartyDto? Party, PrintMetaDto Meta, IReadOnlyList<PrintLineDto> Lines, IReadOnlyList<PrintTaxSummaryDto> TaxSummary,
    PrintTotalsDto Totals, PrintCurrencyDto Currency, string AmountInWords, PrintUpiDto? Upi, PrintBankDto? Bank, string? Footer, string? Terms,
    string? SignatureLabel, PrintColumnsDto Columns)
{
    /// <summary>PD-D42: Invoice for P1/P2 documents (the default), Challan / Voucher for the P3 types.</summary>
    public PrintLayout Layout { get; init; } = PrintLayout.Invoice;

    /// <summary>Prints the "Powered by Sellora" line at the foot (print setting ShowPoweredBy). Set by the print flow, not by the builders.</summary>
    public bool PoweredBy { get; init; }
}

public sealed record PrintSellerDto(string Name, IReadOnlyList<string> AddressLines, string? Gstin, string? Phone, string? Email, string RegistrationType, Guid? LogoId);

/// <summary><paramref name="Label"/> is the heading of the party block ("Customer" / "Supplier"), supplied by the backend (PD-D39).</summary>
public sealed record PrintPartyDto(string Label, string Name, IReadOnlyList<string> AddressLines, string? Gstin, string? PlaceOfSupply);

/// <summary>A document the print refers to (supplier invoice, original invoice, purchase); serialised date is yyyy-MM-dd or null (PD-D39).</summary>
public sealed record PrintReferenceDto(string Type, string Number, DateOnly? Date);

/// <summary>
/// <paramref name="FromLocation"/> / <paramref name="ToLocation"/> render as "From:" / "To:". <paramref name="Vehicle"/> is not rendered by the templates: vehicle, driver, seal
/// and the like travel in <see cref="Details"/> (PD-D42, default empty).
/// </summary>
public sealed record PrintMetaDto(string Number, DateOnly Date, string BranchName, IReadOnlyList<PrintReferenceDto> References, string? FromLocation, string? ToLocation, string? Vehicle, string CreatedBy)
{
    public IReadOnlyList<PrintDetailDto> Details { get; init; } = [];
}

/// <summary>One "label: value" row of the meta block (P3, PD-D42).</summary>
public sealed record PrintDetailDto(string Label, string Value);

/// <summary>Quantity is the entered quantity with the saved unit code (BR1); base quantities never appear.</summary>
public sealed record PrintLineDto(
    int Sn, string Name, string? Hsn, decimal EnteredQty, string UnitCode, decimal Rate, decimal? ListRate, decimal Discount,
    decimal TaxableValue, decimal TaxRate, decimal TaxAmount, decimal LineTotal)
{
    /// <summary>P3 (PD-D42): challan group header ("CN-1 → Kochi"); a header row renders whenever it changes. Null on invoices.</summary>
    public string? Group { get; init; }

    /// <summary>R3a: the line's MRP snapshot per printed unit (tax-inclusive); null when the line had none. Sales invoices only.</summary>
    public decimal? Mrp { get; init; }

    /// <summary>R5a: the offer on this line and its amount, printed under the item. The amount is part of <see cref="Discount"/>. Null when none, and then left out of the JSON so documents without offers stay as they were.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PrintOfferDto? Offer { get; init; }
}

public sealed record PrintOfferDto(string Name, decimal Amount);

public sealed record PrintTaxSummaryDto(string ComponentCode, decimal Rate, decimal Taxable, decimal Tax);

/// <summary><paramref name="Returned"/>: value returned against the document so far (Due = Net − Returned − Paid); printed as its own row when &gt; 0 (PD-D41).</summary>
public sealed record PrintTotalsDto(decimal Taxable, decimal Tax, decimal BillDiscount, decimal Charges, decimal? RoundOff, decimal Net, decimal Paid, decimal Due, decimal? YouSaved, decimal Returned = 0m)
{
    /// <summary>R5a: the bill offer, its own row before the manual bill discount. Null when none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PrintOfferDto? BillOffer { get; init; }
}

/// <summary><paramref name="Rate"/> is base units per 1 unit of the document currency; <paramref name="Decimals"/> the money decimals of the document currency; <paramref name="BaseCode"/> the business base currency (PD-D39).</summary>
public sealed record PrintCurrencyDto(string Code, string Symbol, decimal Rate, int Decimals, string BaseCode);

public sealed record PrintUpiDto(string Vpa, string PayeeName, decimal Amount);

public sealed record PrintBankDto(string? BankName, string? AccountName, string? AccountNumber, string? Ifsc, string? Branch);

/// <summary>Which optional columns the template shows. <c>Mrp</c> (R3a) is true only on a sales invoice when ShowMrp is on and at least one line has an MRP.</summary>
public sealed record PrintColumnsDto(bool Hsn, bool Mrp, bool Discount, bool YouSaved)
{
    /// <summary>P3 (PD-D42): Rate / Value columns and the value total on challans; true by default.</summary>
    public bool Value { get; init; } = true;
}

public sealed record PrintOptionsDto(IReadOnlyList<PrintFormat> AllowedFormats, PrintFormat DefaultFormat, int Copies, int NextCopyNo);

public sealed record PrintLogDto(
    Guid Id, string DocumentType, Guid DocumentId, string DocumentNumber, PrintFormat Format, PrintOutput Output, int CopyNo, int Copies,
    DateTimeOffset PrintedAt, Guid PrintedByUserId, string? PrintedByName);

/// <summary>A print or PDF request. <paramref name="Preview"/> builds the model without writing a log row (PD-D31). <paramref name="Copies"/> overrides the resolved copies setting (1-3).</summary>
public sealed record PrintInput(PrintFormat Format, int? Copies, bool Preview);

public sealed record PrintPdfResult(byte[] Content, string FileName);

// ---- Settings resolution (branch, then company, then PrintDefaults; PD-D19) ----

public sealed record EffectiveDocumentTypeSettings(PrintDocumentType DocumentType, PrintFormat DefaultFormat, short Copies, bool CopyLabelsEnabled);

public sealed record EffectivePrintSettings(
    string? HeaderLines, string? FooterText, string? TermsText, string? SignatureLabel,
    string? BankAccountName, string? BankName, string? BankAccountNumber, string? BankIfsc, string? BankBranchName,
    Guid? UpiFinancialAccountId, Guid? LogoId,
    bool ShowLogo, bool ShowBankDetails, bool ShowUpiQr, bool ShowHsn, bool ShowDiscount, bool ShowYouSaved, bool ShowSignature, bool ShowTerms, bool ChallanShowValue,
    IReadOnlyList<EffectiveDocumentTypeSettings> DocumentTypes, bool ShowPoweredBy = PrintDefaults.ShowPoweredBy, bool ShowMrp = PrintDefaults.ShowMrp, bool ShowPriceLevel = PrintDefaults.ShowPriceLevel)
{
    public EffectiveDocumentTypeSettings For(PrintDocumentType type) =>
        DocumentTypes.FirstOrDefault(d => d.DocumentType == type)
        ?? new EffectiveDocumentTypeSettings(type, PrintFormats.SystemDefault(type), PrintDefaults.Copies, PrintDefaults.CopyLabelsEnabled(type));
}

public interface IPrintSettingsResolver
{
    /// <summary>Branch row over company row over <see cref="PrintDefaults"/>; null branch = company level only.</summary>
    Task<EffectivePrintSettings> ResolveAsync(Guid? branchId, CancellationToken ct = default);
}

/// <summary>What a builder needs from the generic flow: the copy number this output carries and the resolved settings.</summary>
public sealed record PrintBuildContext(PrintFormat Format, int CopyNo, IReadOnlyList<string> CopyLabels, EffectivePrintSettings Settings);

/// <summary>
/// Branch and number of a printable document, enough to authorise and log before the model is built (PD-D43). <paramref name="BranchId"/> is the document's own branch (null =
/// company-level). <paramref name="AccessBranchIds"/> are the branches at which the caller's view permission opens it (default: the own branch; a transfer lists its creating,
/// source and destination branch). <paramref name="CompanyLevelOnly"/>: only a company-level permission holder sees it (a shipment with no source branch).
/// </summary>
public sealed record PrintDocumentHead(Guid? BranchId, string Number, IReadOnlyList<Guid>? AccessBranchIds = null, bool CompanyLevelOnly = false)
{
    public IReadOnlyList<Guid> AccessBranches => AccessBranchIds ?? (BranchId is { } own ? [own] : []);
}

/// <summary>
/// Visibility of the document types whose reads are location-based rather than branch-filtered (PD-D43): consignments and send-backs. Implemented in the API layer on the same
/// rules as the consignment and send-back read endpoints. False = hidden (404), whatever the reason.
/// </summary>
public interface IPrintAccessCheck
{
    Task<bool> CanViewAsync(PrintDocumentType type, Guid documentId, CancellationToken ct = default);
}

/// <summary>One per document type. Reads go through the existing branch query filters, so a document outside the caller's branches is simply not found.</summary>
public interface IPrintDocumentBuilder
{
    PrintDocumentType DocumentType { get; }

    Task<PrintDocumentHead?> FindHeadAsync(Guid documentId, CancellationToken ct = default);

    Task<PrintDocumentDto> BuildAsync(Guid documentId, PrintBuildContext context, CancellationToken ct = default);
}

/// <summary>The caller lacks the document's view permission at its branch (403).</summary>
public sealed class PrintForbiddenException(string message) : Exception(message);

public interface IPrintService
{
    /// <summary>Null when the document does not exist or is outside the caller's branches (404). Throws <see cref="PrintForbiddenException"/>.</summary>
    Task<PrintOptionsDto?> GetOptionsAsync(PrintDocumentType type, Guid documentId, CancellationToken ct = default);

    /// <summary>Builds the model; unless <see cref="PrintInput.Preview"/> also writes one Browser log row in the same transaction. Null = 404.</summary>
    Task<PrintDocumentDto?> PrintAsync(PrintDocumentType type, Guid documentId, PrintInput input, Guid userId, CancellationToken ct = default);

    /// <summary>Always logs one Pdf row. Null = 404.</summary>
    Task<PrintPdfResult?> PrintPdfAsync(PrintDocumentType type, Guid documentId, PrintInput input, Guid userId, CancellationToken ct = default);

    /// <summary>Null = 404.</summary>
    Task<IReadOnlyList<PrintLogDto>?> GetLogsAsync(PrintDocumentType type, Guid documentId, CancellationToken ct = default);
}

/// <summary>Renders a print model to PDF bytes (implemented in Infrastructure with QuestPDF).</summary>
public interface IPrintPdfRenderer
{
    byte[] Render(PrintDocumentDto document, byte[]? logo);
}
