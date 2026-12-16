import type { AbstractControl, ValidationErrors } from '@angular/forms';
import { roundMoney } from '../money/money';
import { hasAtMostDecimals, round10 } from './unit-conversion';

/** MRP carries at most 4 decimals (matches unit price). */
export const MRP_DECIMALS = 4;

/** R3a: pure MRP helpers (mirrors the backend rules; components never hand-roll this). */

/** True for a usable MRP: finite, > 0, at most 4 decimals. */
export function isValidMrp(value: number | null | undefined): boolean {
  return value != null && Number.isFinite(value) && value > 0 && hasAtMostDecimals(value, MRP_DECIMALS);
}

/** Optional MRP field validator: blank passes; otherwise > 0 and at most 4 decimals. */
export function mrpValidator(control: AbstractControl): ValidationErrors | null {
  const v = control.value as number | string | null | undefined;
  if (v === null || v === undefined || v === '') return null;
  const n = Number(v);
  if (!Number.isFinite(n) || n <= 0) return { mrpPositive: true };
  if (!hasAtMostDecimals(n, MRP_DECIMALS)) return { mrpDecimals: true };
  return null;
}

export const MRP_ERROR_TEXT = { mrpPositive: 'MRP must be greater than zero.', mrpDecimals: 'MRP can have at most 4 decimal places.' } as const;

/** First MRP error message of a control (client or server), or null. */
export function mrpErrorMessage(control: AbstractControl | null | undefined): string | null {
  const e = control?.errors;
  if (!e) return null;
  if (typeof e['server'] === 'string') return e['server'];
  if (e['mrpPositive']) return MRP_ERROR_TEXT.mrpPositive;
  if (e['mrpDecimals']) return MRP_ERROR_TEXT.mrpDecimals;
  return null;
}

/** "₹120.00" / "₹8.3333": at least 2, at most 4 decimals. */
export function formatMrp(value: number | null | undefined): string {
  if (value == null || !Number.isFinite(value)) return '—';
  const clean = round10(value);
  let decimals = 2;
  while (decimals < MRP_DECIMALS && !hasAtMostDecimals(clean, decimals)) decimals++;
  return '₹' + clean.toFixed(decimals);
}

/**
 * A batch's MRP in another unit. The batch stores the MRP as entered plus the factor of its entry unit (DQ1),
 * so per base unit = mrp / mrpUnitFactor and in a unit with `unitFactor` = per base x unitFactor. Null when no MRP.
 */
export function batchMrpInUnit(mrp: number | null | undefined, mrpUnitFactor: number | null | undefined, unitFactor: number): number | null {
  if (mrp == null || !mrpUnitFactor) return null;
  return round10((mrp / mrpUnitFactor) * unitFactor);
}

/** The MRP side of the above-MRP check: the line total (tax-inclusive, after discount) exceeds MRP x qty rounded to the money precision. */
export function isAboveMrp(lineTotal: number, qty: number, mrp: number | null | undefined, precision = 2): boolean {
  if (mrp == null || !(qty > 0)) return false;
  return roundMoney(lineTotal, precision) > roundMoney(mrp * qty, precision);
}

/** "You saved" of a line: max(0, MRP - price) x qty; 0 without an MRP. */
export function savedAmount(mrp: number | null | undefined, unitPrice: number, qty: number): number {
  return mrp == null ? 0 : Math.max(0, mrp - unitPrice) * qty;
}

// ---------------------------------------------------------------------------
// POS split by MRP (OQ3 / DQ2)
// ---------------------------------------------------------------------------

/** Mirrors `SaleMrpLayerDto`. */
export interface MrpLayer {
  baseQty: number;
  mrp: number | null;
}

/** One part of a POS line: the quantity (in the sold unit) drawn from batches that share one MRP. */
export interface MrpPart {
  qty: number;
  baseQty: number;
  mrp: number | null;
  /** The part's share of the line discount. */
  discount: number;
}

export interface SplitInput {
  qty: number;
  /** Factor of the sold unit. */
  factor: number;
  decimalPlaces: number;
  discount: number;
  /** FIFO layers of the product at the location, in draw order (base units). */
  layers: readonly MrpLayer[] | null | undefined;
  /** Base units already drawn by earlier cart lines of the same product (the server plans cumulatively). */
  drawnBase?: number;
  /** MRP used when there are no layers (the unit's own). */
  fallbackMrp?: number | null;
  moneyDecimals?: number;
}

const round3 = (n: number) => Math.round((n + Number.EPSILON) * 1000) / 1000;

/**
 * The MRP-suggested price of a line without a list price: the MRP of the first FIFO layer of that line's own cumulative
 * plan, i.e. after skipping `skipBase` base units taken by earlier cart lines of the same product (mirrors the server).
 * Falls back to `fallbackMrp` when there are no layers (or the plan is exhausted).
 */
export function suggestedMrpAfter(layers: readonly MrpLayer[] | null | undefined, skipBase: number, fallbackMrp: number | null = null): number | null {
  let skip = skipBase;
  for (const layer of layers ?? []) {
    let avail = layer.baseQty;
    if (skip > 0) {
      const s = Math.min(skip, avail);
      skip = round3(skip - s);
      avail = round3(avail - s);
    }
    if (avail > 0) return layer.mrp;
  }
  return fallbackMrp;
}

/**
 * Mirrors the server's split: draws of the line's base quantity from the FIFO layers are grouped by MRP, one part per MRP.
 * If any part is not representable in the sold unit (decimal places), the line stays whole at the lowest MRP (DQ2).
 * The server stays the authority: a stale split surfaces as its "total is now" error.
 */
export function splitByMrp(input: SplitInput): MrpPart[] {
  const { qty, factor, decimalPlaces, discount } = input;
  const money = input.moneyDecimals ?? 2;
  const whole = (mrp: number | null): MrpPart[] => [{ qty, baseQty: round3(qty * factor), mrp, discount }];
  const layers = input.layers ?? [];
  const fallback = input.fallbackMrp ?? null;
  if (!(qty > 0) || !(factor > 0) || layers.length === 0) return whole(fallback);

  const totalBase = round3(qty * factor);
  let skip = input.drawnBase ?? 0;
  let remaining = totalBase;
  const groups = new Map<string, { mrp: number | null; baseQty: number }>();
  let lastKey: string | null = null;
  for (const layer of layers) {
    if (remaining <= 0) break;
    let avail = layer.baseQty;
    if (skip > 0) {
      const s = Math.min(skip, avail);
      skip = round3(skip - s);
      avail = round3(avail - s);
    }
    if (avail <= 0) continue;
    const take = Math.min(avail, remaining);
    const key = layer.mrp == null ? 'null' : String(layer.mrp);
    const g = groups.get(key) ?? { mrp: layer.mrp, baseQty: 0 };
    g.baseQty = round3(g.baseQty + take);
    groups.set(key, g);
    lastKey = key;
    remaining = round3(remaining - take);
  }
  // A shortfall (stock error shown elsewhere) rides on the last group.
  if (remaining > 0 && lastKey) groups.get(lastKey)!.baseQty = round3(groups.get(lastKey)!.baseQty + remaining);
  const list = [...groups.values()];
  if (list.length <= 1) return whole(list[0]?.mrp ?? fallback);

  const lowest = (): number | null => {
    const known = list.map((g) => g.mrp).filter((m): m is number => m != null);
    return known.length > 0 ? Math.min(...known) : null;
  };
  const partQtys = list.map((g) => round10(g.baseQty / factor));
  if (!partQtys.every((q) => hasAtMostDecimals(q, decimalPlaces) && hasAtMostDecimals(q, 3))) return whole(lowest());

  let qtyLeft = qty;
  let discLeft = discount;
  return list.map((g, i) => {
    const last = i === list.length - 1;
    const partQty = last ? round10(qtyLeft) : partQtys[i];
    const partDisc = last ? roundMoney(discLeft, money) : roundMoney((discount * g.baseQty) / totalBase, money);
    qtyLeft = round10(qtyLeft - partQty);
    discLeft = roundMoney(discLeft - partDisc, money);
    return { qty: partQty, baseQty: g.baseQty, mrp: g.mrp, discount: partDisc };
  });
}
