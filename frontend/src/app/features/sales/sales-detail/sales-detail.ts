import { PriceLevelsService, levelName, priceSourceLabel, type PriceLevelOption } from '../../../shared/pricing/price-levels';
import { formatMrp, savedAmount } from '../../../shared/units/mrp';
import { AiAssistTracker } from '../../../shared/ai/ai-assist-tracker';
import { UiAiAssist } from '../../../shared/ai/ai-assist/ai-assist';
import { Component, OnInit, computed, inject, signal, viewChild } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { AbstractControl, FormBuilder, ReactiveFormsModule, ValidationErrors, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { UiButton } from '../../../shared/ui/button/button';
import { UiBadge } from '../../../shared/ui/badge/badge';
import { ToastService } from '../../../shared/ui/toast/toast.service';
import { ConfirmDialogService } from '../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { AuthService } from '../../../core/auth/auth.service';
import { SalesService } from '../sales.service';
import { formatQuantity } from '../../../shared/units/unit-conversion';
import type { PaymentMethod, SalesInvoiceDetail as SalesInvoiceDetailModel, SalesInvoiceLine, SalesPayment } from '../sales.models';
import { PrintDialog } from '../../print/print-dialog';
import { LEGACY_TAX_CODE, taxByComponent, taxColumns, taxInColumn } from '../../../shared/tax/tax-breakdown';
import type { TaxRowView } from '../../../shared/tax/tax-preview.models';
import { DocumentScope, type DocumentScopeItem } from '../../../shared/scope/document-scope';
import { placeLabel } from '../../../shared/scope/list-scope';
import { loadErrorText, problemText } from '../../../shared/scope/problem-text';
import { toProblem } from '../../../core/http/api-errors';
import { accountOptionLabel, CashBankService, defaultAccountId, shortfallMessage } from '../../accounts/cash-bank/cash-bank.service';
import type { AccountOption } from '../../accounts/cash-bank/cash-bank.models';
import { MAX_DECIMALS_MESSAGE, UTR_MESSAGE, UPI_REFUND_ACCOUNT_MESSAGE, defaultRefundAccountId, maxTwoDecimalsValidator, normalizeUtr, refundAccounts, serverFieldError, upiAccounts, utrValidator } from '../../../shared/upi/upi-rules';
import {
  BANK_REFUND_ACCOUNT_MESSAGE, BANK_UTR_MESSAGE, CARD_LAST4_MESSAGE, CARD_NETWORKS, NO_BANK_ACCOUNT_MESSAGE, UPI_NO_BANK_ACCOUNT_MESSAGE, PAYMENT_REFERENCE_MAX,
  bankUtrValidator, cardLast4Validator, defaultBankOnlyAccountId, cardReferenceValidator, localToday, isBankOnlyMethod, isCardOrTransfer, normalizeAlnumReference,
  paymentReferenceText, receivedOnMessage, receivedOnText, receivedOnValidator, referenceErrorMessage, type CardNetwork,
} from '../../../shared/payments/payment-references';
import { applyPaymentProblem } from '../../../shared/payments/payment-problem';
import { UpiQrDialog } from '../upi-qr-dialog/upi-qr-dialog';
import { GatewayAvailabilityService } from '../../../shared/payments/gateway-availability.service';
import { gatewayProviderLabel } from '../../../shared/payments/gateway.models';
import { GatewayExcessCard } from '../gateway-excess-card/gateway-excess-card';
import { PaymentLinksPanel } from '../payment-links/payment-links-panel';


const INR = (n: number) => '₹' + n.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

@Component({
  selector: 'app-sales-detail',
  standalone: true,
  imports: [ReactiveFormsModule, RouterLink, UiButton, UiBadge, DocumentScope, UpiQrDialog, PrintDialog, UiAiAssist, PaymentLinksPanel, GatewayExcessCard],
  providers: [AiAssistTracker],
  templateUrl: './sales-detail.html',
  styleUrls: ['../../purchases/purchase-detail/purchase-detail.scss'],
})
export class SalesDetail implements OnInit {
  private readonly aiTracker = inject(AiAssistTracker);
  readonly formatQuantity = formatQuantity;
  private readonly fb = inject(FormBuilder);
  private readonly salesService = inject(SalesService);
  private readonly toast = inject(ToastService);
  private readonly confirm = inject(ConfirmDialogService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  private readonly cashBank = inject(CashBankService);
  private readonly gatewayAvailability = inject(GatewayAvailabilityService);
  private readonly levelsService = inject(PriceLevelsService);
  /** R3b: level display names (seeded per company). */
  readonly levels = signal<PriceLevelOption[]>(PriceLevelsService.fallback());
  readonly levelName = (level: Parameters<typeof levelName>[1]) => levelName(this.levels(), level);
  readonly lineLevelLabel = (level: Parameters<typeof levelName>[1], scope: Parameters<typeof priceSourceLabel>[2]) => priceSourceLabel(this.levels(), level, scope);
  readonly gatewayCard = viewChild(GatewayExcessCard);
  readonly gatewayLabel = gatewayProviderLabel;
  readonly accountOptions = signal<AccountOption[]>([]);
  /** Account picker label with the balance where the caller may see it (FI-D59). */
  readonly accountLabel = accountOptionLabel;

  readonly INR = INR;
  readonly formatMrp = formatMrp;
  /** R3a: Σ max(0, MRP − price after discount) × qty over lines with an MRP (the server prints the same figure). */
  readonly youSaved = computed(() =>
    // R5a: the MRP check already includes the line offer, so that offer is added only without an MRP; the bill offer is in neither.
    (this.invoice()?.lines ?? []).reduce((t, l) => t + savedAmount(l.mrp, l.mrpCheckUnitPrice ?? l.unitPrice, l.qty) + (l.mrp == null ? (l.offer?.amount ?? 0) : 0) + (l.billOfferShare ?? 0), 0),
  );
  /** R5a: every offer on the bill, line offers and the bill offer. */
  readonly offersTotal = computed(() => (this.invoice()?.lines ?? []).reduce((t, l) => t + (l.offer?.amount ?? 0), 0) + (this.invoice()?.billOffer?.amount ?? 0));

  readonly invoice = signal<SalesInvoiceDetailModel | null>(null);
  readonly loading = signal(true);
  readonly loadError = signal<string | null>(null);
  readonly scopeItems = computed<DocumentScopeItem[]>(() => {
    const i = this.invoice();
    if (!i) return [];
    return [
      { label: `Seller ${this.taxIdLabel()}`, value: i.sellerGstin || '—', testId: 'scope-gstin' },
      { label: 'Branch', value: placeLabel(i.branchCode, i.branchName), testId: 'scope-branch' },
      { label: 'Stock location', value: placeLabel(i.stockLocationCode, i.stockLocationName), testId: 'scope-location' },
    ];
  });

  // ---- Print (print-documents P1): the print route replaces screen printing (AC26) ----
  readonly printOpen = signal(false);
  /** The POS could not open the print window after the sale (AC19): offer the button instead. */
  readonly printBlocked = signal(((history.state as { printBlocked?: boolean } | null)?.printBlocked) === true);

  /** Warnings of the save that created this invoice (passed once via the router state; GET returns none). */
  readonly createWarnings = signal<string[]>(((history.state as { warnings?: string[] } | null)?.warnings) ?? []);
  /** VAT registrations are "TRN", everything else (and history) "GSTIN". */
  readonly taxIdLabel = computed(() => this.invoice()?.sellerTaxIdLabel || (this.invoice()?.regime === 'Vat' ? 'TRN' : 'GSTIN'));
  /** Tax rows of a line; history without rows shows the line's tax as one legacy "Tax" row. */
  readonly rowsOf = (line: SalesInvoiceLine): TaxRowView[] =>
    line.taxes && line.taxes.length > 0
      ? line.taxes
      : [{ code: LEGACY_TAX_CODE, kind: 'Other', method: 'Percent', ratePercent: line.taxRatePercent, amountPerBaseUnit: null, baseAmount: line.taxableValue, taxAmount: line.taxAmount, isLegacy: true }];
  private readonly lineRows = computed(() => (this.invoice()?.lines ?? []).map((l) => ({ rows: this.rowsOf(l) })));
  /** Distinct tax codes across the lines (CGST/SGST or IGST, Cess, VAT; legacy rows as one "Tax" column last). */
  readonly taxCols = computed(() => taxColumns(this.lineRows()));
  /** Tax per component over the whole invoice. */
  readonly taxByCode = computed(() => taxByComponent(this.lineRows()));
  readonly cell = (line: SalesInvoiceLine, code: string) => taxInColumn(this.rowsOf(line), code);
  readonly hasHsn = computed(() => (this.invoice()?.lines ?? []).some((l) => !!l.hsnCode));
  readonly anyInclusive = computed(() => (this.invoice()?.lines ?? []).some((l) => l.priceIncludesTax));
  readonly taxable = computed(() => {
    const i = this.invoice();
    return i ? i.taxableTotal ?? i.subtotal - i.discountTotal : 0;
  });
  /** Whole-bill discount included in `discountTotal` (0 on history). */
  readonly billDiscount = computed(() => this.invoice()?.billDiscountAmount ?? 0);
  readonly billCharges = computed(() => this.invoice()?.billCharges ?? 0);

  readonly canCancel = computed(() => this.auth.hasPermission('Sales.Cancel'));
  readonly paymentMethods: PaymentMethod[] = ['Cash', 'Upi', 'Card', 'Credit', 'BankTransfer'];

  // ---- Receive payment (against the outstanding due) ----
  readonly paying = signal(false);
  readonly paySaving = signal(false);
  readonly payError = signal<string | null>(null);
  private payRequested = this.route.snapshot.queryParamMap.get('pay') !== null;

  readonly canReceive = computed(() => {
    const i = this.invoice();
    return this.auth.hasPermission('Sales.Receive') && !!i && i.status === 'Completed' && i.dueAmount > 0;
  });

  // Whole paise only: a payment that rounds to zero is not a payment.
  private readonly positiveAmount = (c: AbstractControl): ValidationErrors | null =>
    c.value == null || c.value === '' || Math.round(Number(c.value) * 100) > 0 ? null : { positive: true };
  private readonly withinDue = (c: AbstractControl): ValidationErrors | null =>
    c.value == null || c.value === '' || Math.round(Number(c.value) * 100) <= Math.round((this.invoice()?.dueAmount ?? 0) * 100)
      ? null
      : { exceedsDue: true };

  readonly payForm = this.fb.nonNullable.group({
    amount: [null as number | null, [Validators.required, this.positiveAmount, maxTwoDecimalsValidator, this.withinDue]],
    paymentMethod: ['Cash' as PaymentMethod, Validators.required],
    accountId: [''],
    // UPI-D14: every UPI payment needs its 12-digit UTR (required only while the method is Upi, see syncUpiRules).
    utr: ['', utrValidator],
    // CB-D2 / CB-D8: card approval code / RRN (reference), optional last 4 and network; bank transfer UTR travels in `utr`.
    reference: ['', cardReferenceValidator],
    cardLast4: ['', cardLast4Validator],
    cardNetwork: ['' as CardNetwork | ''],
    // CB-D10: information only; not in the future, not before the invoice date.
    receivedOn: ['', receivedOnValidator(() => this.invoice()?.invoiceDate, localToday)],
  });
  private readonly payAmount = toSignal(this.payForm.controls.amount.valueChanges, { initialValue: null as number | null });
  private readonly payMethod = toSignal(this.payForm.controls.paymentMethod.valueChanges, { initialValue: this.payForm.controls.paymentMethod.value });
  private readonly payAccountId = toSignal(this.payForm.controls.accountId.valueChanges, { initialValue: this.payForm.controls.accountId.value });
  readonly isUpiPayment = computed(() => this.payMethod() === 'Upi');
  readonly isCardPayment = computed(() => this.payMethod() === 'Card');
  readonly isTransferPayment = computed(() => this.payMethod() === 'BankTransfer');
  /** UPI, card and bank transfer money lands in a Bank account (UPI-D14, CB-D2, CB-D4): no cash accounts, no "Not tracked". */
  readonly bankOnlyPayment = computed(() => isBankOnlyMethod(this.payMethod()));
  readonly payAccountOptions = computed(() => (this.bankOnlyPayment() ? upiAccounts(this.accountOptions()) : this.accountOptions()));
  /** UPI / card / bank transfer with no Bank account to receive into: explain instead of showing an empty picker. */
  readonly noBankAccount = computed(() => (this.isUpiPayment() || this.isCardPayment() || this.isTransferPayment()) && this.payAccountOptions().length === 0);
  readonly payNoBankMessage = computed(() => (this.isUpiPayment() ? UPI_NO_BANK_ACCOUNT_MESSAGE : NO_BANK_ACCOUNT_MESSAGE));
  readonly cardNetworks = CARD_NETWORKS;
  readonly cardLast4Message = CARD_LAST4_MESSAGE;
  readonly bankUtrMessage = BANK_UTR_MESSAGE;
  readonly referenceMax = PAYMENT_REFERENCE_MAX;
  readonly referenceError = referenceErrorMessage;
  readonly receivedOnError = receivedOnMessage;
  readonly today = localToday();
  /** The QR needs the chosen Bank account to hold a VPA (AC18). */
  readonly selectedPayAccount = computed(() => this.accountOptions().find((a) => a.id === this.payAccountId()) ?? null);
  /** Gateway UPI QR (PG-D22): "UPI at POS" is on and the gateway is usable. It is always for the full due (UPI-D26). */
  readonly gatewayUpi = computed(() => this.canReceive() && this.gatewayAvailability.current().available && this.gatewayAvailability.current().upiAtPos);
  readonly canShowQr = computed(() => this.isUpiPayment() && this.canReceive() && (this.gatewayUpi() || this.selectedPayAccount()?.hasUpiVpa === true));
  /** The shop QR's Bank account (manual UTR fallback): the chosen one when it holds a VPA, else any that does; '' when none. */
  readonly shopQrAccountId = computed(() => {
    const chosen = this.selectedPayAccount();
    if (chosen?.hasUpiVpa) return chosen.id;
    return this.accountOptions().find((a) => a.hasUpiVpa)?.id ?? '';
  });
  readonly noVpaHint = computed(() => this.isUpiPayment() && !this.gatewayUpi() && !!this.selectedPayAccount() && !this.selectedPayAccount()!.hasUpiVpa);
  readonly utrMessage = UTR_MESSAGE;
  readonly maxDecimalsMessage = MAX_DECIMALS_MESSAGE;
  /** The QR dialog is open for this amount / account. */
  readonly qr = signal<{ amount: number; accountId: string; useGateway: boolean } | null>(null);
  readonly qrError = signal<string | null>(null);
  readonly dueAfter = computed(() => Math.max(0, (this.invoice()?.dueAmount ?? 0) - (this.payAmount() ?? 0)));

  // ---- Return items / refund / reverse ----
  readonly canReturn = computed(() => {
    const i = this.invoice();
    return this.auth.hasPermission('Sales.Return') && !!i && i.status === 'Completed' && i.lines.some((l) => l.returnableBaseQty > 0);
  });
  readonly canRefund = computed(() => this.auth.hasPermission('Sales.Refund') && (this.invoice()?.refundableAmount ?? 0) > 0);
  /** A gateway payment cannot be reversed (the server answers 400 PaymentId): it is refunded through the gateway instead. */
  readonly isGatewayPayment = (p: SalesPayment) => !!p.gatewayPaymentId;
  readonly canReverse = (p: SalesPayment) => this.auth.hasPermission('Sales.Refund') && p.kind === 'Payment' && !p.isReversed && !this.isGatewayPayment(p);
  readonly canGatewayRefund = (p: SalesPayment) => this.auth.hasPermission('Sales.Refund') && p.kind === 'Payment' && !p.isReversed && this.isGatewayPayment(p);
  refundThroughGateway(p: SalesPayment): void {
    if (p.gatewayPaymentId) this.gatewayCard()?.openRefund(p.gatewayPaymentId);
  }

  readonly refunding = signal(false);
  readonly refundSaving = signal(false);
  readonly refundError = signal<string | null>(null);

  private readonly withinRefundable = (c: AbstractControl): ValidationErrors | null =>
    c.value == null || c.value === '' || Math.round(Number(c.value) * 100) <= Math.round((this.invoice()?.refundableAmount ?? 0) * 100)
      ? null
      : { exceedsRefundable: true };

  /** FI-D59: early warning when the refund account cannot cover the refund (sales are in the base currency). */
  refundShortfall(): string | null {
    const v = this.refundForm.getRawValue();
    return shortfallMessage(this.accountOptions(), v.accountId, v.amount);
  }

  readonly refundForm = this.fb.nonNullable.group({
    amount: [null as number | null, [Validators.required, this.positiveAmount, maxTwoDecimalsValidator, this.withinRefundable]],
    paymentMethod: ['Cash' as PaymentMethod, Validators.required],
    accountId: [''],
    reason: [''],
    salesReturnId: [''],
    // UPI-D10: optional free-text reference of a refund (e.g. the UTR of a UPI refund), not unique.
    reference: ['', Validators.maxLength(50)],
  });

  private readonly refundMethod = toSignal(this.refundForm.controls.paymentMethod.valueChanges, { initialValue: this.refundForm.controls.paymentMethod.value });
  readonly isUpiRefund = computed(() => this.refundMethod() === 'Upi');
  /** UPI-D27 / CB rule 10: a UPI, card or bank transfer refund goes through a Bank account (no cash accounts, no "Not tracked"). */
  readonly bankOnlyRefund = computed(() => isBankOnlyMethod(this.refundMethod()));
  readonly refundAccountOptions = computed(() => refundAccounts(this.refundMethod(), this.accountOptions()));
  readonly upiRefundAccountMessage = UPI_REFUND_ACCOUNT_MESSAGE;
  readonly bankRefundAccountMessage = BANK_REFUND_ACCOUNT_MESSAGE;
  readonly refundAccountMessage = computed(() => (this.isUpiRefund() ? UPI_REFUND_ACCOUNT_MESSAGE : BANK_REFUND_ACCOUNT_MESSAGE));
  readonly refundHint = computed(() => this.refundMethod() === 'Upi' ? 'The bank account the UPI refund is paid from.' : this.bankOnlyRefund() ? 'The bank account the refund is paid from.' : 'Where the money was paid from.');
  /** UPI / card / bank transfer refund with no Bank account: explain instead of showing an empty picker. */
  readonly refundNoBank = computed(() => (this.refundMethod() === 'Upi' || isCardOrTransfer(this.refundMethod())) && this.refundAccountOptions().length === 0);
  readonly noBankAccountMessage = computed(() => (this.refundMethod() === 'Upi' ? UPI_NO_BANK_ACCOUNT_MESSAGE : NO_BANK_ACCOUNT_MESSAGE));

  private defaultRefundAccount(method: PaymentMethod): string {
    return defaultRefundAccountId(method, this.accountOptions(), (m) => defaultAccountId(this.accountOptions(), m as PaymentMethod));
  }

  /** The account is mandatory for a UPI, card or bank transfer refund. */
  private syncRefundRules(method: PaymentMethod): void {
    const account = this.refundForm.controls.accountId;
    account.setValidators(isBankOnlyMethod(method) ? [Validators.required] : []);
    account.updateValueAndValidity({ emitEvent: false });
  }

  readonly reversing = signal<SalesPayment | null>(null);
  readonly reverseSaving = signal(false);
  readonly reverseError = signal<string | null>(null);
  readonly reverseReason = this.fb.nonNullable.control('');

  goReturn(): void {
    this.router.navigate(['/sales', this.invoice()!.id, 'return']);
  }

  private loadAccounts(): void {
    this.cashBank.options().subscribe({ next: (o) => this.accountOptions.set(o) });
  }

  openRefund(): void {
    if (!this.canRefund()) return;
    this.refundError.set(null);
    this.reversing.set(null);
    this.paying.set(false);
    this.loadAccounts();
    // Money goes back the way it came in, so start from the invoice's last payment method.
    this.refundForm.reset({
      amount: this.invoice()!.refundableAmount, paymentMethod: this.invoice()!.paymentMethod,
      accountId: this.defaultRefundAccount(this.invoice()!.paymentMethod), reason: '', salesReturnId: '', reference: '',
    });
    this.syncRefundRules(this.invoice()!.paymentMethod);
    this.refunding.set(true);
  }

  submitRefund(): void {
    if (this.refundSaving()) return;
    this.refundError.set(null);
    this.refundForm.controls.amount.updateValueAndValidity();
    this.refundForm.controls.accountId.updateValueAndValidity();
    if (this.refundForm.invalid) {
      this.refundForm.markAllAsTouched();
      return;
    }

    const i = this.invoice()!;
    const v = this.refundForm.getRawValue();
    this.refundSaving.set(true);
    this.salesService
      .addRefund(i.id, {
        amount: v.amount!, paymentMethod: v.paymentMethod, expectedRefundable: i.refundableAmount,
        accountId: v.accountId || null, reason: v.reason || null, salesReturnId: v.salesReturnId || null,
        reference: v.reference.trim() || null,
      })
      .subscribe({
        next: (updated) => {
          this.refundSaving.set(false);
          this.invoice.set(updated);
          this.refunding.set(false);
          this.toast.show('Refund recorded.');
        },
        error: (err) => {
          this.refundSaving.set(false);
          const accountError = serverFieldError(toProblem(err)?.errors, 'accountId');
          if (accountError) {
            this.refundForm.controls.accountId.setErrors({ server: accountError });
            this.refundForm.controls.accountId.markAsTouched();
            return;
          }
          this.refundError.set(problemText(err, 'Could not record this refund.'));
        },
      });
  }

  startReverse(p: SalesPayment): void {
    this.reverseError.set(null);
    this.reverseReason.reset('');
    this.aiTracker.unmark('reason');
    this.refunding.set(false);
    this.paying.set(false);
    this.reversing.set(p);
  }

  cancelReverse(): void {
    this.aiTracker.unmark('reason');
    this.reversing.set(null);
  }

  submitReverse(): void {
    const p = this.reversing();
    if (!p || this.reverseSaving()) return;
    this.reverseError.set(null);
    this.reverseSaving.set(true);
    this.salesService.reversePayment(this.invoice()!.id, p.id, this.reverseReason.value || null, this.aiTracker.fieldsFor({ reason: this.reverseReason.value })).subscribe({
      next: (updated) => {
        this.reverseSaving.set(false);
        this.aiTracker.reset();
        this.invoice.set(updated);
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
    this.gatewayAvailability.load().subscribe();
    this.levelsService.list().subscribe({ next: (l) => this.levels.set(l), error: () => undefined });
    this.load();
    this.refundForm.controls.paymentMethod.valueChanges.subscribe((m) => {
      this.refundForm.patchValue({ accountId: this.defaultRefundAccount(m) });
      this.syncRefundRules(m);
    });
    this.payForm.controls.paymentMethod.valueChanges.subscribe((m) => {
      this.payForm.patchValue({ accountId: this.defaultPayAccount(this.accountOptions(), m) });
      this.syncUpiRules(m);
    });
  }

  load(): void {
    const id = this.route.snapshot.paramMap.get('id')!;
    this.loading.set(true);
    this.loadError.set(null);
    this.salesService.get(id).subscribe({
      next: (i) => {
        this.invoice.set(i);
        this.loading.set(false);

        // Arriving from the list's Receive payment action opens the payment panel straight away.
        if (this.payRequested) {
          this.payRequested = false;
          if (this.canReceive()) this.openPay();
        }
      },
      error: (err) => {
        this.loadError.set(loadErrorText(err, 'Could not load this sale.'));
        this.loading.set(false);
      },
    });
  }

  openPay(): void {
    if (!this.canReceive()) return;
    this.payError.set(null);
    this.refunding.set(false);
    this.reversing.set(null);
    const method = this.invoice()!.paymentMethod;
    // Loaded when the panel opens, since only people who can receive payments ever need the list.
    this.cashBank.options().subscribe({
      next: (o) => {
        this.accountOptions.set(o);
        this.payForm.patchValue({ accountId: this.defaultPayAccount(o, this.payForm.controls.paymentMethod.value) });
      },
    });
    this.payForm.reset({ amount: null, paymentMethod: method, accountId: this.defaultPayAccount(this.accountOptions(), method), utr: '', reference: '', cardLast4: '', cardNetwork: '', receivedOn: '' });
    this.syncUpiRules(method);
    this.qr.set(null);
    this.qrError.set(null);
    this.paying.set(true);
  }

  private defaultPayAccount(options: AccountOption[], method: PaymentMethod): string {
    return defaultBankOnlyAccountId(method, options) ?? defaultAccountId(options, method);
  }

  /**
   * Per-method rules: the UTR is mandatory for UPI (12 digits) and bank transfer (6-22 letters/digits); the approval code is
   * mandatory for card; a Bank account is mandatory for card and bank transfer. Fields a method does not use are cleared.
   */
  private syncUpiRules(method: PaymentMethod): void {
    const f = this.payForm.controls;
    f.utr.setValidators(method === 'Upi' ? [Validators.required, utrValidator] : method === 'BankTransfer' ? [Validators.required, bankUtrValidator] : [utrValidator]);
    f.reference.setValidators(method === 'Card' ? [Validators.required, cardReferenceValidator] : [cardReferenceValidator]);
    f.accountId.setValidators(isCardOrTransfer(method) ? [Validators.required] : []);
    f.utr.setValue('');
    if (method !== 'Card') f.reference.setValue('');
    if (method !== 'Card') f.cardLast4.setValue('');
    if (method !== 'Card') f.cardNetwork.setValue('');
    if (method !== 'BankTransfer') f.receivedOn.setValue('');
    for (const c of Object.values(f)) c.updateValueAndValidity({ emitEvent: false });
  }

  /** Folds an entered reference to upper-case on blur (what the server stores); separators are left for the validator to reject. */
  upperCase(control: AbstractControl): void {
    const v = (control.value as string | null) ?? '';
    const next = v.trim().toUpperCase();
    if (next !== v) control.setValue(next);
  }

  /** Payment-history cell text (CB-D7): card details / UTR formatted, other references as they are. */
  readonly referenceText = paymentReferenceText;
  readonly receivedText = receivedOnText;

  /** Opens the QR for the amount typed (UPI-D6); the cashier then confirms with the UTR inside the dialog. */
  showQr(): void {
    this.qrError.set(null);
    if (this.gatewayUpi() && this.canShowQr()) {
      // The gateway QR is for the full due, whatever amount was typed.
      this.qr.set({ amount: this.invoice()!.dueAmount, accountId: this.shopQrAccountId(), useGateway: true });
      return;
    }
    const { amount, accountId } = this.payForm.getRawValue();
    this.payForm.controls.amount.markAsTouched();
    this.payForm.controls.amount.updateValueAndValidity();
    if (!this.canShowQr() || this.payForm.controls.amount.invalid || amount == null) {
      if (this.payForm.controls.amount.invalid || amount == null) this.qrError.set('Enter a valid amount first.');
      return;
    }
    this.qr.set({ amount, accountId, useGateway: false });
  }

  onQrConfirmed(updated: SalesInvoiceDetailModel): void {
    this.qr.set(null);
    this.invoice.set(updated);
    this.toast.show(updated.dueAmount > 0 ? `UPI payment confirmed · ${INR(updated.dueAmount)} still due.` : `${updated.invoiceNo} is fully paid.`);
    this.closePay();
  }

  /** The dialog was closed without a payment; reload when the server state moved behind it. */
  onQrClosed(changed: boolean): void {
    this.qr.set(null);
    if (changed) {
      this.closePay();
      this.load();
    }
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

    const i = this.invoice()!;
    const v = this.payForm.getRawValue();
    this.paySaving.set(true);
    const isCard = v.paymentMethod === 'Card';
    const isTransfer = v.paymentMethod === 'BankTransfer';
    // UTRs go in `utr` (CB-D8); the card approval code goes in `reference`. Fields of other methods are not sent.
    const utr = v.paymentMethod === 'Upi' ? normalizeUtr(v.utr) : isTransfer ? normalizeAlnumReference(v.utr) : null;
    const body = {
      amount: v.amount!, paymentMethod: v.paymentMethod, expectedDue: i.dueAmount, accountId: v.accountId || null, utr,
      ...(isCard
        ? { reference: normalizeAlnumReference(v.reference), cardLast4: v.cardLast4.trim() || null, cardNetwork: v.cardNetwork || null }
        : {}),
      ...(isTransfer ? { receivedOn: v.receivedOn || null } : {}),
    };
    this.salesService.addPayment(i.id, body).subscribe({
      next: (updated) => {
        this.paySaving.set(false);
        this.invoice.set(updated);
        this.toast.show(updated.dueAmount > 0 ? `Payment recorded · ${INR(updated.dueAmount)} still due.` : `${updated.invoiceNo} is fully paid.`);
        this.closePay();
      },
      error: (err) => {
        this.paySaving.set(false);
        this.payError.set(applyPaymentProblem(this.payForm, err, 'Could not record this payment.'));
      },
    });
  }

  openPrint(): void {
    this.printOpen.set(true);
  }

  cancelSale(): void {
    const i = this.invoice()!;
    this.confirm
      .ask({
        title: `Cancel ${i.invoiceNo}?`,
        body: 'This reverses the stock this sale removed, restoring the exact batches it drew from.',
        confirmLabel: 'Cancel sale',
        destructive: true,
      })
      .then((confirmed) => {
        if (!confirmed) return;
        this.salesService.cancel(i.id).subscribe({
          next: () => {
            this.toast.show(`${i.invoiceNo} cancelled — stock restored.`);
            this.load();
          },
          error: (err) => {
            this.toast.error(problemText(err, 'Could not cancel this sale.'));
          },
        });
      });
  }

  goBack(): void {
    this.router.navigateByUrl('/sales');
  }
}
