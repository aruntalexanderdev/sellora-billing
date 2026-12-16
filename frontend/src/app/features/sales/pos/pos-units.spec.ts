import { describe, expect, it } from 'vitest';
import type { SaleCatalogUnit } from '../sales.models';
import { defaultSaleUnit, isPriced, unitAtLevel } from './pos-units';

const unit = (over: Partial<SaleCatalogUnit>): SaleCatalogUnit => ({
  productUnitId: 'u',
  unitId: 'unit',
  unitCode: 'PC',
  displayName: 'Piece',
  conversionFactorToBase: 1,
  decimalPlaces: 0,
  isBaseUnit: false,
  isDefault: false,
  currentPrice: null,
  barcode: null,
  ...over,
});

describe('isPriced', () => {
  it('is true for any price including zero, false for null', () => {
    expect(isPriced(unit({ currentPrice: 5 }))).toBe(true);
    expect(isPriced(unit({ currentPrice: 0 }))).toBe(true);
    expect(isPriced(unit({ currentPrice: null }))).toBe(false);
    expect(isPriced(undefined)).toBe(false);
  });
});

describe('defaultSaleUnit', () => {
  it('prefers the default sales unit when it is priced', () => {
    const units = [unit({ productUnitId: 'pc', currentPrice: 5 }), unit({ productUnitId: 'box', isDefault: true, currentPrice: 45 })];
    expect(defaultSaleUnit(units)?.productUnitId).toBe('box');
  });

  it('skips an unpriced default and falls back to the first priced unit', () => {
    const units = [unit({ productUnitId: 'pc' }), unit({ productUnitId: 'box', isDefault: true }), unit({ productUnitId: 'ctn', currentPrice: 90 })];
    expect(defaultSaleUnit(units)?.productUnitId).toBe('ctn');
  });

  it('is undefined when nothing is priced or there are no units', () => {
    expect(defaultSaleUnit([unit({ productUnitId: 'pc' }), unit({ productUnitId: 'box', isDefault: true })])).toBeUndefined();
    expect(defaultSaleUnit([])).toBeUndefined();
    expect(defaultSaleUnit(undefined)).toBeUndefined();
  });
});

describe('R3a: reference price and manual pricing', () => {
  it('uses the suggested (MRP) price when there is no list price', async () => {
    const { referencePrice, isPriced: priced } = await import('./pos-units');
    expect(referencePrice(unit({ currentPrice: null, suggestedPrice: 100 }))).toBe(100);
    expect(referencePrice(unit({ currentPrice: 90, suggestedPrice: 90 }))).toBe(90);
    expect(referencePrice(unit({ currentPrice: 90 }))).toBe(90);
    expect(referencePrice(unit({ currentPrice: null }))).toBeNull();
    expect(priced(unit({ currentPrice: null, suggestedPrice: 100 }))).toBe(true);
    expect(priced(unit({ currentPrice: null }))).toBe(false);
  });

  it('offers an unpriced unit only to someone who may type a price', async () => {
    const { defaultSaleUnitFor } = await import('./pos-units');
    const units = [unit({ productUnitId: 'a', isDefault: true })];
    expect(defaultSaleUnitFor(units, false)).toBeUndefined();
    expect(defaultSaleUnitFor(units, true)?.productUnitId).toBe('a');
    expect(defaultSaleUnitFor([unit({ productUnitId: 'p', currentPrice: 5 }), ...units], false)?.productUnitId).toBe('p');
  });
});

describe('unitAtLevel (R3b)', () => {
  const base = { productUnitId: 'u', unitId: 'pc', unitCode: 'pc', displayName: 'Piece', conversionFactorToBase: 1, decimalPlaces: 0, isBaseUnit: true, isDefault: true, barcode: null } as const;
  const leveled = {
    ...base, currentPrice: 100, mrp: 120, suggestedPrice: 100, priceLevelUsed: 'Retail', priceScope: 'Company',
    levelPrices: [
      { level: 'Retail', price: 100, levelUsed: 'Retail', scope: 'Company' },
      { level: 'Wholesale', price: 90, levelUsed: 'Wholesale', scope: 'Branch' },
      { level: 'Special', price: null, levelUsed: null, scope: null },
    ],
  } as SaleCatalogUnit;

  it('prices the unit from the chosen level and keeps the level and scope that supplied it', () => {
    const w = unitAtLevel(leveled, 'Wholesale');
    expect(w.currentPrice).toBe(90);
    expect(w.suggestedPrice).toBe(90);
    expect(w.priceLevelUsed).toBe('Wholesale');
    expect(w.priceScope).toBe('Branch');
  });

  it('returns the same unit when the level gives the same price', () => {
    expect(unitAtLevel(leveled, 'Retail')).toBe(leveled);
  });

  it('falls back to the MRP suggestion when the level has no list price', () => {
    const s = unitAtLevel(leveled, 'Special');
    expect(s.currentPrice).toBeNull();
    expect(s.suggestedPrice).toBe(120);
    expect(s.priceLevelUsed).toBeNull();
  });

  it('leaves a unit without per-level data untouched', () => {
    const plain = { ...base, currentPrice: 10 } as SaleCatalogUnit;
    expect(unitAtLevel(plain, 'Wholesale')).toBe(plain);
  });
});
