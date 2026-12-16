import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { ProductUnitsLookup } from '../../stock-transfers/product-units-lookup';
import type { ProductUnit } from '../../products/products.models';
import type { StockBatch } from '../stock.models';
import { StockService } from '../stock.service';
import { CorrectMrpDialog } from './correct-mrp-dialog';

const units = [
  { id: 'pu-pc', unitCode: 'pc', displayName: 'Piece', conversionFactorToBase: 1, isBaseUnit: true, isActive: true, decimalPlaces: 0 },
  { id: 'pu-box', unitCode: 'box', displayName: 'Box', conversionFactorToBase: 10, isBaseUnit: false, isActive: true, decimalPlaces: 0 },
  { id: 'pu-old', unitCode: 'old', displayName: 'Old', conversionFactorToBase: 5, isBaseUnit: false, isActive: false, decimalPlaces: 0 },
] as unknown as ProductUnit[];

const batch = (over: Partial<StockBatch> = {}) => ({ id: 'b1', internalBatchNo: 'B-1', mrp: 500, mrpUnitFactor: 10, ...over }) as StockBatch;

function setup(opts: { batch?: StockBatch; correct?: () => unknown } = {}) {
  const correctBatchMrp = vi.fn(opts.correct ?? (() => of(batch({ mrp: 600 }))));
  TestBed.configureTestingModule({
    providers: [
      { provide: ProductUnitsLookup, useValue: { units: () => of(units) } },
      { provide: StockService, useValue: { correctBatchMrp } },
    ],
  });
  const fixture = TestBed.createComponent(CorrectMrpDialog);
  fixture.componentRef.setInput('productId', 'p1');
  fixture.componentRef.setInput('batch', opts.batch ?? batch());
  fixture.detectChanges();
  return { c: fixture.componentInstance, correctBatchMrp, fixture };
}

describe('CorrectMrpDialog', () => {
  it('starts in the unit the MRP was entered in, listing active units only', () => {
    const { c } = setup();
    expect(c.units().map((u) => u.id)).toEqual(['pu-pc', 'pu-box']);
    expect(c.form.controls.productUnitId.value).toBe('pu-box');
    expect(c.form.controls.mrp.value).toBe(500);
  });

  it('shows the batch MRP converted when another unit is picked (per base = entered / entry factor)', () => {
    const { c } = setup();
    c.pickUnit('pu-pc');
    expect(c.form.controls.mrp.value).toBe(50);
  });

  it('requires a reason and does not call the API without one', () => {
    const { c, correctBatchMrp } = setup();
    c.submit();
    expect(correctBatchMrp).not.toHaveBeenCalled();
    expect(c.form.controls.reason.touched).toBe(true);
  });

  it('rejects an MRP of zero or more than 4 decimals', () => {
    const { c, correctBatchMrp } = setup();
    c.form.patchValue({ mrp: 0, reason: 'x' });
    c.submit();
    expect(c.mrpError()).toBe('MRP must be greater than zero.');
    c.form.patchValue({ mrp: 1.23456 });
    c.submit();
    expect(c.mrpError()).toBe('MRP can have at most 4 decimal places.');
    expect(correctBatchMrp).not.toHaveBeenCalled();
  });

  it('sends unit, MRP and trimmed reason and emits the corrected batch', () => {
    const { c, correctBatchMrp } = setup();
    const done = vi.fn();
    c.done.subscribe(done);
    c.form.patchValue({ mrp: 600, reason: '  misprint ' });
    c.submit();
    expect(correctBatchMrp).toHaveBeenCalledWith('b1', { productUnitId: 'pu-box', mrp: 600, reason: 'misprint' });
    expect(done).toHaveBeenCalledWith(expect.objectContaining({ mrp: 600 }));
  });

  it('a blank MRP clears it (sent as null)', () => {
    const { c, correctBatchMrp } = setup();
    c.form.patchValue({ mrp: null, reason: 'no MRP on the pack' });
    expect(c.clearing()).toBe(true);
    c.submit();
    expect(correctBatchMrp).toHaveBeenCalledWith('b1', expect.objectContaining({ mrp: null }));
  });

  it('maps server field errors onto the controls', () => {
    const err = new HttpErrorResponse({ status: 400, error: { errors: { Mrp: ['MRP can have at most 4 decimal places.'], Reason: ['A reason is required.'] } } });
    const { c } = setup({ correct: () => throwError(() => err) });
    c.form.patchValue({ mrp: 1, reason: 'x' });
    c.submit();
    expect(c.form.controls.mrp.errors?.['server']).toContain('4 decimal');
    expect(c.form.controls.reason.errors?.['server']).toContain('reason');
    expect(c.busy()).toBe(false);
  });
});
