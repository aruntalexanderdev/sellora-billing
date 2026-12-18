import { formatMrp } from '../../../shared/units/mrp';
import { AiAssistTracker } from '../../../shared/ai/ai-assist-tracker';
import { UiAiAssist } from '../../../shared/ai/ai-assist/ai-assist';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { AbstractControl, FormBuilder, ReactiveFormsModule, ValidationErrors, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { PrintDialog } from '../../print/print-dialog';
import { UiButton } from '../../../shared/ui/button/button';
import { UiBadge } from '../../../shared/ui/badge/badge';
import { ToastService } from '../../../shared/ui/toast/toast.service';
import { ConfirmDialogService } from '../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { AuthService } from '../../../core/auth/auth.service';
import { PurchasesService } from '../purchases.service';
import { CostAdjustmentsService } from '../cost-adjustments.service';
import { LandedCostDialog } from '../landed-cost/landed-cost-dialog';
import { ReverseAdjustmentDialog } from '../landed-cost/reverse-adjustment-dialog';
import { allocationFor, basisLabel, billCharges, formatAmount, formatUnitCost, lateCharges } from '../purchase-charges';
import type { CostAdjustmentListItem } from '../purchase-charges.models';
import type { PurchaseDetail as PurchaseDetailModel, PurchaseLine, PurchasePayment, PaymentMethod } from '../purchases.models';
import { DocumentScope, type DocumentScopeItem } from '../../../shared/scope/document-scope';
import { placeLabel } from '../../../shared/scope/list-scope';
import { LocationSelect } from '../../../shared/locations/location-select';
import { loadErrorText, problemText } from '../../../shared/scope/problem-text';
import { formatQuantity } from '../../../shared/units/unit-conversion';
import { LEGACY_TAX_CODE, placeOfSupplyLabel, taxByComponent, taxColumns, taxInColumn } from '../../../shared/tax/tax-breakdown';
import { LineTaxBreakdown } from '../../../shared/tax/line-tax-breakdown/line-tax-breakdown';
import type { TaxRowView } from '../../../shared/tax/tax-preview.models';
import { accountOptionLabel, CashBankService, defaultAccountId, shortfallMessage } from '../../accounts/cash-bank/cash-bank.service';
import { PAYMENT_REFERENCE_MAX, isCardOrTransfer } from '../../../shared/payments/payment-references';
import { serverFieldError } from '../../../shared/upi/upi-rules';
import { toProblem } from '../../../core/http/api-errors';
import type { AccountOption } from '../../accounts/cash-bank/cash-bank.models';


const roundTo = (n: number, places: number) => {
  const f = 10 ** places;
  return (Math.sign(n) * Math.round(Math.abs(n) * f + Number.EPSILON)) / f;
};

const FORMAT = (n: number) => n.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

@Component({
  selector: 'app-purchase-detail',
  standalone: true,
  imports: [ReactiveFormsModule, RouterLink, UiButton, UiBadge, DocumentScope, LocationSelect, LineTaxBreakdown, PrintDialog, UiAiAssist, LandedCostDialog, ReverseAdjustmentDialog],
  providers: [AiAssistTracker],
  templateUrl: './purchase-detail.html',
  styleUrl: './purchase-detail.scss',
})
export class PurchaseDetail implements OnInit {
  private readonly aiTracker = inject(AiAssistTracker);
  readonly formatQuantity = formatQuantity;
  readonly formatMrp = formatMrp;
  private readonly fb = inject(FormBuilder);
  private readonly purchasesService = inject(PurchasesService);
  private readonly toast = inject(ToastService);
  private readonly confirm = inject(ConfirmDialogService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  private readonly cashBank = inject(CashBankService);
  private readonly costAdjustments = inject(CostAdjustmentsService);
  readonly accountOptions = signal<AccountOption[]>([]);
  /** Account picker label with the balance where the caller may see it (FI-D59). */
  readonly accountLabel = accountOptionLabel;

  // Every stored amount on a purchase is in the business base currency; only OriginalGrandTotal is in
  // the purchase's own transaction currency.
  readonly base = (n: number) => (this.purchase()?.baseCurrencySymbol ?? '₹') + FORMAT(n);
  readonly original = (n: number) => (this.purchase()?.currencySymbol ?? '') + FORMAT(n);
  readonly paymentMethods: PaymentMethod[] = ['Cash', 'Upi', 'Card', 'Credit', 'BankTransfer'];

  readonly purchase = signal<PurchaseDetailModel | null>(null);
  readonly loading = signal(true);
  readonly loadError = signal<string | null>(null);
  /** Location the returnable quantities are measured at; null = the purchase's own location (server default). */
  readonly returnLocationId = signal<string | null>(null);
  readonly scopeItems = computed<DocumentScopeItem[]>(() => {
    const p = this.purchase();
    if (!p) return [];
    return [
      { label: 'Branch', value: placeLabel(p.branchCode, p.branchName), testId: 'scope-branch' },
      { label: 'Stock location', value: placeLabel(p.stockLocationCode, p.stockLocationName), testId: 'scope-location' },
    ];
  });
  readonly printOpen = signal(false);
  readonly editing = signal(false);
  readonly saving = signal(false);

  // ---- TP-3 tax columns / summary ----
  /** Warnings of the save that created this purchase (passed once via the router state; GET returns none). */
  readonly createWarnings = signal<string[]>(((history.state as { warnings?: string[] } | null)?.warnings) ?? []);

  /** Tax rows of a line; history without rows shows the line's tax as one legacy "Tax" row. */
  readonly rowsOf = (line: PurchaseLine): TaxRowView[] =>
    line.taxes && line.taxes.length > 0
      ? line.taxes
      : [{ code: LEGACY_TAX_CODE, kind: 'Other', method: 'Percent', ratePercent: line.taxRatePercent, amountPerBaseUnit: null, baseAmount: line.taxableValue, taxAmount: line.taxAmount, isLegacy: true }];

  private readonly lineRows = computed(() => (this.purchase()?.lines ?? []).map((l) => ({ rows: this.rowsOf(l) })));
  /** Distinct tax codes across the lines (CGST/SGST/IGST/Cess/VAT...; legacy rows as one "Tax" column last). */
  readonly taxCols = computed(() => taxColumns(this.lineRows()));
  /** Tax per component over the whole purchase. */
  readonly taxByCode = computed(() => taxByComponent(this.lineRows()));
  readonly cell = (line: PurchaseLine, code: string) => taxInColumn(this.rowsOf(line), code);
  readonly placeLabel = computed(() => placeOfSupplyLabel(this.purchase()?.placeOfSupply, null));
  readonly expandedLines = signal<ReadonlySet<string>>(new Set());
  toggleLine(id: string): void {
    this.expandedLines.update((set) => {
      const next = new Set(set);
      if (!next.delete(id)) next.add(id);
      return next;
    });
  }
  readonly hasHsn = computed(() => (this.purchase()?.lines ?? []).some((l) => !!l.hsnCode));
  readonly taxable = computed(() => {
    const p = this.purchase();
    if (!p) return 0;
    return p.taxableTotal ?? p.subtotal + p.otherChargesTotal - p.discountTotal;
  });

  readonly canEdit = computed(() => this.auth.hasPermission('Purchase.Edit'));
  readonly canPayPermission = computed(() => this.auth.hasPermission('Purchase.Pay'));
  readonly canCancel = computed(() => this.auth.hasPermission('Purchase.Cancel'));

  // ---- R3c: typed charges and late landed cost
  readonly formatAmount = formatAmount;
  readonly formatUnitCost = formatUnitCost;
  readonly basisLabel = basisLabel;
  readonly allocationFor = allocationFor;
  readonly billChargeRows = computed(() => billCharges(this.purchase()?.charges));
  readonly lateChargeRows = computed(() => lateCharges(this.purchase()?.charges));
  readonly adjustments = signal<CostAdjustmentListItem[]>([]);
  readonly landedOpen = signal(false);
  readonly reversingAdjustment = signal<CostAdjustmentListItem | null>(null);
  /** DQ1: Purchase.Edit at the purchase's branch (the server enforces the branch); only a completed purchase takes landed cost. */
  readonly canAddLandedCost = computed(() => this.canEdit() && this.purchase()?.status === 'Completed');
  readonly canReverseAdjustment = (a: CostAdjustmentListItem): boolean => this.canCancel() && a.kind === 'Charge' && !a.reversedAt;
  lineName(lineId: string): string {
    return this.purchase()?.lines.find((l) => l.id === lineId)?.productName ?? '';
  }

  private loadAdjustments(id: string): void {
    this.costAdjustments.listForPurchase(id).subscribe({ next: (a) => this.adjustments.set(a), error: () => this.adjustments.set([]) });
  }

  onLandedCostCreated(): void {
    this.landedOpen.set(false);
    this.toast.show('Landed cost added.');
    this.load(false);
  }

  onAdjustmentReversed(): void {
    this.reversingAdjustment.set(null);
    this.toast.show('Landed cost reversed.');
    this.load(false);
  }

  // ---- Pay (an additional payment against the outstanding due) ----
  readonly paying = signal(false);
  readonly paySaving = signal(false);
  readonly payError = signal<string | null>(null);
  private payRequested = this.route.snapshot.queryParamMap.get('pay') !== null;

  readonly canPay = computed(() => {
    const p = this.purchase();
    return this.canPayPermission() && !!p && p.status === 'Completed' && p.originalDueAmount > 0;
  });

  private readonly precision = () => this.purchase()?.currencyDecimalPrecision ?? 2;

  // Must be more than zero once rounded to the purchase currency's precision, and no more than the due.
  private readonly positiveAmount = (c: AbstractControl): ValidationErrors | null =>
    c.value == null || c.value === '' || roundTo(Number(c.value), this.precision()) > 0 ? null : { positive: true };
  private readonly withinDue = (c: AbstractControl): ValidationErrors | null => {
    const due = this.purchase()?.originalDueAmount ?? 0;
    return c.value == null || c.value === '' || roundTo(Number(c.value), this.precision()) <= due ? null : { exceedsDue: true };
  };

  /** FI-D59: early warning when the paying account cannot cover the payment (converted to base at the purchase's rate). */
  payShortfall(): string | null {
    const p = this.purchase();
    const v = this.payForm.getRawValue();
    return p && v.amount ? shortfallMessage(this.accountOptions(), v.accountId, v.amount * p.exchangeRateToBase) : null;
  }

  readonly payForm = this.fb.nonNullable.group({
    amount: [null as number | null, [Validators.required, this.positiveAmount, this.withinDue]],
    paymentMethod: ['Cash' as PaymentMethod, Validators.required],
    accountId: [''],
    // CB-D9: optional supplier-payment reference, only for Card and BankTransfer; not unique.
    reference: ['', Validators.maxLength(PAYMENT_REFERENCE_MAX)],
  });
  private readonly payMethod = toSignal(this.payForm.controls.paymentMethod.valueChanges, { initialValue: this.payForm.controls.paymentMethod.value });
  /** The reference field exists for Card and BankTransfer only. */
  readonly showPayReference = computed(() => isCardOrTransfer(this.payMethod()));
  readonly referenceMax = PAYMENT_REFERENCE_MAX;
  private readonly payAmount = toSignal(this.payForm.controls.amount.valueChanges, { initialValue: null as number | null });

  readonly payStep = computed(() => String(1 / 10 ** (this.purchase()?.currencyDecimalPrecision ?? 2)));

  // Previews what the server will record, using the same steps: the amount is added to what was already
  // paid, a payment that clears the whole invoice books the exact base total, otherwise the running paid
  // amount is converted at the purchase's captured rate. The response from the server is authoritative.
  readonly afterPayment = computed(() => {
    const p = this.purchase();
    if (!p) return null;
    const amount = roundTo(this.payAmount() ?? 0, p.currencyDecimalPrecision);
    const paidOriginal = p.originalPaidAmount + amount;
    const foreign = p.exchangeRateToBase !== 1;
    let paidBase = paidOriginal;
    if (foreign) {
      paidBase = paidOriginal >= p.originalNetTotal ? p.netTotal : roundTo(paidOriginal * p.exchangeRateToBase, p.baseCurrencyDecimalPrecision);
    }
    return {
      dueOriginal: Math.max(0, p.originalNetTotal - paidOriginal),
      dueBase: Math.max(0, p.netTotal - paidBase),
    };
  });

  readonly headerForm = this.fb.nonNullable.group({
    supplierInvoiceNumber: [''],
    notes: [''],
  });

  // ---- Return items / refund / reverse ----
  readonly canReturn = computed(() => {
    const p = this.purchase();
    return this.auth.hasPermission('Purchase.Return') && !!p && p.status === 'Completed' && p.lines.some((l) => l.returnableBaseQty > 0);
  });
  readonly canRefund = computed(() => this.auth.hasPermission('Purchase.Refund') && (this.purchase()?.originalRefundableAmount ?? 0) > 0);
  readonly canReverse = (x: PurchasePayment) => this.auth.hasPermission('Purchase.Refund') && x.kind === 'Payment' && !x.isReversed;

  readonly refunding = signal(false);
  readonly refundSaving = signal(false);
  readonly refundError = signal<string | null>(null);

  private readonly withinRefundable = (c: AbstractControl): ValidationErrors | null =>
    c.value == null || c.value === '' || roundTo(Number(c.value), this.precision()) <= (this.purchase()?.originalRefundableAmount ?? 0)
      ? null
      : { exceedsRefundable: true };

  readonly refundForm = this.fb.nonNullable.group({
    amount: [null as number | null, [Validators.required, this.positiveAmount, this.withinRefundable]],
    paymentMethod: ['Cash' as PaymentMethod, Validators.required],
    accountId: [''],
    reason: [''],
    purchaseReturnId: [''],
  });

  readonly reversing = signal<PurchasePayment | null>(null);
  readonly reverseSaving = signal(false);
  readonly reverseError = signal<string | null>(null);
  readonly reverseReason = this.fb.nonNullable.control('');

  goReturn(): void {
    this.router.navigate(['/purchases', this.purchase()!.id, 'return']);
  }

  openRefund(): void {
    if (!this.canRefund()) return;
    this.refundError.set(null);
    this.reversing.set(null);
    this.paying.set(false);
    this.cashBank.options().subscribe({ next: (o) => this.accountOptions.set(o) });
    // The supplier pays back the way we paid, so start from the purchase's last payment method.
    this.refundForm.reset({
      amount: this.purchase()!.originalRefundableAmount, paymentMethod: this.purchase()!.paymentMethod,
      accountId: defaultAccountId(this.accountOptions(), this.purchase()!.paymentMethod), reason: '', purchaseReturnId: '',
    });
    this.refunding.set(true);
  }

  submitRefund(): void {
    if (this.refundSaving()) return;
    this.refundError.set(null);
    this.refundForm.controls.amount.updateValueAndValidity();
    if (this.refundForm.invalid) {
      this.refundForm.markAllAsTouched();
      return;
    }

    const p = this.purchase()!;
    const v = this.refundForm.getRawValue();
    this.refundSaving.set(true);
    this.purchasesService
      .addRefund(p.id, {
        amount: v.amount!, paymentMethod: v.paymentMethod, expectedRefundable: p.originalRefundableAmount,
        accountId: v.accountId || null, reason: v.reason || null, purchaseReturnId: v.purchaseReturnId || null,
      })
      .subscribe({
        next: (updated) => {
          this.refundSaving.set(false);
          this.purchase.set(updated);
          this.refunding.set(false);
          this.toast.show('Refund recorded.');
        },
        error: (err) => {
          this.refundSaving.set(false);
          this.refundError.set(problemText(err, 'Could not record this refund.'));
        },
      });
  }

  startReverse(x: PurchasePayment): void {
    this.reverseError.set(null);
    this.reverseReason.reset('');
    this.aiTracker.unmark('reason');
    this.refunding.set(false);
    this.paying.set(false);
    this.reversing.set(x);
  }

  cancelReverse(): void {
    this.aiTracker.unmark('reason');
    this.reversing.set(null);
  }

  submitReverse(): void {
    const x = this.reversing();
    if (!x || this.reverseSaving()) return;
    this.reverseError.set(null);
    this.reverseSaving.set(true);
    this.purchasesService.reversePayment(this.purchase()!.id, x.id, this.reverseReason.value || null, this.aiTracker.fieldsFor({ reason: this.reverseReason.value }, ['reason'])).subscribe({
      next: (updated) => {
        this.reverseSaving.set(false);
        this.aiTracker.unmark('reason');
        this.purchase.set(updated);
        this.reversing.set(null);
        this.toast.show('Payment reversed.');
      },
      error: (err) => {
        this.reverseSaving.set(false);
        this.reverseError.set(problemText(err, 'Could not reverse this payment.'));
      },
    });
  }

  ngOnInit(): void {
    this.load();
    this.refundForm.controls.paymentMethod.valueChanges.subscribe((m) =>
      this.refundForm.patchValue({ accountId: defaultAccountId(this.accountOptions(), m) }),
    );
    this.payForm.controls.paymentMethod.valueChanges.subscribe((m) =>
      this.payForm.patchValue({ accountId: defaultAccountId(this.accountOptions(), m) }),
    );
  }

  /** Re-measure returnable quantities at another location (secondary reload: the page stays rendered). */
  onReturnLocationChange(locationId: string | null): void {
    if (locationId === this.returnLocationId()) return;
    this.returnLocationId.set(locationId);
    this.load(false);
  }

  private load(showSpinner = true): void {
    const id = this.route.snapshot.paramMap.get('id')!;
    if (showSpinner) this.loading.set(true);
    this.loadError.set(null);
    this.purchasesService.get(id, this.returnLocationId()).subscribe({
      next: (p) => {
        this.purchase.set(p);
        this.loadAdjustments(p.id);
        this.headerForm.patchValue({
          supplierInvoiceNumber: p.supplierInvoiceNumber ?? '',
          notes: p.notes ?? '',
        });
        this.loading.set(false);

        // Arriving from the list's Pay action opens the payment panel straight away.
        if (this.payRequested) {
          this.payRequested = false;
          if (this.canPay()) this.openPay();
        }
      },
      error: (err) => {
        this.loadError.set(loadErrorText(err, 'Could not load this purchase.'));
        this.loading.set(false);
      },
    });
  }

  openPay(): void {
    if (!this.canPay()) return;
    this.payError.set(null);
    this.refunding.set(false);
    this.reversing.set(null);
    const method = this.purchase()!.paymentMethod;
    // Loaded when the panel opens, since only people who can pay ever need the list.
    this.cashBank.options().subscribe({
      next: (o) => {
        this.accountOptions.set(o);
        this.payForm.patchValue({ accountId: defaultAccountId(o, this.payForm.controls.paymentMethod.value) });
      },
    });
    this.payForm.reset({ amount: null, paymentMethod: method, accountId: defaultAccountId(this.accountOptions(), method), reference: '' });
    this.editing.set(false);
    this.paying.set(true);
  }

  closePay(): void {
    this.paying.set(false);
    this.payError.set(null);
    this.router.navigate([], { queryParams: { pay: null }, queryParamsHandling: 'merge', replaceUrl: true });
  }

  submitPay(): void {
    // A second click while the first request is in flight must not send a second payment.
    if (this.paySaving()) return;
    this.payError.set(null);
    this.payForm.controls.amount.updateValueAndValidity();
    if (this.payForm.invalid) {
      this.payForm.markAllAsTouched();
      return;
    }

    const p = this.purchase()!;
    const v = this.payForm.getRawValue();
    this.paySaving.set(true);
    this.purchasesService
      .addPayment(p.id, {
        amount: v.amount!, paymentMethod: v.paymentMethod, expectedDue: p.originalDueAmount, accountId: v.accountId || null,
        reference: isCardOrTransfer(v.paymentMethod) ? v.reference.trim() || null : null,
      })
      .subscribe({
        next: (updated) => {
          this.paySaving.set(false);
          this.purchase.set(updated);
          this.toast.show(
            updated.originalDueAmount > 0
              ? `Payment recorded · ${this.original(updated.originalDueAmount)} still due.`
              : `${updated.purchaseNo} is fully paid.`,
          );
          this.closePay();
        },
        error: (err) => {
          this.paySaving.set(false);
          const referenceError = serverFieldError(toProblem(err)?.errors, 'reference');
          if (referenceError) {
            this.payForm.controls.reference.setErrors({ server: referenceError });
            this.payForm.controls.reference.markAsTouched();
            return;
          }
          this.payError.set(problemText(err, 'Could not record this payment.'));
        },
      });
  }

  startEdit(): void {
    this.paying.set(false);
    this.editing.set(true);
  }

  cancelEdit(): void {
    const p = this.purchase()!;
    this.headerForm.patchValue({
      supplierInvoiceNumber: p.supplierInvoiceNumber ?? '',
      notes: p.notes ?? '',
    });
    this.aiTracker.unmark('notes');
    this.editing.set(false);
  }

  saveEdit(): void {
    if (this.headerForm.invalid) {
      this.headerForm.markAllAsTouched();
      return;
    }
    const notesAi = this.aiTracker.fieldsFor({ notes: this.headerForm.getRawValue().notes }, ['notes']);
    this.saving.set(true);
    this.purchasesService.updateHeader(this.purchase()!.id, {
      ...this.headerForm.getRawValue(),
      ...(notesAi.length ? { aiAssistedFields: notesAi } : {}),
    }).subscribe({
      next: (p) => {
        this.aiTracker.unmark('notes');
        this.purchase.set(p);
        this.saving.set(false);
        this.editing.set(false);
        this.toast.show('Purchase updated.');
      },
      error: (err) => {
        this.saving.set(false);
        this.toast.error(problemText(err, 'Could not update this purchase.'));
      },
    });
  }

  cancelPurchase(): void {
    const p = this.purchase()!;
    this.confirm
      .ask({
        title: `Cancel ${p.purchaseNo}?`,
        body: 'This reverses the stock this purchase added. It can only be cancelled if none of it has been sold yet.',
        confirmLabel: 'Cancel purchase',
        destructive: true,
      })
      .then((confirmed) => {
        if (!confirmed) return;
        this.purchasesService.cancel(p.id).subscribe({
          next: () => {
            this.toast.show(`${p.purchaseNo} cancelled — stock reversed.`);
            this.load();
          },
          error: (err) => {
            this.toast.error(problemText(err, 'Could not cancel this purchase.'));
          },
        });
      });
  }

  goBack(): void {
    this.router.navigateByUrl('/purchases');
  }
}
