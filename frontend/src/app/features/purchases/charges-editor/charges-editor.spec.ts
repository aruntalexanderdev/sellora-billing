import { TestBed } from '@angular/core/testing';
import { FormArray } from '@angular/forms';
import { describe, expect, it } from 'vitest';
import { CHARGE_TYPES } from '../purchases-testing';
import type { ChargeGroup } from '../purchase-charges';
import { ChargesEditor } from './charges-editor';

function setup(types = CHARGE_TYPES) {
  const fixture = TestBed.createComponent(ChargesEditor);
  const array = new FormArray<ChargeGroup>([]);
  fixture.componentRef.setInput('array', array);
  fixture.componentRef.setInput('types', types);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, c: fixture.componentInstance, array, el, rows: () => el.querySelectorAll('[data-testid="charge-row"]') };
}

describe('ChargesEditor', () => {
  it('adds a row with the first active type and removes it', () => {
    const { c, fixture, array, rows } = setup();
    c.add();
    fixture.detectChanges();
    expect(rows()).toHaveLength(1);
    expect(array.at(0).controls.chargeTypeId.value).toBe('ct-freight');
    expect(array.at(0).controls.allocationBasis.value).toBe('Value');
    c.remove(0);
    fixture.detectChanges();
    expect(rows()).toHaveLength(0);
  });

  it('sums the complete rows and shows the total', () => {
    const { c, fixture, array, el } = setup();
    c.add();
    c.add();
    array.at(0).controls.amount.setValue(100.5);
    array.at(1).controls.amount.setValue(20);
    fixture.detectChanges();
    expect(c.total()).toBe(120.5);
    expect(el.querySelector('[data-testid="charges-total"]')?.textContent).toContain('120.50');
  });

  it('offers a quantity basis and lists an inactive type only on the row that has it', () => {
    const types = [...CHARGE_TYPES, { id: 'old', code: 'Old', name: 'Old', isSystem: false, isActive: false, sortOrder: 5 }];
    const { c, array } = setup(types);
    c.add();
    expect(c.typeOptions(array.at(0)).map((t) => t.id)).toEqual(['ct-freight', 'ct-other']);
    array.at(0).controls.chargeTypeId.setValue('old');
    expect(c.typeOptions(array.at(0)).map((t) => t.id)).toContain('old');
    expect(c.basisOptions.map((b) => b.value)).toEqual(['Value', 'Quantity']);
  });

  it('shows a server error on the amount of its row', () => {
    const { c, fixture, array, el } = setup();
    c.add();
    const amount = array.at(0).controls.amount;
    amount.setErrors({ server: 'A charge must be above zero.' });
    amount.markAsTouched();
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="charge-amount-error"]')?.textContent).toContain('above zero');
  });
});
