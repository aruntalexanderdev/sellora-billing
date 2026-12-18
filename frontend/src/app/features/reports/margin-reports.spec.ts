import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap } from '@angular/router';
import { of, throwError } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { AuthService } from '../../core/auth/auth.service';
import { PriceLevelsService } from '../../shared/pricing/price-levels';
import { ProductCategoriesService } from '../../shared/product-categories/product-categories.service';
import { provideScopeStubs } from '../../shared/scope/scope-testing';
import { UsersService } from '../administration/users/users.service';
import type { CostVarianceRow, PriceChangeRow } from '../inventory/margin-tools/margin-tools.models';
import { CostVarianceReport } from './cost-variance-report/cost-variance-report';
import { PriceChangeReport, defaultRange } from './price-change-report/price-change-report';
import { ReportsService } from './reports.service';

const change = (over: Partial<PriceChangeRow> = {}): PriceChangeRow => ({
  changedAt: '2026-12-10T09:30:00Z', userId: 'u1', userName: 'Asha', productId: 'p1', productSku: 'P1', productName: 'Rice', productUnitId: 'pu1', unitLabel: 'Kg', level: 'Retail',
  scope: 'Company', branchId: null, branchName: null, oldPrice: 50, newPrice: 55, changePercent: 10, cleared: false, source: 'Bulk', batchId: 'b1', reason: 'Festival', ...over,
});

function priceReport(o: { items?: PriceChangeRow[]; query?: Record<string, string> } = {}) {
  const priceChanges = vi.fn((..._a: unknown[]) => of({ items: o.items ?? [change()], total: (o.items ?? [change()]).length, page: 1, pageSize: 20 }));
  TestBed.configureTestingModule({
    providers: [
      ...provideScopeStubs(),
      { provide: ReportsService, useValue: { priceChanges } },
      { provide: UsersService, useValue: { list: () => of({ items: [], total: 0, page: 1, pageSize: 100 }) } },
      { provide: AuthService, useValue: { hasAnyPermission: () => false } },
      { provide: PriceLevelsService, useValue: { list: () => of([{ code: 'Retail', name: 'Retail', sortOrder: 0 }]) } },
      { provide: ProductCategoriesService, useValue: { list: () => of([]) } },
      { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap(o.query ?? {}) } } },
    ],
  });
  const fixture = TestBed.createComponent(PriceChangeReport);
  fixture.detectChanges();
  return { c: fixture.componentInstance, el: fixture.nativeElement as HTMLElement, fixture, priceChanges };
}
const texts = (c: PriceChangeReport, r: number) => c.rows()[r].cells.map((x) => (x as { text: string }).text);

describe('PriceChangeReport', () => {
  it('defaults to the last 30 days and loads the first page', () => {
    const { c, priceChanges } = priceReport();
    const { from, to } = defaultRange();
    expect(priceChanges).toHaveBeenCalledWith(expect.objectContaining({ dateFrom: from, dateTo: to, page: 1, pageSize: 20 }));
    expect(c.rows()[0].cells).toHaveLength(c.cols().length);
    const t = texts(c, 0);
    expect(t).toContain('Rice');
    expect(t).toContain('₹50.00');
    expect(t).toContain('₹55.00');
    expect(t).toContain('10%');
    expect(t).toContain('Bulk');
  });

  it('shows a cleared price as a badge with no new price, and earlier rows as Manual (earlier)', () => {
    const { c } = priceReport({ items: [change({ cleared: true, newPrice: null, changePercent: null, source: 'ManualEarlier', batchId: null })] });
    expect(c.rows()[0].cells[7]).toMatchObject({ kind: 'badge', text: 'Cleared' });
    expect(texts(c, 0)).toContain('Manual (earlier)');
  });

  it('hints and does not call the server for a range over 92 days', () => {
    const { c, priceChanges, fixture, el } = priceReport();
    priceChanges.mockClear();
    c.setFrom('2026-01-01');
    c.setTo('2026-12-17');
    fixture.detectChanges();
    expect(priceChanges).not.toHaveBeenCalled();
    expect(el.querySelector('[data-testid="range-hint"]')?.textContent).toContain('at most 92');
  });

  it('sends the filters and takes the bulk run id from the query string', () => {
    const { c, priceChanges } = priceReport({ query: { batchId: 'b-9' } });
    expect(priceChanges).toHaveBeenLastCalledWith(expect.objectContaining({ batchId: 'b-9' }));
    c.setLevel('Wholesale');
    c.setScope('branch');
    c.setSource('Rule');
    c.setUser('u1');
    expect(priceChanges).toHaveBeenLastCalledWith(expect.objectContaining({ level: 'Wholesale', priceScope: 'branch', source: 'Rule', userId: 'u1', page: 1 }));
  });
});

describe('CostVarianceReport', () => {
  const vrow = (over: Partial<CostVarianceRow> = {}): CostVarianceRow => ({
    id: 'v1', occurredAt: '2026-12-10T09:30:00Z', sourceType: 'LandedCost', sourceId: 'a1', sourceNo: 'LC-1', productId: 'p1', productName: 'Pen', purchaseBatchId: 'b1', baseQty: 40, amount: 20,
    branchId: 'b1', branchCode: 'B1', branchName: 'Main', userName: 'Asha', ...over,
  });
  function report(fail = false) {
    const costVariances = vi.fn((..._a: unknown[]) => (fail ? throwError(() => ({ status: 500, error: { title: 'boom' } })) : of({ page: { items: [vrow()], total: 1, page: 1, pageSize: 20 }, totalAmount: 20 })));
    TestBed.configureTestingModule({ providers: [...provideScopeStubs(), { provide: ReportsService, useValue: { costVariances } }] });
    const fixture = TestBed.createComponent(CostVarianceReport);
    fixture.detectChanges();
    return { c: fixture.componentInstance, el: fixture.nativeElement as HTMLElement, costVariances };
  }

  it('shows rows and the total', () => {
    const { c, el } = report();
    expect(c.state()).toBe('ready');
    const t = c.rows()[0].cells.map((x) => (x as { text: string }).text);
    expect(t).toContain('Landed cost');
    expect(t).toContain('LC-1');
    expect(t).toContain('₹20.00');
    expect(el.querySelector('[data-testid="variance-total"]')?.textContent).toContain('₹20.00');
  });

  it('filters by source and reloads from page 1', () => {
    const { c, costVariances } = report();
    c.setSource('SalesReturn');
    expect(costVariances).toHaveBeenLastCalledWith(expect.objectContaining({ sourceType: 'SalesReturn', page: 1 }));
  });

  it('offers and labels the SaleCancellation source', () => {
    const { c, el, costVariances } = report();
    expect(el.querySelector('[data-testid="source-filter"] option[value="SaleCancellation"]')?.textContent).toContain('Sale cancellation');
    c.setSource('SaleCancellation');
    expect(costVariances).toHaveBeenLastCalledWith(expect.objectContaining({ sourceType: 'SaleCancellation', page: 1 }));
  });

  it('shows an error state when loading fails', () => {
    const { c } = report(true);
    expect(c.state()).toBe('error');
    expect(c.errorMessage()).toBeTruthy();
  });
});
