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
  /** PD-D31: true builds the model without writing a log row (the PDF endpoint ignores it). */
  preview?: boolean;
}

export type PrintOutput = 'Browser' | 'Pdf' | string;

export interface PrintLogDto {
  id: string;
  documentType: string;
  documentId: string;
  documentNumber: string;
  format: PrintFormat;
  output: PrintOutput;
  copyNo: number;
  copies: number;
  printedAt: string;
  printedByUserId: string;
  printedByName?: string | null;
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
  /** PD-D39: heading for the party block (Customer / Supplier ...), supplied by the backend. */
  label: string;
  name: string;
  addressLines: string[];
  gstin?: string | null;
  placeOfSupply?: string | null;
}

export interface PrintReference {
  type: string;
  number: string;
  /** ISO date (yyyy-MM-dd) or null. */
  date: string | null;
}

export interface PrintMeta {
  number: string;
  date: string;
  branchName: string;
  references: PrintReference[];
  fromLocation?: string | null;
  toLocation?: string | null;
  vehicle?: string | null;
  createdBy: string;
  /** P3 (PD-D42): extra "label: value" rows (vehicle, driver, seal, location ...); defaults to []. */
  details?: PrintDetail[];
}

export interface PrintDetail {
  label: string;
  value: string;
}

export interface PrintOffer {
  name: string;
  amount: number;
}

export interface PrintLine {
  sn: number;
  name: string;
  hsn?: string | null;
  enteredQty: number;
  unitCode: string;
  rate: number;
  listRate?: number | null;
  /** R3a: the line's MRP snapshot per printed unit (tax-inclusive); null when none. Sales invoices only. */
  mrp?: number | null;
  discount: number;
  taxableValue: number;
  taxRate: number;
  taxAmount: number;
  lineTotal: number;
  /** R5a: the offer on this line, printed under the item; its amount is part of `discount`. */
  offer?: PrintOffer | null;
  /** P3: challan group header ("CN-1 -> Kochi"); a header row renders whenever it changes. */
  group?: string | null;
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
  /** R5a: the bill offer; own row before the manual bill discount. */
  billOffer?: PrintOffer | null;
  charges: number;
  roundOff?: number | null;
  net: number;
  paid: number;
  due: number;
  /** Value returned against the document so far; own row when > 0 (PD-D41). */
  returned?: number;
  youSaved?: number | null;
}

export interface PrintCurrency {
  code: string;
  symbol: string;
  rate: number;
  /** Money decimals of the document currency (PD-D39). */
  decimals: number;
  baseCode: string;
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
  /** P3: Rate/Value columns on challans; default true when absent. */
  value?: boolean;
}

/** P3 (PD-D42): Invoice (default) | Challan | Voucher. */
export type PrintLayout = 'Invoice' | 'Challan' | 'Voucher';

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
  bank?: PrintBank | null;
  footer?: string | null;
  terms?: string | null;
  signatureLabel?: string | null;
  columns: PrintColumns;
  layout?: PrintLayout;
  /** Mirrors PrintDocumentDto.PoweredBy: print the "Powered by Sellora" footer line. */
  poweredBy?: boolean;
}

/** Mirrors PrintBankDto. */
export interface PrintBank {
  bankName?: string | null;
  accountName?: string | null;
  accountNumber?: string | null;
  ifsc?: string | null;
  branch?: string | null;
}
