import { HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { ContextService } from '../../../../core/context/context.service';
import { PriceLevelsService } from '../../../../shared/pricing/price-levels';
import { ProductCategoriesService } from '../../../../shared/product-categories/product-categories.service';
import { ConfirmDialogService } from '../../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import type { MarkupRule } from '../margin-tools.models';
import { MarkupRulesService } from '../markup-rules.service';
import { MarkupRules } from './markup-rules';

const rule = (over: Partial<MarkupRule> = {}): MarkupRule => ({
  id: 'r1', categoryId: 'c1', categoryName: 'Grocery', subcategoryId: null, subcategoryName: null, priceLevel: null, markupPercent: 12,
  costBasis: 'LatestLandedCost', roundingMode: 'Nearest1', roundingDirection: 'Up', isActive: true, updatedAt: '2026-12-17T00:00:00Z', ...over,
});
const categories = [
  { id: 'c1', code: 'G', name: 'Grocery', sortOrder: 0, isActive: true, productCount: 1, subcategories: [{ id: 's1', categoryId: 'c1', code: 'R', name: 'Rice', sortOrder: 0, isActive: true, productCount: 1 }] },
];

function setup(o: { rules?: MarkupRule[]; companyWide?: boolean; create?: () => unknown; confirm?: boolean } = {}) {
  const list = vi.fn((..._a: unknown[]) => of(o.rules ?? [rule(), rule({ id: 'r2', subcategoryId: 's1', subcategoryName: 'Rice', priceLevel: 'Wholesale', markupPercent: 8 })]));
  const create = vi.fn((..._a: unknown[]) => (o.create ? o.create() : of(rule())));
  const update = vi.fn((..._a: unknown[]) => of(rule()));
  const deactivate = vi.fn((..._a: unknown[]) => of(undefined));
  const ask = vi.fn(() => Promise.resolve(o.confirm ?? true));
  TestBed.configureTestingModule({
    providers: [
      { provide: MarkupRulesService, useValue: { list, create, update, deactivate } },
      { provide: ProductCategoriesService, useValue: { list: () => of(categories) } },
      { provide: PriceLevelsService, useValue: { list: () => of([{ code: 'Retail', name: 'Retail', sortOrder: 0 }, { code: 'Wholesale', name: 'Trade', sortOrder: 1 }]) } },
      { provide: ContextService, useValue: { canCompanyView: () => o.companyWide ?? true, accessScope: signal((o.companyWide ?? true) ? 'CompanyWide' : 'AssignedBranches') } },
      { provide: ToastService, useValue: { show: vi.fn(), error: vi.fn() } },
      { provide: ConfirmDialogService, useValue: { ask } },
    ],
  });
  const fixture = TestBed.createComponent(MarkupRules);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const set = (testid: string, value: string) => {
    const input = el.querySelector(`[data-testid="${testid}"]`) as HTMLInputElement | HTMLSelectElement;
    input.value = value;
    input.dispatchEvent(new Event(input instanceof HTMLSelectElement ? 'change' : 'input'));
    fixture.detectChanges();
  };
  return { fixture, c: fixture.componentInstance, el, list, create, update, deactivate, ask, set };
}

describe('MarkupRules', () => {
  it('lists rules with category, subcategory, level, markup and rounding', () => {
    const { el } = setup();
    const rows = Array.from(el.querySelectorAll('[data-testid="rule-row"]')).map((r) => r.textContent!.replace(/\s+/g, ' '));
    expect(rows).toHaveLength(2);
    expect(rows[0]).toContain('Grocery');
    expect(rows[0]).toContain('All levels');
    expect(rows[0]).toContain('12%');
    expect(rows[0]).toContain('up');
    expect(rows[1]).toContain('Rice');
    expect(rows[1]).toContain('Trade');
  });

  it('asks for active rules by default and for all with the inactive toggle', () => {
    const { c, list } = setup();
    expect(list).toHaveBeenLastCalledWith({ categoryId: null, active: true });
    c.onShowInactive(true);
    expect(list).toHaveBeenLastCalledWith({ categoryId: null, active: null });
    c.onFilterCategory('c1');
    expect(list).toHaveBeenLastCalledWith({ categoryId: 'c1', active: null });
  });

  it('is read only without company-level, all-branch access (DQ1)', () => {
    const { el } = setup({ companyWide: false });
    expect(el.querySelector('[data-testid="read-only-note"]')).not.toBeNull();
    expect(el.querySelector('[data-testid="edit-rule"]')).toBeNull();
    expect(el.querySelector('[data-testid="deactivate-rule"]')).toBeNull();
  });

  it('keeps the subcategory dependent on the category and saves the request', () => {
    const { c, fixture, el, create, set } = setup();
    c.startAdd();
    fixture.detectChanges();
    expect(el.querySelectorAll('[data-testid="subcategory-select"] option')).toHaveLength(1);
    set('category-select', 'c1');
    expect(el.querySelectorAll('[data-testid="subcategory-select"] option')).toHaveLength(2);
    set('subcategory-select', 's1');
    set('level-select', 'Wholesale');
    set('markup-input', '12.5');
    set('rounding-mode', 'EndIn9');
    c.submit();
    expect(create).toHaveBeenCalledWith({ categoryId: 'c1', subcategoryId: 's1', priceLevel: 'Wholesale', markupPercent: 12.5, roundingMode: 'EndIn9', roundingDirection: 'Nearest' });
  });

  it('does not submit without a category or markup', () => {
    const { c, create } = setup();
    c.startAdd();
    c.submit();
    expect(create).not.toHaveBeenCalled();
    expect(c.form.controls.categoryId.touched).toBe(true);
  });

  it('maps server errors onto the markup and category controls', () => {
    const problem = { status: 400, errors: { markupPercent: ['The markup cannot be negative.'], categoryId: ['A rule for this key already exists.'] } };
    const { c, fixture, el, set } = setup({ create: () => throwError(() => new HttpErrorResponse({ status: 400, error: problem })) });
    c.startAdd();
    fixture.detectChanges();
    set('category-select', 'c1');
    set('markup-input', '5');
    c.submit();
    fixture.detectChanges();
    expect(c.form.controls.markupPercent.errors?.['server']).toBe('The markup cannot be negative.');
    expect(el.querySelector('[data-testid="markup-error"]')?.textContent).toContain('negative');
    expect(el.querySelector('[data-testid="category-error"]')?.textContent).toContain('already exists');
    expect(c.serverError()).toBeNull();
  });

  it('locks the key on edit and sends a PUT', () => {
    const { c, update } = setup();
    c.startEdit(rule({ subcategoryId: 's1', priceLevel: 'Wholesale' }));
    expect(c.form.controls.categoryId.disabled).toBe(true);
    expect(c.form.controls.subcategoryId.disabled).toBe(true);
    expect(c.form.controls.subcategoryId.value).toBe('s1');
    c.form.controls.markupPercent.setValue(15);
    c.submit();
    expect(update).toHaveBeenCalledWith('r1', { categoryId: 'c1', subcategoryId: 's1', priceLevel: 'Wholesale', markupPercent: 15, roundingMode: 'Nearest1', roundingDirection: 'Up' });
  });

  it('deactivates after confirmation only', async () => {
    const yes = setup();
    await yes.c.deactivate(rule());
    expect(yes.deactivate).toHaveBeenCalledWith('r1');
    TestBed.resetTestingModule();
    const no = setup({ confirm: false });
    await no.c.deactivate(rule());
    expect(no.deactivate).not.toHaveBeenCalled();
  });
});
