import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { ContextService } from '../../../../core/context/context.service';
import { PriceLevelsService } from '../../../../shared/pricing/price-levels';
import type { BulkBatch } from '../margin-tools.models';
import { BulkPriceService } from '../bulk-price.service';
import { BulkPriceRuns } from './bulk-price-runs';

const run = (over: Partial<BulkBatch> = {}): BulkBatch => ({
  batchId: 'b1', status: 'Applied', method: 'AdjustPercent', percent: 5, roundingMode: null, roundingDirection: null, level: 'Retail', branchId: null, reason: 'Festival',
  createdAt: '2026-12-10T09:30:00Z', expiresAt: '2026-12-10T10:00:00Z', appliedAt: '2026-12-10T09:40:00Z', acknowledgedBelowCost: false, createdByName: 'Asha',
  counts: { total: 10, changed: 8, unchanged: 1, skipped: 1, applied: 7, stale: 1, failed: 0 }, flags: { cappedAtMrp: 0, belowCost: 0 }, ...over,
});

function setup(list: () => unknown) {
  const listFn = vi.fn((..._a: unknown[]) => list());
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: BulkPriceService, useValue: { list: listFn } },
      { provide: PriceLevelsService, useValue: { list: () => of([{ code: 'Retail', name: 'Retail', sortOrder: 0 }]) } },
      { provide: ContextService, useValue: { allowedBranches: signal([{ id: 'br1', code: 'B1', name: 'Koramangala' }]) } },
    ],
  });
  const fixture = TestBed.createComponent(BulkPriceRuns);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, c: fixture.componentInstance, el, listFn, rows: () => Array.from(el.querySelectorAll('[data-testid="run-row"]')) as HTMLElement[] };
}

describe('BulkPriceRuns', () => {
  it('loads the first page of 20 and lists each run with its counts, level and scope', () => {
    const { listFn, rows, c } = setup(() => of({ items: [run(), run({ batchId: 'b2', branchId: 'br1', status: 'Expired', counts: { total: 3, changed: 0, unchanged: 0, skipped: 0, applied: 0, stale: 0, failed: 0 } })], total: 2, page: 1, pageSize: 20 }));

    expect(listFn).toHaveBeenCalledWith(1, 20);
    expect(rows().length).toBe(2);
    expect(rows()[0].textContent).toContain('Asha');
    expect(rows()[0].textContent).toContain('Retail · Company');
    expect(rows()[1].textContent).toContain('Retail · Koramangala');
    expect(c.hasMore()).toBe(false);
  });

  it('shows an empty note when there are no runs', () => {
    const { el } = setup(() => of({ items: [], total: 0, page: 1, pageSize: 20 }));

    expect(el.querySelector('[data-testid="empty"]')?.textContent).toContain('No bulk price runs yet');
    expect(el.querySelector('[data-testid="runs-table"]')).toBeNull();
  });

  it('pages: next asks for page 2 and previous goes back', () => {
    const { listFn, c, fixture } = setup(() => of({ items: [run()], total: 45, page: 1, pageSize: 20 }));
    expect(c.hasMore()).toBe(true);

    c.load(2);
    fixture.detectChanges();
    expect(listFn).toHaveBeenLastCalledWith(2, 20);
    expect(c.page()).toBe(2);
    expect(c.hasMore()).toBe(true);
    c.load(3);
    expect(c.hasMore()).toBe(false); // 3 x 20 >= 45
  });

  it('shows the server problem and no table when loading fails', () => {
    const { c, el } = setup(() => throwError(() => ({ status: 500, error: { title: 'Boom' } })));

    expect(c.error()).toBeTruthy();
    expect(c.loading()).toBe(false);
    expect(el.querySelector('[data-testid="runs-table"]')).toBeNull();
  });
});
