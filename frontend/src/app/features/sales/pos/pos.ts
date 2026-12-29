import { HttpErrorResponse } from '@angular/common/http';
import { IdempotentSubmission } from '../../../core/idempotency';
import { Component, OnInit, computed, effect, inject, linkedSignal, signal, untracked } from '@angular/core';
import { toObservable, toSignal } from '@angular/core/rxjs-interop';
import { AbstractControl, FormArray, FormBuilder, FormGroup, FormControl, ReactiveFormsModule, ValidationErrors, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { LocationSelect } from '../../../shared/locations/location-select';
import { isEligibleLocation } from '../../../shared/locations/locations.models';
import { StockLocationsService } from '../../../shared/locations/stock-locations.service';
import { splitLocationError } from '../../../shared/locations/location-errors';
import { ConfirmDialogService } from '../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ContextService } from '../../../core/context/context.service';
import { problemMessage } from '../../../core/http/api-errors';
import { UiBadge } from '../../../shared/ui/badge/badge';
import { UiButton } from '../../../shared/ui/button/button';
import { BASE_CURRENCY_DECIMALS, discountExceedsGross, discountFromPercent, discountWithinGross, hasTooManyDecimals, isValidPercent, roundMoney } from '../../../shared/money/money';
import { ToastService } from '../../../shared/ui/toast/toast.service';
import { PrintLauncher } from '../../print/print-launcher';
import { SalesService } from '../sales.service';
import { CustomersService } from '../customers/customers.service';
import type { CustomerItem } from '../customers/customers.models';
import type { SaleCatalogProduct, SaleCatalogUnit, SalePreview, SalePreviewRequest, SalesInvoiceDetail } from '../sales.models';
import { UpiQrDialog } from '../upi-qr-dialog/upi-qr-dialog';
import { GatewayAvailabilityService } from '../../../shared/payments/gateway-availability.service';
import { withoutJsonPrefix } from '../../../shared/payments/payment-problem';
import {
  CARD_LAST4_MESSAGE, CARD_NETWORKS, NO_BANK_ACCOUNT_MESSAGE, UPI_NO_BANK_ACCOUNT_MESSAGE, PAYMENT_REFERENCE_MAX, bankUtrValidator, cardLast4Validator,
  cardReferenceValidator, defaultBankOnlyAccountId, isBankOnlyMethod, localToday, normalizeAlnumReference, receivedOnMessage, receivedOnValidator, referenceErrorMessage,
  type CardNetwork,
} from '../../../shared/payments/payment-references';
import { MAX_DECIMALS_MESSAGE, UTR_MESSAGE, maxTwoDecimalsValidator, normalizeUtr, utrValidator, upiAccounts } from '../../../shared/upi/upi-rules';
import { defaultSaleUnitFor, isPriced, needsPriceOverride, priceDiffers, referencePrice, referencePriceAt, unitAtLevel } from './pos-units';
import { DEFAULT_PRICE_LEVEL, PriceLevelsService, isCheaperLevel, levelName, priceSourceLabel, selectLevelPrice, type PriceLevel, type PriceLevelOption } from '../../../shared/pricing/price-levels';
import { formatMrp, isAboveMrp, savedAmount, splitByMrp, type MrpPart } from '../../../shared/units/mrp';
import { convert, formatQuantity } from '../../../shared/units/unit-conversion';
import { quantityStep, quantityValidators } from '../../../shared/forms/quantity-input';
import { AuthService } from '../../../core/auth/auth.service';
import { LineTaxBreakdown } from '../../../shared/tax/line-tax-breakdown/line-tax-breakdown';
import { billDiscountFields, type BillDiscountMode } from '../../../shared/tax/bill-discount';
import { hsnLineMessage, problemMessagesLabelled } from '../../../shared/tax/hsn';
import { taxByComponent, placeOfSupplyLabel } from '../../../shared/tax/tax-breakdown';
import { planKey, previewStates, type PreviewPlan, type PreviewState } from '../../../shared/tax/tax-preview.service';
import type { TaxPreviewLine, TaxRowView } from '../../../shared/tax/tax-preview.models';
import { applySaleProblem, buildSalePreview, problemField, totalChangedMessage } from './pos-tax';
import type { ApiProblem } from '../../../core/auth/auth.models';
import type { PaymentMethod } from '../sales.models';
import { accountOptionLabel, CashBankService, defaultAccountId } from '../../accounts/cash-bank/cash-bank.service';
import type { AccountOption } from '../../accounts/cash-bank/cash-bank.models';

import type { HasUnsavedChanges } from '../../../core/unsaved-changes.guard';
import { localDate } from '../../../shared/dates/local-date';
import { HelpLink } from '../../../shared/ui/help-link/help-link';
import { HELP_TARGETS } from '../../manuals/manuals.catalog';

type LineGroup = FormGroup<{
  productId: FormControl<string>;
  productUnitId: FormControl<string>;
  qty: FormControl<number>;
  unitPrice: FormControl<number>;
  discount: FormControl<number>;
  /** Optional % entry (0-100); only converts to `discount`, never sent. */
  discountPercent: FormControl<number | null>;
  /** R3a: why the line is sold above its MRP (sent only when it is above). */
  aboveMrpReason: FormControl<string>;
}>;

/** R3a: the MRP facts of one cart row (its parts after the split by MRP, and the above-MRP verdict). */
export interface LineMrp {
  parts: MrpPart[];
  /** Distinct known MRPs of the parts, in part order. */
  mrps: number[];
  above: boolean;
  /** Sum of (MRP - price) x qty over parts with an MRP above the price ("You saved"). */
  saved: number;
}

const NO_MRP: LineMrp = { parts: [], mrps: [], above: false, saved: 0 };

interface LinePreview {
  baseQty: number;
  baseUnitLabel: string;
  availableOnHand: number;
  exceedsStock: boolean;
}

const EMPTY_PREVIEW: LinePreview = {
  baseQty: 0,
  baseUnitLabel: '',
  availableOnHand: 0,
  exceedsStock: false,
};

/** What the cart shows for one line: the server figures, or a tax-less estimate while they are not available. */
interface LineView {
  taxable: number;
  tax: number;
  lineTotal: number;
  /** Combined percent of the line's percent rows (null when not known or per-unit based). */
  ratePercent: number | null;
  hsnCode: string | null;
  priceIncludesTax: boolean;
  rows: TaxRowView[];
  profileName: string | null;
  estimated: boolean;
}

@Component({
  selector: 'app-pos',
  standalone: true,
  imports: [ReactiveFormsModule, RouterLink, UiButton, UiBadge, LocationSelect, LineTaxBreakdown, UpiQrDialog, HelpLink],
  templateUrl: './pos.html',
  styleUrl: './pos.scss',
})
export class Pos implements OnInit, HasUnsavedChanges {
  readonly help = HELP_TARGETS.posBilling;
  private readonly fb = inject(FormBuilder);
  // One key per sale, so a double-tap on Complete can't sell the stock twice.
  private readonly submission = new IdempotentSubmission();
  private readonly salesService = inject(SalesService);
  private readonly customersService = inject(CustomersService);
  private readonly levelsService = inject(PriceLevelsService);
  private readonly toast = inject(ToastService);
  private readonly router = inject(Router);
  private readonly printLauncher = inject(PrintLauncher);
  private readonly route = inject(ActivatedRoute);
  private readonly stockLocations = inject(StockLocationsService);
  private readonly auth = inject(AuthService);
  private readonly context = inject(ContextService);
  private readonly confirmDialog = inject(ConfirmDialogService);

  /** Only holders of Sales.PriceOverride may change a price or discount; everyone else charges the list price. */
  readonly canOverridePrice = computed(() => this.auth.hasPermission('Sales.PriceOverride'));
  readonly formatQuantity = formatQuantity;
  readonly quantityStep = quantityStep;

  private readonly cashBank = inject(CashBankService);
  private readonly allAccountOptions = signal<AccountOption[]>([]);
  /** Accounts usable for this sale: company-level ones plus those of the working branch. */
  readonly accountOptions = computed(() => {
    const branchId = this.context.workingBranch()?.id ?? null;
    return this.allAccountOptions().filter((a) => !a.branchId || a.branchId === branchId);
  });
  /** Account picker label with the balance where the caller may see it (FI-D59). */
  readonly accountLabel = accountOptionLabel;
  /** UPI-D16: the QR needs Sales.Receive; without it the QR choice is hidden and UPI is recorded with its UTR. */
  readonly canReceive = computed(() => this.auth.hasPermission('Sales.Receive'));
  private readonly gatewayAvailability = inject(GatewayAvailabilityService);
  /** Gateway UPI QR at the POS: the company switched "UPI at POS" on and the gateway is usable (fails closed), and the user may receive payments. */
  readonly gatewayUpi = computed(() => this.canReceive() && this.gatewayAvailability.current().available && this.gatewayAvailability.current().upiAtPos);
  /** Selling location (null = server default: the working branch's store). Bound to the picker, which is hidden unless O5 holds. */
  readonly locationId = signal<string | null>(null);
  readonly locationError = signal<string | null>(null);
  private readonly committedLocation = signal<string | null>(null);
  private catalogSeq = 0;
  readonly paymentMethods: PaymentMethod[] = ['Cash', 'Upi', 'Card', 'Credit', 'BankTransfer'];
  readonly utrMessage = UTR_MESSAGE;
  readonly maxDecimalsMessage = MAX_DECIMALS_MESSAGE;

  readonly cardNetworks = CARD_NETWORKS;
  readonly cardLast4Message = CARD_LAST4_MESSAGE;
  readonly noBankAccountMessage = computed(() => (this.isUpi() ? UPI_NO_BANK_ACCOUNT_MESSAGE : NO_BANK_ACCOUNT_MESSAGE));
  readonly referenceMax = PAYMENT_REFERENCE_MAX;
  readonly referenceError = referenceErrorMessage;
  readonly receivedOnError = receivedOnMessage;
  readonly today = localToday();

  private invoiceDateValue(): string {
    return this.form.controls.invoiceDate.value;
  }

  /** Money is taken now with this method (the paid amount is above zero). */
  private takingNow(control: AbstractControl, method: PaymentMethod): boolean {
    const group = control.parent;
    return group?.get('paymentMethod')?.value === method && Number(group?.get('paidAmount')?.value ?? 0) > 0;
  }

  /** UPI: 12 digits, required when taken manually (UPI-D14). Bank transfer: 6-22 letters/digits, required when money is taken (CB-D4). */
  private utrRule(control: AbstractControl): ValidationErrors | null {
    const empty = normalizeUtr(control.value as string) === '';
    if (this.takingNow(control, 'BankTransfer')) return empty ? { required: true } : bankUtrValidator(control);
    if (this.takingNow(control, 'Upi') && this.upiMode() === 'manual' && empty) return { required: true };
    return control.parent?.get('paymentMethod')?.value === 'BankTransfer' ? bankUtrValidator(control) : utrValidator(control);
  }

  /** Card approval code / RRN: required when card money is taken (CB-D2), 4-12 letters/digits, no separators (CB-D11). */
  private cardReferenceRule(control: AbstractControl): ValidationErrors | null {
    if (this.takingNow(control, 'Card') && normalizeAlnumReference(control.value as string) === '') return { required: true };
    return cardReferenceValidator(control);
  }

  /** Card / bank transfer money needs a Bank account (CB-D2, CB-D4). */
  private bankAccountRule(control: AbstractControl): ValidationErrors | null {
    const takingCardOrTransfer = this.takingNow(control, 'Card') || this.takingNow(control, 'BankTransfer');
    return takingCardOrTransfer && ((control.value as string) ?? '') === '' ? { required: true } : null;
  }
  readonly customers = signal<CustomerItem[]>([]);
  /** The catalog as loaded: `currentPrice` is the Retail resolution; every level's resolution is in `levelPrices` (R3b). */
  readonly catalog = signal<SaleCatalogProduct[]>([]);

  // ---- R3b: the bill's price level. It defaults from the customer (walk-in: Retail) and can be changed per bill.
  readonly levels = signal<PriceLevelOption[]>(PriceLevelsService.fallback());
  readonly billLevel = signal<PriceLevel>(DEFAULT_PRICE_LEVEL);
  readonly levelServerError = signal<string | null>(null);
  private readonly customerIdSignal = signal('');
  readonly selectedCustomer = computed(() => this.customers().find((c) => c.id === this.customerIdSignal()) ?? null);
  /** The level the customer is billed at by default; the walk-in customer is always Retail. */
  readonly customerDefaultLevel = computed<PriceLevel>(() => {
    const c = this.selectedCustomer();
    return c && !c.isWalkIn ? (c.defaultPriceLevel ?? DEFAULT_PRICE_LEVEL) : DEFAULT_PRICE_LEVEL;
  });
  readonly levelLabel = computed(() => levelName(this.levels(), this.billLevel()));

  /** The catalog priced at the bill's level: everything that reads a list price goes through this. */
  private readonly pricedCatalog = computed<SaleCatalogProduct[]>(() => {
    const level = this.billLevel();
    return this.catalog().map((p) => {
      const units = p.units.map((u) => unitAtLevel(u, level));
      return units.some((u, i) => u !== p.units[i]) ? { ...p, units } : p;
    });
  });
  readonly productQuery = signal('');

  readonly searchResults = computed<SaleCatalogProduct[]>(() => {
    const q = this.productQuery().trim().toLowerCase();
    if (!q) return [];
    return this.pricedCatalog()
      .filter((p) => p.name.toLowerCase().includes(q) || p.sku.toLowerCase().includes(q) || p.units.some((u) => u.barcode?.toLowerCase() === q))
      .slice(0, 8);
  });

  readonly form = this.fb.nonNullable.group({
    customerId: ['', Validators.required],
    invoiceDate: [localDate()],
    paymentMethod: ['Cash' as PaymentMethod, Validators.required],
    accountId: ['', (c: AbstractControl) => this.bankAccountRule(c)],
    paidAmount: [0, [Validators.required, Validators.min(0), maxTwoDecimalsValidator]],
    // UPI-D14: the UTR of a UPI payment recorded with the sale (the static-QR path); mandatory when UPI money is taken now.
    utr: ['', (c: AbstractControl) => this.utrRule(c)],
    // CB-D2: card approval code / RRN, optional last 4 and network. CB-D10: bank transfer received-on (information only).
    reference: ['', (c: AbstractControl) => this.cardReferenceRule(c)],
    cardLast4: ['', cardLast4Validator],
    cardNetwork: ['' as CardNetwork | ''],
    receivedOn: ['', receivedOnValidator(() => this.invoiceDateValue(), localToday)],
    // ---- TP-4: whole-bill discount (percent or amount; needs Sales.BillDiscount) and charges
    billDiscountPercent: [null as number | null, [Validators.min(0), Validators.max(100)]],
    billDiscountAmount: [null as number | null, [Validators.min(0)]],
    billCharges: [0, [Validators.min(0)]],
    lines: this.fb.array<LineGroup>([]),
  });

  /** Only holders of Sales.BillDiscount may give a whole-bill discount; the input is hidden for everyone else. */
  readonly canBillDiscount = computed(() => this.auth.hasPermission('Sales.BillDiscount'));
  /** The bill discount is a percent or an amount, never both: only the active mode's control is shown and sent. */
  readonly billDiscountMode = signal<BillDiscountMode>('percent');

  setBillDiscountMode(mode: BillDiscountMode): void {
    if (mode === this.billDiscountMode()) return;
    this.billDiscountMode.set(mode);
    const other = mode === 'percent' ? this.form.controls.billDiscountAmount : this.form.controls.billDiscountPercent;
    other.setValue(null);
    other.setErrors(null);
  }

  get lines(): FormArray<LineGroup> {
    return this.form.controls.lines;
  }

  private readonly linesValue = toSignal(this.lines.valueChanges, { initialValue: this.lines.value });
  private readonly formValue = toSignal(this.form.valueChanges, { initialValue: this.form.getRawValue() });
  private readonly paidAmountValue = toSignal(this.form.controls.paidAmount.valueChanges, {
    initialValue: this.form.controls.paidAmount.value,
  });

  readonly previews = computed<LinePreview[]>(() => {
    const catalog = this.pricedCatalog();
    const rows = this.linesValue();

    const baseQtys = rows.map((row) => {
      const product = row?.productId ? catalog.find((p) => p.productId === row.productId) : undefined;
      const unit = product?.units.find((u) => u.productUnitId === row?.productUnitId);
      // Preview only; the server computes and validates the stored base quantity.
      return product && unit && row?.qty ? convert(row.qty, unit.conversionFactorToBase, 1) : 0;
    });

    const requestedByProduct = new Map<string, number>();
    rows.forEach((row, i) => {
      const productId = row?.productId;
      if (!productId) return;
      requestedByProduct.set(productId, (requestedByProduct.get(productId) ?? 0) + baseQtys[i]);
    });

    return rows.map((row, i) => {
      const productId = row?.productId;
      const product = productId ? catalog.find((p) => p.productId === productId) : undefined;
      const unit = product?.units.find((u) => u.productUnitId === row?.productUnitId);
      if (!product || !unit || !row?.qty || !productId) return EMPTY_PREVIEW;

      // Quantity facts only; tax and totals come from the server breakdown (`/api/v1/sales/preview`).
      const totalRequested = requestedByProduct.get(productId) ?? 0;

      return {
        baseQty: baseQtys[i],
        baseUnitLabel: product.baseUnitLabel,
        availableOnHand: product.quantityOnHand,
        exceedsStock: totalRequested > product.quantityOnHand,
      };
    });
  });

  /** R3a: each row's quantity split by MRP, mirroring the server (FIFO layers, cumulative per product in cart order). */
  readonly lineSplits = computed<MrpPart[][]>(() => {
    const catalog = this.pricedCatalog();
    const drawn = new Map<string, number>();
    return this.linesValue().map((row) => {
      const product = row?.productId ? catalog.find((p) => p.productId === row.productId) : undefined;
      const unit = product?.units.find((u) => u.productUnitId === row?.productUnitId);
      if (!product || !unit || !row?.qty || row.qty <= 0) return [];
      const drawnBase = drawn.get(product.productId) ?? 0;
      const parts = splitByMrp({
        qty: row.qty, factor: unit.conversionFactorToBase, decimalPlaces: unit.decimalPlaces, discount: row.discount ?? 0,
        layers: unit.mrpLayers, drawnBase, fallbackMrp: unit.mrp ?? null, moneyDecimals: BASE_CURRENCY_DECIMALS,
      });
      drawn.set(product.productId, drawnBase + parts.reduce((s, p) => s + p.baseQty, 0));
      return parts;
    });
  });

  /** Base units each row's own plan skips: drawn by earlier cart rows of the same product. */
  private readonly lineOffsets = computed<number[]>(() => {
    const drawn = new Map<string, number>();
    const splits = this.lineSplits();
    return this.linesValue().map((row, i) => {
      const id = row?.productId ?? '';
      const before = drawn.get(id) ?? 0;
      drawn.set(id, Math.round((before + (splits[i] ?? []).reduce((s, p) => s + p.baseQty, 0) + Number.EPSILON) * 1000) / 1000);
      return before;
    });
  });

  /** R3a: per row, the list price or (no list price) the MRP of the first layer of the row's own cumulative FIFO plan. */
  readonly lineReferences = computed<(number | null)[]>(() => {
    const catalog = this.pricedCatalog();
    const offsets = this.lineOffsets();
    return this.linesValue().map((row, i) => {
      const unit = catalog.find((p) => p.productId === row?.productId)?.units.find((u) => u.productUnitId === row?.productUnitId);
      return referencePriceAt(unit, offsets[i] ?? 0);
    });
  });

  private readonly lastReferences = new WeakMap<object, number | null>();

  private readonly keepSuggestedPrices = effect(() => {
    const refs = this.lineReferences();
    untracked(() => {
      this.lines.controls.forEach((row, i) => {
        const ref = refs[i] ?? null;
        const prev = this.lastReferences.get(row);
        this.lastReferences.set(row, ref);
        // An un-overridden price follows its reference when earlier lines change quantity.
        if (prev !== undefined && prev !== null && ref !== null && ref !== prev && !priceDiffers(row.controls.unitPrice.value, prev)) {
          row.controls.unitPrice.setValue(ref);
        }
      });
    });
  });

  /**
   * R3b-DQ2: billing below the customer's default level (any list-priced line cheaper at the chosen level) needs Sales.PriceOverride.
   * Null when allowed; otherwise the message shown next to the selector and as the reason Complete is disabled.
   */
  readonly levelBlock = computed<string | null>(() => {
    if (this.canOverridePrice()) return null;
    const chosen = this.billLevel();
    const lines = this.linesValue().map((row) => {
      const unit = this.catalog().find((p) => p.productId === row?.productId)?.units.find((u) => u.productUnitId === row?.productUnitId);
      return { levelPrices: unit?.levelPrices, listPriced: !!unit && selectLevelPrice(unit.levelPrices, chosen, unit).price != null };
    });
    if (!isCheaperLevel(lines, chosen, this.customerDefaultLevel())) return null;
    return `You are not allowed to bill ${this.selectedCustomer()?.name ?? 'this customer'} at ${levelName(this.levels(), chosen)} prices.`;
  });

  /** The level and scope that priced a line, for the "Wholesale · branch price" marker; empty for MRP-suggested and manual lines. */
  lineLevelLabel(row: LineGroup): string {
    const unit = this.selectedUnit(row);
    if (!unit || unit.currentPrice == null) return '';
    return priceSourceLabel(this.levels(), unit.priceLevelUsed, unit.priceScope);
  }

  onBillLevelChange(event: Event): void {
    this.billLevel.set((event.target as HTMLSelectElement).value as PriceLevel);
    this.levelServerError.set(null);
  }

  readonly hasStockError = computed(() => this.previews().some((p) => p.exceedsStock));

  /** Per-line blocking problem (unpriced unit, or a price/discount change the user may not make); null when fine. */
  readonly lineErrors = computed<(string | null)[]>(() => {
    const catalog = this.pricedCatalog();
    const canOverride = this.canOverridePrice();
    return this.linesValue().map((row, i) => {
      const unit = catalog.find((p) => p.productId === row?.productId)?.units.find((u) => u.productUnitId === row?.productUnitId);
      if (!unit) return null;
      if (!isPriced(unit) && !canOverride) return `${unit.displayName} has no price — set it in Pricing.`;
      if (hasTooManyDecimals(row.discount)) return `Discount can have at most ${BASE_CURRENCY_DECIMALS} decimal places.`;
      if (discountExceedsGross(row.qty, row.unitPrice, row.discount)) return 'Discount cannot be more than quantity × unit price.';
      if (row.discountPercent != null && !isValidPercent(row.discountPercent)) return 'Discount % must be between 0 and 100.';
      if (!canOverride && needsPriceOverride(row.unitPrice, this.lineReferences()[i] ?? null, row.discount)) {
        return 'You are not allowed to change the price or give a discount.';
      }
      return this.mrpBlock(i);
    });
  });

  /** R3a: why an above-MRP line cannot be sold at all (company block, or no Sales.PriceOverride); null when it may be sold with a reason. */
  private mrpBlock(i: number): string | null {
    if (!this.lineMrp()[i]?.above) return null;
    const row = this.linesValue()[i];
    const product = this.pricedCatalog().find((p) => p.productId === row?.productId);
    if (product?.blockSalesAboveMrp) return 'Selling above the MRP is blocked by the company setting.';
    if (!this.canOverridePrice()) return 'You are not allowed to sell above the MRP.';
    return null;
  }

  /** R3a: rows above MRP that may be sold but still need a reason. */
  readonly mrpReasonMissing = computed(() =>
    this.linesValue().some((row, i) => this.lineMrp()[i]?.above && !this.mrpBlock(i) && !(row.aboveMrpReason ?? '').trim()),
  );

  // ---- Live tax breakdown: debounced, newest request wins (switchMap cancels the one in flight) ----
  /** Bumped to re-request an unchanged preview (after "the total is now X" / "rate changed"). */
  private readonly previewNonce = signal(0);

  readonly previewPlan = computed<(PreviewPlan<SalePreviewRequest> & { nonce: number }) | null>(() => {
    const plan = this.enteredPlan();
    if (!plan) return null;
    const known = this.lineOffers();
    const probing = known?.key === offerKey(plan) && known.amounts === null;
    if (!probing) return plan;
    const percents = this.linesValue().map((l) => l.discountPercent != null);
    return { ...plan, request: { ...plan.request, lines: plan.request.lines.map((l, k) => (percents[plan.rows[k]] ? { ...l, discount: 0 } : l)) } };
  });

  private readonly enteredPlan = computed<(PreviewPlan<SalePreviewRequest> & { nonce: number }) | null>(() => {
    const v = this.formValue();
    const plan = buildSalePreview({
      customerId: v.customerId ?? '',
      invoiceDate: v.invoiceDate ?? '',
      canBillDiscount: this.canBillDiscount(),
      billDiscountMode: this.billDiscountMode(),
      billDiscountPercent: v.billDiscountPercent ?? null,
      billDiscountAmount: v.billDiscountAmount ?? null,
      billCharges: v.billCharges ?? 0,
      stockLocationId: this.committedLocation(),
      priceLevel: this.billLevel(),
      lines: (v.lines ?? []).map((l) => ({
        productId: l.productId ?? '', productUnitId: l.productUnitId ?? '', qty: l.qty ?? null, unitPrice: l.unitPrice ?? null, discount: l.discount ?? 0,
      })),
    });
    return plan ? { ...plan, nonce: this.previewNonce() } : null;
  });

  private readonly previewState = toSignal(
    previewStates(toObservable(this.previewPlan), (request) => this.salesService.preview(request)),
    { initialValue: { kind: 'idle' } as PreviewState<SalePreviewRequest, SalePreview> },
  );

  /**
   * R5a (OP-013): a "%" discount is a percentage of what the line's offer leaves (BR14), and only the server knows the offer. Per cart (without its manual discounts, on which offers do not depend):
   * the offer amount of each row. `amounts` null = the server refused the cart as entered, so it is asked once without the % discounts; without this a refused % would hide the offer for good.
   */
  private readonly lineOffers = linkedSignal<PreviewState<SalePreviewRequest, SalePreview>, { key: string; amounts: Map<number, number> | null } | null>({
    source: () => this.previewState(),
    computation: (s, previous) => {
      const last = previous?.value ?? null;
      if (s.kind === 'idle') return last;
      const key = offerKey(s.plan);
      if (s.kind === 'error') return last?.key === key ? last : { key, amounts: null };
      const amounts = new Map<number, number>();
      s.preview.lines.forEach((l, k) => {
        const row = s.plan.rows[s.preview.tax.lines[k].index];
        if (l.offer) amounts.set(row, (amounts.get(row) ?? 0) + l.offer.amount);
      });
      return { key, amounts };
    },
  });

  /** Keeps the amount of every "%" row in step with its offer. Until the amount has its own answer the preview is pending, so the sale cannot be completed. */
  private readonly keepPercentDiscounts = effect(() => {
    const known = this.lineOffers();
    const plan = this.enteredPlan();
    if (!plan || !known?.amounts || known.key !== offerKey(plan)) return;
    untracked(() => {
      for (const row of this.lines.controls) this.onPercentInput(row);
    });
  });

  /** The latest server breakdown (kept while a newer one is loading; used for the totals only). */
  private readonly salePreview = computed(() => {
    const s = this.previewState();
    return s.kind === 'ok' ? s.preview : null;
  });
  readonly preview = computed(() => this.salePreview()?.tax ?? null);

  /** R5a: what the server took off by itself, one entry per item (a line split by MRP counts once) and then the bill offer. Like the totals, the last answer stays while a newer one loads. */
  readonly appliedOffers = computed<{ name: string; on: string; amount: number }[]>(() => {
    const sale = this.salePreview();
    if (!sale) return [];
    const list: { key: string; name: string; on: string; amount: number }[] = [];
    sale.lines.forEach((l, k) => {
      if (!l.offer) return;
      const line = sale.tax.lines[k];
      const key = `${line.index}:${l.offer.id}`;
      const known = list.find((x) => x.key === key);
      if (known) known.amount = roundMoney(known.amount + l.offer.amount, this.precision());
      else list.push({ key, name: l.offer.name, on: line.productName, amount: l.offer.amount });
    });
    if (sale.billOffer) list.push({ key: 'bill', name: sale.billOffer.name, on: 'Whole bill', amount: sale.billOffer.amount });
    return list;
  });
  readonly offersTotal = computed(() => roundMoney(this.appliedOffers().reduce((t, o) => t + o.amount, 0), this.precision()));
  readonly nextBillOffer = computed(() => this.salePreview()?.nextBillOffer ?? null);

  /** The offer on each cart row, only while the shown breakdown belongs to exactly this cart. */
  readonly rowOffers = computed(() => {
    const s = this.previewState();
    const map = new Map<number, { name: string; amount: number }>();
    if (s.kind !== 'ok' || this.previewPending()) return map;
    s.preview.lines.forEach((l, k) => {
      if (!l.offer) return;
      const row = s.plan.rows[s.preview.tax.lines[k].index];
      map.set(row, { name: l.offer.name, amount: roundMoney((map.get(row)?.amount ?? 0) + l.offer.amount, this.precision()) });
    });
    return map;
  });
  /** The cart changed since the shown breakdown was requested (or none was requested yet). */
  readonly previewPending = computed(() => {
    const plan = this.previewPlan();
    if (!plan) return false;
    const s = this.previewState();
    return planKey(plan) !== (s.kind === 'idle' ? '' : planKey(s.plan));
  });
  private readonly previewProblem = computed(() => {
    const s = this.previewState();
    return s.kind === 'error' && !this.previewPending() ? s.problem : null;
  });
  /** Why the current cart could not be calculated (e.g. a stock shortage or a bill discount over the cap); null when fine. */
  readonly previewError = computed(() => {
    const s = this.previewState();
    if (s.kind !== 'error' || this.previewPending()) return null;
    const fields = problemMessagesLabelled(s.problem?.errors, s.plan.rows);
    return fields.length > 0 ? fields.join(' ') : problemMessage(s.problem, 'Tax could not be calculated.');
  });
  /** Server message of a bill field from the preview (cap exceeded, both given...). */
  readonly previewBillError = computed(
    () => problemField(this.previewProblem(), 'billDiscountPercent') ?? problemField(this.previewProblem(), 'billDiscountAmount'),
  );

  /** The bill discount message: from the last save attempt, else from the preview (cap exceeded). */
  billDiscountError(): string | null {
    const c = this.billDiscountMode() === 'percent' ? this.form.controls.billDiscountPercent : this.form.controls.billDiscountAmount;
    const own = c.errors?.['server'] as string | undefined;
    if (own) return own;
    if (c.errors?.['max']) return 'Enter a percent between 0 and 100.';
    if (c.errors?.['min']) return 'Enter an amount of zero or more.';
    return this.previewBillError();
  }

  /** Soft findings of the preview (e.g. a missing HSN), prefixed with the cart row number. */
  readonly previewWarnings = computed<string[]>(() => {
    const s = this.previewState();
    if (s.kind !== 'ok') return [];
    return s.preview.tax.warnings.map((w) => saleWarningLabel(w.field, w.message, s.plan.rows));
  });

  private readonly previewRows = computed(() => {
    const s = this.previewState();
    const map = new Map<number, TaxPreviewLine[]>();
    // While a newer breakdown is pending, the shown one was planned for the old rows (a deleted row would shift the
    // figures onto the wrong lines), so lines fall back to a tax-less estimate until it arrives (TP-3 review).
    // R3a: a split cart row has one preview line per part.
    if (s.kind === 'ok' && !this.previewPending()) for (const l of s.preview.tax.lines) map.set(s.plan.rows[l.index], [...(map.get(s.plan.rows[l.index]) ?? []), l]);
    return map;
  });

  readonly precision = computed(() => this.preview()?.precision ?? BASE_CURRENCY_DECIMALS);
  readonly money = (n: number) => '₹' + n.toFixed(this.precision());

  readonly lineViews = computed<LineView[]>(() => {
    const server = this.previewRows();
    const catalog = this.pricedCatalog();
    const places = this.precision();
    return this.linesValue().map((row, i) => {
      const parts = server.get(i);
      const line = parts && parts.length > 1
        ? { ...parts[0], taxable: sumOf(parts, 'taxable'), taxTotal: sumOf(parts, 'taxTotal'), lineTotal: sumOf(parts, 'lineTotal'), rows: parts.flatMap((p) => p.rows) }
        : parts?.[0];
      if (line) {
        const percentRows = line.rows.filter((r) => r.method === 'Percent');
        return {
          taxable: line.taxable, tax: line.taxTotal, lineTotal: line.lineTotal, ratePercent: percentRows.length === line.rows.length ? line.taxRatePercent : null,
          hsnCode: line.hsnCode, priceIncludesTax: line.priceIncludesTax, rows: line.rows, profileName: line.profileName, estimated: false,
        };
      }
      const product = row?.productId ? catalog.find((p) => p.productId === row.productId) : undefined;
      const gross = roundMoney((row?.qty ?? 0) * (row?.unitPrice ?? 0) - (row?.discount ?? 0), places);
      return {
        taxable: gross, tax: 0, lineTotal: gross, ratePercent: null, hsnCode: product?.hsnCode ?? null, priceIncludesTax: !!product?.priceIncludesTax,
        rows: [], profileName: null, estimated: true,
      };
    });
  });

  /** R3a: MRP per cart row: the parts, their MRPs, whether a part is above its MRP, and "You saved". */
  readonly lineMrp = computed<LineMrp[]>(() => {
    const catalog = this.pricedCatalog();
    const places = this.precision();
    const server = this.previewRows();
    return this.linesValue().map((row, i) => {
      const parts = this.lineSplits()[i] ?? [];
      if (parts.length === 0) return NO_MRP;
      const product = catalog.find((p) => p.productId === row.productId);
      const inclusive = !!product?.priceIncludesTax;
      const preview = server.get(i);
      let above = false;
      let saved = 0;
      parts.forEach((part, k) => {
        if (part.mrp == null) return;
        // Tax-inclusive total after discount: from the price when prices include tax, else from the server preview of that part.
        const price = row.unitPrice ?? 0;
        // R5a: the server's line discount also holds the offer, which counts against the MRP like a manual discount.
        const discount = preview?.length === parts.length ? preview[k].lineDiscount : part.discount;
        const exact = roundMoney(part.qty * price - discount, places);
        // The server checks the unit price after the line discount only (no bill-discount share): scale the part's tax to that net.
        let total: number | null = exact;
        if (!inclusive) {
          const pl = preview?.length === parts.length ? preview[k] : null;
          total = pl === null ? null : pl.taxable > 0 ? roundMoney(exact + (pl.taxTotal * exact) / pl.taxable, places) : roundMoney(exact + pl.taxTotal, places);
        }
        if (total != null && isAboveMrp(total, part.qty, part.mrp, places)) above = true;
        saved += savedAmount(part.mrp, part.qty > 0 ? (total ?? exact) / part.qty : price, part.qty);
      });
      return { parts, mrps: [...new Set(parts.map((p) => p.mrp).filter((m): m is number => m != null))], above, saved: roundMoney(saved, places) };
    });
  });

  /** "MRP ₹100.00" or "MRP ₹100.00 / ₹110.00" for a split row; null without an MRP. */
  mrpLabel(i: number): string | null {
    const m = this.lineMrp()[i];
    return m && m.mrps.length > 0 ? 'MRP ' + m.mrps.map(formatMrp).join(' / ') : null;
  }

  /** "3 × ₹100.00 · 2 × ₹110.00" when the row was split by MRP, else null. */
  splitLabel(i: number): string | null {
    const m = this.lineMrp()[i];
    if (!m || m.parts.length < 2) return null;
    return m.parts.map((p) => `${formatQuantity(p.qty, 0)} × ${p.mrp == null ? 'no MRP' : formatMrp(p.mrp)}`).join(' · ');
  }

  readonly formatMrp = formatMrp;

  /** R3a (OQ10): copies this row's reason to every other above-MRP row. */
  applyReasonToAll(row: LineGroup): void {
    const reason = row.controls.aboveMrpReason.value;
    this.lines.controls.forEach((r, i) => {
      if (r !== row && this.lineMrp()[i]?.above) r.controls.aboveMrpReason.setValue(reason);
    });
  }

  /** R3a: "You saved" over the whole cart: against the MRP, plus the offers (R5a). */
  readonly totalSaved = computed(() => {
    // R5a: an offer on an item with an MRP is already inside "saved against the MRP"; the others and the bill offer are added, so each rupee counts once (as on the printed bill).
    const sale = this.salePreview();
    const offers = sale ? sale.lines.reduce((t, l) => t + (l.mrp === null && l.offer ? l.offer.amount : 0), 0) + (sale.billOffer?.amount ?? 0) : 0;
    return roundMoney(this.lineMrp().reduce((t, m) => t + m.saved, 0) + offers, this.precision());
  });

  /** True when more than one cart row is above its MRP (offers "apply to all"). */
  readonly multipleAbove = computed(() => this.lineMrp().filter((m) => m.above).length > 1);

  readonly totals = computed(() => {
    const p = this.preview();
    if (p) {
      return {
        subtotal: p.subtotal, discount: p.discountTotal, billDiscount: p.billDiscountAmount, charges: p.chargesTotal, taxable: p.taxableTotal, tax: p.taxTotal,
        grandTotal: p.grandTotal, byComponent: taxByComponent(p.lines), estimated: false,
      };
    }
    const rows = this.linesValue();
    let subtotal = 0,
      discount = 0;
    rows.forEach((row) => {
      subtotal += roundMoney((row?.qty ?? 0) * (row?.unitPrice ?? 0));
      discount += roundMoney(row?.discount ?? 0);
    });
    const charges = this.formValue().billCharges ?? 0;
    const grandTotal = roundMoney(subtotal - discount + charges);
    return { subtotal: roundMoney(subtotal), discount: roundMoney(discount), billDiscount: 0, charges, taxable: grandTotal, tax: 0, grandTotal, byComponent: [], estimated: true };
  });

  readonly placeLabel = computed(() => {
    const p = this.preview();
    return p ? placeOfSupplyLabel(p.placeOfSupply, p.regime) : null;
  });

  /** True when the bill carries a price-inclusive line (the subtotal then includes tax). */
  readonly anyInclusive = computed(() => this.lineViews().some((l) => l.priceIncludesTax));

  /** The sale figures are final only once the preview of exactly this cart is in. */
  readonly completeSaleDisabledReason = computed(() => {
    if (this.linesValue().length === 0) return 'Add at least one item to the cart first.';
    if (this.lineErrors().some((e) => !!e)) return 'Fix the highlighted items — a unit has no price or a price is not allowed.';
    if (this.levelBlock()) return this.levelBlock();
    if (this.hasStockError()) return 'Reduce quantity — not enough stock for one or more items.';
    if (this.mrpReasonMissing()) return 'Give a reason for each item sold above its MRP.';
    // The second check covers the moment between an offer arriving and the % amount following it.
    if (this.previewPending() || this.lines.controls.some((l) => l.controls.discountPercent.value != null && l.controls.discount.value !== this.percentDiscount(l))) return 'Calculating tax…';
    if (this.previewError()) return `Tax could not be calculated: ${this.previewError()}`;
    if (!this.preview() || this.previewPlan() === null) return 'Waiting for the tax calculation — check the customer and quantities.';
    return null;
  });

  readonly dueAmount = computed(() => Math.max(0, roundMoney(this.totals().grandTotal - (this.paidAmountValue() ?? 0), this.precision())));
  readonly changeAmount = computed(() => Math.max(0, roundMoney((this.paidAmountValue() ?? 0) - this.totals().grandTotal, this.precision())));

  private readonly expandedRows = signal<ReadonlySet<LineGroup>>(new Set());
  isExpanded(row: LineGroup): boolean {
    return this.expandedRows().has(row);
  }
  toggleTax(row: LineGroup): void {
    this.expandedRows.update((set) => {
      const next = new Set(set);
      if (!next.delete(row)) next.add(row);
      return next;
    });
  }

  /** Server message(s) stored on the controls of a cart row (qty, price, discount, unit), shown under the row. */
  rowServerError(row: LineGroup): string | null {
    const c = row.controls;
    const messages = [c.productId, c.productUnitId, c.qty, c.unitPrice, c.discount, c.aboveMrpReason]
      .map((x) => x.errors?.['server'] as string | undefined)
      .filter((m): m is string => !!m);
    return messages.length > 0 ? messages.join(' ') : null;
  }

  readonly saving = signal(false);
  readonly serverError = signal<string | null>(null);
  private saved = false;

  // ---- UPI (UPI-D4, D14, D15) ----
  private readonly method = toSignal(this.form.controls.paymentMethod.valueChanges, { initialValue: this.form.controls.paymentMethod.value });
  private readonly accountIdValue = toSignal(this.form.controls.accountId.valueChanges, { initialValue: this.form.controls.accountId.value });
  readonly isUpi = computed(() => this.method() === 'Upi');
  /** 'qr': bill first, then the QR; 'manual': UPI money recorded now with its UTR (static printed QR / no VPA). */
  readonly upiMode = signal<'qr' | 'manual'>('qr');
  /** UPI money lands in a Bank account, so UPI hides cash accounts (and "Not tracked"). */
  readonly isCard = computed(() => this.method() === 'Card');
  readonly isTransfer = computed(() => this.method() === 'BankTransfer');
  /** UPI, card and bank transfer money lands in a Bank account (UPI-D14, CB-D2, CB-D4): no cash accounts, no "Not tracked". */
  readonly bankOnly = computed(() => isBankOnlyMethod(this.method()));
  readonly payAccountOptions = computed(() => (this.bankOnly() ? upiAccounts(this.accountOptions()) : this.accountOptions()));
  /** UPI / card / bank transfer with no Bank account to receive into: explain instead of showing an empty picker. */
  readonly noBankAccount = computed(() => (this.isUpi() || this.isCard() || this.isTransfer()) && this.payAccountOptions().length === 0);
  readonly selectedAccount = computed(() => this.accountOptions().find((a) => a.id === this.accountIdValue()) ?? null);
  /** The QR can be offered: UPI, the right permission and a chosen bank account with a VPA (AC18). */
  readonly canUseQr = computed(() => this.isUpi() && this.canReceive() && (this.gatewayUpi() || this.selectedAccount()?.hasUpiVpa === true));
  /** The bank account of the shop QR (manual UTR fallback): the chosen one when it holds a VPA, else any account that does; '' when none. */
  readonly shopQrAccountId = computed(() => {
    const chosen = this.selectedAccount();
    if (chosen?.hasUpiVpa) return chosen.id;
    return this.accountOptions().find((a) => a.hasUpiVpa)?.id ?? '';
  });
  /** This sale will be saved as due and followed by the QR dialog. */
  readonly isUpiQr = computed(() => this.canUseQr() && this.upiMode() === 'qr');
  readonly noVpaHint = computed(() => this.isUpi() && !this.gatewayUpi() && !!this.selectedAccount() && !this.selectedAccount()!.hasUpiVpa);
  readonly upiManual = computed(() => this.isUpi() && !this.isUpiQr());
  /** The saved sale whose QR is on screen (the bill exists first, UPI-D4). */
  readonly qrSale = signal<{ invoice: SalesInvoiceDetail; warnings: string[]; accountId: string | null; useGateway: boolean } | null>(null);

  setUpiMode(mode: 'qr' | 'manual'): void {
    this.upiMode.set(mode);
    if (mode === 'qr') this.form.patchValue({ paidAmount: 0, utr: '' });
    this.form.controls.utr.updateValueAndValidity();
  }

  /**
   * AC19: opens the print route in a new tab in the branch default format (the print page resolves it from options())
   * and prints once rendered. The sale is already saved, so a failure here only shows a hint (the sale detail then
   * offers a Print bill button); it never throws and never changes the saved sale.
   */
  private printBill(invoiceId: string, reserved: Window | null = null): { printBlocked?: true } {
    let opened = false;
    try {
      opened = this.printLauncher.open('sales-invoice', invoiceId, { autoprint: true }, reserved);
    } catch {
      opened = false;
    }
    if (opened) return {};
    this.toast.warning('The bill was not printed: the browser blocked the print window. Use Print bill on the sale.');
    return { printBlocked: true };
  }

  /** The QR was confirmed: the payment is on the sale, so print the bill with its UTR (UPI-D15). */
  onQrConfirmed(updated: SalesInvoiceDetail): void {
    const sale = this.qrSale();
    this.qrSale.set(null);
    this.toast.show(updated.dueAmount > 0 ? `UPI payment confirmed · ${updated.invoiceNo} has ${updated.dueAmount} still due.` : `${updated.invoiceNo} paid by UPI · stock updated.`);
    const state = { ...this.printBill(updated.id), ...(sale && sale.warnings.length > 0 ? { warnings: sale.warnings } : {}) };
    this.router.navigate(['/sales', updated.id], Object.keys(state).length > 0 ? { state } : undefined);
  }

  /**
   * The QR dialog closed without confirming here. `stale` means the server state changed behind it, i.e. another
   * cashier confirmed the attempt: the sale is paid, so follow the confirmed path (UPI-D25). Otherwise the invoice
   * stays due and visible (AC11).
   */
  onQrClosed(stale = false): void {
    const sale = this.qrSale();
    this.qrSale.set(null);
    if (!sale) return;
    if (stale) this.toast.show(`${sale.invoice.invoiceNo} was already paid by UPI (confirmed on another device).`);
    else this.toast.show(`${sale.invoice.invoiceNo} saved as due. Receive the UPI payment from the sale when the customer pays.`);
    const state = { ...(stale ? this.printBill(sale.invoice.id) : {}), ...(sale.warnings.length > 0 ? { warnings: sale.warnings } : {}) };
    this.router.navigate(['/sales', sale.invoice.id], Object.keys(state).length > 0 ? { state } : undefined);
  }

  hasUnsavedChanges(): boolean {
    return !this.saved && this.lines.length > 0;
  }

  ngOnInit(): void {
    this.gatewayAvailability.load().subscribe();
    this.cashBank.options().subscribe({
      next: (o) => {
        this.allAccountOptions.set(o);
        this.form.patchValue({ accountId: this.defaultAccount(this.accountOptions(), this.form.controls.paymentMethod.value) });
        this.form.controls.accountId.markAsPristine();
      },
    });
    this.form.controls.paymentMethod.valueChanges.subscribe((m) => {
      this.form.patchValue({ accountId: this.defaultAccount(this.accountOptions(), m), utr: '', reference: '', cardLast4: '', cardNetwork: '', receivedOn: '' });
      this.revalidatePaymentFields();
    });
    this.form.controls.paidAmount.valueChanges.subscribe(() => this.revalidatePaymentFields());
    // Received-on may not be before the invoice date: re-check it when the invoice date moves.
    this.form.controls.invoiceDate.valueChanges.subscribe(() => this.revalidatePaymentFields());
    this.levelsService.list().subscribe({ next: (l) => this.levels.set(l), error: () => undefined });
    // R3b: the bill level follows the customer (walk-in: Retail); the cashier may change it afterwards.
    this.form.controls.customerId.valueChanges.subscribe((id) => {
      this.customerIdSignal.set(id);
      this.billLevel.set(this.customerDefaultLevel());
      this.levelServerError.set(null);
    });
    this.customersService.list().subscribe({
      next: (res) => {
        const active = res.items.filter((c) => c.isActive);
        this.customers.set(active);
        const walkIn = active.find((c) => c.isWalkIn);
        // The customer list arrives after a possible earlier selection: re-derive the level now the customer is known.
        this.customerIdSignal.set(this.form.controls.customerId.value);
        if (walkIn) this.form.controls.customerId.setValue(walkIn.id);
        else this.billLevel.set(this.customerDefaultLevel());
      },
    });
    this.preselectLocation();
  }

  /**
   * `?locationId=` (from the van workspace) preselects the selling location when it is an eligible, visible sale location;
   * anything else is ignored silently and the server default stays. The catalog loads once the choice is known.
   */
  private preselectLocation(): void {
    const wanted = this.route.snapshot.queryParamMap.get('locationId');
    if (!wanted || !this.auth.hasPermission('StockLocations.View')) {
      this.loadCatalog();
      return;
    }
    this.stockLocations.list().subscribe({
      next: (all) => {
        if (all.some((l) => l.id === wanted && l.isActive && isEligibleLocation(l, 'sale'))) {
          this.committedLocation.set(wanted);
          this.locationId.set(wanted);
        }
        this.loadCatalog();
      },
      error: () => this.loadCatalog(),
    });
  }

  /** Loads the catalog at the selling location; a stale response (location changed meanwhile) is dropped. */
  private loadCatalog(): void {
    const seq = ++this.catalogSeq;
    this.salesService.catalog(undefined, this.committedLocation()).subscribe({
      next: (res) => {
        if (seq === this.catalogSeq) this.catalog.set(res);
      },
    });
  }

  /**
   * Picker change. Availability and prices are per location, so with items in the cart the user must confirm; the cart is then
   * cleared. Declining puts the picker back on the committed location.
   */
  async onLocationChange(next: string | null): Promise<void> {
    this.locationId.set(next);
    if (next === this.committedLocation()) return;
    this.locationError.set(null);
    if (this.lines.length > 0) {
      const ok = await this.confirmDialog.ask({
        title: 'Change selling location?',
        body: 'Stock availability is per location, so the items in the cart will be cleared.',
        confirmLabel: 'Change and clear cart',
        destructive: true,
      });
      if (!ok) {
        this.locationId.set(this.committedLocation());
        return;
      }
      this.lines.clear();
    }
    this.committedLocation.set(next);
    // The old list belongs to the previous location: nothing may be added from it while the new one loads.
    this.catalog.set([]);
    this.loadCatalog();
  }

  addToCart(product: SaleCatalogProduct): void {
    const unit = defaultSaleUnitFor(product.units, this.canOverridePrice());
    if (!unit) {
      this.toast.show(`${product.name} has no priced unit — set a price in Pricing.`);
      return;
    }
    this.addLine(product, unit);
    this.productQuery.set('');
  }

  /** Adds a cart line in the given unit, or bumps the quantity of an existing line in that same unit. */
  addLine(product: SaleCatalogProduct, unit: SaleCatalogUnit): void {
    // No price and no MRP: only a holder of Sales.PriceOverride may type one (OQ4).
    if (!isPriced(unit) && !this.canOverridePrice()) {
      this.toast.show(`${product.name} ${unit.displayName} has no price — set it in Pricing.`);
      return;
    }
    const existing = this.lines.controls.find(
      (r) => r.controls.productId.value === product.productId && r.controls.productUnitId.value === unit.productUnitId,
    );
    if (existing) {
      existing.controls.qty.setValue(Math.round((existing.controls.qty.value + 1) * 1000) / 1000);
      return;
    }
    // A new line plans after the earlier lines of the same product.
    const offset = this.lineSplits().reduce(
      (sum, parts, i) => sum + (this.linesValue()[i]?.productId === product.productId ? parts.reduce((s, p) => s + p.baseQty, 0) : 0), 0);
    this.lines.push(
      this.fb.group(
        {
          productId: this.fb.nonNullable.control(product.productId, Validators.required),
          productUnitId: this.fb.nonNullable.control(unit.productUnitId, Validators.required),
          qty: this.fb.nonNullable.control(1, quantityValidators(unit.decimalPlaces)),
          unitPrice: this.fb.nonNullable.control(referencePriceAt(unit, offset) ?? 0, [Validators.required, Validators.min(0)]),
          discount: this.fb.nonNullable.control(0, [Validators.min(0)]),
          discountPercent: new FormControl<number | null>(null, [Validators.min(0), Validators.max(100)]),
          aboveMrpReason: this.fb.nonNullable.control('', [Validators.maxLength(200)]),
        },
        { validators: discountWithinGross },
      ) as LineGroup,
    );
  }

  /** Enter in the search box: an exact barcode lookup resolves product and unit (weighed codes are not supported). */
  scan(event?: Event): void {
    event?.preventDefault();
    const code = this.productQuery().trim();
    if (!code) return;
    this.salesService.lookupBarcode(code, this.committedLocation()).subscribe({
      next: (match) => {
        this.catalog.update((c) =>
          c.some((p) => p.productId === match.product.productId)
            ? c.map((p) => (p.productId === match.product.productId ? match.product : p))
            : [...c, match.product],
        );
        const matched = match.product.units.find((u) => u.productUnitId === match.productUnitId);
        const unit = matched ? unitAtLevel(matched, this.billLevel()) : undefined;
        if (!unit) {
          this.toast.show(`No sellable item found for barcode ${code}.`);
          return;
        }
        this.addLine(match.product, unit);
        this.productQuery.set('');
      },
      error: (err: HttpErrorResponse) =>
        this.toast.error(err.status === 404 ? `No sellable item found for barcode ${code}.` : 'Could not look up that barcode.'),
    });
  }

  onUnitChange(row: LineGroup): void {
    const unit = this.selectedUnit(row);
    // A new unit means a new list price: any earlier override is cleared.
    const i = this.lines.controls.indexOf(row);
    row.controls.unitPrice.setValue(referencePriceAt(unit, i >= 0 ? (this.lineOffsets()[i] ?? 0) : 0) ?? 0);
    row.controls.qty.setValidators(quantityValidators(unit?.decimalPlaces));
    row.controls.qty.updateValueAndValidity();
  }

  /** Quantity `step` of a line, from its selected unit's decimal places. */
  stepFor(row: LineGroup): string {
    return quantityStep(this.selectedUnit(row)?.decimalPlaces);
  }

  /** List price of a line's selected unit (null when unpriced). */
  listPriceFor(row: LineGroup): number | null {
    const i = this.lines.controls.indexOf(row);
    return referencePriceAt(this.selectedUnit(row), i >= 0 ? (this.lineOffsets()[i] ?? 0) : 0);
  }

  /** Free item: unit price 0 (needs Sales.PriceOverride like any price change). */
  isFree(row: LineGroup): boolean {
    return row.controls.unitPrice.value === 0;
  }

  /** The % box was edited: convert to the discount amount, a percentage of the price after the line's offer (rounded, never above it). */
  onPercentInput(row: LineGroup): void {
    if (row.controls.discountPercent.value == null) return;
    const discount = this.percentDiscount(row);
    if (discount !== row.controls.discount.value) row.controls.discount.setValue(discount);
  }

  private percentDiscount(row: LineGroup): number {
    const known = this.lineOffers();
    const plan = this.enteredPlan();
    // An offer of an earlier quantity or price is not used: the full price stands in until the new one is known.
    const offer = plan && known?.amounts && known.key === offerKey(plan) ? (known.amounts.get(this.lines.controls.indexOf(row)) ?? 0) : 0;
    return discountFromPercent(row.controls.qty.value, row.controls.unitPrice.value, row.controls.discountPercent.value, this.precision(), offer);
  }

  /** Qty or price changed while a % is entered: keep the amount in step with the percentage. */
  onGrossInput(row: LineGroup): void {
    this.onPercentInput(row);
  }

  /** The amount was typed directly: it replaces any % entry. */
  onDiscountAmountInput(row: LineGroup): void {
    row.controls.discountPercent.setValue(null);
  }

  isOverride(row: LineGroup): boolean {
    return needsPriceOverride(row.controls.unitPrice.value, this.listPriceFor(row), row.controls.discount.value);
  }

  unitsFor(productId: string): SaleCatalogUnit[] {
    return this.pricedCatalog().find((p) => p.productId === productId)?.units ?? [];
  }

  private selectedUnit(row: LineGroup): SaleCatalogUnit | undefined {
    return this.unitsFor(row.controls.productId.value).find((u) => u.productUnitId === row.controls.productUnitId.value);
  }

  productName(productId: string): string {
    return this.catalog().find((p) => p.productId === productId)?.name ?? '';
  }

  /** TP-5a: why this product has no real tax rate today (no sales profile / valid version), or null. */
  taxWarningOf(productId: string): string | null {
    return this.catalog().find((p) => p.productId === productId)?.taxWarning ?? null;
  }

  private unitPriceOf(productId: string, productUnitId: string): number | null {
    return referencePrice(this.unitsFor(productId).find((u) => u.productUnitId === productUnitId));
  }

  /** After a "price is now X" rejection: reload the carted products and move un-overridden lines to the new list price. */
  private refreshPrices(): void {
    const skus = new Set(
      this.lines.controls.map((r) => this.catalog().find((p) => p.productId === r.controls.productId.value)?.sku).filter((s): s is string => !!s),
    );
    for (const sku of skus) {
      this.salesService.catalog(sku, this.committedLocation()).subscribe({
        next: (fresh) => {
          for (const product of fresh.filter((p) => p.sku === sku)) {
            for (const row of this.lines.controls.filter((r) => r.controls.productId.value === product.productId)) {
              const oldList = this.unitPriceOf(product.productId, row.controls.productUnitId.value);
              const freshUnit = product.units.find((u) => u.productUnitId === row.controls.productUnitId.value);
              const newList = referencePrice(freshUnit ? unitAtLevel(freshUnit, this.billLevel()) : undefined);
              if (newList != null && !needsPriceOverride(row.controls.unitPrice.value, oldList, 0)) row.controls.unitPrice.setValue(newList);
            }
            this.catalog.update((c) => c.map((p) => (p.productId === product.productId ? product : p)));
          }
        },
      });
    }
  }

  /** The payment fields' rules depend on the method and on whether money is taken now. */
  private revalidatePaymentFields(): void {
    const f = this.form.controls;
    for (const c of [f.utr, f.reference, f.accountId, f.cardLast4, f.receivedOn]) c.updateValueAndValidity({ emitEvent: false });
  }

  /** Folds an entered reference to upper-case on blur (what the server stores); separators are left for the validator to reject. */
  upperCase(control: AbstractControl): void {
    const v = (control.value as string | null) ?? '';
    const next = v.trim().toUpperCase();
    if (next !== v) control.setValue(next);
  }

  private defaultAccount(options: AccountOption[], method: PaymentMethod): string {
    return defaultBankOnlyAccountId(method, options) ?? defaultAccountId(options, method);
  }

  removeLine(index: number): void {
    this.lines.removeAt(index);
  }

  submit(): void {
    this.serverError.set(null);

    if (this.lines.length === 0) {
      this.serverError.set('Add at least one item.');
      return;
    }
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    if (this.lineErrors().some((e) => !!e)) {
      this.serverError.set(this.lineErrors().find((e) => !!e) ?? null);
      return;
    }
    if (this.levelBlock()) {
      this.serverError.set(this.levelBlock());
      return;
    }
    if (this.hasStockError()) {
      this.serverError.set('Reduce quantity — not enough stock for one or more items.');
      return;
    }
    // Cash is only taken on a total the server has calculated for exactly this cart.
    const blocked = this.completeSaleDisabledReason();
    const preview = this.preview();
    if (blocked || !preview) {
      this.serverError.set(blocked ?? 'Waiting for the tax calculation.');
      return;
    }

    this.saving.set(true);
    const v = this.form.getRawValue();
    const upiQr = this.isUpiQr();
    // Review Major 2: open the bill tab inside this click (a tab opened after the HTTP reply is usually blocked).
    // UPI QR bills print later, from the QR dialog.
    const printTab = upiQr ? null : this.printLauncher.reserve();
    const body = {
        customerId: v.customerId,
        invoiceDate: v.invoiceDate,
        paymentMethod: v.paymentMethod,
        // UPI QR: the bill is saved as due first (UPI-D4); the payment is added when the cashier confirms the UTR.
        paidAmount: upiQr ? 0 : v.paidAmount,
        accountId: v.accountId || null,
        // UTRs travel in `utr` (CB-D8): UPI (manual) and bank transfer; the card approval code travels in `reference`.
        utr: v.paidAmount > 0 && (this.upiManual() || v.paymentMethod === 'BankTransfer') ? (v.paymentMethod === 'BankTransfer' ? normalizeAlnumReference(v.utr) : normalizeUtr(v.utr)) : null,
        ...(v.paymentMethod === 'Card' && v.paidAmount > 0
          ? { reference: normalizeAlnumReference(v.reference), cardLast4: v.cardLast4.trim() || null, cardNetwork: v.cardNetwork || null }
          : {}),
        ...(v.paymentMethod === 'BankTransfer' && v.paidAmount > 0 ? { receivedOn: v.receivedOn || null } : {}),
        stockLocationId: this.committedLocation(),
        ...(this.canBillDiscount()
          ? billDiscountFields(this.billDiscountMode(), v.billDiscountPercent, v.billDiscountAmount)
          : { billDiscountPercent: null, billDiscountAmount: null }),
        billCharges: v.billCharges ?? 0,
        // R3b: the level the bill is made at (the server re-resolves every price; cheaper than the customer's default needs Sales.PriceOverride).
        priceLevel: this.billLevel(),
        expectedGrandTotal: preview.grandTotal,
        lines: v.lines.map((l, i) => {
          const reference = this.unitPriceOf(l.productId, l.productUnitId);
          return {
            productId: l.productId,
            productUnitId: l.productUnitId,
            qty: l.qty,
            unitPrice: l.unitPrice,
            discount: l.discount,
            // No list price and no MRP: the typed price is a manual price (needs Sales.PriceOverride, OQ4).
            overridePrice: this.canOverridePrice() && (reference === null || needsPriceOverride(l.unitPrice, reference, l.discount)),
            ...(this.lineMrp()[i]?.above && l.aboveMrpReason.trim() ? { aboveMrpReason: l.aboveMrpReason.trim() } : {}),
          };
        }),
      };
    this.salesService
      .create(body, this.submission.keyFor(body))
      .subscribe({
        next: (invoice) => {
          this.saving.set(false);
          this.saved = true;
          const warnings = (invoice.warnings ?? []).map((w) => saleWarningLabel(w.field, w.message));
          if (upiQr) {
            this.toast.show(`${invoice.invoiceNo} saved · waiting for the UPI payment.`);
            this.qrSale.set({ invoice, warnings, accountId: body.accountId, useGateway: this.gatewayUpi() });
            return;
          }
          this.toast.show(`${invoice.invoiceNo} completed · stock updated.`);
          // The detail screen shows the warnings once (GET returns none).
          const state = { ...this.printBill(invoice.id, printTab), ...(warnings.length > 0 ? { warnings } : {}) };
          this.router.navigate(['/sales', invoice.id], Object.keys(state).length > 0 ? { state } : undefined);
        },
        error: (err: HttpErrorResponse) => {
          this.saving.set(false);
          this.printLauncher.release(printTab);
          const { locationError, rest } = splitLocationError(withoutJsonPrefix(err.error as ApiProblem | undefined));
          if (locationError) this.locationError.set(locationError);
          const totalChanged = totalChangedMessage(rest);
          if (totalChanged) {
            // The total moved while the cashier looked at it: re-calculate and say what it is now. Nothing was sold.
            this.previewNonce.update((n) => n + 1);
            this.serverError.set(`${totalChanged} Check the amount, then complete the sale again.`);
            return;
          }
          this.levelServerError.set(problemField(rest, 'priceLevel'));
          const hasFieldErrors = Object.keys(rest?.errors ?? {}).length > 0;
          let message: string | null;
          if (hasFieldErrors) {
            message = applySaleProblem(this.form, rest) ?? locationError ?? 'Fix the highlighted fields and try again.';
          } else if (err.status === 403 && (body.billDiscountPercent != null || body.billDiscountAmount != null)) {
            message = null;
            const control = body.billDiscountPercent != null ? this.form.controls.billDiscountPercent : this.form.controls.billDiscountAmount;
            control.setErrors({ server: problemMessage(rest, 'You are not allowed to give a bill discount.') });
            control.markAsTouched();
          } else {
            message = locationError ?? problemMessage(rest, 'Something went wrong.');
          }
          this.serverError.set(message);
          const allText = Object.values(rest?.errors ?? {}).flat().join(' ');
          if (/price of .* is now|tax rate changed/i.test(allText)) {
            // The refresh moves the price (clearing the field error), so the new price must stay visible in the banner.
            const moved = Object.values(rest?.errors ?? {}).flat().filter((m) => /is now|tax rate changed/i.test(m)).join(' ');
            this.serverError.set(message && message !== 'Fix the highlighted fields and try again.' ? message : moved);
            this.refreshPrices();
            this.previewNonce.update((n) => n + 1);
          }
        },
      });
  }
}

/** What the line offers of a cart depend on: everything asked except the manual discounts and charges. */
const offerKey = (plan: PreviewPlan<SalePreviewRequest> & { nonce?: number }): string => {
  const { customerId, invoiceDate, stockLocationId, priceLevel, lines } = plan.request;
  return JSON.stringify([plan.nonce, plan.rows, customerId, invoiceDate, stockLocationId, priceLevel, lines.map((l) => [l.productId, l.productUnitId, l.qty, l.unitPrice])]);
};

/** Warning text for a `lines[i].hsnCode` field of the create response, prefixed with the item number. */
export const saleWarningLabel = hsnLineMessage;


const sumOf = (lines: readonly TaxPreviewLine[], key: 'taxable' | 'taxTotal' | 'lineTotal'): number => lines.reduce((t, l) => t + l[key], 0);
