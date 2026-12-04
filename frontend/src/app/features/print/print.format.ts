import type { PrintCurrency, PrintDocumentDto, PrintUpi } from './print.models';

/** Money as saved: 2 dp, Indian grouping, document currency symbol. Never used for quantities. */
export function money(value: number | null | undefined, currency: PrintCurrency): string {
  const n = value ?? 0;
  return `${currency.symbol}${n.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`;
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
