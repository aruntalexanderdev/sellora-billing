using System.ComponentModel.DataAnnotations;
using Sellora.Domain.Entities;

namespace Sellora.Api.Contracts;

/// <summary>An active, sellable unit of a catalog product. <c>IsDefault</c> mirrors IsDefaultSalesUnit;
/// <c>CurrentPrice</c> is null when the unit is not priced (POS refuses it).</summary>
public record SaleCatalogUnitDto(Guid ProductUnitId, Guid UnitId, string UnitCode, string DisplayName,
    decimal ConversionFactorToBase, short DecimalPlaces, bool IsBaseUnit, bool IsDefault, decimal? CurrentPrice, string? Barcode,
    // ---- R3a: Mrp = MRP of the first FIFO layer at the location in this unit (else the unit's master MRP); SuggestedPrice = CurrentPrice ?? Mrp; MrpLayers = the FIFO batches
    // in draw order, adjacent ones with the same MRP merged, so the POS can mirror the split by MRP (the server decides at save).
    decimal? Mrp = null, decimal? SuggestedPrice = null, IReadOnlyList<SaleMrpLayerDto>? MrpLayers = null,
    // ---- R3b: CurrentPrice is the price resolved for the requested level at the active branch; PriceLevelUsed/PriceScope say which row supplied it (null with no list price);
    // LevelPrices has the same resolution for every level so the POS can switch the bill's level without reloading.
    PriceLevel? PriceLevelUsed = null, PriceScope? PriceScope = null, IReadOnlyList<SaleLevelPriceDto>? LevelPrices = null);

/// <summary>R3b: the list price of one unit when billed at <see cref="Level"/> (null = no list price at any level), the level whose row supplied it and its scope.</summary>
public record SaleLevelPriceDto(PriceLevel Level, decimal? Price, PriceLevel? LevelUsed, PriceScope? Scope);

/// <summary>R3a: <see cref="BaseQty"/> base units on hand whose MRP in the sold unit is <see cref="Mrp"/> (null = no MRP).</summary>
public record SaleMrpLayerDto(decimal BaseQty, decimal? Mrp);

public record SaleBarcodeMatchDto(SaleCatalogProductDto Product, Guid ProductUnitId);

public record SaleCatalogProductDto(
    Guid ProductId, string Sku, string Name, string? Category, string BaseUnitLabel,
    decimal QuantityOnHand, decimal TaxRatePercent, IReadOnlyList<SaleCatalogUnitDto> Units,
    Guid? StockLocationId = null,
    Guid? CategoryId = null, string? SubcategoryName = null,
    // ---- TP-4: the price basis the unit prices are in (product setting, else the company's) and the effective HSN/SAC (product, else subcategory).
    bool PriceIncludesTax = false, string? HsnCode = null,
    // ---- TP-5a (F7): set when the product has no sales profile or valid version today, so TaxRatePercent (0) is not a real rate.
    string? TaxWarning = null,
    // ---- R3a: the company setting "Block sales above MRP" (above-MRP lines are refused for everyone).
    bool BlockSalesAboveMrp = false
);

public record SalesInvoiceListItemDto(
    Guid Id, string InvoiceNo, string CustomerName, DateOnly InvoiceDate,
    decimal GrandTotal, decimal PaidAmount, decimal DueAmount, PaymentStatus PaymentStatus, SalesStatus Status,
    Guid BranchId, string? BranchCode, string? BranchName,
    Guid? StockLocationId = null, string? StockLocationCode = null, string? StockLocationName = null
);

/// <summary>How much of one purchase batch a sale line drew, at the batch's cost — the sale → batch → purchase trail.</summary>
public record SaleBatchConsumptionDto(
    Guid PurchaseBatchId, string InternalBatchNo, string? SupplierBatchNumber,
    string SourceType, string SourceRefNo, Guid? PurchaseOrderId,
    decimal QtyBaseUnits, decimal ReturnedQtyBaseUnits, decimal UnitCost
);

/// <summary>A unit a sold line can be returned in. <c>MaxQty</c> is the largest entered quantity that satisfies both the unit's
/// and the base unit's decimal rules without exceeding the returnable base quantity.</summary>
public record SaleReturnUnitDto(Guid ProductUnitId, string UnitCode, string DisplayName, short DecimalPlaces,
    decimal ConversionFactorToBase, bool IsLineUnit, decimal MaxQty);

/// <summary>One tax row of a sales or sales-return line (BR23). For a per-base-unit row <see cref="BaseAmount"/> is the base quantity, not money.
/// <see cref="IsLegacy"/>: a row of a document saved before the calculator (no component, no treatment).</summary>
public record SalesLineTaxDto(
    Guid? ComponentId, string Code, TaxComponentKind Kind, TaxCalculationMethod Method, decimal? RatePercent, decimal? AmountPerBaseUnit,
    decimal BaseAmount, decimal TaxAmount, TaxTreatment? Treatment, bool IsLegacy);

/// <summary>A soft finding of the save: field <c>lines[i].hsnCode</c>. Only the create response carries them.</summary>
public record SalesWarningDto(string Field, string Message);

public record SalesInvoiceLineDto(
    Guid Id, Guid ProductId, string ProductName, Guid ProductUnitId, string UnitLabel, string UnitCode,
    decimal ConversionFactorToBase, short UnitDecimalPlaces,
    decimal Qty, decimal BaseQty, string BaseUnitLabel, short BaseUnitDecimalPlaces,
    decimal UnitPrice, decimal? ListUnitPrice, bool PriceOverridden,
    decimal TaxRatePercent, decimal Discount, decimal TaxableValue, decimal TaxAmount, decimal LineTotal, decimal CostOfGoodsSold,
    decimal ReturnedBaseQty, decimal ReturnableBaseQty, IReadOnlyList<SaleReturnUnitDto> ReturnUnits,
    IReadOnlyList<SaleBatchConsumptionDto> BatchConsumptions,
    // ---- TP-4 tax snapshot (null / empty / false / 0 on history). PriceIncludesTax: UnitPrice (and Discount) include tax.
    IReadOnlyList<SalesLineTaxDto>? Taxes = null,
    Guid? TaxProfileId = null, string? TaxProfileName = null, Guid? TaxProfileVersionId = null,
    PlaceOfSupply? PlaceOfSupply = null, bool PriceIncludesTax = false, string? HsnCode = null,
    decimal BillDiscountShare = 0m, decimal BillChargeShare = 0m,
    // ---- R3a: MRP snapshot per sold unit (null = none), the tax-inclusive unit price after line discount it was checked against, the override flag and reason, and where
    // the unit price came from (List / Mrp / Manual; null on history).
    decimal? Mrp = null, decimal? MrpCheckUnitPrice = null, bool AboveMrp = false, string? AboveMrpReason = null, SalesLinePriceSource? PriceSource = null,
    // ---- R3b: the level whose list price was used and its scope (null for MRP, manual and pre-R3b lines).
    PriceLevel? PriceLevel = null, PriceScope? PriceScope = null,
    // ---- R5a: the line offer as it was at the sale (Discount stays the manual discount) and the line's share of the bill offer.
    SaleOfferDto? Offer = null, decimal BillOfferShare = 0m
);

public record SalesPaymentDto(
    Guid Id, PaymentEntryKind Kind, DateOnly PaymentDate, decimal Amount, PaymentMethod PaymentMethod,
    string CreatedByName, DateTimeOffset CreatedAt, bool IsReversed, string? Reason, string? ReturnNo,
    // ---- UPI QR payments (null on older rows): the UTR of a UPI payment or a refund's free-text reference, how it was confirmed, and the payee VPA/name shown on the QR.
    string? Reference = null, PaymentProvider? Provider = null, string? UpiVpa = null, string? UpiPayeeName = null,
    // ---- Card and bank transfer payments (null on other methods and older rows): Reference is then the approval code / RRN or the UTR.
    string? CardLast4 = null, CardNetwork? CardNetwork = null, DateOnly? ReceivedOn = null,
    // ---- Payment gateway (null on manual rows): the gateway payment this entry books or refunds, and the provider's payment id.
    Guid? GatewayPaymentId = null, string? ProviderPaymentId = null
);

public record SalesReturnSummaryDto(Guid Id, string ReturnNo, DateOnly ReturnDate, decimal Total, decimal RefundedAmount);

public record SalesInvoiceDetailDto(
    Guid Id, string InvoiceNo, Guid CustomerId, string CustomerName, DateOnly InvoiceDate,
    PaymentMethod PaymentMethod, decimal PaidAmount, decimal DueAmount, PaymentStatus PaymentStatus,
    decimal Subtotal, decimal TaxTotal, decimal DiscountTotal, decimal GrandTotal,
    SalesStatus Status, string CreatedByName, DateTimeOffset CreatedAt, DateTimeOffset? CancelledAt,
    IReadOnlyList<SalesInvoiceLineDto> Lines,
    IReadOnlyList<SalesPaymentDto> Payments,
    decimal ReturnedAmount, decimal NetTotal, decimal RefundableAmount,
    IReadOnlyList<SalesReturnSummaryDto> Returns,
    Guid BranchId, string? BranchCode, string? BranchName,
    string? SellerGstin,
    Guid? StockLocationId = null, string? StockLocationCode = null, string? StockLocationName = null,
    // ---- TP-4 tax snapshot. TaxableTotal falls back to Subtotal - DiscountTotal for history; Regime is null for history (no place of supply).
    decimal TaxableTotal = 0m,
    decimal? BillDiscountPercent = null, decimal BillDiscountAmount = 0m, decimal BillCharges = 0m,
    PlaceOfSupply? PlaceOfSupply = null, TaxRegime? Regime = null,
    Guid? PlaceOfSupplyStateId = null, string? PlaceOfSupplyStateName = null,
    Guid? SellerStateId = null, string? SellerStateName = null, PartyTaxStatus PartyTaxStatus = PartyTaxStatus.Unspecified,
    IReadOnlyList<SalesWarningDto>? Warnings = null,
    // ---- T31b: the seller as the printed tax invoice shows it, set by the server from the invoice's branch (company settings as fallback), so it does not depend
    // on the reader's permissions. SellerTaxIdLabel is "TRN" for VAT invoices, else "GSTIN".
    string? SellerName = null, string? SellerAddress = null, string SellerTaxIdLabel = "GSTIN",
    string? SellerStateGstCode = null, string? PlaceOfSupplyStateGstCode = null,
    // ---- R3b: the level the bill was made at (null on invoices from before R3b).
    PriceLevel? PriceLevel = null,
    // ---- R5a: the bill offer as it was at the sale. DiscountTotal includes every offer and manual discount.
    SaleOfferDto? BillOffer = null, decimal? BillOfferMinAmount = null
);

public record CreateSaleLineRequest(
    [Required] Guid? ProductId,
    [Required] Guid? ProductUnitId,
    [Range(0.001, 999999999)] decimal Qty,
    [Range(0, 999999999)] decimal UnitPrice,
    [Range(0, 999999999)] decimal Discount,
    bool OverridePrice = false,
    // R3a: why a line above its MRP is sold anyway (needs Sales.PriceOverride; unused otherwise).
    [MaxLength(200)] string? AboveMrpReason = null
);

public record CreateSaleRequest(
    [Required] Guid? CustomerId,
    [Required] DateOnly InvoiceDate,
    PaymentMethod PaymentMethod,
    [Range(0, 999999999)] decimal PaidAmount,
    [MinLength(1), MaxLength(200)] CreateSaleLineRequest[] Lines,
    Guid? AccountId = null,
    Guid? StockLocationId = null,
    // ---- TP-4 (all optional: an old client keeps today's behaviour). At most one of the bill discount percent and amount.
    [Range(0, 100)] decimal? BillDiscountPercent = null,
    [Range(0, 999999999)] decimal? BillDiscountAmount = null,
    [Range(0, 999999999)] decimal BillCharges = 0m,
    // The total the cashier saw; a different saved total is a 400 on expectedGrandTotal, so cash is never taken on a stale total.
    [Range(0, 999999999)] decimal? ExpectedGrandTotal = null,
    // UPI QR payments: the 12-digit UTR of a UPI payment recorded with the sale (required for method Upi with PaidAmount > 0; UPI-D14).
    [MaxLength(50)] string? Utr = null,
    // Card payments: approval code / RRN (required, 4-12 letters/digits), optional last 4 digits and network. Bank transfer: ReceivedOn (optional); the UTR travels in Utr.
    [MaxLength(50)] string? Reference = null,
    [MaxLength(50)] string? CardLast4 = null,
    CardNetwork? CardNetwork = null,
    DateOnly? ReceivedOn = null,
    // R3b: the level the bill is made at; null = the customer's default (walk-in: Retail). Cheaper than the default needs Sales.PriceOverride.
    PriceLevel? PriceLevel = null
);

public record AddSalePaymentRequest(
    [Range(0.000001, 999999999)] decimal Amount,
    PaymentMethod PaymentMethod,
    [Range(0, 999999999)] decimal ExpectedDue,
    Guid? AccountId = null,
    // Required for method Upi (12 digits) and BankTransfer (6-22 letters/digits); unique per company among active payments of the method.
    [MaxLength(50)] string? Utr = null,
    // Card approval code / RRN (required for Card), optional last 4 digits and network; ReceivedOn for BankTransfer (optional, information only).
    [MaxLength(50)] string? Reference = null,
    [MaxLength(50)] string? CardLast4 = null,
    CardNetwork? CardNetwork = null,
    DateOnly? ReceivedOn = null
);

public record SaleReturnLineRequest([Required] Guid? SalesInvoiceLineId, Guid? ProductUnitId, [Range(0.001, 999999999)] decimal Qty);

public record RefundRequest(
    [Range(0.000001, 999999999)] decimal Amount,
    PaymentMethod PaymentMethod,
    Guid? AccountId = null,
    [MaxLength(200)] string? Reason = null,
    // UPI-D10: optional free-text reference (e.g. a UPI refund UTR); not unique.
    [MaxLength(50)] string? Reference = null,
    // PG-D26: refund the return through this gateway payment (the refund is requested after the return commits; AccountId and PaymentMethod are then ignored).
    Guid? GatewayPaymentId = null
);

public record CreateSaleReturnRequest(
    [Required] Guid? SalesInvoiceId,
    [Required] DateOnly ReturnDate,
    [MaxLength(300)] string? Reason,
    [MinLength(1)] SaleReturnLineRequest[] Lines,
    RefundRequest? Refund = null,
    [MaxLength(2)] IReadOnlyList<AiAssistedFieldRequest>? AiAssistedFields = null
);

public record AddSaleRefundRequest(
    [Range(0.000001, 999999999)] decimal Amount,
    PaymentMethod PaymentMethod,
    [Range(0, 999999999)] decimal ExpectedRefundable,
    Guid? AccountId = null,
    [MaxLength(200)] string? Reason = null,
    Guid? SalesReturnId = null,
    [MaxLength(50)] string? Reference = null
);

public record ReversePaymentRequest([MaxLength(200)] string? Reason = null, [MaxLength(2)] IReadOnlyList<AiAssistedFieldRequest>? AiAssistedFields = null);

public record SalesReturnListItemDto(
    Guid Id, string ReturnNo, DateOnly ReturnDate, Guid SalesInvoiceId, string InvoiceNo, string CustomerName,
    decimal Total, decimal RefundedAmount,
    Guid BranchId, string? BranchCode, string? BranchName,
    Guid? StockLocationId = null, string? StockLocationCode = null, string? StockLocationName = null
);

public record SalesReturnLineDto(
    Guid Id, string ProductName, string UnitLabel, string UnitCode, decimal Qty, decimal BaseQty, string BaseUnitLabel, short BaseUnitDecimalPlaces,
    decimal TaxableValue, decimal TaxAmount, decimal LineTotal,
    // ---- TP-4: the reversed tax rows of the return line (empty on history that missed the catch-up) and the original line's place of supply
    IReadOnlyList<SalesLineTaxDto>? Taxes = null, PlaceOfSupply? PlaceOfSupply = null,
    // ---- R3a: the sold line's MRP in this return line's own unit (null = none)
    decimal? Mrp = null
);

public record SalesReturnDetailDto(
    Guid Id, string ReturnNo, DateOnly ReturnDate, Guid SalesInvoiceId, string InvoiceNo, string CustomerName,
    string? Reason, decimal TaxableTotal, decimal TaxTotal, decimal Total, decimal RefundedAmount,
    string CreatedByName, DateTimeOffset CreatedAt,
    IReadOnlyList<SalesReturnLineDto> Lines, IReadOnlyList<SalesPaymentDto> Refunds,
    Guid BranchId, string? BranchCode, string? BranchName,
    Guid? StockLocationId = null, string? StockLocationCode = null, string? StockLocationName = null,
    // ---- Payment gateway (PG-D26): present on the create answer when the refund was requested through the gateway. The return is committed either way; a rejected refund
    // shows as GatewayRefund.Status = Failed (retry or record manually from the sale), a refund that could not even be requested as GatewayRefundError.
    GatewayRefundDto? GatewayRefund = null, string? GatewayRefundError = null
);

// ---- UPI QR payments (docs/features/upi-qr-payments.md, API contract)

public record CreateUpiAttemptRequest(
    [Required] Guid? AccountId,
    // At most 2 decimals, > 0 and <= the due: checked by the service (field Amount), so the error names the rule.
    decimal Amount,
    [Range(0, 999999999)] decimal? ExpectedDue = null
);

public record ConfirmUpiAttemptRequest([Required, MaxLength(50)] string? Utr);

/// <summary><see cref="Status"/> is computed on read: a Pending attempt past <see cref="ExpiresAt"/> shows Expired (nothing is written by a GET).
/// <see cref="ServerNow"/> lets the client run the countdown without trusting its own clock. <see cref="IntentUri"/> is what the QR encodes.</summary>
public record UpiPaymentAttemptDto(
    Guid Id, Guid SalesInvoiceId, string InvoiceNo, UpiPaymentAttemptStatus Status, PaymentProvider Provider, decimal Amount,
    Guid AccountId, string AccountName, string? PayeeVpa, string? PayeeName, DateTimeOffset ExpiresAt, DateTimeOffset CreatedAt,
    DateTimeOffset ServerNow, string? IntentUri, Guid? ConfirmedSalesPaymentId,
    // ---- Payment gateway (null for a manual QR): the QR to show (image URL or UPI intent payload), and where the automatic check stands.
    // CheckState: checking | delayed (the gateway did not answer) | needs_review; null for a manual QR and for a finished attempt.
    string? QrImageUrl = null, string? QrPayload = null, string? CheckState = null, DateTimeOffset? LastCheckedAt = null
);
