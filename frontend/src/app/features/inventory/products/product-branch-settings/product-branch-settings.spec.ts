import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import type { ProductBranchSetting } from '../products.models';
import { ProductsService } from '../products.service';
import { ProductBranchSettings, parseReorderInput, reorderKind } from './product-branch-settings';

const setting = (code: string, reorderLevel: number | null, effective: number, canEdit = true): ProductBranchSetting => ({
  branchId: code.toLowerCase(), branchCode: code, branchName: `Branch ${code}`, reorderLevel, effectiveReorderLevel: effective, canEdit,
});

describe('reorder helpers (DQ8)', () => {
  it('tells blank, a value and 0 apart', () => {
    expect(reorderKind({ reorderLevel: null, effectiveReorderLevel: 10 })).toBe('inherit');
    expect(reorderKind({ reorderLevel: 20, effectiveReorderLevel: 20 })).toBe('branch');
    expect(reorderKind({ reorderLevel: 0, effectiveReorderLevel: 0 })).toBe('none');
  });

  it('parses the input: blank clears, 0 is a value, bad input is rejected', () => {
    expect(parseReorderInput('')).toBeNull();
    expect(parseReorderInput('  ')).toBeNull();
    expect(parseReorderInput('0')).toBe(0);
    expect(parseReorderInput('12.5')).toBe(12.5);
    expect(parseReorderInput('-1')).toBeUndefined();
    expect(parseReorderInput('1.2345')).toBeUndefined();
    expect(parseReorderInput('abc')).toBeUndefined();
  });
});

describe('ProductBranchSettings panel', () => {
  function setup(rows: ProductBranchSetting[]) {
    const getBranchSettings = vi.fn(() => of(rows));
    const setBranchSetting = vi.fn((..._a: unknown[]) => of(undefined));
    const show = vi.fn();
    TestBed.configureTestingModule({
      providers: [
        { provide: ProductsService, useValue: { getBranchSettings, setBranchSetting } },
        { provide: ToastService, useValue: { show, error: vi.fn() } },
      ],
    });
    const fixture = TestBed.createComponent(ProductBranchSettings);
    fixture.componentRef.setInput('productId', 'p1');
    fixture.componentRef.setInput('baseUnitLabel', 'pc');
    fixture.componentRef.setInput('decimalPlaces', 0);
    fixture.detectChanges();
    return { fixture, el: fixture.nativeElement as HTMLElement, setBranchSetting, show };
  }

  const text = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

  it('lists branches with the effective value and shows blank, branch and 0 differently', () => {
    const { el } = setup([setting('B1', null, 10), setting('B2', 20, 20), setting('B3', 0, 0)]);
    expect(text(el.querySelector('[data-testid="branch-row-B1"] [data-testid="effective-reorder"]'))).toContain('Product level 10 pc');
    expect(text(el.querySelector('[data-testid="branch-row-B2"] [data-testid="effective-reorder"]'))).toContain('Branch level 20 pc');
    expect(text(el.querySelector('[data-testid="branch-row-B3"] [data-testid="effective-reorder"]'))).toContain('No alert (0)');
    expect((el.querySelector('[data-testid="branch-row-B1"] input') as HTMLInputElement).value).toBe('');
  });

  it('disables editing where the caller cannot edit', () => {
    const { el } = setup([setting('B1', null, 10, false), setting('B2', null, 10, true)]);
    expect((el.querySelector('[data-testid="branch-row-B1"] input') as HTMLInputElement).disabled).toBe(true);
    expect((el.querySelector('[data-testid="branch-row-B2"] input') as HTMLInputElement).disabled).toBe(false);
  });

  it('saves a value, blank (null) and 0 as distinct requests', () => {
    const { el, setBranchSetting } = setup([setting('B1', 5, 5)]);
    const input = el.querySelector('input') as HTMLInputElement;
    for (const [raw, expected] of [['', null], ['0', 0], ['7', 7]] as const) {
      input.value = raw;
      input.dispatchEvent(new Event('change'));
      expect(setBranchSetting).toHaveBeenLastCalledWith('p1', 'b1', expected);
    }
  });

  it('maps a server error on reorderLevel onto the row', () => {
    const { fixture, el, setBranchSetting } = setup([setting('B1', 5, 5)]);
    setBranchSetting.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { reorderLevel: ['Reorder level cannot be negative.'] } } })));
    const input = el.querySelector('input') as HTMLInputElement;
    input.value = '3';
    input.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(text(el.querySelector('[data-testid="branch-error"]'))).toBe('Reorder level cannot be negative.');
  });

  it('rejects bad input before calling the server', () => {
    const { fixture, el, setBranchSetting } = setup([setting('B1', 5, 5)]);
    const input = el.querySelector('input') as HTMLInputElement;
    input.value = '1.23456';
    input.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(setBranchSetting).not.toHaveBeenCalled();
    expect(el.querySelector('[data-testid="branch-error"]')).not.toBeNull();
  });
});
