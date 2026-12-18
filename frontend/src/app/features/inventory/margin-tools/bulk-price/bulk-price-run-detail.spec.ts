import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { ContextService } from '../../../../core/context/context.service';
import { PriceLevelsService } from '../../../../shared/pricing/price-levels';
import type { BulkBatch, BulkLine } from '../margin-tools.models';
import { BulkPriceService } from '../bulk-price.service';
import { BulkPriceRunDetail } from './bulk-price-run-detail';

const line = (over: Partial<BulkLine> = {}): BulkLine => ({
  id: 'l1', productId: 'p1', productSku: 'P1', productName: 'Rice', productUnitId: 'u1', unitLabel: 'Kg', oldPrice: 50, newPrice: 62.5, costPerUnit: 50, mrp: 70,
  marginPercent: 20, cappedAtMrp: false, belowCost: false, status: 'Applied', reason: null, ...over,
});
const batch = (over: Partial<BulkBatch> = {}): BulkBatch => ({
  batchId: 'b1', status: 'Applied', method: 'OverCost', percent: 25, roundingMode: 'Nearest1', roundingDirection: 'Nearest', level: 'Retail', branchId: null, reason: 'Festival',
  createdAt: '2026-12-10T09:30:00Z', expiresAt: '2026-12-10T10:00:00Z', appliedAt: '2026-12-10T09:40:00Z', acknowledgedBelowCost: true, createdByName: 'Asha',
  counts: { total: 2, changed: 2, unchanged: 0, skipped: 0, applied: 2, stale: 0, failed: 0 }, flags: { cappedAtMrp: 0, belowCost: 1 }, ...over,
});

function setup(o: { get?: () => unknown; lines?: () => unknown } = {}) {
  const get = vi.fn((..._a: unknown[]) => (o.get ? o.get() : of(batch())));
  const lines = vi.fn((..._a: unknown[]) => (o.lines ? o.lines() : of({ items: [line(), line({ id: 'l2', belowCost: true })], total: 2, page: 1, pageSize: 100 })));
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: BulkPriceService, useValue: { get, lines } },
      { provide: PriceLevelsService, useValue: { list: () => of([{ code: 'Retail', name: 'Retail', sortOrder: 0 }]) } },
      { provide: ContextService, useValue: { allowedBranches: signal([]) } },
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 'b1' }) } } },
    ],
  });
  const fixture = TestBed.createComponent(BulkPriceRunDetail);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, c: fixture.componentInstance, el, get, lines, q: (id: string) => el.querySelector(`[data-testid="${id}"]`) as HTMLElement | null };
}

describe('BulkPriceRunDetail', () => {
  it('loads the run by id, then its rows 100 at a time, and shows the summary and the acknowledgement note', () => {
    const { get, lines, q, el } = setup();

    expect(get).toHaveBeenCalledWith('b1');
    expect(lines).toHaveBeenCalledWith('b1', { status: null, flag: null, page: 1, pageSize: 100 });
    expect(q('run-summary')?.textContent).toContain('Festival');
    expect(q('run-summary')?.textContent).toContain('Retail · Company');
    expect(q('ack-note')).not.toBeNull();
    expect(el.querySelectorAll('[data-testid="line-row"]').length).toBe(2);
  });

  it('reloads from page 1 with the chosen status and flag filters', () => {
    const { c, lines } = setup();

    c.onStatusFilter('Stale');
    expect(lines).toHaveBeenLastCalledWith('b1', { status: 'Stale', flag: null, page: 1, pageSize: 100 });
    c.onFlagFilter('belowCost');
    expect(lines).toHaveBeenLastCalledWith('b1', { status: 'Stale', flag: 'belowCost', page: 1, pageSize: 100 });
    c.onStatusFilter('');
    expect(lines).toHaveBeenLastCalledWith('b1', { status: null, flag: 'belowCost', page: 1, pageSize: 100 });
  });

  it('offers to continue only a still-valid preview', () => {
    const live = setup({ get: () => of(batch({ status: 'Previewed', appliedAt: null, expiresAt: new Date(Date.now() + 10 * 60_000).toISOString() })) });
    expect(live.c.canContinue()).toBe(true);
    TestBed.resetTestingModule();

    const expired = setup({ get: () => of(batch({ status: 'Previewed', appliedAt: null, expiresAt: new Date(Date.now() - 60_000).toISOString() })) });
    expect(expired.c.canContinue()).toBe(false);
    TestBed.resetTestingModule();

    const applied = setup();
    expect(applied.c.canContinue()).toBe(false);
  });

  it('says the run no longer exists on a 404, and shows an error text on other failures', () => {
    const gone = setup({ get: () => throwError(() => ({ status: 404, error: {} })) });
    expect(gone.q('not-found')).not.toBeNull();
    expect(gone.lines).not.toHaveBeenCalled();
    TestBed.resetTestingModule();

    const broken = setup({ get: () => throwError(() => ({ status: 500, error: { title: 'Boom' } })) });
    expect(broken.q('not-found')).toBeNull();
    expect(broken.c.error()).toBeTruthy();
  });

  it('reports a failure to load the rows without losing the run', () => {
    const { c, q } = setup({ lines: () => throwError(() => ({ status: 500, error: { title: 'Boom' } })) });

    expect(c.batch()).not.toBeNull();
    expect(c.error()).toBeTruthy();
    expect(c.loadingLines()).toBe(false);
    expect(q('run-summary')).not.toBeNull();
  });
});
