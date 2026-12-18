import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { merge } from 'rxjs';
import { FormArray, FormBuilder, ReactiveFormsModule } from '@angular/forms';
import {
  BASIS_OPTIONS,
  MAX_CHARGES,
  SUPPLIER_BILL_REF_MAX,
  chargesTotal,
  defaultChargeTypeId,
  newChargeGroup,
  selectableChargeTypes,
  type ChargeGroup,
} from '../purchase-charges';
import type { PurchaseChargeType } from '../purchase-charges.models';

/**
 * R3c: typed charges editor (charge type, amount, allocation basis, supplier bill reference), shared by the purchase form and the
 * landed-cost dialog. The parent owns the `FormArray`; server errors on `charges[i].amount|chargeTypeId` land on the row controls.
 */
@Component({
  selector: 'app-charges-editor',
  standalone: true,
  imports: [ReactiveFormsModule],
  templateUrl: './charges-editor.html',
  styleUrl: './charges-editor.scss',
})
export class ChargesEditor {
  private readonly fb = inject(FormBuilder).nonNullable;

  readonly array = input.required<FormArray<ChargeGroup>>();
  readonly types = input<readonly PurchaseChargeType[]>([]);
  /** Currency symbol and decimal places of the amounts (document currency; late charges: base currency). */
  readonly symbol = input('₹');
  readonly places = input(2);
  readonly heading = input('Charges');
  readonly hint = input('Freight, loading and similar bill charges. Each is spread over the lines on its own basis and becomes part of the item cost.');

  readonly basisOptions = BASIS_OPTIONS;
  readonly billRefMax = SUPPLIER_BILL_REF_MAX;
  readonly step = computed(() => 1 / 10 ** this.places());

  canAdd(): boolean {
    this.tick();
    return this.array().length < MAX_CHARGES;
  }

  /** The array is a mutable form model, not a signal: this ticks on every value or status change so the view follows it. */
  private readonly tick = signal(0);
  readonly rows = computed(() => {
    this.tick();
    return [...this.array().controls];
  });
  readonly total = computed(() => {
    this.tick();
    return chargesTotal(this.array().getRawValue(), this.places());
  });

  constructor() {
    effect((onCleanup) => {
      const a = this.array();
      const sub = merge(a.valueChanges, a.statusChanges).subscribe(() => this.tick.update((n) => n + 1));
      this.tick.update((n) => n + 1);
      onCleanup(() => sub.unsubscribe());
    });
  }

  typeOptions(row: ChargeGroup): PurchaseChargeType[] {
    return selectableChargeTypes(this.types(), row.controls.chargeTypeId.value);
  }

  add(): void {
    if (!this.canAdd()) return;
    this.array().push(newChargeGroup(this.fb, defaultChargeTypeId(this.types())));
    this.array().markAsDirty();
  }

  remove(index: number): void {
    this.array().removeAt(index);
    this.array().markAsDirty();
  }

  errorOf(row: ChargeGroup, field: 'chargeTypeId' | 'amount' | 'supplierBillRef'): string | null {
    const c = row.controls[field];
    if (!c.touched || !c.errors) return null;
    if (typeof c.errors['server'] === 'string') return c.errors['server'];
    if (field === 'chargeTypeId') return 'Select a charge type.';
    if (field === 'amount') return 'Enter an amount above zero.';
    return `At most ${SUPPLIER_BILL_REF_MAX} characters.`;
  }
}
