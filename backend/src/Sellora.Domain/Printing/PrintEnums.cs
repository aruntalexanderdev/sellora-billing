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
