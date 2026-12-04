namespace Sellora.Domain.Printing;

/// <summary>Printable document kinds. Persisted as strings (varchar(30)). Vouchers are pending owner question DOQ1.</summary>
public enum PrintDocumentType
{
    SalesInvoice,
    SalesReturn,
    Purchase,
    PurchaseReturn,
    StockTransfer,
    Shipment,
    Consignment,
    SendBack,
    StockAdjustment,
    Expense,
    ReceiptVoucher,
    PaymentVoucher,
}

/// <summary>Paper formats. T80/T112 are thermal widths in mm; A4Portrait/A4Landscape are for reports.</summary>
public enum PrintFormat
{
    T80,
    T112,
    A4,
    A5,
    A4Portrait,
    A4Landscape,
}

/// <summary>How the template lays the document out (PD-D42): the tax invoice table, a delivery challan / manifest / note (no tax block) or a voucher (Particulars / Amount). Serialised as its name.</summary>
public enum PrintLayout
{
    Invoice,
    Challan,
    Voucher,
}

public enum PrintOutput
{
    Browser,
    Pdf,
}

/// <summary>Seller GST registration (BR13, PD-D24). Composition sellers issue a bill of supply, not a tax invoice.</summary>
public enum GstRegistrationType
{
    Regular,
    Composition,
}
