import { levelName, type PriceLevelOption } from '../../../shared/pricing/price-levels';
import type { BadgeTone } from '../../../shared/ui/badge/badge';
import type { OfferItem, OfferKind, OfferStatus, OfferTarget } from './offers.models';

/** Offer wording shared by the list, the detail and the editor's summary, so an offer reads the same everywhere. */

export const OFFER_KINDS: { kind: OfferKind; label: string }[] = [
  { kind: 'LinePercent', label: 'Percent off items' },
  { kind: 'LineAmount', label: 'Flat amount off a product' },
  { kind: 'BillPercent', label: 'Percent off the bill' },
  { kind: 'BillAmount', label: 'Flat amount off the bill' },
];
export const kindLabel = (kind: OfferKind): string => OFFER_KINDS.find((k) => k.kind === kind)?.label ?? kind;
export const isPercent = (kind: OfferKind): boolean => kind === 'LinePercent' || kind === 'BillPercent';
export const isLineOffer = (kind: OfferKind): boolean => kind === 'LinePercent' || kind === 'LineAmount';

export const OFFER_STATUSES: { status: OfferStatus; label: string; tone: BadgeTone }[] = [
  { status: 'Active', label: 'Active', tone: 'good' },
  { status: 'Pending', label: 'Pending approval', tone: 'warn' },
  { status: 'Scheduled', label: 'Scheduled', tone: 'info' },
  { status: 'Draft', label: 'Draft', tone: 'mute' },
  { status: 'Rejected', label: 'Rejected', tone: 'bad' },
  { status: 'Paused', label: 'Paused', tone: 'warn' },
  { status: 'Expired', label: 'Expired', tone: 'mute' },
  { status: 'Ended', label: 'Ended', tone: 'mute' },
];
export const statusLabel = (s: OfferStatus): string => OFFER_STATUSES.find((x) => x.status === s)?.label ?? s;
export const statusTone = (s: OfferStatus): BadgeTone => OFFER_STATUSES.find((x) => x.status === s)?.tone ?? 'mute';

export const WEEKDAYS = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];
export const EVERY_DAY = 127;

/** ₹2,000 or ₹12.50: whole amounts without decimals. */
export function rupees(amount: number): string {
  const whole = Number.isInteger(amount);
  return '₹' + amount.toLocaleString('en-IN', { minimumFractionDigits: whole ? 0 : 2, maximumFractionDigits: whole ? 0 : 4 });
}

/** "28 Dec 2026, 5:30 pm" from a wall-clock time without a zone (read as it is, never shifted). */
export function wallTime(value: string): string {
  const d = new Date(value);
  return Number.isNaN(d.getTime()) ? '…' : d.toLocaleString('en-IN', { day: 'numeric', month: 'short', year: 'numeric', hour: 'numeric', minute: '2-digit' });
}

/** "5:30 pm" from "17:30" or "17:30:00". */
export const clockTime = (time: string): string => new Date(`2026-01-01T${time}`).toLocaleTimeString('en-IN', { hour: 'numeric', minute: '2-digit' });

export type OfferTerms = Pick<OfferItem, 'kind' | 'value' | 'maxDiscount' | 'minBillAmount' | 'targets' | 'startsAt' | 'endsAt' | 'weekdays' | 'windowStart' | 'windowEnd' | 'priceLevels'>;

/** "20% off, up to ₹50" or "₹15 off". */
export function discountText(o: Pick<OfferTerms, 'kind' | 'value' | 'maxDiscount'>): string {
  const base = isPercent(o.kind) ? `${o.value}% off` : `${rupees(o.value)} off`;
  return o.maxDiscount ? `${base}, up to ${rupees(o.maxDiscount)}` : base;
}

export const targetText = (t: Pick<OfferTarget, 'name' | 'unitName'>): string => (t.unitName ? `${t.name}, ${t.unitName}` : t.name);

/** What it applies to; `limit` keeps list rows short ("Snacks, Rice and 3 more"). */
export function appliesToText(o: Pick<OfferTerms, 'kind' | 'minBillAmount' | 'targets'>, limit = Infinity): string {
  if (!isLineOffer(o.kind)) return `bills of ${rupees(o.minBillAmount ?? 0)} or more`;
  const names = o.targets.map(targetText);
  const shown = names.slice(0, limit).join(', ');
  const text = names.length > limit ? `${shown} and ${names.length - limit} more` : shown;
  return o.kind === 'LineAmount' ? `${text}, for each one sold` : text;
}

export function daysText(o: Pick<OfferTerms, 'weekdays' | 'windowStart' | 'windowEnd'>): string {
  const days = o.weekdays === EVERY_DAY ? 'Every day' : WEEKDAYS.filter((_, i) => o.weekdays & (1 << i)).join(', ');
  return o.windowStart && o.windowEnd ? `${days}, ${clockTime(o.windowStart)} to ${clockTime(o.windowEnd)}` : days;
}

export function branchesText(o: Pick<OfferItem, 'branch' | 'allBranches' | 'branches'>): string {
  if (o.branch) return `${o.branch.name} only`;
  return o.allBranches ? 'All branches' : o.branches.map((b) => b.name).join(', ');
}

export const levelsText = (levels: OfferTerms['priceLevels'], names: readonly PriceLevelOption[]): string => levels.map((l) => levelName(names, l)).join(', ');
