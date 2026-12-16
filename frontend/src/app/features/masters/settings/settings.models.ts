/** Mirrors Domain ReceiptPostingMode (string enum). */
export type ReceiptPostingMode = 'Direct' | 'SupervisorApproval';

/** Mirrors Domain GstRegistrationType (string enum), BR13/PD-D24. */
export type GstRegistrationType = 'Regular' | 'Composition';

export interface BusinessSettings {
  id: string;
  businessName: string;
  addressLine: string | null;
  city: string | null;
  state: string | null;
  gstin: string | null;
  phone: string | null;
  email: string | null;
  invoicePrefix: string;
  baseCurrencyId: string;
  baseCurrencyCode: string;
  baseCurrencySymbol: string;
  companyId: string;
  receiptPostingMode: ReceiptPostingMode;
  receiptSeparationOfDuties: boolean;
  /** Maker-checker for stock transfer requests: the creator / submitter cannot approve. Applies to requests submitted afterwards. */
  transferApprovalSeparationOfDuties: boolean;
  /** FI-D48: requests at or above this estimated value (base currency) need the requesting branch's approval first; null = off. */
  transferRequesterApprovalThreshold?: number | null;
  /** `state` above is the read-only legacy hint, shown only while stateId is null (D6). */
  countryId: string | null;
  countryName: string | null;
  stateId: string | null;
  stateName: string | null;
  /** Whether stored selling prices include tax (T2/T18). */
  sellingPricesIncludeTax: boolean;
  /** Cap of a whole-bill discount in percent; null = no cap (T15). */
  maxBillDiscountPercent: number | null;
  /** Date (yyyy-MM-dd) from which a GST-taxable line without HSN is blocked; null = warning only (T11). */
  hsnRequiredFrom?: string | null;
  /** Read-only: active products under a GST-taxable profile without HSN; null when the company has no country. */
  productsWithoutHsnCount?: number | null;
  /** NT-D31: days notifications are kept (7-365); the UI treats a missing value as 90. */
  notificationRetentionDays?: number | null;
  /** PD-D24: decides the invoice title (Tax Invoice vs Bill of Supply); the UI treats a missing value as Regular. */
  gstRegistrationType?: GstRegistrationType | null;
  /** #80: stored business time zone (IANA id); null = automatic from the country. */
  timeZoneId?: string | null;
  /** #80: the zone in effect (stored, else the country's, else Asia/Kolkata). */
  effectiveTimeZoneId?: string | null;
  /** R3a (D-O9): above-MRP sales lines are refused for everyone; the UI treats a missing value as off. */
  blockSalesAboveMrp?: boolean;
}

export interface UpdateBusinessSettingsRequest {
  businessName: string;
  addressLine?: string | null;
  city?: string | null;
  gstin?: string | null;
  phone?: string | null;
  email?: string | null;
  invoicePrefix: string;
  baseCurrencyId: string;
  /** Omitted = unchanged. Applies only to receipts recorded afterwards. */
  receiptPostingMode?: ReceiptPostingMode;
  receiptSeparationOfDuties?: boolean;
  /** Omitted = unchanged. Applies only to transfer requests submitted afterwards. */
  transferApprovalSeparationOfDuties?: boolean;
  /** FI-D48: omitted = unchanged; clearing needs clearTransferRequesterApprovalThreshold. */
  transferRequesterApprovalThreshold?: number | null;
  clearTransferRequesterApprovalThreshold?: boolean;
  /** Always post the current values: null clears the link (D17/D22). */
  countryId: string | null;
  stateId: string | null;
  sellingPricesIncludeTax: boolean;
  /** 0-100; always post the current value, null clears the cap. */
  maxBillDiscountPercent: number | null;
  /** Omitted/null = unchanged (T34); clearing needs clearHsnRequiredFrom. */
  hsnRequiredFrom?: string | null;
  /** true removes the date (warning only again); wins over hsnRequiredFrom. */
  clearHsnRequiredFrom?: boolean;
  /** NT-D49: integer 7-365. */
  notificationRetentionDays: number;
  /** PD-D24: omitted = unchanged. */
  gstRegistrationType?: GstRegistrationType;
  /** #80: '' = automatic (from the country), an IANA id = override; omitted = unchanged. */
  timeZoneId?: string;
  /** R3a: omitted = unchanged; a change is audited server-side. */
  blockSalesAboveMrp?: boolean;
}
