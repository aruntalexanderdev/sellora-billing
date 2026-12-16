import { Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { applyProblem, toProblem } from '../../../core/http/api-errors';
import { IdempotentSubmission } from '../../../core/idempotency';
import type { GatewayPayment, GatewayRefund, GatewayRefundPurpose } from '../../../shared/payments/gateway.models';
import { problemText } from '../../../shared/scope/problem-text';
import { MAX_DECIMALS_MESSAGE, maxTwoDecimalsValidator } from '../../../shared/upi/upi-rules';
import { UiButton } from '../../../shared/ui/button/button';
import { UiModal } from '../../../shared/ui/modal/modal';
import { GatewaySalesService } from '../gateway-sales.service';

const INR = (n: number) => '₹' + n.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const round2 = (n: number) => Math.round(n * 100) / 100;

export const PURPOSE_LABELS: Record<GatewayRefundPurpose, string> = {
  SaleRefund: 'Refund of the sale', ReturnRefund: 'Refund of a return', PaymentReversal: 'Payment reversal', Excess: 'Excess payment',
};

/**
 * Refund of a gateway payment through the gateway (PG-D6, D17): purpose, amount up to what is still refundable, reason.
 * The books change only when the gateway accepts it; a rejection shows the reason and leaves a Failed refund to retry.
 */
@Component({
  selector: 'app-gateway-refund-dialog',
  standalone: true,
  imports: [ReactiveFormsModule, UiButton, UiModal],
  templateUrl: './gateway-refund-dialog.html',
})
export class GatewayRefundDialog implements OnInit {
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(GatewaySalesService);

  readonly invoiceId = input.required<string>();
  readonly payment = input.required<GatewayPayment>();
  /** Preselected purpose (Excess from the excess card). */
  readonly purpose = input<GatewayRefundPurpose>('SaleRefund');
  /** Amount to start with; defaults to what is refundable. */
  readonly amountHint = input<number | null>(null);

  /** The refund as the server answered it (may be Failed: the caller then shows the failure). */
  readonly done = output<GatewayRefund>();
  readonly closed = output<void>();

  readonly INR = INR;
  readonly maxDecimalsMessage = MAX_DECIMALS_MESSAGE;
  readonly purposeLabels = PURPOSE_LABELS;
  readonly saving = signal(false);
  readonly error = signal<string | null>(null);
  private readonly submission = new IdempotentSubmission();

  readonly purposes = computed<GatewayRefundPurpose[]>(() => (this.payment().excess > 0 ? ['SaleRefund', 'Excess'] : ['SaleRefund']));
  readonly refundable = computed(() => this.payment().refundable);

  readonly form = this.fb.nonNullable.group({
    purpose: ['SaleRefund' as GatewayRefundPurpose, Validators.required],
    amount: [null as number | null, [Validators.required, (c: { value: unknown }) => (Number(c.value) > 0 ? null : { positive: true }), maxTwoDecimalsValidator,
      (c: { value: unknown }) => (c.value != null && round2(Number(c.value)) > round2(this.refundable()) ? { exceedsRefundable: true } : null)]],
    reason: ['', [Validators.required, Validators.maxLength(500)]],
  });

  ngOnInit(): void {
    this.form.patchValue({ purpose: this.purpose(), amount: this.amountHint() ?? this.refundable() });
  }

  submit(): void {
    if (this.saving()) return;
    this.error.set(null);
    this.form.controls.amount.updateValueAndValidity();
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const v = this.form.getRawValue();
    const body = {
      gatewayPaymentId: this.payment().id, amount: round2(v.amount!), purpose: v.purpose, reason: v.reason.trim(), expectedRefundable: this.refundable(),
    };
    this.saving.set(true);
    this.api.createRefund(this.invoiceId(), body, this.submission.keyFor(body)).subscribe({
      next: (refund) => {
        this.submission.succeeded();
        this.saving.set(false);
        this.done.emit(refund);
      },
      error: (err) => {
        this.submission.failed(err);
        this.saving.set(false);
        const problem = toProblem(err);
        if (Object.keys(problem?.errors ?? {}).length > 0) this.error.set(applyProblem(this.form, problem, { GatewayPaymentId: 'amount' }));
        else this.error.set(problemText(err, 'Could not request this refund.'));
      },
    });
  }
}
