import type { AiAssistedFieldRequest } from '../../../shared/ai/ai.models';
import type { PrintDocType, PrintFormat } from '../../print/print.models';

/** Mirrors Domain PrintDocumentType (string enum, PascalCase). */
export type PrintSettingsDocType =
  | 'SalesInvoice' | 'SalesReturn' | 'Purchase' | 'PurchaseReturn' | 'StockTransfer'
  | 'Shipment' | 'Consignment' | 'SendBack' | 'StockAdjustment' | 'Expense';

/** Mirrors PrintDocumentTypeSettingDto; null = inherit. */
export interface PrintDocumentTypeSetting {
  documentType: PrintSettingsDocType | string;
  defaultFormat: PrintFormat | null;
  copies: number | null;
  copyLabelsEnabled: boolean | null;
}

/** Mirrors PrintSettingsDto: the raw stored row, every null means "inherit". `id` is null for a level without a row. */
export interface PrintSettingsRow {
  id: string | null;
  branchId: string | null;
  headerLines: string | null;
  footerText: string | null;
  termsText: string | null;
  signatureLabel: string | null;
  bankAccountName: string | null;
  bankName: string | null;
  bankAccountNumber: string | null;
  bankIfsc: string | null;
  bankBranchName: string | null;
  upiFinancialAccountId: string | null;
  logoId: string | null;
  logoSha256: string | null;
  showLogo: boolean | null;
  showBankDetails: boolean | null;
  showUpiQr: boolean | null;
  showHsn: boolean | null;
  showDiscount: boolean | null;
  showYouSaved: boolean | null;
  showSignature: boolean | null;
  showTerms: boolean | null;
  challanShowValue: boolean | null;
  updatedAt: string | null;
  documentTypes: PrintDocumentTypeSetting[];
  showPoweredBy?: boolean | null;
  /** R3a: show the MRP column on sales invoices; null = inherit (default on). */
  showMrp?: boolean | null;
  /** R3b: show the price level on sales invoices; null = inherit (default off). */
  showPriceLevel?: boolean | null;
  /** Who saved the row last (null for a level without a row). */
  updatedByName?: string | null;
}

/** Mirrors PrintSettingsListDto. */
export interface PrintSettingsList {
  company: PrintSettingsRow;
  branches: PrintSettingsRow[];
}

/** Mirrors PrintSettingsRequest: the PUT replaces the whole row including its document types. */
export interface PrintSettingsRequest {
  headerLines: string | null;
  footerText: string | null;
  termsText: string | null;
  signatureLabel: string | null;
  bankAccountName: string | null;
  bankName: string | null;
  bankAccountNumber: string | null;
  bankIfsc: string | null;
  bankBranchName: string | null;
  upiFinancialAccountId: string | null;
  showLogo: boolean | null;
  showBankDetails: boolean | null;
  showUpiQr: boolean | null;
  showHsn: boolean | null;
  showDiscount: boolean | null;
  showYouSaved: boolean | null;
  showSignature: boolean | null;
  showTerms: boolean | null;
  challanShowValue: boolean | null;
  documentTypes: PrintDocumentTypeSetting[];
  showPoweredBy: boolean | null;
  /** R3a: null = inherit (default on). */
  showMrp?: boolean | null;
  /** R3b: null = inherit (default off). */
  showPriceLevel?: boolean | null;
  /** Optional trailing audit markers for headerLines / footerText / termsText (no text). */
  aiAssistedFields?: AiAssistedFieldRequest[];
}

export interface EffectiveDocumentTypeSettings {
  documentType: PrintSettingsDocType | string;
  defaultFormat: PrintFormat;
  copies: number;
  copyLabelsEnabled: boolean;
}

/** Mirrors EffectivePrintSettings (branch, then company, then system default). */
export interface EffectivePrintSettings {
  headerLines: string | null;
  footerText: string | null;
  termsText: string | null;
  signatureLabel: string | null;
  bankAccountName: string | null;
  bankName: string | null;
  bankAccountNumber: string | null;
  bankIfsc: string | null;
  bankBranchName: string | null;
  upiFinancialAccountId: string | null;
  logoId: string | null;
  showLogo: boolean;
  showBankDetails: boolean;
  showUpiQr: boolean;
  showHsn: boolean;
  showDiscount: boolean;
  showYouSaved: boolean;
  showSignature: boolean;
  showTerms: boolean;
  challanShowValue: boolean;
  documentTypes: EffectiveDocumentTypeSettings[];
  showPoweredBy: boolean;
  /** R3a: effective MRP column setting (a missing value counts as on). */
  showMrp?: boolean;
  /** R3b: effective setting (a missing value counts as off). */
  showPriceLevel?: boolean;
}

/** Mirrors PrintSettingsPreviewRequest: the unsaved form of one level applied to a built-in sample document. */
export interface PrintSettingsPreviewRequest {
  branchId: string | null;
  documentType: PrintSettingsDocType | PrintDocType | string;
  format: PrintFormat;
  settings: PrintSettingsRequest;
}

/** Mirrors PrintLogoDto. */
export interface PrintLogoResult {
  logoId: string;
  sha256: string;
}
