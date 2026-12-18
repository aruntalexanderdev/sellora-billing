import { HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ContextService } from '../../../../core/context/context.service';
import { PriceLevelsService } from '../../../../shared/pricing/price-levels';
import { ProductCategoriesService } from '../../../../shared/product-categories/product-categories.service';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { SuppliersService } from '../../../purchases/suppliers/suppliers.service';
import type { BulkLine, BulkPreview } from '../margin-tools.models';
import { BulkPriceService } from '../bulk-price.service';
import { BulkPriceWizard } from './bulk-price-wizard';

const line = (over: Partial<BulkLine> = {}): BulkLine => ({
  id: 'l1', productId: 'p1', productSku: 'P1', productName: 'Rice', productUnitId: 'u1', unitLabel: 'Kg', oldPrice: 50, newPrice: 62.5, costPerUnit: 50,
  mrp: 70, marginPercent: 20, cappedAtMrp: false, belowCost: false, status: 'Pending', reason: null, ...over,
});
const preview = (over: Partial<BulkPreview> = {}): BulkPreview => ({
  batchId: 'b1', expiresAt: new Date(Date.now() + 10 * 60_000).toISOString(),
  counts: { total: 3, changed: 2, unchanged: 0, skipped: 1, applied: 0, stale: 0, failed: 0 },
  flags: { cappedAtMrp: 1, belowCost: 0 },
  page: { items: [line(), line({ id: 'l2', cappedAtMrp: true }), line({ id: 'l3', status: 'Skipped', newPrice: null, reason: 'No cost' })], total: 3, page: 1, pageSize: 100 },
  ...over,
});

function setup(o: { preview?: () => unknown; apply?: () => unknown; companyWide?: boolean; run?: string } = {}) {
  const previewFn = vi.fn((..._a: unknown[]) => (o.preview ? o.preview() : of(preview())));
  const apply = vi.fn((..._a: unknown[]) => (o.apply ? o.apply() : of({ applied: 2, stale: 0, unchanged: 0, skipped: 1, failed: [] })));
  const lines = vi.fn((..._a: unknown[]) => of({ items: [line()], total: 1, page: 1, pageSize: 100 }));
  const get = vi.fn((..._a: unknown[]) => of({ ...preview(), status: 'Applied', counts: { total: 3, changed: 2, unchanged: 0, skipped: 1, applied: 2, stale: 0, failed: 0 } }));
  const branches = [{ id: 'b1', code: 'B1', name: 'Main' }];
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: BulkPriceService, useValue: { preview: previewFn, apply, lines, get, list: () => of({ items: [], total: 0, page: 1, pageSize: 20 }) } },
      { provide: SuppliersService, useValue: { list: () => of({ items: [{ id: 's1', name: 'Acme', isActive: true }], total: 1, page: 1, pageSize: 100 }) } },
      { provide: ProductCategoriesService, useValue: { list: () => of([]) } },
      { provide: PriceLevelsService, useValue: { list: () => of([{ code: 'Retail', name: 'Retail', sortOrder: 0 }]) } },
      { provide: ContextService, useValue: { allowedBranches: signal(branches), workingBranch: signal(branches[0]), canCompanyView: () => o.companyWide ?? true, accessScope: signal((o.companyWide ?? true) ? 'CompanyWide' : 'AssignedBranches') } },
      { provide: ToastService, useValue: { show: vi.fn(), error: vi.fn() } },
      { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap(o.run ? { run: o.run } : {}) } } },
    ],
  });
  const fixture = TestBed.createComponent(BulkPriceWizard);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const q = (id: string) => el.querySelector(`[data-testid="${id}"]`) as HTMLElement | null;
  const clickButton = (id: string) => {
    (q(id)?.querySelector('button') as HTMLButtonElement).click();
    fixture.detectChanges();
  };
  const fillSetup = (percent: string | null = '25', reason = 'Festival') => {
    fixture.componentInstance.form.patchValue({ percent: percent === null ? null : Number(percent), reason });
    fixture.detectChanges();
  };
  return { fixture, c: fixture.componentInstance, el, q, clickButton, fillSetup, previewFn, apply, lines, get };
}

describe('BulkPriceWizard', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('starts on the setup step and does not preview without a reason or percent', () => {
    const { c, q, fillSetup, previewFn, fixture } = setup();
    expect(q('setup-form')).not.toBeNull();
    fillSetup(null, '');
    c.createPreview();
    fixture.detectChanges();
    expect(previewFn).not.toHaveBeenCalled();
    expect(q('reason-error')?.textContent).toContain('required');
    expect(q('percent-error')?.textContent).toContain('Enter a percent');
  });

  it('offers the company scope only to company-level all-branch users', () => {
    const wide = setup();
    expect(wide.q('scope-select')!.querySelectorAll('option')).toHaveLength(2);
    TestBed.resetTestingModule();
    const narrow = setup({ companyWide: false });
    expect(narrow.q('scope-select')!.querySelectorAll('option')).toHaveLength(1);
    expect(narrow.c.form.controls.scopeId.value).toBe('b1');
    expect(narrow.q('company-note')).not.toBeNull();
  });

  it('creates the preview with the request and shows counts, flags and the countdown', () => {
    const { c, q, el, fixture, fillSetup, previewFn } = setup();
    fillSetup();
    c.createPreview();
    fixture.detectChanges();
    expect(previewFn.mock.calls[0][0]).toMatchObject({ level: 'Retail', branchId: null, method: 'OverCost', percent: 25, reason: 'Festival', filters: { uncategorised: false } });
    expect(q('lines-table')).not.toBeNull();
    expect(q('count-changed')?.textContent).toContain('2 to change');
    expect(q('flag-capped')?.textContent).toContain('1 capped at MRP');
    expect(q('countdown')?.textContent?.trim()).toMatch(/^(9|10):\d\d$/);
    expect(el.querySelectorAll('[data-testid="capped-flag"]')).toHaveLength(1);
    expect(q('capped-note')?.textContent).toContain('floored to 2 decimals');
    expect(q('capped-note')?.textContent).toContain('rounding mode does not apply');
    expect(el.querySelector('[data-testid="line-reason"]')?.textContent).toContain('No cost');
    vi.advanceTimersByTime(11 * 60_000);
    fixture.detectChanges();
    expect(q('expiry')?.textContent).toContain('expired');
    expect(c.applyBlocked()).toContain('expired');
  });

  it('maps server errors: percent onto its control, a too-large run into the banner', () => {
    const problem = { status: 400, errors: { filters: ['This run covers 6000 units; the limit is 5000. Narrow the filter.'], percent: ['The percent must be between 0 and 1000.'] } };
    const { c, q, fixture, fillSetup } = setup({ preview: () => throwError(() => new HttpErrorResponse({ status: 400, error: problem })) });
    fillSetup();
    c.createPreview();
    fixture.detectChanges();
    expect(c.step()).toBe('setup');
    expect(c.form.controls.percent.errors?.['server']).toContain('between 0 and 1000');
    expect(q('banner-error')?.textContent).toContain('limit is 5000');
  });

  it('applies and shows the result summary with all counts', () => {
    const { c, q, fixture, fillSetup, apply, clickButton } = setup();
    fillSetup();
    c.createPreview();
    fixture.detectChanges();
    clickButton('apply-button');
    expect(apply).toHaveBeenCalledWith('b1', { acknowledgeBelowCost: false });
    expect(c.step()).toBe('result');
    expect(q('result-summary')?.textContent).toContain('2 applied, 1 skipped');
    expect(q('new-run')).not.toBeNull();
  });

  it('needs the below-cost acknowledgement before applying and sends it', () => {
    const p = preview({ flags: { cappedAtMrp: 0, belowCost: 2 } });
    const { c, q, fixture, fillSetup, apply, clickButton } = setup({ preview: () => of(p) });
    fillSetup();
    c.createPreview();
    fixture.detectChanges();
    expect(q('ack-below-cost')).not.toBeNull();
    expect(q('apply-blocked')?.textContent).toContain('below-cost');
    clickButton('apply-button');
    expect(apply).not.toHaveBeenCalled();
    const box = q('ack-checkbox') as HTMLInputElement;
    box.checked = true;
    box.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(q('apply-blocked')).toBeNull();
    clickButton('apply-button');
    expect(apply).toHaveBeenCalledWith('b1', { acknowledgeBelowCost: true });
  });

  it('shows no acknowledgement when nothing is below cost', () => {
    const { c, q, fixture, fillSetup } = setup();
    fillSetup();
    c.createPreview();
    fixture.detectChanges();
    expect(q('ack-below-cost')).toBeNull();
  });

  it('lists failures and marks the run expired when apply answers 400 on batchId', () => {
    const failed = setup({ apply: () => of({ applied: 1, stale: 1, unchanged: 0, skipped: 0, failed: [{ productUnitId: 'u9', reason: 'Product is locked' }] }) });
    failed.fillSetup();
    failed.c.createPreview();
    failed.fixture.detectChanges();
    failed.clickButton('apply-button');
    expect(failed.q('failed-list')?.textContent).toContain('Product is locked');
    expect(failed.q('result-summary')?.textContent).toContain('1 stale');
    expect(failed.q('result-summary')?.textContent).toContain('1 failed');
    TestBed.resetTestingModule();
    const problem = { status: 400, errors: { batchId: ['This preview has expired. Preview the run again.'] } };
    const exp = setup({ apply: () => throwError(() => new HttpErrorResponse({ status: 400, error: problem })) });
    exp.fillSetup();
    exp.c.createPreview();
    exp.fixture.detectChanges();
    exp.clickButton('apply-button');
    expect(exp.c.step()).toBe('preview');
    expect(exp.c.expired()).toBe(true);
    expect(exp.q('banner-error')?.textContent).toContain('expired');
  });

  it('pages the preview 100 at a time and filters by status and flag', () => {
    const { c, fixture, fillSetup, lines } = setup();
    fillSetup();
    c.createPreview();
    fixture.detectChanges();
    c.onStatusFilter('Skipped');
    expect(lines).toHaveBeenLastCalledWith('b1', { status: 'Skipped', flag: null, page: 1, pageSize: 100 });
    c.onFlagFilter('belowCost');
    expect(lines).toHaveBeenLastCalledWith('b1', { status: 'Skipped', flag: 'belowCost', page: 1, pageSize: 100 });
  });

  it('reopens an applied run on the result step', () => {
    const { c, q, get } = setup({ run: 'b1' });
    expect(get).toHaveBeenCalledWith('b1');
    expect(c.step()).toBe('result');
    expect(q('count-applied')?.textContent).toContain('2 applied');
  });

  it('hides the percent field for a markup-rule run', () => {
    const { c, q, fixture } = setup();
    c.form.controls.method.setValue('MarkupRule');
    fixture.detectChanges();
    expect(q('percent-input')).toBeNull();
    expect(q('rounding-mode')).toBeNull();
  });
});
