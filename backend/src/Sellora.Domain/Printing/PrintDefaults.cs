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
    public const bool ShowPoweredBy = true;
    public const bool ShowMrp = true;
    /// <summary>R3b: the price level name is not printed unless the setting is on.</summary>
    public const bool ShowPriceLevel = false;
    public const short Copies = 1;
    public const short MaxCopies = 3;

    /// <summary>CGST Rule 48 labels, in copy order (BR7).</summary>
    public static readonly IReadOnlyList<string> CopyLabels = ["Original for Recipient", "Duplicate for Transporter", "Triplicate for Supplier"];

    /// <summary>CGST Rule 55 labels for delivery challans, in copy order (PD-D46).</summary>
    public static readonly IReadOnlyList<string> ChallanCopyLabels = ["Original for Consignee", "Duplicate for Transporter", "Triplicate for Consignor"];

    /// <summary>
    /// The label set a document type's copies carry when copy labels are enabled: Rule 55 for challan types (stock transfer, consignment, send-back), Rule 48 for tax documents,
    /// none for manifests, adjustment notes and vouchers (which are not tax or challan documents). A transfer request prints no labels: its builder drops them (PD-D46).
    /// </summary>
    public static IReadOnlyList<string> CopyLabelsFor(PrintDocumentType type) => type switch
    {
        PrintDocumentType.StockTransfer or PrintDocumentType.Consignment or PrintDocumentType.SendBack => ChallanCopyLabels,
        PrintDocumentType.Shipment or PrintDocumentType.StockAdjustment or PrintDocumentType.Expense
            or PrintDocumentType.ReceiptVoucher or PrintDocumentType.PaymentVoucher => [],
        _ => CopyLabels,
    };

    /// <summary>Copy labels default on for tax invoices and delivery challans (PD-D15).</summary>
    public static bool CopyLabelsEnabled(PrintDocumentType type) =>
        type is PrintDocumentType.SalesInvoice or PrintDocumentType.StockTransfer or PrintDocumentType.Shipment
            or PrintDocumentType.Consignment or PrintDocumentType.SendBack;
}
