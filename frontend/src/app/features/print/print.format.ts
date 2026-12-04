import type { PrintCurrency, PrintDocumentDto, PrintReference, PrintUpi } from './print.models';

/** Money as saved: currency decimals, Indian grouping, document currency symbol. Never used for quantities. */
export function money(value: number | null | undefined, currency: PrintCurrency): string {
  const n = value ?? 0;
  const d = currency.decimals ?? 2;
  return `${currency.symbol}${n.toLocaleString('en-IN', { minimumFractionDigits: d, maximumFractionDigits: d })}`;
}

/** yyyy-MM-dd (or full ISO) to dd-MM-yyyy; other text is returned unchanged. */
export function ddMMyyyy(iso: string): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(iso);
  return m ? `${m[3]}-${m[2]}-${m[1]}` : iso;
}

/** "<type>: <number> (<dd-MM-yyyy>)"; the date part is omitted when null. */
export function referenceLine(r: PrintReference): string {
  return `${r.type}: ${r.number}${r.date ? ` (${ddMMyyyy(r.date)})` : ''}`;
}

/** "Exchange rate: 1 <code> = <rate> <baseCode>" when the document currency differs from base, else null. */
/** Rate without digit grouping, 2-6 decimals: identical to the PDF's "0.00####". */
export function exchangeRateLine(c: PrintCurrency): string | null {
  if (c.code === c.baseCode) return null;
  return `Exchange rate: 1 ${c.code} = ${c.rate.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 6, useGrouping: false })} ${c.baseCode}`;
}

/** Paid and Due rows are hidden when both are zero (matches the PDF). */
export function showPaidDue(totals: { paid: number; due: number }): boolean {
  return !!(totals.paid || totals.due);
}

/** Entered quantity exactly as saved (BR1), no rounding, plus the snapshotted unit code. */
export function qtyWithUnit(qty: number, unitCode: string): string {
  return `${qty} ${unitCode}`;
}

/** Copies to render: one page per copy label, or a single unlabelled page. */
export function copyPages(doc: PrintDocumentDto): (string | null)[] {
  return doc.copyLabels.length > 0 ? doc.copyLabels : [null];
}

/** Standard UPI intent text for the QR (amount = due, PD-D30). */
export function upiIntent(upi: PrintUpi, currencyCode: string): string {
  const q = new URLSearchParams({ pa: upi.vpa, pn: upi.payeeName, am: upi.amount.toFixed(2), cu: currencyCode || 'INR' });
  return `upi://pay?${q.toString().replace(/\+/g, '%20')}`;
}

/** Installs an `@page` rule for the lifetime of a template; returns the remover. */
export function applyPageStyle(css: string): () => void {
  const el = document.createElement('style');
  el.setAttribute('data-print-page', '');
  el.textContent = css;
  document.head.appendChild(el);
  return () => el.remove();
}
