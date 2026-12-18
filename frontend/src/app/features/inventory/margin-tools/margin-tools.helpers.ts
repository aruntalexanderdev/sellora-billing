import type { PriceLevel } from '../../../shared/pricing/price-levels';
import type {
  BulkBatch,
  BulkFilters,
  BulkPreviewRequest,
  MarkupRoundingMode,
  PriceChangeBatchStatus,
  PriceChangeLineStatus,
  PriceChangeMethod,
  RoundingDirection,
} from './margin-tools.models';

// Pure helpers of the R3c margin tools screens. Price maths stays on the server (preview is the source of truth);
// nothing here recomputes a price.

export interface Option<T extends string> {
  value: T;
  label: string;
}

export const METHOD_OPTIONS: readonly Option<PriceChangeMethod>[] = [
  { value: 'OverCost', label: '% over cost' },
  { value: 'BelowMrp', label: '% below MRP' },
  { value: 'AdjustPercent', label: 'Adjust current price by %' },
  { value: 'MarkupRule', label: 'Set to markup rule' },
];

export const ROUNDING_MODE_OPTIONS: readonly Option<MarkupRoundingMode>[] = [
  { value: 'None', label: 'None (2 decimals)' },
  { value: 'Nearest005', label: 'To 0.05' },
  { value: 'Nearest1', label: 'To 1' },
  { value: 'EndIn9', label: 'End in 9 (49, 99)' },
];

export const ROUNDING_DIRECTION_OPTIONS: readonly Option<RoundingDirection>[] = [
  { value: 'Nearest', label: 'Nearest' },
  { value: 'Up', label: 'Up' },
];

export const LINE_STATUS_OPTIONS: readonly Option<PriceChangeLineStatus>[] = [
  { value: 'Pending', label: 'To change' },
  { value: 'Unchanged', label: 'Unchanged' },
  { value: 'Skipped', label: 'Skipped' },
  { value: 'Applied', label: 'Applied' },
  { value: 'Stale', label: 'Stale' },
  { value: 'Failed', label: 'Failed' },
];

export const METHOD_HINTS: Record<PriceChangeMethod, string> = {
  OverCost: 'Price = latest landed cost × (1 + percent). Units without a cost are skipped.',
  BelowMrp: 'Price = MRP × (1 − percent). Units without an MRP are skipped.',
  AdjustPercent: 'Price = current price × (1 + percent); a negative percent lowers it. Units without a price in this scope are skipped.',
  MarkupRule: 'Each product uses the most specific markup rule of its category, subcategory and level. Products without a rule are skipped.',
};

const labelOf = <T extends string>(options: readonly Option<T>[], value: T | null | undefined): string => options.find((o) => o.value === value)?.label ?? (value ?? '');

export const methodLabel = (m: PriceChangeMethod | null | undefined): string => labelOf(METHOD_OPTIONS, m);
export const lineStatusLabel = (s: PriceChangeLineStatus | null | undefined): string => labelOf(LINE_STATUS_OPTIONS, s);

/** "To 1 · up", or "None" for no rounding. */
export function roundingLabel(mode: MarkupRoundingMode | null | undefined, direction: RoundingDirection | null | undefined): string {
  if (!mode || mode === 'None') return 'None';
  const base = labelOf(ROUNDING_MODE_OPTIONS, mode);
  return direction === 'Up' ? `${base} · up` : `${base} · nearest`;
}

export const methodNeedsPercent = (m: PriceChangeMethod): boolean => m !== 'MarkupRule';
/** A markup-rule run takes its rounding from each rule. */
export const methodUsesRounding = (m: PriceChangeMethod): boolean => m !== 'MarkupRule';

/** Server limits of the percent per method (BulkPriceService). */
export function percentRange(m: PriceChangeMethod): { min: number; max: number } {
  switch (m) {
    case 'OverCost': return { min: 0, max: 1000 };
    case 'BelowMrp': return { min: 0, max: 99.9999 };
    case 'AdjustPercent': return { min: -99.9999, max: 1000 };
    default: return { min: 0, max: 0 };
  }
}

/** Message for an invalid percent of a method, or null when it is acceptable. */
export function percentError(m: PriceChangeMethod, percent: number | null): string | null {
  if (!methodNeedsPercent(m)) return null;
  if (percent === null || Number.isNaN(percent)) return 'Enter a percent.';
  const { min, max } = percentRange(m);
  if (percent < min || percent > max) return `The percent must be between ${min} and ${max}.`;
  if (Math.round(percent * 10000) / 10000 !== percent) return 'The percent can have at most 4 decimal places.';
  return null;
}

// ---- wizard state

export type WizardStep = 'setup' | 'preview' | 'result';

export interface WizardSetup {
  level: PriceLevel;
  /** '' = company price, else a branch id. */
  scopeId: string;
  method: PriceChangeMethod;
  percent: number | null;
  roundingMode: MarkupRoundingMode;
  roundingDirection: RoundingDirection;
  categoryId: string | null;
  subcategoryId: string | null;
  uncategorised: boolean;
  supplierId: string;
  search: string;
  reason: string;
}

export const DEFAULT_WIZARD_SETUP: WizardSetup = {
  level: 'Retail',
  scopeId: '',
  method: 'OverCost',
  percent: null,
  roundingMode: 'None',
  roundingDirection: 'Nearest',
  categoryId: null,
  subcategoryId: null,
  uncategorised: false,
  supplierId: '',
  search: '',
  reason: '',
};

/** Field -> message for the setup step (client mirror of the server rules; the server stays authoritative). */
export function validateSetup(s: WizardSetup): Record<string, string> {
  const errors: Record<string, string> = {};
  const reason = s.reason.trim();
  if (!reason) errors['reason'] = 'A reason is required.';
  else if (reason.length > 300) errors['reason'] = 'The reason must be at most 300 characters.';
  const pe = percentError(s.method, s.percent);
  if (pe) errors['percent'] = pe;
  if (s.uncategorised && s.method === 'MarkupRule') errors['filters'] = 'Markup rules need a category; use a percent method for uncategorised products.';
  else if (s.uncategorised && (s.categoryId || s.subcategoryId)) errors['filters'] = 'Uncategorised cannot be combined with a category.';
  return errors;
}

/** The preview request of a setup. Uncategorised clears the category pickers; a rule run sends no percent or rounding. */
export function buildPreviewRequest(s: WizardSetup): BulkPreviewRequest {
  const filters: BulkFilters = {
    categoryId: s.uncategorised ? null : s.categoryId,
    subcategoryId: s.uncategorised ? null : s.subcategoryId,
    uncategorised: s.uncategorised,
    supplierId: s.supplierId || null,
    search: s.search.trim() || null,
  };
  return {
    level: s.level,
    branchId: s.scopeId || null,
    method: s.method,
    percent: methodNeedsPercent(s.method) ? s.percent : null,
    roundingMode: methodUsesRounding(s.method) ? s.roundingMode : null,
    roundingDirection: methodUsesRounding(s.method) && s.roundingMode !== 'None' ? s.roundingDirection : null,
    filters,
    reason: s.reason.trim() || null,
  };
}

/** Rows the apply step will try to write: the "to change" rows. */
export const changedCount = (c: { changed: number } | null | undefined): number => c?.changed ?? 0;

/** The apply button needs the below-cost tick whenever the run has below-cost rows (AC-16). */
export function applyBlockedReason(o: { flagsBelowCost: number; acknowledged: boolean; changed: number; expired: boolean; applying: boolean }): string | null {
  if (o.expired) return 'This preview has expired. Preview the run again.';
  if (o.applying) return 'Applying…';
  if (o.changed === 0) return 'Nothing to change in this run.';
  if (o.flagsBelowCost > 0 && !o.acknowledged) return 'Tick the below-cost acknowledgement to apply.';
  return null;
}

/** Whole seconds until `expiresAt` (never negative). */
export function secondsLeft(expiresAt: string, now: number): number {
  const ms = new Date(expiresAt).getTime() - now;
  return Number.isNaN(ms) ? 0 : Math.max(0, Math.floor(ms / 1000));
}

/** "12:05" style countdown, or "Expired". */
export function countdownLabel(expiresAt: string, now: number): string {
  const s = secondsLeft(expiresAt, now);
  if (s <= 0) return 'Expired';
  const m = Math.floor(s / 60);
  const rest = s % 60;
  return `${m}:${rest.toString().padStart(2, '0')}`;
}

export const isExpired = (expiresAt: string, now: number): boolean => secondsLeft(expiresAt, now) <= 0;

/** Summary line of an apply result: "12 applied, 1 stale, ...". Zero parts are left out. */
export function resultSummary(r: { applied: number; stale: number; unchanged: number; skipped: number; failed: readonly unknown[] }): string {
  const parts: string[] = [`${r.applied} applied`];
  if (r.stale) parts.push(`${r.stale} stale`);
  if (r.unchanged) parts.push(`${r.unchanged} unchanged`);
  if (r.skipped) parts.push(`${r.skipped} skipped`);
  if (r.failed.length) parts.push(`${r.failed.length} failed`);
  return parts.join(', ');
}

export const BATCH_STATUS_LABEL: Record<PriceChangeBatchStatus, string> = {
  Previewed: 'Previewed',
  Applying: 'Applying',
  Applied: 'Applied',
  Expired: 'Expired',
};

export function batchStatusTone(s: PriceChangeBatchStatus): 'good' | 'warn' | 'bad' | 'info' | 'mute' {
  switch (s) {
    case 'Applied': return 'good';
    case 'Applying': return 'warn';
    case 'Previewed': return 'info';
    default: return 'mute';
  }
}

/** A run is still usable in the wizard when it is only previewed and has not expired. */
export const canContinueRun = (b: Pick<BulkBatch, 'status' | 'expiresAt'>, now: number): boolean => (b.status === 'Previewed' || b.status === 'Applying') && !isExpired(b.expiresAt, now);

// ---- price-change history report

export const MAX_REPORT_DAYS = 92;

/** Inclusive number of days between two yyyy-mm-dd dates (null when either is missing or the range is reversed). */
export function rangeDays(dateFrom: string, dateTo: string): number | null {
  if (!dateFrom || !dateTo) return null;
  const a = Date.parse(`${dateFrom}T00:00:00Z`);
  const b = Date.parse(`${dateTo}T00:00:00Z`);
  if (Number.isNaN(a) || Number.isNaN(b) || b < a) return null;
  return Math.round((b - a) / 86_400_000) + 1;
}

/** Client hint for the DQ7 limit; null when the range is fine or incomplete (the server enforces it). */
export function rangeHint(dateFrom: string, dateTo: string): string | null {
  if (dateFrom && dateTo && dateTo < dateFrom) return 'The end date is before the start date.';
  const days = rangeDays(dateFrom, dateTo);
  return days !== null && days > MAX_REPORT_DAYS ? `Choose at most ${MAX_REPORT_DAYS} days (this range is ${days}).` : null;
}

/** Label of a report row's source ("ManualEarlier" shows as "Manual (earlier)"). */
export function sourceLabel(source: string): string {
  return source === 'ManualEarlier' ? 'Manual (earlier)' : source;
}

export const SOURCE_FILTER_OPTIONS: readonly Option<'Manual' | 'Bulk' | 'Rule'>[] = [
  { value: 'Manual', label: 'Manual' },
  { value: 'Bulk', label: 'Bulk update' },
  { value: 'Rule', label: 'Markup rule' },
];

/** "₹1,234.50" (base currency, 2 decimals); "—" for no value. */
export function formatMoney(n: number | null | undefined): string {
  if (n == null || !Number.isFinite(n)) return '—';
  return (n < 0 ? '−₹' : '₹') + Math.abs(n).toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
}

/** "12.5%" / "—". */
export const formatPercent = (n: number | null | undefined): string => (n == null || !Number.isFinite(n) ? '—' : `${n}%`);
