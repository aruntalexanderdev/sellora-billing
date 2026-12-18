using Sellora.Domain.Abstractions;
using Sellora.Domain.Printing;

namespace Sellora.Domain.Entities;

/// <summary>Singleton row — one business identity per deployment, required for invoices (docx §8.5).</summary>
public class BusinessSettings : ICompanyOwned
{
    public Guid CompanyId { get; set; }

    public Guid Id { get; set; }
    public required string BusinessName { get; set; }
    public string? AddressLine { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? Gstin { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public required string InvoicePrefix { get; set; }

    /// <summary>The single currency all reports, stock valuation and sales are expressed in.</summary>
    /// <summary>FI-D39: how consignment receipts are posted. Direct (default) keeps Phase 05 behaviour.</summary>
    public ReceiptPostingMode ReceiptPostingMode { get; set; } = ReceiptPostingMode.Direct;

    /// <summary>FI-D39: when true the poster/approver of a receipt must differ from its recorder.</summary>
    public bool ReceiptSeparationOfDuties { get; set; }

    /// <summary>
    /// Transfer approval maker-checker: when true, neither the creator nor the submitter of a transfer request may approve it. Snapshotted on
    /// the request at submit. New companies start with it on; the column default (true) turns it on for existing companies too.
    /// </summary>
    public bool TransferApprovalSeparationOfDuties { get; set; } = true;

    /// <summary>
    /// FI-D48: requests whose estimated value (FI-D49) reaches this amount (base currency) need a level-1 approval by the requesting
    /// (destination) branch before the source branch decides. Null = off (single-level approval, as before).
    /// </summary>
    public decimal? TransferRequesterApprovalThreshold { get; set; }

    public Guid BaseCurrencyId { get; set; }
    public Currency BaseCurrency { get; set; } = null!;

    /// <summary>Optional country (BR8). StateId, when set, must belong to it (composite FK).</summary>
    public Guid? CountryId { get; set; }
    public Guid? StateId { get; set; }

    /// <summary>
    /// #80: the company's business time zone (IANA id, e.g. "Asia/Kolkata"). Null = automatic from <see cref="CountryId"/>.
    /// Business dates (today, document date defaults, day filters) are calendar dates in this zone; timestamps stay UTC.
    /// </summary>
    public string? TimeZoneId { get; set; }

    /// <summary>BR14/T18: whether stored selling prices already include tax. Existing companies keep false (their prices keep their meaning);
    /// new companies start with true. No database default: the column default is dropped after the migration.</summary>
    public bool SellingPricesIncludeTax { get; set; } = true;

    /// <summary>T15: cap on a whole-bill discount as a percent of the bill (0-100); NULL = no cap.</summary>
    public decimal? MaxBillDiscountPercent { get; set; }

    /// <summary>TP-5a (T11): documents dated on/after this date are refused for GST-taxable products without an HSN; NULL = warning only (existing companies).</summary>
    public DateOnly? HsnRequiredFrom { get; set; }

    /// <summary>Notifications N4 (NT-D31, NT-D49): days a read/closed notification stays visible before cleanup. 7-365, default 90.</summary>
    public int NotificationRetentionDays { get; set; } = 90;

    /// <summary>PD-D24 (BR13): Regular sellers issue tax invoices, Composition sellers bills of supply. Existing companies default to Regular.</summary>
    public GstRegistrationType GstRegistrationType { get; set; } = GstRegistrationType.Regular;

    /// <summary>R3a (D-O9): when true, sales lines priced above MRP are refused for everyone. Company level only; default off.</summary>
    public bool BlockSalesAboveMrp { get; set; }
}
