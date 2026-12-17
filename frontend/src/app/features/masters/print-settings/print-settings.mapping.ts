import type { PrintFormat } from '../../print/print.models';
import type { PrintDocumentTypeSetting, PrintSettingsDocType, PrintSettingsRequest, PrintSettingsRow } from './print-settings.models';

/** PD-D19: every boolean is Inherit / On / Off; null on the wire = inherit. */
export type TriState = 'inherit' | 'on' | 'off';

export const toTri = (v: boolean | null | undefined): TriState => (v === true ? 'on' : v === false ? 'off' : 'inherit');
export const fromTri = (t: TriState): boolean | null => (t === 'on' ? true : t === 'off' ? false : null);

/** Text fields: blank means inherit (null). */
export const textOrNull = (s: string | null | undefined): string | null => {
  const t = (s ?? '').trim();
  return t === '' ? null : t;
};

export const MAX_LOGO_BYTES = 512 * 1024;
export const MAX_COPIES = 3;
export const TEXT_LIMITS = { headerLines: 500, footerText: 1000, termsText: 2000, signatureLabel: 100, bankAccountName: 150, bankName: 100, bankAccountNumber: 40, bankIfsc: 20, bankBranchName: 100 } as const;

/** Document types the settings table lists (vouchers are out of the feature, PD-D30), with the allowed formats mirrored from the backend constant (PD-D9, PD-D20). */
/** `slug` is the print route segment; `hasCopyLabels` mirrors PrintDefaults.CopyLabelsFor (no labels for shipment, adjustment, expense). */
export const DOC_TYPE_ROWS: { type: PrintSettingsDocType; label: string; slug: string; formats: PrintFormat[]; hasCopyLabels: boolean }[] = [
  { type: 'SalesInvoice', label: 'Sales invoice', slug: 'sales-invoice', formats: ['T80', 'T112', 'A4', 'A5'], hasCopyLabels: true },
  { type: 'SalesReturn', label: 'Sales return', slug: 'sales-return', formats: ['A4', 'A5', 'T80', 'T112'], hasCopyLabels: true },
  { type: 'Purchase', label: 'Purchase', slug: 'purchase', formats: ['A4', 'A5'], hasCopyLabels: true },
  { type: 'PurchaseReturn', label: 'Purchase return', slug: 'purchase-return', formats: ['A4', 'A5'], hasCopyLabels: true },
  { type: 'StockTransfer', label: 'Stock transfer', slug: 'stock-transfer', formats: ['A4', 'A5'], hasCopyLabels: true },
  { type: 'Shipment', label: 'Shipment', slug: 'shipment', formats: ['A4', 'A5'], hasCopyLabels: false },
  { type: 'Consignment', label: 'Consignment', slug: 'consignment', formats: ['A4', 'A5'], hasCopyLabels: true },
  { type: 'SendBack', label: 'Send-back', slug: 'send-back', formats: ['A4', 'A5'], hasCopyLabels: true },
  { type: 'StockAdjustment', label: 'Stock adjustment', slug: 'stock-adjustment', formats: ['A4', 'A5'], hasCopyLabels: false },
  { type: 'Expense', label: 'Expense', slug: 'expense', formats: ['A4', 'A5'], hasCopyLabels: false },
];

export interface DocTypeFormValue {
  documentType: string;
  defaultFormat: PrintFormat | '';
  /** '' = inherit, otherwise '1'..'3' (a select value). */
  copies: string;
  copyLabels: TriState;
}

export interface PrintSettingsFormValue {
  headerLines: string; footerText: string; termsText: string; signatureLabel: string;
  bankAccountName: string; bankName: string; bankAccountNumber: string; bankIfsc: string; bankBranchName: string;
  /** '' = inherit. */
  upiFinancialAccountId: string;
  showLogo: TriState; showBankDetails: TriState; showUpiQr: TriState; showHsn: TriState; showDiscount: TriState;
  showYouSaved: TriState; showSignature: TriState; showTerms: TriState; challanShowValue: TriState; showPoweredBy: TriState; showMrp: TriState; showPriceLevel: TriState;
  documentTypes: DocTypeFormValue[];
}

/** Form value of a stored row (or of a level without a row: every field inherits). */
export function formValueFromRow(row: PrintSettingsRow | null): PrintSettingsFormValue {
  const types = row?.documentTypes ?? [];
  return {
    headerLines: row?.headerLines ?? '', footerText: row?.footerText ?? '', termsText: row?.termsText ?? '', signatureLabel: row?.signatureLabel ?? '',
    bankAccountName: row?.bankAccountName ?? '', bankName: row?.bankName ?? '', bankAccountNumber: row?.bankAccountNumber ?? '',
    bankIfsc: row?.bankIfsc ?? '', bankBranchName: row?.bankBranchName ?? '',
    upiFinancialAccountId: row?.upiFinancialAccountId ?? '',
    showLogo: toTri(row?.showLogo), showBankDetails: toTri(row?.showBankDetails), showUpiQr: toTri(row?.showUpiQr), showHsn: toTri(row?.showHsn),
    showDiscount: toTri(row?.showDiscount), showYouSaved: toTri(row?.showYouSaved), showSignature: toTri(row?.showSignature),
    showTerms: toTri(row?.showTerms), challanShowValue: toTri(row?.challanShowValue), showPoweredBy: toTri(row?.showPoweredBy), showMrp: toTri(row?.showMrp), showPriceLevel: toTri(row?.showPriceLevel),
    documentTypes: DOC_TYPE_ROWS.map((d) => {
      const s = types.find((t) => t.documentType === d.type);
      // A type without copy labels never sends the toggle (inherit).
      return { documentType: d.type, defaultFormat: s?.defaultFormat ?? '', copies: s?.copies ? String(s.copies) : '', copyLabels: d.hasCopyLabels ? toTri(s?.copyLabelsEnabled) : 'inherit' };
    }),
  };
}

/** Request for a PUT: blank text and Inherit become null; a document type with nothing set is not sent. */
export function requestFromFormValue(v: PrintSettingsFormValue): PrintSettingsRequest {
  const documentTypes: PrintDocumentTypeSetting[] = v.documentTypes
    .map((d) => ({ documentType: d.documentType, defaultFormat: d.defaultFormat === '' ? null : d.defaultFormat, copies: d.copies === '' ? null : Number(d.copies), copyLabelsEnabled: fromTri(d.copyLabels) }))
    .filter((d) => d.defaultFormat !== null || d.copies !== null || d.copyLabelsEnabled !== null);
  return {
    headerLines: textOrNull(v.headerLines), footerText: textOrNull(v.footerText), termsText: textOrNull(v.termsText), signatureLabel: textOrNull(v.signatureLabel),
    bankAccountName: textOrNull(v.bankAccountName), bankName: textOrNull(v.bankName), bankAccountNumber: textOrNull(v.bankAccountNumber),
    bankIfsc: textOrNull(v.bankIfsc), bankBranchName: textOrNull(v.bankBranchName),
    upiFinancialAccountId: v.upiFinancialAccountId || null,
    showLogo: fromTri(v.showLogo), showBankDetails: fromTri(v.showBankDetails), showUpiQr: fromTri(v.showUpiQr), showHsn: fromTri(v.showHsn),
    showDiscount: fromTri(v.showDiscount), showYouSaved: fromTri(v.showYouSaved), showSignature: fromTri(v.showSignature),
    showTerms: fromTri(v.showTerms), challanShowValue: fromTri(v.challanShowValue), showPoweredBy: fromTri(v.showPoweredBy), showMrp: fromTri(v.showMrp), showPriceLevel: fromTri(v.showPriceLevel),
    documentTypes,
  };
}

/** Client-side logo check (the server re-checks by magic bytes): PNG or JPG, at most 512 KB. */
export function validateLogoFile(file: { name: string; type: string; size: number }): string | null {
  const okType = file.type === 'image/png' || file.type === 'image/jpeg' || /\.(png|jpe?g)$/i.test(file.name);
  if (!okType) return 'The logo must be a PNG or JPG image.';
  if (file.size > MAX_LOGO_BYTES) return 'The logo must be 512 KB or smaller.';
  if (file.size === 0) return 'Choose a PNG or JPG image.';
  return null;
}

/** Measurements of a picked logo image: pixel size and the mean luminance (0 dark .. 1 light) of its opaque border pixels, null when unknown or transparent. */
export interface LogoMeasure {
  width: number;
  height: number;
  borderLuminance: number | null;
}

/** Advisory warnings shown before a logo is uploaded (the upload is still allowed). */
export function logoWarnings(m: LogoMeasure): string[] {
  const warnings: string[] = [];
  if (m.width > 0 && m.height > 0 && m.width / m.height > 4) warnings.push('Very wide logo: it is scaled down to fit the header and may print small.');
  if (Math.max(m.width, m.height) < 120) warnings.push('Low resolution: the logo may print blurry. Use an image at least 300 px wide.');
  if (m.borderLuminance !== null && m.borderLuminance < 0.35) warnings.push('Dark background: on thermal paper it prints as a solid black block. A white or transparent background works best.');
  return warnings;
}

/** Mean luminance of the opaque pixels on the edge of an RGBA buffer; null when the edge is (mostly) transparent. */
export function borderLuminance(data: Uint8ClampedArray, width: number, height: number): number | null {
  let sum = 0;
  let count = 0;
  let total = 0;
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      if (x !== 0 && y !== 0 && x !== width - 1 && y !== height - 1) continue;
      total++;
      const i = (y * width + x) * 4;
      if (data[i + 3] < 128) continue;
      sum += (0.2126 * data[i] + 0.7152 * data[i + 1] + 0.0722 * data[i + 2]) / 255;
      count++;
    }
  }
  return count === 0 || count < total / 2 ? null : sum / count;
}

/** Placeholder text of a text field: what a blank field prints (the inherited value, else nothing). */
export function inheritPlaceholder(inherited: string | null | undefined, isBranch: boolean, fallback?: string): string {
  const value = (inherited ?? '').trim() || fallback;
  if (!value) return isBranch ? 'Blank = inherit (company has none)' : 'Blank = none';
  const oneLine = value.replace(/\s*\n\s*/g, ' / ');
  return `Blank = ${isBranch ? 'inherit' : 'default'}: ${oneLine.length > 60 ? oneLine.slice(0, 57) + '…' : oneLine}`;
}
