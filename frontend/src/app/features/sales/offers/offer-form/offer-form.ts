import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { FormBuilder, FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ContextService } from '../../../../core/context/context.service';
import { problemMessage, toProblem } from '../../../../core/http/api-errors';
import type { HasUnsavedChanges } from '../../../../core/unsaved-changes.guard';
import { localDate } from '../../../../shared/dates/local-date';
import { DEFAULT_PRICE_LEVEL, PRICE_LEVELS, PriceLevelsService, levelName } from '../../../../shared/pricing/price-levels';
import { LoadError } from '../../../../shared/scope/load-error';
import { UiButton } from '../../../../shared/ui/button/button';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { OfferItemPicker } from '../item-picker/item-picker';
import type { OfferDetail, OfferKind, OfferTarget, SaveOfferRequest } from '../offers.models';
import { OffersService } from '../offers.service';
import { EVERY_DAY, OFFER_KINDS, WEEKDAYS, appliesToText, daysText, discountText, isLineOffer, isPercent, levelsText, wallTime } from '../offer-text';

/** Create or edit an offer (R5a). A company user makes offers for all or chosen branches; everyone else makes them for the working branch, and the company approves those. */
@Component({
  selector: 'app-offer-form',
  standalone: true,
  imports: [ReactiveFormsModule, RouterLink, UiButton, LoadError, OfferItemPicker],
  templateUrl: './offer-form.html',
  styleUrl: './offer-form.scss',
})
export class OfferForm implements OnInit, HasUnsavedChanges {
  private readonly fb = inject(FormBuilder);
  private readonly service = inject(OffersService);
  private readonly context = inject(ContextService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly toast = inject(ToastService);
  private readonly priceLevels = inject(PriceLevelsService);

  readonly id = this.route.snapshot.paramMap.get('id');
  readonly kinds = OFFER_KINDS;
  readonly weekdays = WEEKDAYS;
  readonly levelCodes = PRICE_LEVELS;
  readonly levels = signal(PriceLevelsService.fallback());
  readonly nameOfLevel = (i: number) => levelName(this.levels(), PRICE_LEVELS[i]);

  readonly form = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(80)]],
    description: ['', Validators.maxLength(300)],
    kind: ['LinePercent' as OfferKind],
    value: [null as number | null, [Validators.required, Validators.min(0.0001)]],
    maxDiscount: [null as number | null],
    minBillAmount: [null as number | null],
    startsAt: [`${localDate()}T00:00`, Validators.required],
    endsAt: ['', Validators.required],
    windowStart: [''],
    windowEnd: [''],
    weekdays: this.fb.array(WEEKDAYS.map(() => new FormControl(true, { nonNullable: true }))),
    priceLevels: this.fb.array(PRICE_LEVELS.map((l) => new FormControl(l === DEFAULT_PRICE_LEVEL, { nonNullable: true }))),
    allBranches: [true],
    allowBelowCost: [false],
  });
  private readonly value = toSignal(this.form.valueChanges, { initialValue: this.form.getRawValue() });

  readonly targets = signal<OfferTarget[]>([]);
  readonly branchIds = signal<string[]>([]);
  private readonly partsChanged = signal(false);
  readonly original = signal<OfferDetail | null>(null);
  readonly loading = signal(!!this.id);
  readonly loadError = signal<string | null>(null);
  readonly saving = signal<'draft' | 'submit' | null>(null);
  readonly serverError = signal<string | null>(null);
  readonly errors = signal<Record<string, string>>({});
  private saved = false;

  /** Mirrors the server: the right company-wide and membership of every branch (R5a-D15). The server decides; this only shapes the form. */
  readonly companyUser = computed(() => this.context.accessScope() === 'CompanyWide' && this.context.companyPermissions().has('Offers.Manage'));
  /** The branch a branch offer belongs to; null = a company offer. */
  readonly ownerBranch = computed(() => {
    const o = this.original();
    if (o) return o.offer.branch?.name ?? null;
    return this.companyUser() ? null : (this.context.workingBranch()?.name ?? 'your branch');
  });
  readonly branches = this.context.allowedBranches;
  readonly kind = computed(() => this.value().kind ?? 'LinePercent');
  readonly percent = computed(() => isPercent(this.kind()));
  readonly line = computed(() => isLineOffer(this.kind()));

  readonly canSubmit = computed(() => {
    const o = this.original();
    return !o || o.offer.status === 'Draft' || o.offer.status === 'Rejected';
  });
  /** An approved branch offer waits for the company again once its terms change, unless this user may approve. */
  readonly needsApprovalAgain = computed(() => {
    const o = this.original()?.offer;
    return !!o?.branch && ['Active', 'Scheduled', 'Expired', 'Paused'].includes(o.status) && !(this.companyUser() && this.context.companyPermissions().has('Offers.Approve'));
  });

  readonly summary = computed(() => {
    const v = this.value();
    if (!v.value || !v.startsAt || !v.endsAt || (this.line() ? this.targets().length === 0 : !v.minBillAmount)) return 'Enter the discount, what it applies to and the dates to read the offer here.';
    const terms = {
      kind: this.kind(), value: v.value ?? 0, maxDiscount: this.percent() ? (v.maxDiscount ?? null) : null, minBillAmount: v.minBillAmount ?? null, targets: this.targets(),
      startsAt: v.startsAt ?? '', endsAt: v.endsAt ?? '', weekdays: this.mask(), windowStart: v.windowStart || null, windowEnd: v.windowEnd || null,
      priceLevels: PRICE_LEVELS.filter((_, i) => v.priceLevels?.[i]),
    };
    const owner = this.ownerBranch();
    const where = owner ? `${owner} only` : v.allBranches ? 'all branches' : this.branches().filter((b) => this.branchIds().includes(b.id)).map((b) => b.name).join(', ') || '…';
    return `${discountText(terms)} on ${appliesToText(terms) || '…'}. ${daysText(terms)}, from ${wallTime(terms.startsAt)} to ${wallTime(terms.endsAt)}. For ${where}, ${levelsText(terms.priceLevels, this.levels()) || '…'} customers.`;
  });

  hasUnsavedChanges(): boolean {
    return !this.saved && (this.form.dirty || this.partsChanged());
  }

  ngOnInit(): void {
    this.priceLevels.list().subscribe({ next: (l) => this.levels.set(l), error: () => undefined });
    if (!this.id) return;
    this.service.get(this.id).subscribe({
      next: (d) => {
        this.fill(d);
        this.loading.set(false);
      },
      error: (err) => {
        this.loadError.set(problemMessage(toProblem(err)));
        this.loading.set(false);
      },
    });
  }

  private fill(d: OfferDetail): void {
    const o = d.offer;
    this.original.set(d);
    this.targets.set(o.targets);
    this.branchIds.set(o.branches.map((b) => b.id));
    this.form.reset({
      name: o.name, description: d.description ?? '', kind: o.kind, value: o.value, maxDiscount: o.maxDiscount, minBillAmount: o.minBillAmount,
      // The inputs take minutes; seconds are never entered.
      startsAt: o.startsAt.slice(0, 16), endsAt: o.endsAt.slice(0, 16), windowStart: o.windowStart?.slice(0, 5) ?? '', windowEnd: o.windowEnd?.slice(0, 5) ?? '',
      weekdays: WEEKDAYS.map((_, i) => (o.weekdays & (1 << i)) !== 0), priceLevels: PRICE_LEVELS.map((l) => o.priceLevels.includes(l)), allBranches: o.allBranches, allowBelowCost: d.allowBelowCost,
    });
    this.partsChanged.set(false);
  }

  onTargets(targets: OfferTarget[]): void {
    this.targets.set(targets);
    this.partsChanged.set(true);
    this.clearError('targets');
  }

  toggleBranch(id: string): void {
    this.branchIds.update((all) => (all.includes(id) ? all.filter((x) => x !== id) : [...all, id]));
    this.partsChanged.set(true);
    this.clearError('branchIds');
  }

  /** Categories cannot carry a flat amount, and a flat amount needs a unit: what no longer fits the type is dropped. */
  onKind(): void {
    const kind = this.form.controls.kind.value;
    this.targets.update((all) => (kind === 'LineAmount' ? all.filter((t) => t.productUnitId) : isLineOffer(kind) ? all : []));
    this.errors.set({});
  }

  private clearError(field: string): void {
    this.errors.update(({ [field]: _, ...rest }) => rest);
  }

  private mask(): number {
    return (this.value().weekdays ?? []).reduce((m, on, i) => (on ? m | (1 << i) : m), 0);
  }

  /** The checks a user can fix without asking the server; the server repeats all of them. */
  private validate(): Record<string, string> {
    const v = this.form.getRawValue();
    const e: Record<string, string> = {};
    if (!v.name.trim()) e['name'] = 'Give the offer a name.';
    if (!v.value || v.value <= 0) e['value'] = 'Enter a discount above zero.';
    else if (this.percent() && v.value > 100) e['value'] = 'The percent cannot be more than 100.';
    if (this.percent() && v.maxDiscount !== null && v.maxDiscount <= 0) e['maxDiscount'] = 'Enter an amount above zero, or leave it empty.';
    if (!this.line() && (!v.minBillAmount || v.minBillAmount <= 0)) e['minBillAmount'] = 'Enter the minimum bill amount.';
    if (this.line() && this.targets().length === 0) e['targets'] = 'Choose at least one item or category.';
    if (!v.startsAt) e['startsAt'] = 'Enter when the offer starts.';
    if (!v.endsAt) e['endsAt'] = 'Enter when the offer ends.';
    else if (v.startsAt && v.endsAt <= v.startsAt) e['endsAt'] = 'The end must be after the start.';
    if (!!v.windowStart !== !!v.windowEnd) e['windowEnd'] = 'Give both the daily start and end time, or neither.';
    if (this.mask() === 0) e['weekdays'] = 'Choose at least one day.';
    if (!v.priceLevels.some((on) => on)) e['priceLevels'] = 'Choose at least one price level.';
    if (!this.ownerBranch() && !v.allBranches && this.branchIds().length === 0) e['branchIds'] = 'Choose at least one branch.';
    return e;
  }

  private request(): SaveOfferRequest {
    const v = this.form.getRawValue();
    const company = !this.ownerBranch();
    return {
      name: v.name.trim(), description: v.description.trim() || null, kind: v.kind, value: v.value!, maxDiscount: this.percent() ? v.maxDiscount : null, minBillAmount: this.line() ? null : v.minBillAmount,
      startsAt: v.startsAt, endsAt: v.endsAt, weekdays: this.mask() || EVERY_DAY, windowStart: v.windowStart || null, windowEnd: v.windowEnd || null,
      priceLevels: PRICE_LEVELS.filter((_, i) => v.priceLevels[i]),
      targets: this.line() ? this.targets().map(({ targetType, productId, productUnitId, categoryId, subcategoryId }) => ({ targetType, productId, productUnitId, categoryId, subcategoryId })) : [],
      allBranches: company && v.allBranches, branchIds: company && !v.allBranches ? this.branchIds() : [], allowBelowCost: company && v.allowBelowCost,
      ...(this.original() ? { version: this.original()!.offer.version } : {}),
    };
  }

  save(andSubmit: boolean): void {
    if (this.saving()) return;
    this.serverError.set(null);
    const errors = this.validate();
    this.errors.set(errors);
    if (Object.keys(errors).length > 0) {
      this.serverError.set('Check the highlighted fields.');
      return;
    }
    this.saving.set(andSubmit ? 'submit' : 'draft');
    const request = this.request();
    const current = this.original();
    (current ? this.service.update(current.offer.id, request) : this.service.create(request)).subscribe({
      next: (d) => {
        if (!andSubmit) {
          this.done(d, d.offer.status === 'Pending' && current?.offer.status !== 'Pending' ? 'Saved. The company must approve the change before it applies again.' : 'Offer saved.');
          return;
        }
        this.service.command(d.offer.id, 'submit', d.offer.version).subscribe({
          next: (s) => this.done(s, s.offer.status === 'Pending' ? 'Sent to the company for approval.' : 'The offer is live from its start time.'),
          // The offer itself is saved: show it with its buttons rather than creating it twice on a second try.
          error: (err) => {
            this.done(d, 'Saved as a draft.');
            this.toast.show(`It could not be submitted: ${problemMessage(toProblem(err))}`);
          },
        });
      },
      error: (err) => {
        this.saving.set(null);
        const problem = toProblem(err);
        const fields = Object.fromEntries(Object.entries(problem?.errors ?? {}).map(([k, m]) => [k.charAt(0).toLowerCase() + k.slice(1), m.join(' ')]));
        this.errors.set(fields);
        this.serverError.set(problem?.status === 409 ? 'Someone else changed this offer. Open it again to see the new version, then make your change.' : problemMessage(problem));
      },
    });
  }

  private done(d: OfferDetail, message: string): void {
    this.saving.set(null);
    this.saved = true;
    this.toast.show(message);
    this.router.navigate(['/sales/offers', d.offer.id]);
  }
}
