import { Component, inject, input, output, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { applyProblem, toProblem } from '../../../core/http/api-errors';
import { UiButton } from '../../../shared/ui/button/button';
import { UiModal } from '../../../shared/ui/modal/modal';
import { CostAdjustmentsService } from '../cost-adjustments.service';
import type { CostAdjustmentDetail } from '../purchase-charges.models';

/** R3c: reverses a landed-cost adjustment (Purchase.Cancel). A reason is required; a second reversal is refused by the server. */
@Component({
  selector: 'app-reverse-adjustment-dialog',
  standalone: true,
  imports: [ReactiveFormsModule, UiModal, UiButton],
  template: `
    <ui-modal [title]="'Reverse ' + adjustmentNo()" (closed)="closed.emit()">
      <p class="note">This takes the added cost off the stock still on hand. Anything already sold stays as a cost variance.</p>
      @if (error()) {
        <div class="err" role="alert" data-testid="reverse-error">{{ error() }}</div>
      }
      <form [formGroup]="form" (ngSubmit)="submit()">
        <label class="lbl" for="rv-reason">Reason</label>
        <input id="rv-reason" type="text" maxlength="300" class="inp" formControlName="reason" data-testid="reverse-reason" />
        @if (form.controls.reason.touched && form.controls.reason.errors; as e) {
          <div class="err" data-testid="reverse-reason-error">{{ e['server'] ?? 'A reason is required.' }}</div>
        }
      </form>
      <div modal-footer>
        <ui-button variant="secondary" (onClick)="closed.emit()">Keep adjustment</ui-button>
        <ui-button variant="destructive" [disabled]="saving()" (onClick)="submit()" data-testid="reverse-confirm">{{ saving() ? 'Reversing…' : 'Reverse' }}</ui-button>
      </div>
    </ui-modal>
  `,
  styles: [`.note{font-size:13px;color:var(--color-text-muted)} .lbl{display:block;font-size:12px;font-weight:650;margin-bottom:6px} .inp{width:100%;padding:9px 11px;border:1px solid var(--color-border-strong);border-radius:var(--radius-control)} .err{font-size:12.5px;color:var(--color-danger);margin:6px 0}`],
})
export class ReverseAdjustmentDialog {
  private readonly fb = inject(FormBuilder);
  private readonly service = inject(CostAdjustmentsService);

  readonly adjustmentId = input.required<string>();
  readonly adjustmentNo = input('adjustment');
  readonly closed = output<void>();
  readonly reversed = output<CostAdjustmentDetail>();

  readonly form = this.fb.nonNullable.group({ reason: ['', [Validators.required, Validators.maxLength(300)]] });
  readonly saving = signal(false);
  readonly error = signal<string | null>(null);

  submit(): void {
    if (this.saving()) return;
    if (this.form.invalid || !this.form.controls.reason.value.trim()) {
      this.form.markAllAsTouched();
      this.form.controls.reason.setErrors({ ...(this.form.controls.reason.errors ?? {}), required: true });
      return;
    }
    this.saving.set(true);
    this.error.set(null);
    this.service.reverse(this.adjustmentId(), { reason: this.form.controls.reason.value.trim() }).subscribe({
      next: (d) => {
        this.saving.set(false);
        this.reversed.emit(d);
      },
      error: (err) => {
        this.saving.set(false);
        const problem = toProblem(err);
        this.error.set(problem?.status === 403 || problem?.status === 404 ? "You can't reverse landed cost for this purchase's branch." : applyProblem(this.form, problem));
      },
    });
  }
}
