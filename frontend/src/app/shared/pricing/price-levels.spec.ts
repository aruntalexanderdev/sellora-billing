import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { PriceLevelsService, canClearPrice, isCheaperLevel, levelName, priceSourceLabel, selectLevelPrice, type LevelPrice, type PriceLevelOption } from './price-levels';

const lp = (level: LevelPrice['level'], price: number | null, levelUsed: LevelPrice['levelUsed'] = level, scope: LevelPrice['scope'] = 'Company'): LevelPrice => ({ level, price, levelUsed, scope });

describe('selectLevelPrice', () => {
  const prices = [lp('Retail', 100), lp('Wholesale', 90, 'Wholesale', 'Branch'), lp('Special', 100, 'Retail')];

  it('reads the chosen level from the catalog without a reload', () => {
    expect(selectLevelPrice(prices, 'Wholesale', { currentPrice: 100 })).toEqual({ price: 90, levelUsed: 'Wholesale', scope: 'Branch' });
  });

  it('reports the fallback level the server used', () => {
    expect(selectLevelPrice(prices, 'Special', { currentPrice: 100 }).levelUsed).toBe('Retail');
  });

  it('returns no price when the level has none', () => {
    expect(selectLevelPrice([lp('Retail', null, null, null)], 'Retail', { currentPrice: null })).toEqual({ price: null, levelUsed: null, scope: null });
  });

  it('falls back to the unit current price without per-level data', () => {
    expect(selectLevelPrice(undefined, 'Retail', { currentPrice: 55, priceLevelUsed: 'Retail', priceScope: 'Company' })).toEqual({ price: 55, levelUsed: 'Retail', scope: 'Company' });
  });
});

describe('isCheaperLevel (R3b-DQ2)', () => {
  const line = (r: number | null, w: number | null, listPriced = true) => ({ levelPrices: [lp('Retail', r), lp('Wholesale', w)], listPriced });

  it('is false at the customer default level', () => {
    expect(isCheaperLevel([line(100, 90)], 'Retail', 'Retail')).toBe(false);
  });

  it('is true when any list line is cheaper at the chosen level', () => {
    expect(isCheaperLevel([line(100, 100), line(50, 40)], 'Wholesale', 'Retail')).toBe(true);
  });

  it('is false when the chosen level is dearer or equal on every line', () => {
    expect(isCheaperLevel([line(100, 100), line(50, 60)], 'Wholesale', 'Retail')).toBe(false);
  });

  it('ignores MRP and manual lines and lines without both prices', () => {
    expect(isCheaperLevel([line(100, 10, false), line(null, 10), line(100, null)], 'Wholesale', 'Retail')).toBe(false);
  });

  it('compares against a non-Retail default', () => {
    expect(isCheaperLevel([{ levelPrices: [lp('Wholesale', 90), lp('Special', 80)], listPriced: true }], 'Special', 'Wholesale')).toBe(true);
    expect(isCheaperLevel([{ levelPrices: [lp('Wholesale', 90), lp('Retail', 100)], listPriced: true }], 'Retail', 'Wholesale')).toBe(false);
  });
});

describe('labels', () => {
  const levels: PriceLevelOption[] = [{ code: 'Retail', name: 'Retail', sortOrder: 0 }, { code: 'Wholesale', name: 'Trade', sortOrder: 1 }];
  it('uses the seeded name', () => {
    expect(levelName(levels, 'Wholesale')).toBe('Trade');
    expect(levelName(levels, 'Special')).toBe('Special');
    expect(levelName(levels, null)).toBe('');
  });
  it('marks branch prices', () => {
    expect(priceSourceLabel(levels, 'Wholesale', 'Branch')).toBe('Trade · branch price');
    expect(priceSourceLabel(levels, 'Retail', 'Company')).toBe('Retail');
    expect(priceSourceLabel(levels, null, null)).toBe('');
  });
});

describe('canClearPrice (DQ5)', () => {
  it('blocks only the company Retail price', () => {
    expect(canClearPrice('Retail', null)).toBe(false);
    expect(canClearPrice('Wholesale', null)).toBe(true);
    expect(canClearPrice('Retail', 'b1')).toBe(true);
  });
});

describe('PriceLevelsService', () => {
  const setupService = () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    return { service: TestBed.inject(PriceLevelsService), http: TestBed.inject(HttpTestingController) };
  };

  it('loads the labels sorted by sortOrder and serves the next call from the cache', () => {
    const { service, http } = setupService();
    const seen: PriceLevelOption[][] = [];

    service.list().subscribe((l) => seen.push(l));
    http.expectOne((r) => r.url.endsWith('/price-levels')).flush([
      { code: 'Special', name: 'Special', sortOrder: 3 }, { code: 'Retail', name: 'Shop', sortOrder: 1 }, { code: 'Wholesale', name: 'Trade', sortOrder: 2 },
    ]);
    service.list().subscribe((l) => seen.push(l));

    http.expectNone((r) => r.url.endsWith('/price-levels'));   // the second call is cached
    expect(seen[1].map((l) => l.code)).toEqual(['Retail', 'Wholesale', 'Special']);   // the cache is sorted (the server already answers in this order)
    expect(seen[0].map((l) => l.code)).toEqual(['Retail', 'Wholesale', 'Special']);   // the first emission is sorted too
    expect(levelName(seen[1], 'Wholesale')).toBe('Trade');
  });

  it('offers the three fixed levels as a fallback before (or without) the response', () => {
    expect(PriceLevelsService.fallback().map((l) => l.code)).toEqual(['Retail', 'Wholesale', 'Special']);
    expect(levelName(PriceLevelsService.fallback(), 'Special')).toBe('Special');
    expect(levelName([], 'Special')).toBe('Special');
    expect(levelName([], null)).toBe('');
  });
});
