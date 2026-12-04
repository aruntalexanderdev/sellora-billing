namespace Sellora.Domain.Printing;

/// <summary>
/// System defaults of the print settings (last step of the branch, company, system resolution; PD-D19). Lazy: nothing is seeded.
/// Elements that need data (logo, bank, UPI account, terms) still print only when that data exists.
/// </summary>
public static class PrintDefaults
{
    public const bool ShowLogo = true;
    public const bool ShowBankDetails = true;
    public const bool ShowUpiQr = true;
    public const bool ShowHsn = true;
    public const bool ShowDiscount = true;
    public const bool ShowYouSaved = false;
    public const bool ShowSignature = false;
    public const bool ShowTerms = true;
    public const bool ChallanShowValue = true;
    public const short Copies = 1;
    public const short MaxCopies = 3;

    /// <summary>CGST Rule 48 labels, in copy order (BR7).</summary>
    public static readonly IReadOnlyList<string> CopyLabels = ["Original for Recipient", "Duplicate for Transporter", "Triplicate for Supplier"];

    /// <summary>Copy labels default on for tax invoices and delivery challans (PD-D15).</summary>
    public static bool CopyLabelsEnabled(PrintDocumentType type) =>
        type is PrintDocumentType.SalesInvoice or PrintDocumentType.StockTransfer or PrintDocumentType.Shipment
            or PrintDocumentType.Consignment or PrintDocumentType.SendBack;
}
