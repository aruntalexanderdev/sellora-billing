import { describe, expect, it } from 'vitest';
import type { SaleCatalogUnit } from '../sales.models';
import { defaultSaleUnit, isPriced } from './pos-units';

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
