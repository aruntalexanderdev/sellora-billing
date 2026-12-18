import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { AuthService } from '../../../core/auth/auth.service';
import { ToastService } from '../../../shared/ui/toast/toast.service';
import { PurchaseChargeTypesService } from '../purchase-charge-types.service';
import type { PurchaseChargeType } from '../purchase-charges.models';
import { ChargeTypes } from './charge-types';

const types: PurchaseChargeType[] = [
  { id: 't1', code: 'Freight', name: 'Freight', isSystem: false, isActive: true, sortOrder: 1 },
  { id: 't2', code: 'Other', name: 'Other', isSystem: true, isActive: true, sortOrder: 9 },
];

function setup(canEdit = true, create?: () => unknown) {
  const list = vi.fn((..._a: unknown[]) => of(types));
  const createFn = vi.fn((..._a: unknown[]) => (create ? create() : of(types[0])));
  const update = vi.fn((..._a: unknown[]) => of(types[0]));
  TestBed.configureTestingModule({
    providers: [
      { provide: PurchaseChargeTypesService, useValue: { list, create: createFn, update } },
      { provide: AuthService, useValue: { hasPermission: (c: string) => canEdit && c === 'Masters.Edit' } },
      { provide: ToastService, useValue: { show: vi.fn(), error: vi.fn() } },
    ],
  });
  const fixture = TestBed.createComponent(ChargeTypes);
  fixture.detectChanges();
  void signal;
  return { fixture, c: fixture.componentInstance, el: fixture.nativeElement as HTMLElement, list, create: createFn, update };
}

describe('ChargeTypes', () => {
  it('lists the types including inactive ones', () => {
    const { el, list } = setup();
    expect(list).toHaveBeenCalledWith(true);
    expect(el.querySelectorAll('[data-testid="type-row"]')).toHaveLength(2);
  });

  it('keeps Other fixed: no rename or deactivate', () => {
    const { el } = setup();
    const rows = el.querySelectorAll('[data-testid="type-row"]');
    expect(rows[0].querySelector('[data-testid="edit-type"]')).not.toBeNull();
    expect(rows[1].querySelector('[data-testid="edit-type"]')).toBeNull();
    expect(rows[1].querySelector('[data-testid="toggle-type"]')).toBeNull();
  });

  it('is read only without Masters.Edit', () => {
    const { el } = setup(false);
    expect(el.querySelector('[data-testid="add-type"]')).toBeNull();
    expect(el.querySelector('[data-testid="edit-type"]')).toBeNull();
  });

  it('creates a type and maps server errors onto the form', () => {
    const problem = { status: 400, errors: { name: ['A charge type with this name already exists.'] } };
    const { c, create } = setup(true, () => throwError(() => new HttpErrorResponse({ status: 400, error: problem })));
    c.startAdd();
    c.form.patchValue({ code: 'Packing', name: 'Packing' });
    c.submit();
    expect(create).toHaveBeenCalledWith({ code: 'Packing', name: 'Packing', sortOrder: 10, isActive: true });
    expect(c.form.controls.name.errors?.['server']).toContain('already exists');
  });

  it('deactivates a type by sending the same fields with isActive flipped', () => {
    const { c, update } = setup();
    c.toggle(types[0]);
    expect(update).toHaveBeenCalledWith('t1', { code: 'Freight', name: 'Freight', sortOrder: 1, isActive: false });
    update.mockClear();
    c.toggle(types[1]);
    expect(update).not.toHaveBeenCalled();
  });
});
