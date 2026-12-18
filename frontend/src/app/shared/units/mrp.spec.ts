import { FormControl } from '@angular/forms';
import { batchMrpInUnit, formatMrp, isAboveMrp, isValidMrp, mrpErrorMessage, mrpValidator, savedAmount, splitByMrp } from './mrp';

describe('mrp validation and formatting', () => {
  it('accepts blank and positive values with at most 4 decimals', () => {
    expect(mrpValidator(new FormControl(null))).toBeNull();
    expect(mrpValidator(new FormControl(''))).toBeNull();
    expect(mrpValidator(new FormControl(120.5))).toBeNull();
    expect(mrpValidator(new FormControl(8.3333))).toBeNull();
  });
  it('rejects zero, negative and more than 4 decimals', () => {
    expect(mrpErrorMessage(new FormControl(0, mrpValidator))).toBe('MRP must be greater than zero.');
    expect(mrpErrorMessage(new FormControl(-1, mrpValidator))).toBe('MRP must be greater than zero.');
    expect(mrpErrorMessage(new FormControl(1.23456, mrpValidator))).toBe('MRP can have at most 4 decimal places.');
    expect(isValidMrp(0.0001)).toBe(true);
    expect(isValidMrp(0.00001)).toBe(false);
  });
  it('prefers a server error message', () => {
    const c = new FormControl(5);
    c.setErrors({ server: 'Nope' });
    expect(mrpErrorMessage(c)).toBe('Nope');
  });
  it('formats with 2 to 4 decimals', () => {
    expect(formatMrp(120)).toBe('₹120.00');
    expect(formatMrp(8.3333)).toBe('₹8.3333');
    expect(formatMrp(8.5)).toBe('₹8.50');
    expect(formatMrp(null)).toBe('—');
  });
  it('shows a batch MRP in another unit (as entered + entry factor)', () => {
    expect(batchMrpInUnit(500, 10, 1)).toBe(50);
    expect(batchMrpInUnit(100, 12, 1)).toBeCloseTo(8.3333333333, 8);
    expect(batchMrpInUnit(500, 10, 10)).toBe(500);
    expect(batchMrpInUnit(null, 10, 1)).toBeNull();
  });
});

describe('above-MRP detection', () => {
  it('compares the line total with MRP x qty at the money precision', () => {
    expect(isAboveMrp(100, 1, 100)).toBe(false);
    expect(isAboveMrp(105, 1, 100)).toBe(true);
    expect(isAboveMrp(300, 3, 100)).toBe(false);
    expect(isAboveMrp(100.004, 1, 100)).toBe(false);
  });
  it('never flags a line without an MRP', () => {
    expect(isAboveMrp(1e6, 1, null)).toBe(false);
  });
  it('computes You saved', () => {
    expect(savedAmount(100, 90, 3)).toBe(30);
    expect(savedAmount(100, 105, 3)).toBe(0);
    expect(savedAmount(null, 90, 3)).toBe(0);
  });
});

describe('splitByMrp', () => {
  const base = { factor: 1, decimalPlaces: 0, discount: 0 };
  it('keeps one part when there are no layers', () => {
    expect(splitByMrp({ ...base, qty: 5, layers: [], fallbackMrp: 100 })).toEqual([{ qty: 5, baseQty: 5, mrp: 100, discount: 0 }]);
  });
  it('keeps one part when the draw stays in one layer', () => {
    const parts = splitByMrp({ ...base, qty: 2, layers: [{ baseQty: 3, mrp: 100 }, { baseQty: 2, mrp: 110 }] });
    expect(parts).toEqual([{ qty: 2, baseQty: 2, mrp: 100, discount: 0 }]);
  });
  it('splits 3 at 100 and 2 at 110', () => {
    const parts = splitByMrp({ ...base, qty: 5, layers: [{ baseQty: 3, mrp: 100 }, { baseQty: 4, mrp: 110 }], discount: 10 });
    expect(parts.map((p) => [p.qty, p.mrp])).toEqual([[3, 100], [2, 110]]);
    expect(parts[0].discount + parts[1].discount).toBe(10);
    expect(parts[0].discount).toBe(6);
  });
  it('skips base units drawn by earlier cart lines', () => {
    const parts = splitByMrp({ ...base, qty: 2, drawnBase: 3, layers: [{ baseQty: 3, mrp: 100 }, { baseQty: 4, mrp: 110 }] });
    expect(parts).toEqual([{ qty: 2, baseQty: 2, mrp: 110, discount: 0 }]);
  });
  it('groups layers that share an MRP into one part', () => {
    const parts = splitByMrp({ ...base, qty: 6, layers: [{ baseQty: 2, mrp: 100 }, { baseQty: 2, mrp: 110 }, { baseQty: 2, mrp: 100 }] });
    expect(parts.map((p) => [p.qty, p.mrp])).toEqual([[4, 100], [2, 110]]);
  });
  it('keeps one line at the lowest MRP when a part is not whole in the sold unit (DQ2)', () => {
    // 1 Box of 12 drawing 7 pieces at 100 and 5 at 110: 7/12 of a Box is not whole.
    const parts = splitByMrp({ qty: 1, factor: 12, decimalPlaces: 0, discount: 0, layers: [{ baseQty: 7, mrp: 100 }, { baseQty: 5, mrp: 110 }] });
    expect(parts).toEqual([{ qty: 1, baseQty: 12, mrp: 100, discount: 0 }]);
  });
  it('splits in a larger unit when every part is whole', () => {
    const parts = splitByMrp({ qty: 3, factor: 10, decimalPlaces: 0, discount: 0, layers: [{ baseQty: 10, mrp: 500 }, { baseQty: 20, mrp: 550 }] });
    expect(parts.map((p) => [p.qty, p.mrp])).toEqual([[1, 500], [2, 550]]);
  });
});
