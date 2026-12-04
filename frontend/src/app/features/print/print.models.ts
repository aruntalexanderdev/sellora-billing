// Mirrors the approved P1 contract in docs/features/print-documents.md (## API contract). camelCase.
export type PrintFormat = 'T80' | 'T112' | 'A4' | 'A5';
export const PRINT_FORMATS: readonly PrintFormat[] = ['T80', 'T112', 'A4', 'A5'];

export type PrintDocType =
  | 'sales-invoice' | 'sales-return' | 'purchase' | 'purchase-return'
  | 'stock-transfer' | 'shipment' | 'consignment' | 'send-back' | 'stock-adjustment' | 'expense';

export interface PrintOptions {
  allowedFormats: PrintFormat[];
  defaultFormat: PrintFormat;
  copies: number;
  nextCopyNo: number;
}

export interface PrintRequest {
  format: PrintFormat;
  copies?: number;
}

export interface PrintSeller {
  name: string;
  addressLines: string[];
  gstin?: string | null;
  phone?: string | null;
  email?: string | null;
  registrationType: 'Regular' | 'Composition' | string;
  logoId?: string | null;
}

export interface PrintParty {
  name: string;
  addressLines: string[];
  gstin?: string | null;
  placeOfSupply?: string | null;
}

export interface PrintMeta {
  number: string;
  date: string;
  branchName: string;
  reference?: { type: string; number: string } | null;
  fromLocation?: string | null;
  toLocation?: string | null;
  vehicle?: string | null;
  createdBy: string;
}

export interface PrintLine {
  sn: number;
  name: string;
  hsn?: string | null;
  enteredQty: number;
  unitCode: string;
  rate: number;
  listRate?: number | null;
  discount: number;
  taxableValue: number;
  taxRate: number;
  taxAmount: number;
  lineTotal: number;
}

export interface PrintTaxSummaryRow {
  componentCode: string;
  rate: number;
  taxable: number;
  tax: number;
}

export interface PrintTotals {
  taxable: number;
  tax: number;
  billDiscount: number;
  charges: number;
  roundOff?: number | null;
  net: number;
  paid: number;
  due: number;
  youSaved?: number | null;
}

export interface PrintCurrency {
  code: string;
  symbol: string;
  rate: number;
}

export interface PrintUpi {
  vpa: string;
  payeeName: string;
  amount: number;
}

export interface PrintColumns {
  hsn: boolean;
  mrp: boolean;
  discount: boolean;
  youSaved: boolean;
}

export interface PrintDocumentDto {
  documentType: PrintDocType | string;
  format: PrintFormat;
  title: string;
  copyLabels: string[];
  copyNo: number;
  isReprint: boolean;
  isCancelled: boolean;
  seller: PrintSeller;
  party?: PrintParty | null;
  meta: PrintMeta;
  lines: PrintLine[];
  taxSummary: PrintTaxSummaryRow[];
  totals: PrintTotals;
  currency: PrintCurrency;
  amountInWords: string;
  upi?: PrintUpi | null;
  // Shape not fixed by the spec (`bank?`): assumed to be a list of display lines (see report).
  bank?: PrintBank | null;
  footer?: string | null;
  terms?: string | null;
  signatureLabel?: string | null;
  columns: PrintColumns;
}

/** ASSUMPTION: contract only says `bank?`; fields below are the usual bank-detail set, all optional. */
export interface PrintBank {
  bankName?: string | null;
  accountName?: string | null;
  accountNumber?: string | null;
  ifsc?: string | null;
  branch?: string | null;
}
