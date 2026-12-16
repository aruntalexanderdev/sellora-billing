import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap } from '@angular/router';
import { of } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import type { PricingRow } from '../pricing.models';
import { PricingService } from '../pricing.service';
import { PricingPage, groupPricingRows } from './pricing-page';

const row = (productId: string, productUnitId: string, sortOrder: number): PricingRow => ({
  productId,
  productSku: productId.toUpperCase(),
  productName: `Product ${productId}`,
  productUnitId,
  unitCode: productUnitId,
  unitLabel: productUnitId,
  conversionFactorToBase: 1,
  baseUnitLabel: 'pc',
  sortOrder,
  isBaseUnit: sortOrder === 0,
  costPerUnit: 0,
  currentPrice: null,
  suggestedPrice: null,
  marginPercent: null,
  taxLabel: 'GST 5%',
});

describe('groupPricingRows', () => {
  it('groups by product in server order and sorts units by sortOrder', () => {
    const groups = groupPricingRows([
      row('pen', 'box', 1),
      row('rice', 'kg', 0),
      row('pen', 'ctn', 2),
      row('pen', 'pc', 0),
      row('rice', 'bag', 1),
    ]);
    expect(groups.map((g) => g.productId)).toEqual(['pen', 'rice']);
    expect(groups[0].rows.map((r) => r.productUnitId)).toEqual(['pc', 'box', 'ctn']);
    expect(groups[1].rows.map((r) => r.productUnitId)).toEqual(['kg', 'bag']);
    expect(groups[0].productName).toBe('Product pen');
  });

  it('returns no groups for no rows', () => {
    expect(groupPricingRows([])).toEqual([]);
  });
});

describe('PricingPage MRP (R3a)', () => {
  function setup(rows: PricingRow[]) {
    const list = vi.fn(() => of(rows));
    const setPrice = vi.fn(() => of(undefined));
    const warning = vi.fn();
    TestBed.configureTestingModule({
      providers: [
        { provide: PricingService, useValue: { list, setPrice, history: vi.fn(() => of([])) } },
        { provide: ToastService, useValue: { show: vi.fn(), error: vi.fn(), warning } },
        { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap({}) } } },
      ],
    });
    const fixture = TestBed.createComponent(PricingPage);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    return { fixture, el, list, setPrice, warning };
  }

  it('shows the MRP of a unit, marks a derived one, and badges a price above the MRP', () => {
    const { el } = setup([
      { ...row('pen', 'pc', 0), currentPrice: 12, mrp: 10, aboveMrp: true },
      { ...row('pen', 'box', 1), currentPrice: 90, mrp: 100, mrpIsDerived: true, aboveMrp: false },
      { ...row('rice', 'kg', 0), currentPrice: 40 },
    ]);

    const cells = Array.from(el.querySelectorAll('[data-testid="mrp-cell"]')).map((c) => c.textContent!.replace(/\s+/g, ' ').trim());
    expect(cells[0]).toContain('10');
    expect(cells[0]).toContain('Price above MRP');
    expect(cells[1]).toContain('derived');
    expect(cells[1]).not.toContain('Price above MRP');
    expect(cells[2]).not.toContain('Price above MRP');
    expect(el.querySelectorAll('[data-testid="above-mrp-warning"]').length).toBe(1);
  });

  it('still saves a price above the MRP and then warns without blocking (warning only)', () => {
    const { fixture, el, list, setPrice, warning } = setup([{ ...row('pen', 'pc', 0), currentPrice: 8, mrp: 10, aboveMrp: false }]);
    list.mockReturnValue(of([{ ...row('pen', 'pc', 0), currentPrice: 12, mrp: 10, aboveMrp: true }]));
    const input = el.querySelector('input[type="number"]') as HTMLInputElement | null;
    expect(input).not.toBeNull();

    input!.value = '12';
    input!.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    expect(setPrice).toHaveBeenCalledWith('pc', 12);
    expect(warning).toHaveBeenCalledTimes(1);
    expect(warning.mock.calls[0][0]).toContain('above the MRP');
    expect(warning.mock.calls[0][0]).toContain('It was saved');
  });
});
