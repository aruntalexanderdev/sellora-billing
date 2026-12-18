import { selectLevelPrice, type PriceLevel } from '../../../shared/pricing/price-levels';
import { suggestedMrpAfter } from '../../../shared/units/mrp';
import type { SaleCatalogUnit } from '../sales.models';

type PriceFields = Pick<SaleCatalogUnit, 'currentPrice'> & Partial<Pick<SaleCatalogUnit, 'suggestedPrice'>>;

/**
 * The price a line starts at and is compared with for the override rule: the list price, else the MRP-suggested price
 * (R3a, DQ3). Null when the unit has neither (only a holder of Sales.PriceOverride may then type a price).
 */
export function referencePrice(unit: PriceFields | null | undefined): number | null {
  return unit?.suggestedPrice ?? unit?.currentPrice ?? null;
}

/**
 * `referencePrice` for a cart line that follows earlier lines of the same product: a list price wins; otherwise the MRP of
 * the first layer left after `drawnBase` base units taken by those earlier lines (the server plans cumulatively).
 */
export function referencePriceAt(unit: SaleCatalogUnit | null | undefined, drawnBase: number): number | null {
  if (!unit) return null;
  if (unit.currentPrice != null) return unit.currentPrice;
  if (!unit.mrpLayers?.length) return referencePrice(unit);
  return suggestedMrpAfter(unit.mrpLayers, drawnBase, unit.suggestedPrice ?? null);
}

/** A unit can be sold at the POS without typing a price when it has a list price or an MRP suggestion (D2, R3a). */
export function isPriced(unit: PriceFields | null | undefined): boolean {
  return referencePrice(unit) !== null;
}

/**
 * Preselected POS unit for a catalog product: the default sales unit when it is priced, otherwise the
 * first priced unit; undefined when nothing is priced. The catalog lists only active, sellable units.
 */
export function defaultSaleUnit(units: readonly SaleCatalogUnit[] | null | undefined): SaleCatalogUnit | undefined {
  const priced = (units ?? []).filter(isPriced);
  return priced.find((u) => u.isDefault) ?? priced[0];
}

/** Like `defaultSaleUnit`, but for a holder of Sales.PriceOverride an unpriced unit is still sellable (manual price, OQ4). */
export function defaultSaleUnitFor(units: readonly SaleCatalogUnit[] | null | undefined, canTypePrice: boolean): SaleCatalogUnit | undefined {
  return defaultSaleUnit(units) ?? (canTypePrice ? ((units ?? []).find((u) => u.isDefault) ?? (units ?? [])[0]) : undefined);
}

const to4dp = (n: number) => Math.round((n + Number.EPSILON) * 1e4) / 1e4;

/** True when the charged price differs from the list price (compared at the server's 4 dp). */
export function priceDiffers(price: number | null | undefined, listPrice: number | null | undefined): boolean {
  if (price == null || listPrice == null) return false;
  return to4dp(price) !== to4dp(listPrice);
}

/**
 * Whether a line needs the `Sales.PriceOverride` permission: its price differs from the list price, or it carries a
 * discount. Such lines are sent with `overridePrice: true`.
 */
export function needsPriceOverride(
  price: number | null | undefined,
  listPrice: number | null | undefined,
  discount: number | null | undefined,
): boolean {
  return priceDiffers(price, listPrice) || (discount ?? 0) > 0;
}

/**
 * R3b: the catalog unit as it is priced when the bill is made at `level`. The catalog carries the resolution for every level
 * (`levelPrices`), so switching the level needs no reload. The unit is returned unchanged when it has no per-level data or the
 * level gives the same price, and the MRP suggestion keeps its R3a meaning (`price ?? mrp`).
 */
export function unitAtLevel(unit: SaleCatalogUnit, level: PriceLevel): SaleCatalogUnit {
  if (!unit.levelPrices?.length) return unit;
  const sel = selectLevelPrice(unit.levelPrices, level, unit);
  const suggested = sel.price ?? unit.mrp ?? null;
  if (sel.price === unit.currentPrice && sel.levelUsed === (unit.priceLevelUsed ?? null) && sel.scope === (unit.priceScope ?? null) && suggested === (unit.suggestedPrice ?? null)) return unit;
  return { ...unit, currentPrice: sel.price, suggestedPrice: suggested, priceLevelUsed: sel.levelUsed, priceScope: sel.scope };
}
