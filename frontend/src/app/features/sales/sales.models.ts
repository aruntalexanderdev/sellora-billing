import type { LevelPrice, PriceLevel, PriceScope } from '../../shared/pricing/price-levels';
import type { AiAssistedFieldRequest } from '../../shared/ai/ai.models';
import type { BranchFields, LocationFields } from '../../shared/scope/scope.models';
import type { CardNetwork } from '../../shared/payments/payment-references';
import type { GatewayCheckState, GatewayProvider, GatewayRefund } from '../../shared/payments/gateway.models';
import type { PlaceOfSupply, TaxDocumentPreview, TaxRegime, TaxRowView } from '../../shared/tax/tax-preview.models';

export type { CardNetwork };
export type SalesStatus = 'Completed' | 'Cancelled';
export type PaymentStatus = 'Due' | 'PartiallyPaid' | 'Paid';
export type PaymentMethod = 'Cash' | 'Upi' | 'Card' | 'Credit' | 'BankTransfer';
export type PaymentEntryKind = 'Payment' | 'Refund' | 'Reversal';

/** Mirrors `SaleCatalogUnitDto`: an active, sellable product unit with its current list price. */
export interface SaleCatalogUnit {
  productUnitId: string;
  unitId: string;
  unitCode: string;
  displayName: string;
  conversionFactorToBase: number;
  decimalPlaces: number;
  isBaseUnit: boolean;
  /** The product's default sales unit. */
  isDefault: boolean;
  currentPrice: number | null;
  barcode: string | null;
  /** R3a: MRP of the first FIFO layer at the location in this unit (else the master MRP). */
  mrp?: number | null;
  /** R3a: `currentPrice ?? mrp`. */
  suggestedPrice?: number | null;
  /** R3a: FIFO batches in draw order, adjacent same-MRP layers merged (base quantities). */
  mrpLayers?: SaleMrpLayer[] | null;
  /** R3b: `currentPrice` is resolved for the requested level (Retail by default) at the active branch; these say which row supplied it (null with no list price). */
  priceLevelUsed?: PriceLevel | null;
  priceScope?: PriceScope | null;
  /** R3b: the same resolution for every level, so the POS can switch the bill's level without reloading. */
  levelPrices?: LevelPrice[] | null;
}

/** Mirrors `SaleMrpLayerDto`: base units on hand whose MRP in the sold unit is `mrp` (null = no MRP). */
export interface SaleMrpLayer {
  baseQty: number;
  mrp: number | null;
}

/** Mirrors `SaleBarcodeMatchDto`: the product (full catalog payload) and the exact unit the barcode identifies. */
export interface SaleBarcodeMatch {
  product: SaleCatalogProduct;
  productUnitId: string;
}

/** Mirrors `SaleReturnUnitDto`: a unit a return line may be entered in. */
export interface SaleReturnUnit {
  productUnitId: string;
  unitCode: string;
  displayName: string;
  decimalPlaces: number;
  conversionFactorToBase: number;
  isLineUnit: boolean;
  /** Returnable base quantity / factor, truncated to the unit's decimals. Guidance only. */
  maxQty: number;
}

export interface SaleCatalogProduct {
  productId: string;
  sku: string;
  name: string;
  category: string | null;
  categoryId?: string | null;
  subcategoryId?: string | null;
  baseUnitLabel: string;
  quantityOnHand: number;
  /** Deprecated mirror of the tax profile's rate; totals come from the server preview. */
  taxRatePercent: number;
  units: SaleCatalogUnit[];
  /** TP-4: the unit prices are tax-inclusive shelf prices. */
  priceIncludesTax?: boolean;
  /** TP-4: effective HSN/SAC (product, else subcategory). */
  hsnCode?: string | null;
  /** TP-5a: set when the product has no sales tax profile or valid version today, so its tax is not a real rate. */
  taxWarning?: string | null;
  /** R3a: the company setting; above-MRP lines are refused for everyone. */
  blockSalesAboveMrp?: boolean;
}

export interface SalesInvoiceListItem extends BranchFields, LocationFields {
  id: string;
  invoiceNo: string;
  customerName: string;
  invoiceDate: string;
  grandTotal: number;
  paidAmount: number;
  dueAmount: number;
  paymentStatus: PaymentStatus;
  status: SalesStatus;
}

/** A purchase batch a sale line drew stock from, at the batch's cost. */
export interface SaleBatchConsumption {
  purchaseBatchId: string;
  internalBatchNo: string;
  supplierBatchNumber: string | null;
  sourceType: 'Purchase' | 'Adjustment';
  sourceRefNo: string;
  purchaseOrderId: string | null;
  qtyBaseUnits: number;
  returnedQtyBaseUnits: number;
  unitCost: number;
}

export interface SalesInvoiceLine {
  id: string;
  productId: string;
  productName: string;
  productUnitId: string;
  unitLabel: string;
  unitCode: string;
  conversionFactorToBase: number;
  unitDecimalPlaces: number;
  qty: number;
  baseQty: number;
  baseUnitLabel: string;
  baseUnitDecimalPlaces: number;
  unitPrice: number;
  /** Open list price at sale time; null on legacy lines ("not recorded"). */
  listUnitPrice: number | null;
  priceOverridden: boolean;
  taxRatePercent: number;
  discount: number;
  taxableValue: number;
  taxAmount: number;
  lineTotal: number;
  costOfGoodsSold: number;
  returnedBaseQty: number;
  returnableBaseQty: number;
  /** Units a return may be entered in (empty when cancelled or nothing is returnable). */
  returnUnits: SaleReturnUnit[];
  batchConsumptions: SaleBatchConsumption[];
  /** TP-4 tax snapshot (absent / empty on history). */
  taxes?: SalesLineTax[] | null;
  taxProfileId?: string | null;
  taxProfileName?: string | null;
  placeOfSupply?: PlaceOfSupply | null;
  /** `unitPrice` and `discount` include tax. */
  priceIncludesTax?: boolean;
  hsnCode?: string | null;
  billDiscountShare?: number;
  billChargeShare?: number;
  /** R3a: MRP snapshot per sold unit, the tax-inclusive unit price after discount it was checked against, the override flag and reason. */
  mrp?: number | null;
  mrpCheckUnitPrice?: number | null;
  aboveMrp?: boolean;
  aboveMrpReason?: string | null;
  priceSource?: SalesLinePriceSource | null;
  /** R3b: the level whose list price was used and its scope (null for MRP, manual and pre-R3b lines). */
  priceLevel?: PriceLevel | null;
  priceScope?: PriceScope | null;
  /** R5a: the line offer as it was at the sale (`discount` is the manual discount) and the line's share of the bill offer. */
  offer?: SaleOffer | null;
  billOfferShare?: number;
}

/** Mirrors `SaleOfferDto`: an offer applied to a line or a bill. */
export interface SaleOffer {
  id: string;
  name: string;
  kind: 'LinePercent' | 'LineAmount' | 'BillPercent' | 'BillAmount';
  value: number;
  amount: number;
}

export type SalesLinePriceSource = 'List' | 'Mrp' | 'Manual';

/** Mirrors `SalesLineTaxDto`; satisfies `TaxRowView`. */
export type SalesLineTax = TaxRowView;

/** Mirrors `SalesWarningDto`. */
export interface SalesWarning {
  field: string;
  message: string;
}

export interface SalesPayment {
  id: string;
  kind: PaymentEntryKind;
  paymentDate: string;
  amount: number;
  paymentMethod: PaymentMethod;
  createdByName: string;
  createdAt: string;
  isReversed: boolean;
  reason: string | null;
  returnNo: string | null;
  /** UPI QR payments (absent / null on older rows): the UTR of a UPI payment, or a refund's free-text reference. */
  reference?: string | null;
  provider?: PaymentProvider | null;
  /** Payee VPA / name shown on the QR, as snapshotted when the payment was confirmed. */
  upiVpa?: string | null;
  upiPayeeName?: string | null;
  /** Card / bank transfer payments (null on other methods and older rows): `reference` is then the approval code / RRN or the UTR. */
  cardLast4?: string | null;
  cardNetwork?: CardNetwork | null;
  /** Bank transfer only, information only (CB-D10). yyyy-mm-dd. */
  receivedOn?: string | null;
  /** Payment gateway (null on manual rows): the gateway payment this entry books / refunds and the provider's payment id. */
  gatewayPaymentId?: string | null;
  providerPaymentId?: string | null;
}

export type PaymentProvider = GatewayProvider;
export type UpiAttemptStatus = 'Pending' | 'Confirmed' | 'Expired' | 'Cancelled' | 'NeedsReview';

/** Mirrors `UpiPaymentAttemptDto`. `status` is computed by the server on read (Pending past `expiresAt` = Expired). */
export interface UpiPaymentAttempt {
  id: string;
  salesInvoiceId: string;
  invoiceNo: string;
  status: UpiAttemptStatus;
  provider: PaymentProvider;
  amount: number;
  accountId: string;
  accountName: string;
  /** Null on a gateway attempt (the QR belongs to the gateway). */
  payeeVpa: string | null;
  payeeName: string | null;
  expiresAt: string;
  createdAt: string;
  /** Server clock at read time: the countdown runs on it, not on the browser's clock. */
  serverNow: string;
  /** What the QR encodes (`upi://pay?...`), built by the server. */
  intentUri: string | null;
  confirmedSalesPaymentId: string | null;
  /** Gateway attempts only (absent / null on a manual QR). Razorpay gives an image URL; `qrPayload` is null for it (PG-D42). */
  qrImageUrl?: string | null;
  qrPayload?: string | null;
  checkState?: GatewayCheckState | null;
  lastCheckedAt?: string | null;
}

/** Mirrors `CreateUpiAttemptRequest`. */
export interface CreateUpiAttemptRequest {
  accountId: string;
  amount: number;
  expectedDue?: number | null;
}

export interface SalesReturnSummary {
  id: string;
  returnNo: string;
  returnDate: string;
  total: number;
  refundedAmount: number;
}

export interface SalesInvoiceDetail extends BranchFields, LocationFields {
  /** R5a: the bill offer as it was at the sale; `discountTotal` includes every offer and manual discount. */
  billOffer?: SaleOffer | null;
  id: string;
  invoiceNo: string;
  customerId: string;
  customerName: string;
  invoiceDate: string;
  paymentMethod: PaymentMethod;
  paidAmount: number;
  dueAmount: number;
  paymentStatus: PaymentStatus;
  subtotal: number;
  taxTotal: number;
  discountTotal: number;
  grandTotal: number;
  status: SalesStatus;
  createdByName: string;
  createdAt: string;
  cancelledAt: string | null;
  lines: SalesInvoiceLine[];
  payments: SalesPayment[];
  returnedAmount: number;
  netTotal: number;
  refundableAmount: number;
  returns: SalesReturnSummary[];
  /** Seller GSTIN snapshot (null for legacy invoices / unregistered branches). */
  sellerGstin: string | null;
  /** TP-4. `taxableTotal` falls back to subtotal - discount for history; `regime` is null for history. */
  taxableTotal?: number;
  billDiscountPercent?: number | null;
  billDiscountAmount?: number;
  billCharges?: number;
  placeOfSupply?: PlaceOfSupply | null;
  regime?: TaxRegime | null;
  placeOfSupplyStateId?: string | null;
  placeOfSupplyStateName?: string | null;
  sellerStateId?: string | null;
  sellerStateName?: string | null;
  /** TP-4 review (T31b): seller block set by the server from the branch / company, readable without Masters.View. */
  sellerName?: string | null;
  sellerAddress?: string | null;
  sellerTaxIdLabel?: string | null;
  sellerStateGstCode?: string | null;
  placeOfSupplyStateGstCode?: string | null;
  partyTaxStatus?: string;
  /** Only the create response carries warnings. */
  warnings?: SalesWarning[] | null;
  /** R3b: the level the bill was made at (null on invoices from before R3b). */
  priceLevel?: PriceLevel | null;
}

export interface CreateSaleLineRequest {
  productId: string;
  productUnitId: string;
  qty: number;
  unitPrice: number;
  discount: number;
  /** True when the cashier deliberately changed the price (or discounted); needs Sales.PriceOverride. */
  overridePrice: boolean;
  /** R3a: why a line above its MRP is sold anyway (needs Sales.PriceOverride). Max 200. */
  aboveMrpReason?: string | null;
}

export interface CreateSaleRequest {
  customerId: string;
  invoiceDate: string;
  paymentMethod: PaymentMethod;
  paidAmount: number;
  accountId?: string | null;
  /** Selling location; omitted/null = the working branch's default store. */
  stockLocationId?: string | null;
  lines: CreateSaleLineRequest[];
  /** TP-4: at most one of the bill discount percent and amount (needs Sales.BillDiscount). */
  billDiscountPercent?: number | null;
  billDiscountAmount?: number | null;
  billCharges?: number;
  /** The total the cashier saw; a different saved total is a 400 on `expectedGrandTotal`. */
  expectedGrandTotal?: number | null;
  /** 12-digit UTR of a UPI payment recorded with the sale (static-QR path, UPI-D14); required for Upi with paidAmount > 0. */
  utr?: string | null;
  /** Card: approval code / RRN (required, 4-12 letters/digits), optional last 4 and network; BankTransfer: optional receivedOn (the UTR travels in `utr`). */
  reference?: string | null;
  cardLast4?: string | null;
  cardNetwork?: CardNetwork | null;
  receivedOn?: string | null;
  /** R3b: the level the bill is made at; omitted/null = the customer's default. Cheaper than the default needs Sales.PriceOverride. */
  priceLevel?: PriceLevel | null;
}

/** Mirrors `SalePreviewRequest`: the cart of a `CreateSaleRequest` without the payment. */
export interface SalePreviewRequest {
  customerId: string;
  invoiceDate: string;
  stockLocationId: string | null;
  priceLevel: PriceLevel | null;
  billDiscountPercent?: number | null;
  billDiscountAmount?: number | null;
  billCharges: number;
  lines: { productId: string; productUnitId: string; qty: number; unitPrice: number; discount: number }[];
}

/** Mirrors `SalePreviewLineDto`: one line as it would be saved (a cart row split by MRP has several). */
export interface SalePreviewLine {
  qty: number;
  unitPrice: number;
  mrp: number | null;
  aboveMrp: boolean;
  stockShort: boolean;
  /** R5a: the line's offer; its amount is part of the tax line's `lineDiscount`. */
  offer?: SaleOffer | null;
}

/** Mirrors `SalePreviewDto`. `lines` runs parallel to `tax.lines`, whose `index` is the cart line in the request. */
export interface SalePreview {
  tax: TaxDocumentPreview;
  lines: SalePreviewLine[];
  billOffer?: SaleOffer | null;
  /** The nearest bill offer not reached yet and what the bill, tax included, still needs. */
  nextBillOffer?: { name: string; missingAmount: number } | null;
}

export interface AddSalePaymentRequest {
  amount: number;
  paymentMethod: PaymentMethod;
  expectedDue: number;
  accountId?: string | null;
  /** Required for method Upi (12 digits) and BankTransfer (6-22 letters/digits). */
  utr?: string | null;
  /** Card: approval code / RRN (required), optional last 4 and network; BankTransfer: optional receivedOn. */
  reference?: string | null;
  cardLast4?: string | null;
  cardNetwork?: CardNetwork | null;
  receivedOn?: string | null;
}

export interface RefundDetails {
  amount: number;
  paymentMethod: PaymentMethod;
  accountId?: string | null;
  reason?: string | null;
  /** UPI-D10: optional free-text reference (at most 50 characters, not unique). */
  reference?: string | null;
  /** PG-D26: refund through this gateway payment (requested after the return commits; accountId / paymentMethod are then ignored). */
  gatewayPaymentId?: string | null;
}

export interface AddSaleRefundRequest extends RefundDetails {
  expectedRefundable: number;
  salesReturnId?: string | null;
}

export interface CreateSaleReturnRequest {
  salesInvoiceId: string;
  returnDate: string;
  reason?: string | null;
  lines: { salesInvoiceLineId: string; productUnitId?: string | null; qty: number }[];
  refund?: RefundDetails | null;
  aiAssistedFields?: AiAssistedFieldRequest[];
}

export interface SalesReturnListItem extends BranchFields, LocationFields {
  id: string;
  returnNo: string;
  returnDate: string;
  salesInvoiceId: string;
  invoiceNo: string;
  customerName: string;
  total: number;
  refundedAmount: number;
}

export interface SalesReturnLine {
  id: string;
  productName: string;
  unitLabel: string;
  unitCode: string;
  qty: number;
  baseQty: number;
  baseUnitLabel: string;
  baseUnitDecimalPlaces: number;
  taxableValue: number;
  taxAmount: number;
  lineTotal: number;
  /** TP-4: the reversed tax rows (empty on history without rows). */
  taxes?: SalesLineTax[] | null;
  placeOfSupply?: PlaceOfSupply | null;
  /** R3a: the sold line's MRP in this return line's unit. */
  mrp?: number | null;
}

export interface SalesReturnDetail extends BranchFields, LocationFields {
  id: string;
  returnNo: string;
  returnDate: string;
  salesInvoiceId: string;
  invoiceNo: string;
  customerName: string;
  reason: string | null;
  taxableTotal: number;
  taxTotal: number;
  total: number;
  refundedAmount: number;
  createdByName: string;
  createdAt: string;
  lines: SalesReturnLine[];
  refunds: SalesPayment[];
  /** Present on the create answer when the refund went through the gateway; Failed = retry or record manually from the sale. */
  gatewayRefund?: GatewayRefund | null;
  gatewayRefundError?: string | null;
}
