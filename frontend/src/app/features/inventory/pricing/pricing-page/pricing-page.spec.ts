import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { of, throwError } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { ContextService } from '../../../../core/context/context.service';
import { PriceLevelsService } from '../../../../shared/pricing/price-levels';
import { ConfirmDialogService } from '../../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import type { PricingRow } from '../pricing.models';
import { PricingService } from '../pricing.service';
import { PricingPage, groupPricingRows, startingScopes } from './pricing-page';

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

interface SetupOptions {
  companyPrice?: boolean;
  confirmAnswer?: boolean;
  scope?: 'CompanyWide' | 'AssignedBranches';
  priceAtWorkingBranch?: boolean;
  working?: string;
  /** Branch ids whose price request answers 403. */
  forbidden?: string[];
}

function setupPage(rows: PricingRow[], options: SetupOptions = {}) {
  const list = vi.fn((_s: string, _l: string, branch: string | null) =>
    options.forbidden?.includes(branch ?? '-') ? throwError(() => new HttpErrorResponse({ status: 403 })) : of(rows),
  );
  const setPrice = vi.fn((..._args: unknown[]) => of(undefined));
  const clearPrice = vi.fn((..._args: unknown[]) => of(undefined));
  const history = vi.fn((..._args: unknown[]) => of([]));
  const warning = vi.fn();
  const error = vi.fn();
  const ask = vi.fn(() => Promise.resolve(options.confirmAnswer ?? true));
  const branches = [
    { id: 'b1', code: 'B1', name: 'Main', isPrimary: true, isDefault: true },
    { id: 'b2', code: 'B2', name: 'North', isPrimary: false, isDefault: false },
  ];
  TestBed.configureTestingModule({
    providers: [
      { provide: PricingService, useValue: { list, setPrice, clearPrice, history } },
      { provide: ToastService, useValue: { show: vi.fn(), error, warning } },
      { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap({}) } } },
      {
        provide: ContextService,
        useValue: {
          allowedBranches: signal(branches),
          workingBranch: signal(branches.find((b) => b.id === (options.working ?? 'b1')) ?? null),
          accessScope: signal(options.scope ?? 'CompanyWide'),
          hasPermission: (code: string) => code === 'Inventory.Price' && (options.priceAtWorkingBranch ?? true),
          canCompanyView: (code: string) => code === 'Inventory.Price' && (options.companyPrice ?? true),
        },
      },
      { provide: ConfirmDialogService, useValue: { ask } },
      {
        provide: PriceLevelsService,
        useValue: { list: () => of([{ code: 'Retail', name: 'Retail', sortOrder: 0 }, { code: 'Wholesale', name: 'Trade', sortOrder: 1 }, { code: 'Special', name: 'Special', sortOrder: 2 }]) },
      },
    ],
  });
  const fixture = TestBed.createComponent(PricingPage);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, el, list, setPrice, clearPrice, history, warning, error, ask };
}

describe('PricingPage MRP (R3a)', () => {
  const setup = (rows: PricingRow[]) => {
    const s = setupPage(rows);
    // The MRP specs exercise the company grid.
    const scope = s.el.querySelector('[data-testid="scope-select"]') as HTMLSelectElement;
    scope.value = '';
    scope.dispatchEvent(new Event('change'));
    s.fixture.detectChanges();
    s.list.mockClear();
    return s;
  };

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

    expect(setPrice).toHaveBeenCalledWith('pc', 12, 'Retail', null);
    expect(warning).toHaveBeenCalledTimes(1);
    expect(warning.mock.calls[0][0]).toContain('above the MRP');
    expect(warning.mock.calls[0][0]).toContain('It was saved');
  });
});

describe('PricingPage price levels and branches (R3b)', () => {
  const priced = (extra: Partial<PricingRow> = {}): PricingRow => ({ ...row('pen', 'pc', 0), currentPrice: 105, ...extra });

  it('loads the working branch at Retail and shows company and effective prices', () => {
    const { el, list } = setupPage([priced({ companyPrice: 100, effectivePrice: 105, effectiveLevel: 'Retail', effectiveScope: 'Branch', branchId: 'b1' })]);
    expect(list).toHaveBeenCalledWith('', 'Retail', 'b1');
    expect(el.querySelector('[data-testid="company-price-cell"]')!.textContent).toContain('100.00');
    const effective = el.querySelector('[data-testid="effective-cell"]')!.textContent!;
    expect(effective).toContain('105.00');
    expect(effective).toContain('Retail · branch price');
  });

  it('reloads with the chosen level and sends it with the price and branch', () => {
    const { fixture, el, list, setPrice } = setupPage([priced()]);
    const level = el.querySelector('[data-testid="level-select"]') as HTMLSelectElement;
    level.value = 'Wholesale';
    level.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(list).toHaveBeenLastCalledWith('', 'Wholesale', 'b1');

    const input = el.querySelector('input[type="number"]') as HTMLInputElement;
    input.value = '88';
    input.dispatchEvent(new Event('change'));
    expect(setPrice).toHaveBeenCalledWith('pc', 88, 'Wholesale', 'b1');
  });

  it('lets a company-level user pick the company scope and hides it from others', () => {
    const a = setupPage([priced()]);
    const options = Array.from(a.el.querySelectorAll('[data-testid="scope-select"] option')).map((o) => o.textContent!.trim());
    expect(options[0]).toContain('Company');
    TestBed.resetTestingModule();
    const b = setupPage([priced()], { companyPrice: false });
    const names = Array.from(b.el.querySelectorAll('[data-testid="scope-select"] option')).map((o) => o.textContent!.trim());
    expect(names.some((n) => n.includes('Company'))).toBe(false);
  });

  it('makes company scope read-only without company-level Inventory.Price (DQ1)', () => {
    const { fixture, el } = setupPage([priced()], { companyPrice: false });
    // Branch scope is editable...
    expect((el.querySelector('input[type="number"]') as HTMLInputElement).disabled).toBe(false);
    // ...the company scope is not offered, so no company edit is possible.
    expect(el.querySelector('[data-testid="read-only-note"]')).toBeNull();
    fixture.componentInstance.scopeId.set('');
    fixture.detectChanges();
    expect((el.querySelector('input[type="number"]') as HTMLInputElement).disabled).toBe(true);
    expect(el.querySelector('[data-testid="read-only-note"]')).not.toBeNull();
  });

  it('makes company prices read-only for a branch-limited user even with company-level Inventory.Price (DQ1)', () => {
    const { fixture, el } = setupPage([priced()], { scope: 'AssignedBranches' });
    fixture.componentInstance.scopeId.set('');
    fixture.detectChanges();
    expect((el.querySelector('input[type="number"]') as HTMLInputElement).disabled).toBe(true);
    expect(el.querySelector('[data-testid="read-only-note"]')).not.toBeNull();
  });

  it('starts at the working branch when Inventory.Price is held there', () => {
    const { list } = setupPage([priced()]);
    expect(list).toHaveBeenCalledTimes(1);
    expect(list).toHaveBeenCalledWith('', 'Retail', 'b1');
  });

  it('starts at the company scope when Inventory.Price is not held at the working branch but company prices are editable', () => {
    const { list } = setupPage([priced()], { priceAtWorkingBranch: false });
    expect(list).toHaveBeenCalledWith('', 'Retail', null);
  });

  it('starts at another branch when neither the working branch nor company editing is available, skipping a 403', () => {
    const { list, fixture } = setupPage([priced()], { priceAtWorkingBranch: false, companyPrice: false, scope: 'AssignedBranches', forbidden: ['b1'] });
    expect(list.mock.calls.map((c) => c[2])).toEqual(['b1', 'b2']);
    expect(fixture.componentInstance.scopeId()).toBe('b2');
  });

  it('clears a branch price after confirming', async () => {
    const { fixture, el, clearPrice } = setupPage([priced()]);
    (el.querySelector('[data-testid="clear-price"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(clearPrice).toHaveBeenCalledWith('pc', 'Retail', 'b1');
  });

  it('does not offer clear for the company Retail price (DQ5) but does for company Wholesale', () => {
    const { fixture, el } = setupPage([priced()]);
    fixture.componentInstance.scopeId.set('');
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="clear-price"]')).toBeNull();
    fixture.componentInstance.level.set('Wholesale');
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="clear-price"]')).not.toBeNull();
  });

  it('does not clear when the confirmation is declined', async () => {
    const { fixture, el, clearPrice } = setupPage([priced()], { confirmAnswer: false });
    (el.querySelector('[data-testid="clear-price"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(clearPrice).not.toHaveBeenCalled();
  });

  it('filters the history by level and scope', () => {
    const { fixture, el, history } = setupPage([priced()]);
    fixture.componentInstance.viewHistory(priced());
    fixture.detectChanges();
    expect(history).toHaveBeenLastCalledWith('pc', { level: null, branchId: 'b1', all: false });
    const level = el.querySelector('[data-testid="history-level"]') as HTMLSelectElement;
    level.value = 'Wholesale';
    level.dispatchEvent(new Event('change'));
    const scope = el.querySelector('[data-testid="history-scope"]') as HTMLSelectElement;
    scope.value = 'all';
    scope.dispatchEvent(new Event('change'));
    expect(history).toHaveBeenLastCalledWith('pc', { level: 'Wholesale', branchId: 'b1', all: true });
  });

  it('shows the server error when a price cannot be set for a branch', () => {
    const { el, setPrice, error } = setupPage([priced()]);
    setPrice.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403, error: { title: 'You are not allowed to set prices for this branch.' } })));
    const input = el.querySelector('input[type="number"]') as HTMLInputElement;
    input.value = '120';
    input.dispatchEvent(new Event('change'));
    expect(error.mock.calls[0][0]).toContain('not allowed');
  });
});

describe('startingScopes', () => {
  const base = { workingBranchId: 'b2', holdsPriceAtWorkingBranch: true, canEditCompany: true, branchIds: ['b1', 'b2'] };
  it('prefers the working branch, then company, then other branches', () => {
    expect(startingScopes(base)).toEqual(['b2', '', 'b1']);
    expect(startingScopes({ ...base, holdsPriceAtWorkingBranch: false })).toEqual(['', 'b1', 'b2']);
    expect(startingScopes({ ...base, holdsPriceAtWorkingBranch: false, canEditCompany: false })).toEqual(['b1', 'b2']);
  });
});

describe('PricingPage markup rule suggestion (R3c)', () => {
  const ruled = (extra: Partial<PricingRow> = {}): PricingRow => ({ ...row('pen', 'pc', 0), currentPrice: 90, latestCostPerUnit: 80, rulePrice: 100, ruleId: 'r1', ...extra });

  it('shows the latest cost, the rule price and its capped-at-MRP and below-cost badges', () => {
    const { el } = setupPage([ruled({ ruleCappedAtMrp: true, ruleBelowCost: true })]);
    expect(el.querySelector('[data-testid="latest-cost-cell"]')!.textContent).toContain('80.00');
    const cell = el.querySelector('[data-testid="rule-cell"]')!.textContent!;
    expect(cell).toContain('100.00');
    expect(el.querySelector('[data-testid="rule-capped"]')).not.toBeNull();
    expect(el.querySelector('[data-testid="rule-below-cost"]')).not.toBeNull();
  });

  it('shows a dash and no badges without a rule', () => {
    const { el } = setupPage([ruled({ rulePrice: null, latestCostPerUnit: null })]);
    expect(el.querySelector('[data-testid="rule-cell"]')!.textContent!.trim()).toBe('—');
    expect(el.querySelector('[data-testid="latest-cost-cell"]')!.textContent).toContain('—');
    expect(el.querySelector('[data-testid="apply-rule"]')).toBeNull();
  });

  it('applies the suggestion with source Rule in the current level and scope', () => {
    const { fixture, el, setPrice } = setupPage([ruled()]);
    (el.querySelector('[data-testid="apply-rule"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(setPrice).toHaveBeenCalledWith('pc', 100, 'Retail', 'b1', 'Rule');
  });

  it('hides the apply action when the price already matches', () => {
    const same = setupPage([ruled({ currentPrice: 100 })]);
    expect(same.el.querySelector('[data-testid="apply-rule"]')).toBeNull();
  });

  it('hides the apply action when the scope is read only (DQ1)', () => {
    const readOnly = setupPage([ruled()], { scope: 'AssignedBranches', priceAtWorkingBranch: false, companyPrice: true });
    const scope = readOnly.el.querySelector('[data-testid="scope-select"]') as HTMLSelectElement;
    scope.value = '';
    scope.dispatchEvent(new Event('change'));
    readOnly.fixture.detectChanges();
    expect(readOnly.el.querySelector('[data-testid="apply-rule"]')).toBeNull();
  });
});
