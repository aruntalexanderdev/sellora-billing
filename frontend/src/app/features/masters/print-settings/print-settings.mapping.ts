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
export const DOC_TYPE_ROWS: { type: PrintSettingsDocType; label: string; formats: PrintFormat[] }[] = [
  { type: 'SalesInvoice', label: 'Sales invoice', formats: ['T80', 'T112', 'A4', 'A5'] },
  { type: 'SalesReturn', label: 'Sales return', formats: ['A4', 'A5', 'T80', 'T112'] },
  { type: 'Purchase', label: 'Purchase', formats: ['A4', 'A5'] },
  { type: 'PurchaseReturn', label: 'Purchase return', formats: ['A4', 'A5'] },
  { type: 'StockTransfer', label: 'Stock transfer', formats: ['A4', 'A5'] },
  { type: 'Shipment', label: 'Shipment', formats: ['A4', 'A5'] },
  { type: 'Consignment', label: 'Consignment', formats: ['A4', 'A5'] },
  { type: 'SendBack', label: 'Send-back', formats: ['A4', 'A5'] },
  { type: 'StockAdjustment', label: 'Stock adjustment', formats: ['A4', 'A5'] },
  { type: 'Expense', label: 'Expense', formats: ['A4', 'A5'] },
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
  showYouSaved: TriState; showSignature: TriState; showTerms: TriState; challanShowValue: TriState;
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
    showTerms: toTri(row?.showTerms), challanShowValue: toTri(row?.challanShowValue),
    documentTypes: DOC_TYPE_ROWS.map((d) => {
      const s = types.find((t) => t.documentType === d.type);
      return { documentType: d.type, defaultFormat: s?.defaultFormat ?? '', copies: s?.copies ? String(s.copies) : '', copyLabels: toTri(s?.copyLabelsEnabled) };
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
    showTerms: fromTri(v.showTerms), challanShowValue: fromTri(v.challanShowValue),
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
