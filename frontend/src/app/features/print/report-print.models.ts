// Mirrors the DRAFT P4a contract (docs/features/print-documents.md ## P4 design, PD-D50). camelCase.
import type { PrintSeller } from './print.models';

export type ReportOrientation = 'A4Portrait' | 'A4Landscape';
export type ReportColumnKind = 'money' | 'qty' | 'text' | 'date' | 'datetime' | 'int' | 'percent';
export type ReportAlign = 'left' | 'right' | 'center';
export type ReportCell = string | number | null;

export interface ReportPrintHeader {
  seller: PrintSeller;
  scopeLabel: string | null;
}
export interface ReportPrintFilter { label: string; value: string }
export interface ReportPrintPeriod { from: string | null; to: string | null }
export interface ReportPrintCurrency { code: string; symbol: string; decimals: number }
export interface ReportPrintSummary { label: string; value: string; kind: string }
export interface ReportPrintColumn {
  key: string;
  label: string;
  align: ReportAlign;
  kind: ReportColumnKind;
  widthHint: number | null;
  decimals: number | null;
}
export interface ReportPrintRow {
  cells: Record<string, ReportCell>;
  group: string | null;
  decimalsOverride: Record<string, number> | null;
}
export interface ReportPrintGroup { key: string; label: string; subtotals: Record<string, number> }
export interface ReportPrintTable {
  title: string | null;
  columns: ReportPrintColumn[];
  rows: ReportPrintRow[];
  groups: ReportPrintGroup[];
  totals: Record<string, number> | null;
}
export interface ReportPrintDto {
  reportKey: string;
  title: string;
  orientation: ReportOrientation;
  header: ReportPrintHeader;
  filters: ReportPrintFilter[];
  period: ReportPrintPeriod;
  generatedBy: string;
  generatedAt: string;
  generatedAtText: string;
  currency: ReportPrintCurrency;
  summary: ReportPrintSummary[];
  tables: ReportPrintTable[];
  notes: string[];
  rowCount: number;
}

export const REPORT_ORIENTATIONS: readonly ReportOrientation[] = ['A4Portrait', 'A4Landscape'];
export const isReportOrientation = (v: string | null | undefined): v is ReportOrientation => v === 'A4Portrait' || v === 'A4Landscape';

/** Default orientation per report key (design table); landscape unless listed (wide tables: purchases, stock-movement, hsn, vat, cash-flow, cash-bank, payments, outstanding). */
export const REPORT_DEFAULT_ORIENTATION: Record<string, ReportOrientation> = {
  profit: 'A4Portrait',
  expenses: 'A4Portrait',
  'payment-methods': 'A4Portrait',
};
export const defaultOrientation = (key: string): ReportOrientation => REPORT_DEFAULT_ORIENTATION[key] ?? 'A4Landscape';
