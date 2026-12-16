import { Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { applyProblem, toProblem } from '../../../../core/http/api-errors';
import { UiButton } from '../../../../shared/ui/button/button';
import { UiModal } from '../../../../shared/ui/modal/modal';
import { batchMrpInUnit, formatMrp, mrpErrorMessage, mrpValidator } from '../../../../shared/units/mrp';
import type { ProductUnit } from '../../products/products.models';
import { ProductUnitsLookup } from '../../stock-transfers/product-units-lookup';
import type { StockBatch } from '../stock.models';
import { StockService } from '../stock.service';

/**
 * R3a (OQ11): audited correction of a batch's MRP (Inventory.Price). The MRP is entered per a chosen unit; blank clears it.
 * A reason is required. Saved invoices keep their snapshot.
 */
@Component({
  selector: 'app-correct-mrp-dialog',
  standalone: true,
  imports: [ReactiveFormsModule, UiModal, UiButton],
  templateUrl: './correct-mrp-dialog.html',
})
export class CorrectMrpDialog implements OnInit {
  private readonly fb = inject(FormBuilder);
  private readonly lookup = inject(ProductUnitsLookup);
  private readonly stock = inject(StockService);

  readonly productId = input.required<string>();
  readonly batch = input.required<StockBatch>();
  readonly done = output<StockBatch>();
  readonly cancelled = output<void>();

  readonly units = signal<ProductUnit[]>([]);
  readonly loadError = signal<string | null>(null);
  readonly busy = signal(false);
  readonly serverError = signal<string | null>(null);
  readonly formatMrp = formatMrp;

  readonly form = this.fb.nonNullable.group({
    productUnitId: ['', Validators.required],
    mrp: [null as number | null, mrpValidator],
    reason: ['', [Validators.required, Validators.maxLength(500)]],
  });

  readonly mrpError = () => mrpErrorMessage(this.form.controls.mrp);
  private readonly formValue = toSignal(this.form.valueChanges, { initialValue: this.form.getRawValue() });
  readonly selectedUnit = computed(() => this.units().find((u) => u.id === this.formValue().productUnitId));
  readonly clearing = computed(() => {
    const mrp = this.formValue().mrp as unknown;
    return mrp === null || mrp === undefined || mrp === '';
  });

  ngOnInit(): void {
    this.lookup.units(this.productId()).subscribe({
      next: (all) => {
        const active = all.filter((u) => u.isActive);
        this.units.set(active);
        // Start in the unit the MRP was entered in when it can be identified, else the base unit.
        const b = this.batch();
        const entry = b.mrpUnitFactor ? active.find((u) => u.conversionFactorToBase === b.mrpUnitFactor) : undefined;
        const unit = entry ?? active.find((u) => u.isBaseUnit) ?? active[0];
        if (unit) this.pickUnit(unit.id);
      },
      error: () => this.loadError.set('Could not load the product units; close and try again.'),
    });
  }

  /** Switching unit shows the current batch MRP in that unit. */
  pickUnit(unitId: string): void {
    const unit = this.units().find((u) => u.id === unitId);
    const b = this.batch();
    this.form.controls.productUnitId.setValue(unitId);
    this.form.controls.mrp.setValue(unit ? batchMrpInUnit(b.mrp, b.mrpUnitFactor, unit.conversionFactorToBase) : null);
  }

  submit(): void {
    this.serverError.set(null);
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const v = this.form.getRawValue();
    this.busy.set(true);
    this.stock
      .correctBatchMrp(this.batch().id, {
        productUnitId: v.productUnitId,
        mrp: v.mrp === null || (v.mrp as unknown) === '' ? null : Number(v.mrp),
        reason: v.reason.trim(),
      })
      .subscribe({
        next: (updated) => {
          this.busy.set(false);
          this.done.emit(updated);
        },
        error: (err) => {
          this.busy.set(false);
          this.serverError.set(applyProblem(this.form, toProblem(err)) ?? null);
        },
      });
  }
}
