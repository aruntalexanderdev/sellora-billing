import { ddMMyyyy } from './print.format';
import type { ReportCell, ReportPrintColumn, ReportPrintCurrency, ReportPrintRow, ReportPrintTable } from './report-print.models';

/**
 * Rounds half away from zero on the decimal text (2.675 -> 2.68), as the server's decimal Math.Round(AwayFromZero) does;
 * toFixed/toLocaleString round the binary double (2.675 -> 2.67). Exponent notation shifts the digits without float error.
 */
const roundHalfAway = (n: number, decimals: number): number => {
  const shifted = Math.round(Number(`${Math.abs(n)}e${decimals}`));
  return Math.sign(n) * Number(`${shifted}e-${decimals}`);
};

/** Values that round to zero print without a sign ("0.00", not "-0.00"), matching the server-side formatter. */
const grouped = (n: number, decimals: number): string => {
  const rounded = roundHalfAway(n, decimals);
  return (rounded === 0 ? 0 : rounded).toLocaleString('en-IN', { minimumFractionDigits: decimals, maximumFractionDigits: decimals });
};

/** yyyy-MM-ddTHH:mm... to dd-MM-yyyy HH:mm (text is not time-zone shifted); other text is returned unchanged. */
export function ddMMyyyyHHmm(iso: string): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})[T ](\d{2}):(\d{2})/.exec(iso);
  return m ? `${m[3]}-${m[2]}-${m[1]} ${m[4]}:${m[5]}` : ddMMyyyy(iso);
}

const asNumber = (v: ReportCell): number | null => {
  if (v === null || v === '') return null;
  const n = typeof v === 'number' ? v : Number(v);
  return Number.isFinite(n) ? n : null;
};

/**
 * One cell by column kind. Money: currency decimals, en-IN grouping, no symbol. Qty: the column decimals, or the row's
 * override, and never rounded further (no decimals given = the value as sent). Date dd-MM-yyyy, datetime dd-MM-yyyy HH:mm,
 * percent 2 dp, int grouped without decimals. Null = empty.
 */
export function formatReportCell(value: ReportCell | undefined, col: ReportPrintColumn, currency: ReportPrintCurrency, row?: ReportPrintRow): string {
  if (value === null || value === undefined) return '';
  switch (col.kind) {
    case 'money': { const n = asNumber(value); return n === null ? String(value) : grouped(n, currency.decimals); }
    case 'qty': {
      const n = asNumber(value);
      if (n === null) return String(value);
      const d = row?.decimalsOverride?.[col.key] ?? col.decimals;
      return d === null || d === undefined ? String(n) : grouped(n, d);
    }
    case 'percent': { const n = asNumber(value); return n === null ? String(value) : `${grouped(n, 2)}%`; }
    case 'int': { const n = asNumber(value); return n === null ? String(value) : grouped(n, 0); }
    case 'date': return ddMMyyyy(String(value));
    case 'datetime': return ddMMyyyyHHmm(String(value));
    default: return String(value);
  }
}

/** Subtotal/total figure (a number the server computed over the whole filter), same formatting as the column. */
export function formatReportTotal(value: number | undefined, col: ReportPrintColumn, currency: ReportPrintCurrency): string {
  return value === undefined ? '' : formatReportCell(value, col, currency);
}

export type ReportBodyRow =
  | { type: 'group'; label: string }
  | { type: 'row'; row: ReportPrintRow }
  | { type: 'subtotal'; label: string; subtotals: Record<string, number> };

/** Flattens a table into body rows: a header row when the group changes, a subtotal row when it ends. */
export function bodyRows(table: ReportPrintTable): ReportBodyRow[] {
  const out: ReportBodyRow[] = [];
  const byKey = new Map(table.groups.map((g) => [g.key, g]));
  let current: string | null = null;
  const close = () => {
    if (current === null) return;
    const g = byKey.get(current);
    if (g && Object.keys(g.subtotals ?? {}).length > 0) out.push({ type: 'subtotal', label: `Subtotal: ${g.label}`, subtotals: g.subtotals });
  };
  for (const row of table.rows) {
    if (row.group !== current) {
      close();
      current = row.group;
      if (current !== null) out.push({ type: 'group', label: byKey.get(current)?.label ?? current });
    }
    out.push({ type: 'row', row });
  }
  close();
  return out;
}
