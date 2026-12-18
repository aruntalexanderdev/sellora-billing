import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, map, of, tap } from 'rxjs';
import { environment } from '../../../environments/environment';

/** R3b: mirrors the backend `PriceLevel` / `PriceScope` enums (serialised as strings). */
export type PriceLevel = 'Retail' | 'Wholesale' | 'Special';
export type PriceScope = 'Company' | 'Branch';

export const PRICE_LEVELS: readonly PriceLevel[] = ['Retail', 'Wholesale', 'Special'];
export const DEFAULT_PRICE_LEVEL: PriceLevel = 'Retail';

/** Mirrors `PriceLevelDto` (GET /price-levels). */
export interface PriceLevelOption {
  code: PriceLevel;
  name: string;
  sortOrder: number;
}

const FALLBACK: PriceLevelOption[] = PRICE_LEVELS.map((code, i) => ({ code, name: code, sortOrder: i }));

/** Level names (seeded per company, R3b-DQ6). Loaded once per session and cached. */
@Injectable({ providedIn: 'root' })
export class PriceLevelsService {
  private readonly http = inject(HttpClient);
  private cache: PriceLevelOption[] | null = null;

  list(): Observable<PriceLevelOption[]> {
    if (this.cache) return of(this.cache);
    return this.http.get<PriceLevelOption[]>(`${environment.apiBaseUrl}/price-levels`).pipe(
      map((levels) => [...levels].sort((a, b) => a.sortOrder - b.sortOrder)),
      tap((sorted) => {
        this.cache = sorted;
      }),
    );
  }

  /** The levels to offer when the request failed or has not returned yet. */
  static fallback(): PriceLevelOption[] {
    return FALLBACK;
  }
}

/** The display name of a level, falling back to its code. */
export function levelName(levels: readonly PriceLevelOption[], level: PriceLevel | null | undefined): string {
  if (!level) return '';
  return levels.find((l) => l.code === level)?.name ?? level;
}

/** Mirrors `SaleLevelPriceDto`: the list price of one unit when billed at `level`. */
export interface LevelPrice {
  level: PriceLevel;
  price?: number | null;
  levelUsed?: PriceLevel | null;
  scope?: PriceScope | null;
}

export interface SelectedLevelPrice {
  price: number | null;
  levelUsed: PriceLevel | null;
  scope: PriceScope | null;
}

/**
 * The list price to show for a bill level, taken from the catalog's `levelPrices` (no reload). Falls back to the unit's own
 * `currentPrice` / `priceLevelUsed` / `priceScope` when the catalog has no per-level data (older server) and the level is the requested one.
 */
export function selectLevelPrice(
  levelPrices: readonly LevelPrice[] | null | undefined,
  level: PriceLevel,
  fallback: { currentPrice: number | null; priceLevelUsed?: PriceLevel | null; priceScope?: PriceScope | null },
): SelectedLevelPrice {
  const hit = levelPrices?.find((p) => p.level === level);
  if (hit) return { price: hit.price ?? null, levelUsed: hit.levelUsed ?? null, scope: hit.scope ?? null };
  return { price: fallback.currentPrice, levelUsed: fallback.priceLevelUsed ?? null, scope: fallback.priceScope ?? null };
}

/** A line the client can price from a list level (one with a catalog price at the chosen level). */
export interface LevelCheckLine {
  levelPrices: readonly LevelPrice[] | null | undefined;
  /** False for MRP-suggested and manually priced lines: the cheaper-level rule only looks at list-priced lines (DQ2). */
  listPriced: boolean;
}

/**
 * R3b-DQ2: the bill needs `Sales.PriceOverride` when the chosen level is not the customer's default and any list-priced line
 * resolves lower at the chosen level than at the default level. Mirrors the server check in `SalesService`.
 */
export function isCheaperLevel(lines: readonly LevelCheckLine[], chosen: PriceLevel, customerDefault: PriceLevel): boolean {
  if (chosen === customerDefault) return false;
  return lines.some((l) => {
    if (!l.listPriced) return false;
    const atChosen = l.levelPrices?.find((p) => p.level === chosen)?.price;
    const atDefault = l.levelPrices?.find((p) => p.level === customerDefault)?.price;
    return atChosen != null && atDefault != null && atChosen < atDefault;
  });
}

/** Display text of the level and scope that supplied a price, e.g. "Wholesale · branch price". Empty when none. */
export function priceSourceLabel(levels: readonly PriceLevelOption[], used: PriceLevel | null | undefined, scope: PriceScope | null | undefined): string {
  if (!used) return '';
  return scope === 'Branch' ? `${levelName(levels, used)} · branch price` : levelName(levels, used);
}

/** R3b-DQ5: branch prices and company Wholesale/Special prices can be cleared; the company Retail price cannot. */
export function canClearPrice(level: PriceLevel, branchId: string | null): boolean {
  return branchId !== null || level !== 'Retail';
}
