import { formatMrp } from '../../../../shared/units/mrp';
import { AiAssistTracker } from '../../../../shared/ai/ai-assist-tracker';
import { UiAiAssist } from '../../../../shared/ai/ai-assist/ai-assist';
import { BANK_REFUND_ACCOUNT_MESSAGE, NO_BANK_ACCOUNT_MESSAGE, isBankOnlyMethod, isCardOrTransfer } from '../../../../shared/payments/payment-references';
import { MAX_DECIMALS_MESSAGE, UPI_REFUND_ACCOUNT_MESSAGE, defaultRefundAccountId, maxTwoDecimalsValidator, refundAccounts, serverFieldError } from '../../../../shared/upi/upi-rules';
import { IdempotentSubmission } from '../../../../core/idempotency';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { toProblem } from '../../../../core/http/api-errors';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { UiButton } from '../../../../shared/ui/button/button';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { SalesService } from '../../sales.service';
import { GatewaySalesService } from '../../gateway-sales.service';
import type { GatewayPayment } from '../../../../shared/payments/gateway.models';
import { accountOptionLabel, CashBankService, defaultAccountId, shortfallMessage } from '../../../accounts/cash-bank/cash-bank.service';
import type { AccountOption } from '../../../accounts/cash-bank/cash-bank.models';
import { formatQuantity } from '../../../../shared/units/unit-conversion';
import { quantityStep } from '../../../../shared/forms/quantity-input';
import { defaultReturnUnit, proratedCredit, returnAllChoice, returnBaseQty, returnQtyError } from '../../../../shared/units/return-units';
import { estimateReturnTax } from '../../../purchases/purchase-tax';
import type { PaymentMethod, SaleReturnUnit, SalesInvoiceDetail, SalesInvoiceLine } from '../../sales.models';
import type { ApiProblem } from '../../../../core/auth/auth.models';
import type { HasUnsavedChanges } from '../../../../core/unsaved-changes.guard';
import { localDate } from '../../../../shared/dates/local-date';

const INR = (n: number) => '₹' + n.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const cents = (n: number) => Math.round(n * 100);
@Component({
  selector: 'app-sales-return-form',
  standalone: true,
  imports: [ReactiveFormsModule, RouterLink, UiButton, UiAiAssist],
  providers: [AiAssistTracker],
  templateUrl: './sales-return-form.html',
  styleUrl: '../../../purchases/purchase-detail/purchase-detail.scss',
})
export class SalesReturnForm implements OnInit, HasUnsavedChanges {
  private readonly aiTracker = inject(AiAssistTracker);
  private readonly fb = inject(FormBuilder);
  private readonly salesService = inject(SalesService);
  private readonly cashBank = inject(CashBankService);
  private readonly gatewaySales = inject(GatewaySalesService);
  private readonly toast = inject(ToastService);
  // One key per return form, so a double-click or retry can't restock twice. The server resolves the restock location.
  private readonly submission = new IdempotentSubmission();
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);

  readonly INR = INR;
  readonly paymentMethods: PaymentMethod[] = ['Cash', 'Upi', 'Card', 'Credit', 'BankTransfer'];

  readonly invoice = signal<SalesInvoiceDetail | null>(null);
  readonly accountOptions = signal<AccountOption[]>([]);
  /** Account picker label with the balance where the caller may see it (FI-D59). */
  readonly accountLabel = accountOptionLabel;
  readonly loading = signal(true);
  readonly saving = signal(false);
  readonly error = signal<string | null>(null);
  private saved = false;

  readonly formatQuantity = formatQuantity;
  readonly formatMrp = formatMrp;
  readonly quantityStep = quantityStep;

  /** Quantity being returned per invoice line, keyed by line id. */
  readonly qty = signal<Record<string, number | null>>({});
  /** Chosen return unit per invoice line (absent = the line's own unit). */
  readonly unitChoice = signal<Record<string, string>>({});

  /** The unit a line's return is entered in. */
  unitFor(l: SalesInvoiceLine): SaleReturnUnit | undefined {
    const id = this.unitChoice()[l.id];
    return l.returnUnits.find((u) => u.productUnitId === id) ?? defaultReturnUnit(l.returnUnits);
  }

  /** Client-side error for the quantity entered on a line, against the chosen unit's max (null when fine). */
  qtyError(l: SalesInvoiceLine): string | null {
    return returnQtyError(this.qty()[l.id], this.unitFor(l), l.baseUnitDecimalPlaces, l.baseUnitLabel);
  }

  readonly form = this.fb.nonNullable.group({
    returnDate: [localDate(), Validators.required],
    reason: [''],
  });

  readonly refundNow = signal(false);
  /** Gateway payments of the invoice that can still be refunded (PG-D26): the refund then defaults to the original gateway method. */
  readonly gatewayPayments = signal<GatewayPayment[]>([]);
  readonly refundablePayments = computed(() => this.gatewayPayments().filter((p) => p.refundable > 0));
  /** '' = refund by the method / account below; otherwise the id of the gateway payment the refund goes back through. */
  readonly refundVia = signal('');
  readonly viaPayment = computed(() => this.refundablePayments().find((p) => p.id === this.refundVia()) ?? null);
  /** Most a refund may be: what is refundable after the return, and for a gateway refund also what is left on that payment. */
  readonly refundCap = computed(() => {
    const p = this.viaPayment();
    return p ? Math.min(this.refundableAfter(), p.refundable) : this.refundableAfter();
  });
  setRefundVia(id: string): void {
    this.refundVia.set(id);
    const cap = this.refundCap();
    const current = this.refundForm.controls.amount.value;
    if (current == null || cents(current) > cents(cap)) this.refundForm.patchValue({ amount: cap });
  }
  /** FI-D59: early warning when the refund account cannot cover the refund. */
  refundShortfall(): string | null {
    const v = this.refundForm.getRawValue();
    return shortfallMessage(this.accountOptions(), v.accountId, v.amount);
  }

  readonly refundForm = this.fb.nonNullable.group({
    amount: [null as number | null, [Validators.min(0.01), maxTwoDecimalsValidator]],
    paymentMethod: ['Cash' as PaymentMethod, Validators.required],
    accountId: [''],
    // UPI-D10: optional free-text reference of the refund (not unique).
    reference: ['', Validators.maxLength(50)],
  });
  readonly maxDecimalsMessage = MAX_DECIMALS_MESSAGE;
  private readonly refundMethod = toSignal(this.refundForm.controls.paymentMethod.valueChanges, { initialValue: this.refundForm.controls.paymentMethod.value });
  readonly isUpiRefund = computed(() => this.refundMethod() === 'Upi');
  /** UPI-D27: a UPI refund goes through a Bank account (no cash accounts, no "Not tracked"). */
  readonly refundAccountOptions = computed(() => refundAccounts(this.refundMethod(), this.accountOptions()));
  readonly upiRefundAccountMessage = UPI_REFUND_ACCOUNT_MESSAGE;
  /** UPI, card and bank transfer refunds are paid from a Bank account (UPI-D27, CB rule 10). */
  readonly bankOnlyRefund = computed(() => isBankOnlyMethod(this.refundMethod()));
  readonly refundAccountMessage = computed(() => (this.isUpiRefund() ? UPI_REFUND_ACCOUNT_MESSAGE : BANK_REFUND_ACCOUNT_MESSAGE));
  readonly refundNoBank = computed(() => isCardOrTransfer(this.refundMethod()) && this.refundAccountOptions().length === 0);
  readonly noBankAccountMessage = NO_BANK_ACCOUNT_MESSAGE;

  private defaultRefundAccount(method: PaymentMethod): string {
    return defaultRefundAccountId(method, this.accountOptions(), (m) => defaultAccountId(this.accountOptions(), m as PaymentMethod));
  }

  /** The account is mandatory only for a UPI refund. */
  private syncRefundRules(method: PaymentMethod): void {
    const account = this.refundForm.controls.accountId;
    account.setValidators(isBankOnlyMethod(method) ? [Validators.required] : []);
    account.updateValueAndValidity({ emitEvent: false });
  }

  readonly lines = computed(() => this.invoice()?.lines.filter((l) => l.returnableBaseQty > 0 && l.returnUnits.length > 0) ?? []);

  /** An estimate of the credit — the server works the exact figure, taking the remainder on a final return. */
  readonly credit = computed(() => {
    let total = 0;
    for (const l of this.lines()) {
      const q = this.qty()[l.id] ?? 0;
      const unit = this.unitFor(l);
      // Prorated by base quantity, the same way the server splits the credit.
      if (q > 0 && unit) total += proratedCredit(l.lineTotal, returnBaseQty(q, unit), l.baseQty);
    }
    return Math.round(total * 100) / 100;
  });

  /** Estimated taxable value and tax of the quantity entered on a line (the original rows prorated by base quantity); null when none is entered. */
  estimateFor(l: SalesInvoiceLine): { taxable: number; tax: number } | null {
    const q = this.qty()[l.id] ?? 0;
    const unit = this.unitFor(l);
    if (!(q > 0) || !unit) return null;
    const e = estimateReturnTax(l, returnBaseQty(q, unit));
    return { taxable: e.taxable, tax: e.tax };
  }

  /** Estimated tax inside the credit (labelled an estimate: the server reverses the rows exactly, the last return takes the remainder). */
  readonly taxEstimate = computed(() => Math.round(this.lines().reduce((s, l) => s + (this.estimateFor(l)?.tax ?? 0), 0) * 100) / 100);

  readonly chosen = computed(() => this.lines().filter((l) => (this.qty()[l.id] ?? 0) > 0));
  readonly linesValid = computed(() => this.chosen().length > 0 && this.lines().every((l) => !this.qtyError(l)));

  /** What could be paid back once this return is credited: what is held, less what is still owed for. */
  readonly refundableAfter = computed(() => {
    const i = this.invoice();
    if (!i) return 0;
    return Math.max(0, (cents(i.paidAmount) - cents(i.netTotal - this.credit())) / 100);
  });

  hasUnsavedChanges(): boolean {
    return !this.saved && (this.chosen().length > 0 || this.form.dirty);
  }

  ngOnInit(): void {
    this.cashBank.options().subscribe({ next: (o) => this.accountOptions.set(o) });
    this.refundForm.controls.paymentMethod.valueChanges.subscribe((m) => {
      this.refundForm.patchValue({ accountId: this.defaultRefundAccount(m) });
      this.syncRefundRules(m);
    });

    this.salesService.get(this.route.snapshot.paramMap.get('id')!).subscribe({
      next: (i) => {
        this.invoice.set(i);
        this.refundForm.patchValue({ paymentMethod: i.paymentMethod, accountId: this.defaultRefundAccount(i.paymentMethod) });
        this.syncRefundRules(i.paymentMethod);
        this.loading.set(false);
        // Gateway payments of the sale (Sales.View); none or an error simply means the usual refund form.
        this.gatewaySales.gatewayPayments(i.id).subscribe({ next: (p) => this.gatewayPayments.set(p), error: () => this.gatewayPayments.set([]) });
      },
      error: () => this.loading.set(false),
    });
  }

  setQty(id: string, value: string): void {
    this.qty.update((q) => ({ ...q, [id]: value === '' ? null : Number(value) }));
  }

  setUnit(id: string, productUnitId: string): void {
    this.unitChoice.update((c) => ({ ...c, [id]: productUnitId }));
  }

  returnAll(): void {
    const qty: Record<string, number | null> = {};
    const units: Record<string, string> = {};
    for (const l of this.lines()) {
      const choice = returnAllChoice(l);
      if (!choice) continue;
      qty[l.id] = choice.qty;
      units[l.id] = choice.productUnitId;
    }
    this.qty.set(qty);
    this.unitChoice.set(units);
  }

  toggleRefund(checked: boolean): void {
    this.refundNow.set(checked);
    if (checked) {
      this.refundForm.patchValue({
        amount: this.refundableAfter(),
        accountId: this.defaultRefundAccount(this.refundForm.controls.paymentMethod.value),
      });
      this.syncRefundRules(this.refundForm.controls.paymentMethod.value);
      // PG-D26: default to the original gateway method when the sale was paid through the gateway.
      this.setRefundVia(this.refundablePayments()[0]?.id ?? '');
    }
  }

  submit(): void {
    this.error.set(null);
    if (this.saving()) return;
    const i = this.invoice();
    if (!i || !this.linesValid() || this.form.invalid) {
      this.form.markAllAsTouched();
      this.error.set(this.chosen().length === 0 ? 'Enter a quantity for at least one item.' : 'Check the quantities entered.');
      return;
    }
    const r = this.refundForm.getRawValue();
    if (this.refundNow() && (r.amount == null || r.amount <= 0 || cents(r.amount) > cents(this.refundCap()))) {
      this.error.set(`The refund must be more than zero and no more than ${INR(this.refundCap())}.`);
      return;
    }

    const viaGateway = this.refundNow() && this.viaPayment() !== null;
    this.refundForm.controls.accountId.updateValueAndValidity();
    if (this.refundNow() && !viaGateway && this.refundForm.invalid) {
      this.refundForm.markAllAsTouched();
      this.error.set(
        this.refundForm.controls.amount.errors?.['maxDecimals'] ? MAX_DECIMALS_MESSAGE
          : this.refundForm.controls.accountId.errors ? this.refundAccountMessage() : 'Check the refund details.',
      );
      return;
    }

    const v = this.form.getRawValue();
    this.saving.set(true);
    const aiList = this.aiTracker.fieldsFor({ reason: v.reason });
    const body = {
        salesInvoiceId: i.id,
        returnDate: v.returnDate,
        reason: v.reason || null,
        lines: this.chosen().map((l) => ({ salesInvoiceLineId: l.id, productUnitId: this.unitFor(l)?.productUnitId ?? null, qty: this.qty()[l.id]! })),
        refund: !this.refundNow() ? null
          : viaGateway ? { amount: r.amount!, paymentMethod: this.viaPayment()!.method, gatewayPaymentId: this.viaPayment()!.id }
          : { amount: r.amount!, paymentMethod: r.paymentMethod, accountId: r.accountId || null, reference: r.reference.trim() || null },
        ...(aiList.length ? { aiAssistedFields: aiList } : {}),
      };
    this.salesService
      .createReturn(body, this.submission.keyFor(body))
      .subscribe({
        next: (created) => {
          this.saving.set(false);
          this.saved = true;
          this.aiTracker.reset();
          this.toast.show(`${created.returnNo} recorded — stock restored.`);
          // The return is committed even when the gateway refused the refund: the detail shows the failure and where to retry it.
          const state = created.gatewayRefundError || created.gatewayRefund ? { gatewayRefund: created.gatewayRefund ?? null, gatewayRefundError: created.gatewayRefundError ?? null } : undefined;
          if (created.gatewayRefundError) this.toast.error(`The return is recorded, but the refund was not requested: ${created.gatewayRefundError}`);
          else if (created.gatewayRefund?.status === 'Failed') this.toast.error(created.gatewayRefund.failureMessage ?? 'The gateway did not accept the refund. Retry it from the sale.');
          this.router.navigate(['/sales/returns', created.id], state ? { state } : undefined);
        },
        error: (err: HttpErrorResponse) => {
          this.saving.set(false);
          const problem = err.error as ApiProblem | undefined;
          const accountError = this.refundNow() && this.viaPayment() === null ? serverFieldError(toProblem(err)?.errors, 'accountId') : undefined;
          if (accountError) {
            this.refundForm.controls.accountId.setErrors({ server: accountError });
            this.refundForm.controls.accountId.markAsTouched();
            this.error.set(accountError);
            return;
          }
          this.error.set(Object.values(problem?.errors ?? {})[0]?.[0] ?? problem?.title ?? 'Could not record this return.');
        },
      });
  }
}
