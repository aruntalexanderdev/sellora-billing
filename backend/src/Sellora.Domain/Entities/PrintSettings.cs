using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>Print settings: one company row (<see cref="BranchId"/> NULL) plus at most one row per branch. Every setting is nullable;
/// NULL = inherit (branch -> company -> system default, PD-D19). Lazy defaults, no seeding.</summary>
public class PrintSettings : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    /// <summary>Null = the company-level row. Composite same-company FK (CompanyId, BranchId) -> Branches.</summary>
    public Guid? BranchId { get; set; }

    public string? HeaderLines { get; set; }
    public string? FooterText { get; set; }
    public string? TermsText { get; set; }
    public string? SignatureLabel { get; set; }

    public string? BankAccountName { get; set; }
    public string? BankName { get; set; }
    public string? BankAccountNumber { get; set; }
    public string? BankIfsc { get; set; }
    public string? BankBranchName { get; set; }

    /// <summary>Account whose UPI VPA feeds the QR (PD-D25). Same-company composite FK to FinancialAccounts.</summary>
    public Guid? UpiFinancialAccountId { get; set; }
    public Guid? LogoId { get; set; }

    public bool? ShowLogo { get; set; }
    public bool? ShowBankDetails { get; set; }
    public bool? ShowUpiQr { get; set; }
    public bool? ShowHsn { get; set; }
    public bool? ShowDiscount { get; set; }
    public bool? ShowYouSaved { get; set; }
    public bool? ShowSignature { get; set; }
    public bool? ShowTerms { get; set; }
    public bool? ChallanShowValue { get; set; }
    /// <summary>"Powered by Sellora" line at the foot of every print (default on).</summary>
    public bool? ShowPoweredBy { get; set; }
    /// <summary>R3a: show MRP and "You saved" on prints (NULL = inherit, default on). The column also hides when no line has an MRP.</summary>
    public bool? ShowMrp { get; set; }
    /// <summary>R3b: show the price level name on sales prints (NULL = inherit, default off).</summary>
    public bool? ShowPriceLevel { get; set; }

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? UpdatedByUserId { get; set; }

    public ICollection<PrintDocumentTypeSettings> DocumentTypes { get; set; } = new List<PrintDocumentTypeSettings>();
}
