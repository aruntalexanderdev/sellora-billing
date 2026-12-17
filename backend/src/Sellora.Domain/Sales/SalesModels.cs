using Sellora.Domain.Entities;
using Sellora.Domain.Payments;

namespace Sellora.Domain.Sales;

public sealed record SaleLineInput(
    Guid ProductId,
    Guid ProductUnitId,
    decimal Qty,
    decimal UnitPrice,
    decimal Discount,
    bool OverridePrice = false,
    // ---- R3a: why a line above its MRP is sold anyway (needs Sales.PriceOverride); max 200 characters.
    string? AboveMrpReason = null
);

/// <summary>A payment received against a saved invoice's outstanding due. <see cref="ExpectedDue"/> is the due
/// the caller saw, so a duplicate or stale submission is rejected instead of being applied twice.</summary>
public sealed record AddSalePaymentInput(
    decimal Amount,
    PaymentMethod PaymentMethod,
    decimal ExpectedDue,
    Guid? AccountId = null,
    string? Utr = null,
    // ---- Card and bank transfer payments. Reference: card approval code / RRN. Each is ignored by a method that does not use it (UPI-D22).
    string? Reference = null,
    string? CardLast4 = null,
    CardNetwork? CardNetwork = null,
    DateOnly? ReceivedOn = null
);

public sealed record CreateSaleInput(
    Guid CustomerId,
    DateOnly InvoiceDate,
    PaymentMethod PaymentMethod,
    decimal PaidAmount,
    IReadOnlyList<SaleLineInput> Lines,
    Guid? AccountId = null,
    string? IdempotencyKey = null,
    bool CanOverridePrice = false,
    Guid? StockLocationId = null,
    // ---- TP-4 (all optional: an old client keeps today's behaviour). At most one of the bill discount percent and amount.
    decimal? BillDiscountPercent = null,
    decimal? BillDiscountAmount = null,
    decimal BillCharges = 0m,
    decimal? ExpectedGrandTotal = null,
    // ---- UPI QR payments: the 12-digit UTR of a UPI payment recorded with the sale (static-QR case, UPI-D14).
    string? Utr = null,
    // ---- Card and bank transfer payments (ignored when PaidAmount is 0). Utr also carries a bank transfer UTR; Reference is the card approval code / RRN.
    string? Reference = null,
    string? CardLast4 = null,
    CardNetwork? CardNetwork = null,
    DateOnly? ReceivedOn = null,
    // ---- R3b: the level the bill is made at; null = the customer's default (the walk-in customer: Retail).
    PriceLevel? PriceLevel = null
);

/// <summary>A soft finding of the save (field <c>lines[i].hsnCode</c>). Only the create response carries them; not stored.</summary>
public sealed record SaleWarning(string Field, string Message);

/// <summary><see cref="Qty"/> is in <see cref="ProductUnitId"/> (default: the unit the invoice line was sold in).</summary>
public sealed record SaleReturnLineInput(Guid SalesInvoiceLineId, Guid? ProductUnitId, decimal Qty);

/// <summary>Goods a customer brings back. An optional <see cref="Refund"/> pays money back in the same step.</summary>
public sealed record CreateSaleReturnInput(
    Guid SalesInvoiceId,
    DateOnly ReturnDate,
    string? Reason,
    IReadOnlyList<SaleReturnLineInput> Lines,
    RefundDetails? Refund = null,
    string? IdempotencyKey = null
)
{
    /// <summary>AI-assist audit marker (D7); null when absent.</summary>
    public IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? AiAssistedFields { get; init; }
}

/// <summary>Money paid back to a customer. <see cref="ExpectedRefundable"/> is the refundable amount the caller
/// saw, so a stale or duplicate submission is rejected instead of being applied twice.</summary>
public sealed record AddSaleRefundInput(
    decimal Amount,
    PaymentMethod PaymentMethod,
    decimal ExpectedRefundable,
    Guid? AccountId = null,
    string? Reason = null,
    Guid? SalesReturnId = null,
    string? Reference = null
);
