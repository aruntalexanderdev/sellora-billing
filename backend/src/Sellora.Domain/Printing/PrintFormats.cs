namespace Sellora.Domain.Printing;

/// <summary>
/// Allowed paper formats per document type (PD-D9, PD-D20: a code constant, not data). The first listed format is the system default.
/// Also maps the kebab-case route slug (<c>sales-invoice</c>) to the document type.
/// </summary>
public static class PrintFormats
{
    private static readonly PrintFormat[] AllFull = [PrintFormat.T80, PrintFormat.T112, PrintFormat.A4, PrintFormat.A5];
    private static readonly PrintFormat[] Sheet = [PrintFormat.A4, PrintFormat.A5];

    private static readonly IReadOnlyDictionary<PrintDocumentType, PrintFormat[]> Map = new Dictionary<PrintDocumentType, PrintFormat[]>
    {
        [PrintDocumentType.SalesInvoice] = AllFull,
        [PrintDocumentType.SalesReturn] = [PrintFormat.A4, PrintFormat.A5, PrintFormat.T80, PrintFormat.T112],
        [PrintDocumentType.Purchase] = Sheet,
        [PrintDocumentType.PurchaseReturn] = Sheet,
        [PrintDocumentType.StockTransfer] = Sheet,
        [PrintDocumentType.Shipment] = Sheet,
        [PrintDocumentType.Consignment] = Sheet,
        [PrintDocumentType.SendBack] = Sheet,
        [PrintDocumentType.StockAdjustment] = Sheet,
        [PrintDocumentType.Expense] = Sheet,
        [PrintDocumentType.ReceiptVoucher] = Sheet,
        [PrintDocumentType.PaymentVoucher] = Sheet,
    };

    private static readonly IReadOnlyDictionary<string, PrintDocumentType> Slugs = new Dictionary<string, PrintDocumentType>(StringComparer.OrdinalIgnoreCase)
    {
        ["sales-invoice"] = PrintDocumentType.SalesInvoice,
        ["sales-return"] = PrintDocumentType.SalesReturn,
        ["purchase"] = PrintDocumentType.Purchase,
        ["purchase-return"] = PrintDocumentType.PurchaseReturn,
        ["stock-transfer"] = PrintDocumentType.StockTransfer,
        ["shipment"] = PrintDocumentType.Shipment,
        ["consignment"] = PrintDocumentType.Consignment,
        ["send-back"] = PrintDocumentType.SendBack,
        ["stock-adjustment"] = PrintDocumentType.StockAdjustment,
        ["expense"] = PrintDocumentType.Expense,
        ["receipt-voucher"] = PrintDocumentType.ReceiptVoucher,
        ["payment-voucher"] = PrintDocumentType.PaymentVoucher,
    };

    public static IReadOnlyList<PrintFormat> Allowed(PrintDocumentType type) => Map[type];

    public static bool IsAllowed(PrintDocumentType type, PrintFormat format) => Map[type].Contains(format);

    /// <summary>First allowed format of the type: the system default.</summary>
    public static PrintFormat SystemDefault(PrintDocumentType type) => Map[type][0];

    public static bool TryParseSlug(string? slug, out PrintDocumentType type)
    {
        type = default;
        return slug is not null && Slugs.TryGetValue(slug, out type);
    }

    public static string ToSlug(PrintDocumentType type) => Slugs.First(kv => kv.Value == type).Key;

    /// <summary>The document types printable so far: P1 sales invoice, P2 purchase, sales return and purchase return, P3 stock transfer, shipment, consignment, send-back, stock adjustment and expense. Vouchers stay deferred (OP-002).</summary>
    public static bool IsPrintableNow(PrintDocumentType type) =>
        type is not (PrintDocumentType.ReceiptVoucher or PrintDocumentType.PaymentVoucher);

    public static bool IsThermal(PrintFormat format) => format is PrintFormat.T80 or PrintFormat.T112;
}
