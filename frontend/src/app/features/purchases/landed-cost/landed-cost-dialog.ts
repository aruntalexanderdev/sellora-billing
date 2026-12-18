import { Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { FormArray, FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { IdempotentSubmission } from '../../../core/idempotency';
import { applyProblem, problemMessage, toProblem } from '../../../core/http/api-errors';
import { localDate } from '../../../shared/dates/local-date';
import { UiButton } from '../../../shared/ui/button/button';
import { UiModal } from '../../../shared/ui/modal/modal';
import { formatQuantity } from '../../../shared/units/unit-conversion';
import { ChargesEditor } from '../charges-editor/charges-editor';
import { CostAdjustmentsService } from '../cost-adjustments.service';
import { PurchaseChargeTypesService } from '../purchase-charge-types.service';
import {
  chargeRequests,
  costAdjustmentRequest,
  defaultChargeTypeId,
  formatAmount,
  formatUnitCost,
  newChargeGroup,
  validateCostAdjustment,
  type ChargeGroup,
} from '../purchase-charges';
import type { CostAdjustmentDetail, CostAdjustmentPreview, PurchaseChargeType } from '../purchase-charges.models';
import type { PurchaseDetail } from '../purchases.models';

const NO_BRANCH_ACCESS = "You can't add landed cost for this purchase's branch.";

/**
 * R3c late landed cost (Purchase.Edit at the purchase's branch): date, reason and charges, a preview of what each batch's cost does,
 * then a confirm that posts it (one idempotency key per request body). Late charges are in the base currency, with no tax and no payable.
 */
@Component({
  selector: 'app-landed-cost-dialog',
  standalone: true,
  imports: [ReactiveFormsModule, UiModal, UiButton, ChargesEditor],
  templateUrl: './landed-cost-dialog.html',
  styleUrl: './landed-cost-dialog.scss',
})
export class LandedCostDialog implements OnInit {
  private readonly fb = inject(FormBuilder);
  private readonly service = inject(CostAdjustmentsService);
  private readonly typesService = inject(PurchaseChargeTypesService);
  private readonly submission = new IdempotentSubmission();

  readonly purchase = input.required<PurchaseDetail>();
  readonly closed = output<void>();
  readonly created = output<CostAdjustmentDetail>();

  readonly money = formatAmount;
  readonly unitCost = formatUnitCost;

  readonly form = this.fb.nonNullable.group({
    adjustmentDate: [localDate(), Validators.required],
    reason: ['', [Validators.required, Validators.maxLength(300)]],
    charges: this.fb.array<ChargeGroup>([]),
  });
  /** Ticks on every edit (also of the charge rows), so the preview's freshness is tracked by the template. */
  private readonly formValue = toSignal(this.form.valueChanges, { initialValue: this.form.getRawValue() });
  readonly chargeTypes = signal<PurchaseChargeType[]>([]);
  readonly preview = signal<CostAdjustmentPreview | null>(null);
  /** The request body the shown preview was computed for; a changed form makes it stale. */
  private readonly previewedBody = signal<string | null>(null);
  readonly working = signal(false);
  readonly error = signal<string | null>(null);

  readonly baseSymbol = computed(() => this.purchase().baseCurrencySymbol ?? '₹');
  readonly places = computed(() => this.purchase().baseCurrencyDecimalPrecision ?? 2);
  readonly maxDate = localDate();

  get charges(): FormArray<ChargeGroup> {
    return this.form.controls.charges;
  }

  private body(): string {
    return JSON.stringify(costAdjustmentRequest(this.form.getRawValue()));
  }

  /** The preview matches what is in the form now. */
  previewCurrent(): boolean {
    this.formValue();
    return this.preview() !== null && this.previewedBody() === this.body();
  }

  qty(planLineId: string, value: number): string {
    const line = this.purchase().lines.find((l) => l.id === planLineId);
    return `${formatQuantity(value, line?.baseUnitDecimalPlaces ?? 3)} ${line?.baseUnitLabel ?? ''}`.trim();
  }

  ngOnInit(): void {
    this.typesService.list().subscribe({
      next: (types) => {
        this.chargeTypes.set(types);
        if (this.charges.length === 0) this.charges.push(newChargeGroup(this.fb.nonNullable, defaultChargeTypeId(types)));
      },
      error: () => {
        if (this.charges.length === 0) this.charges.push(newChargeGroup(this.fb.nonNullable));
      },
    });
  }

  /** Client checks first (messages mirror the server), field errors land on the controls. */
  private validate(): boolean {
    this.form.markAllAsTouched();
    const v = this.form.getRawValue();
    const errors = validateCostAdjustment(v, this.purchase().purchaseDate, this.maxDate);
    this.error.set(errors['charges'] ?? null);
    for (const f of ['reason', 'adjustmentDate'] as const) {
      const c = this.form.controls[f];
      if (errors[f]) c.setErrors({ ...(c.errors ?? {}), server: errors[f] });
    }
    return Object.keys(errors).length === 0 && this.form.valid;
  }

  runPreview(): void {
    if (this.working() || !this.validate()) return;
    const request = costAdjustmentRequest(this.form.getRawValue());
    this.working.set(true);
    this.error.set(null);
    this.service.preview(this.purchase().id, request).subscribe({
      next: (p) => {
        this.working.set(false);
        this.preview.set(p);
        this.previewedBody.set(JSON.stringify(request));
      },
      error: (err) => {
        this.working.set(false);
        this.error.set(this.failure(err));
      },
    });
  }

  /** 403/404 (no right at the purchase's branch, or not visible) get a fixed message; 400 field errors land on the controls. */
  private failure(err: unknown): string | null {
    const problem = toProblem(err);
    if (problem?.status === 403 || problem?.status === 404) return NO_BRANCH_ACCESS;
    return applyProblem(this.form, problem);
  }

  confirm(): void {
    if (this.working() || !this.previewCurrent()) return;
    const request = { ...costAdjustmentRequest(this.form.getRawValue()), idempotencyKey: '' };
    // One key per request body: a retry after a timeout returns the adjustment the first request created.
    request.idempotencyKey = this.submission.keyFor({ ...request, idempotencyKey: undefined });
    this.working.set(true);
    this.error.set(null);
    this.service.create(this.purchase().id, request).subscribe({
      next: (adj) => {
        this.working.set(false);
        this.submission.succeeded();
        this.created.emit(adj);
      },
      error: (err) => {
        this.working.set(false);
        this.submission.failed(err);
        this.error.set(this.failure(err) ?? problemMessage(toProblem(err)));
      },
    });
  }

  /** Charges that would be sent (for the summary line). */
  sentCount(): number {
    return chargeRequests(this.form.getRawValue().charges).length;
  }
}
