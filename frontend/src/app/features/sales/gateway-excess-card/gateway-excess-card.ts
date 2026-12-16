import { DatePipe } from '@angular/common';
import { Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { AuthService } from '../../../core/auth/auth.service';
import { IdempotentSubmission } from '../../../core/idempotency';
import { applyProblem, toProblem } from '../../../core/http/api-errors';
import { FormGroup } from '@angular/forms';
import type { GatewayPayment, GatewayRefund, GatewayRefundPurpose, GatewayRefundStatus } from '../../../shared/payments/gateway.models';
import { problemText } from '../../../shared/scope/problem-text';
import { UiBadge, type BadgeTone } from '../../../shared/ui/badge/badge';
import { UiButton } from '../../../shared/ui/button/button';
import { UiModal } from '../../../shared/ui/modal/modal';
import { ToastService } from '../../../shared/ui/toast/toast.service';
import { CashBankService } from '../../accounts/cash-bank/cash-bank.service';
import type { AccountOption } from '../../accounts/cash-bank/cash-bank.models';
import { GatewayRefundDialog, PURPOSE_LABELS } from '../gateway-refund-dialog/gateway-refund-dialog';
import { GatewaySalesService } from '../gateway-sales.service';
import { SalesService } from '../sales.service';
import type { PaymentMethod, SalesInvoiceListItem } from '../sales.models';

const INR = (n: number) => '₹' + n.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const round2 = (n: number) => Math.round(n * 100) / 100;

const REFUND_TONES: Record<GatewayRefundStatus, BadgeTone> = {
  Requested: 'info', Pending: 'info', Processed: 'good', Failed: 'bad', NeedsReview: 'warn', RecordedManually: 'mute',
};

/** True for a refund the user can retry or record manually (PG-D33, D38). */
export const refundNeedsAction = (r: Pick<GatewayRefund, 'status'>): boolean => r.status === 'Failed' || r.status === 'NeedsReview';

/**
 * Gateway side of a sale: the gateway payments (provider payment id, UTR, applied / excess / refunded), the "Excess payment to
 * review" card (refund through the gateway, apply to this invoice's due, or to another due invoice of the same customer; PG-D14,
 * no customer advance) and the gateway refunds with Retry / Record manually. Existing items stay visible when the feature is off (PG-D16).
 */
@Component({
  selector: 'app-gateway-excess-card',
  standalone: true,
  imports: [ReactiveFormsModule, DatePipe, UiButton, UiBadge, UiModal, GatewayRefundDialog],
  templateUrl: './gateway-excess-card.html',
  styleUrls: ['../../purchases/purchase-detail/purchase-detail.scss'],
})
export class GatewayExcessCard implements OnInit {
  private readonly api = inject(GatewaySalesService);
  private readonly sales = inject(SalesService);
  private readonly cashBank = inject(CashBankService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(ToastService);

  readonly invoiceId = input.required<string>();
  readonly customerId = input.required<string>();
  readonly invoiceNo = input('');
  readonly dueAmount = input(0);
  /** The books of the sale moved (excess applied, refund recorded manually): the parent reloads it. */
  readonly changed = output<void>();

  readonly INR = INR;
  readonly purposeLabels = PURPOSE_LABELS;
  readonly payments = signal<GatewayPayment[]>([]);
  readonly refunds = signal<GatewayRefund[]>([]);
  readonly loading = signal(true);
  readonly error = signal<string | null>(null);
  readonly busy = signal<string | null>(null);

  readonly canRefund = computed(() => this.auth.hasPermission('Sales.Refund'));
  readonly canReceive = computed(() => this.auth.hasPermission('Sales.Receive'));
  readonly visible = computed(() => this.payments().length > 0 || this.refunds().length > 0);
  readonly excessPayments = computed(() => this.payments().filter((p) => p.reviewStatus === 'Open' && p.excess > 0));
  readonly paymentById = (id: string) => this.payments().find((p) => p.id === id) ?? null;

  /** Refund dialog target. */
  readonly refundTarget = signal<{ payment: GatewayPayment; purpose: GatewayRefundPurpose; amount: number | null } | null>(null);

  // ---- apply the excess to a due invoice ----
  readonly applyTarget = signal<{ payment: GatewayPayment; other: boolean } | null>(null);
  readonly otherInvoices = signal<SalesInvoiceListItem[]>([]);
  readonly otherLoading = signal(false);
  readonly applyInvoiceId = new FormControl('', { nonNullable: true, validators: [Validators.required] });
  readonly applyAmount = new FormControl<number | null>(null, [Validators.required, Validators.min(0.01)]);
  readonly applyError = signal<string | null>(null);
  private readonly applySubmission = new IdempotentSubmission();
  private readonly applyGroup = new FormGroup({ amount: this.applyAmount, salesInvoiceId: this.applyInvoiceId });

  // ---- record a failed refund manually ----
  readonly manualTarget = signal<GatewayRefund | null>(null);
  readonly accounts = signal<AccountOption[]>([]);
  readonly manualAccount = new FormControl('', { nonNullable: true, validators: [Validators.required] });
  readonly manualMethod = new FormControl<PaymentMethod>('BankTransfer', { nonNullable: true });
  readonly manualNote = new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.maxLength(500)] });
  readonly manualError = signal<string | null>(null);
  readonly methods: PaymentMethod[] = ['Cash', 'Upi', 'Card', 'BankTransfer'];
  private readonly manualGroup = new FormGroup({ accountId: this.manualAccount, note: this.manualNote });

  ngOnInit(): void {
    this.reload();
  }

  reload(): void {
    this.api.gatewayPayments(this.invoiceId()).subscribe({
      next: (p) => {
        this.payments.set(p);
        this.loading.set(false);
      },
      error: () => this.loading.set(false),
    });
    this.api.gatewayRefunds(this.invoiceId()).subscribe({ next: (r) => this.refunds.set(r), error: () => undefined });
  }

  refundTone(status: GatewayRefundStatus): BadgeTone {
    return REFUND_TONES[status];
  }

  /** Opens the refund dialog for a gateway payment (also used by the sale's payment history in place of Reverse). */
  openRefund(paymentId: string, purpose: GatewayRefundPurpose = 'SaleRefund', amount: number | null = null): void {
    const payment = this.paymentById(paymentId);
    if (!payment || !this.canRefund()) return;
    this.refundTarget.set({ payment, purpose, amount });
  }

  onRefundDone(refund: GatewayRefund): void {
    this.refundTarget.set(null);
    this.refunds.update((l) => [refund, ...l.filter((x) => x.id !== refund.id)]);
    if (refund.status === 'Failed') this.toast.error(refund.failureMessage ?? 'The gateway did not accept the refund. You can retry it or record it manually.');
    else this.toast.show('Refund requested. It is recorded when the gateway confirms.');
    this.reload();
    this.changed.emit();
  }

  retry(r: GatewayRefund): void {
    if (this.busy()) return;
    this.busy.set(r.id);
    this.api.retryRefund(this.invoiceId(), r.id).subscribe({
      next: (updated) => {
        this.busy.set(null);
        this.refunds.update((l) => l.map((x) => (x.id === updated.id ? updated : x)));
        if (updated.status === 'Failed') this.toast.error(updated.failureMessage ?? 'The gateway did not accept the refund.');
        else this.toast.show('Refund requested again.');
        this.reload();
        this.changed.emit();
      },
      error: (err) => {
        this.busy.set(null);
        this.toast.error(problemText(err, 'Could not retry this refund.'));
      },
    });
  }

  // ---- manual record ----
  startManual(r: GatewayRefund): void {
    this.manualError.set(null);
    this.manualNote.reset('');
    this.manualMethod.setValue('BankTransfer');
    this.cashBank.options().subscribe({
      next: (o) => {
        this.accounts.set(o);
        this.manualAccount.setValue(o.find((a) => a.kind === 'Bank')?.id ?? o[0]?.id ?? '');
      },
    });
    this.manualTarget.set(r);
  }

  submitManual(): void {
    const r = this.manualTarget();
    if (!r || this.busy()) return;
    this.manualError.set(null);
    this.manualNote.setValue(this.manualNote.value.trim());
    if (this.manualGroup.invalid) {
      this.manualGroup.markAllAsTouched();
      return;
    }
    this.busy.set(r.id);
    this.api.recordRefundManually(this.invoiceId(), r.id, { accountId: this.manualAccount.value, paymentMethod: this.manualMethod.value, note: this.manualNote.value }).subscribe({
      next: () => {
        this.busy.set(null);
        this.manualTarget.set(null);
        this.toast.show('Refund recorded as refunded outside Sellora.');
        this.reload();
        this.changed.emit();
      },
      error: (err) => {
        this.busy.set(null);
        const problem = toProblem(err);
        if (Object.keys(problem?.errors ?? {}).length > 0) this.manualError.set(applyProblem(this.manualGroup, problem, { Note: 'note', AccountId: 'accountId' }));
        else this.manualError.set(problemText(err, 'Could not record this refund.'));
      },
    });
  }

  // ---- apply excess ----
  /** "Apply to this invoice's due": up to the due. */
  startApplyHere(p: GatewayPayment): void {
    this.applyError.set(null);
    this.applyInvoiceId.setValue(this.invoiceId());
    this.applyAmount.setValue(round2(Math.min(p.excess, this.dueAmount())));
    this.applyTarget.set({ payment: p, other: false });
  }

  /** "Apply to another due invoice of the same customer": lists the customer's other invoices that still have a due. */
  startApplyOther(p: GatewayPayment): void {
    this.applyError.set(null);
    this.applyInvoiceId.setValue('');
    this.applyAmount.setValue(null);
    this.otherInvoices.set([]);
    this.otherLoading.set(true);
    this.applyTarget.set({ payment: p, other: true });
    this.sales.list({ customerId: this.customerId(), status: 'Completed', pageSize: 100 }).subscribe({
      next: (res) => {
        this.otherInvoices.set(res.items.filter((i) => i.id !== this.invoiceId() && i.dueAmount > 0));
        this.otherLoading.set(false);
      },
      error: () => this.otherLoading.set(false),
    });
  }

  onOtherChosen(): void {
    const t = this.applyTarget();
    const inv = this.otherInvoices().find((i) => i.id === this.applyInvoiceId.value);
    if (t && inv) this.applyAmount.setValue(round2(Math.min(t.payment.excess, inv.dueAmount)));
  }

  submitApply(): void {
    const t = this.applyTarget();
    if (!t || this.busy()) return;
    this.applyError.set(null);
    this.applyGroup.markAllAsTouched();
    if (this.applyGroup.invalid) return;
    const body = { salesInvoiceId: this.applyInvoiceId.value, amount: round2(Number(this.applyAmount.value)), reason: 'Excess gateway payment applied to a due invoice' };
    this.busy.set(t.payment.id);
    this.api.applyExcess(t.payment.id, body, this.applySubmission.keyFor(body)).subscribe({
      next: (detail) => {
        this.applySubmission.succeeded();
        this.busy.set(null);
        this.applyTarget.set(null);
        this.toast.show(detail.id === this.invoiceId() ? 'Excess applied to this invoice.' : `Excess applied to ${detail.invoiceNo}.`);
        this.reload();
        this.changed.emit();
      },
      error: (err) => {
        this.applySubmission.failed(err);
        this.busy.set(null);
        const problem = toProblem(err);
        if (Object.keys(problem?.errors ?? {}).length > 0) this.applyError.set(applyProblem(this.applyGroup, problem) ?? Object.values(problem!.errors!)[0][0]);
        else this.applyError.set(problemText(err, 'Could not apply this payment.'));
      },
    });
  }
}
