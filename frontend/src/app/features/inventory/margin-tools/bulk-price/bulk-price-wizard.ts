import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { ContextService } from '../../../../core/context/context.service';
import { applyProblem, problemMessage, toProblem } from '../../../../core/http/api-errors';
import { CategoryFilter } from '../../../../shared/product-categories/category-filter';
import { PriceLevelsService, levelName, type PriceLevel, type PriceLevelOption } from '../../../../shared/pricing/price-levels';
import { problemText } from '../../../../shared/scope/problem-text';
import { UiButton } from '../../../../shared/ui/button/button';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { SuppliersService } from '../../../purchases/suppliers/suppliers.service';
import type { SupplierItem } from '../../../purchases/suppliers/suppliers.models';
import { formatMrp } from '../../../../shared/units/mrp';
import {
  LINE_STATUS_OPTIONS,
  METHOD_HINTS,
  METHOD_OPTIONS,
  ROUNDING_DIRECTION_OPTIONS,
  ROUNDING_MODE_OPTIONS,
  applyBlockedReason,
  buildPreviewRequest,
  countdownLabel,
  formatMoney,
  formatPercent,
  isExpired,
  lineStatusLabel,
  methodLabel,
  methodNeedsPercent,
  methodUsesRounding,
  percentError,
  resultSummary,
  validateSetup,
  type WizardStep,
} from '../margin-tools.helpers';
import type {
  BulkApplyResult,
  BulkBatch,
  BulkCounts,
  BulkFlags,
  BulkLine,
  BulkLineFlag,
  MarkupRoundingMode,
  PriceChangeLineStatus,
  PriceChangeMethod,
  RoundingDirection,
} from '../margin-tools.models';
import { BulkPriceService } from '../bulk-price.service';

export const BULK_PAGE_SIZE = 100;

/**
 * R3c bulk price update wizard (Inventory.Price). Step 1 builds a preview run (writes nothing), step 2 shows the paged preview
 * and applies it (with the below-cost acknowledgement when needed), step 3 shows the result summary. A previewed run can be
 * reopened with `?run=<batchId>`; an applied one opens straight on the result.
 */
@Component({
  selector: 'app-bulk-price-wizard',
  standalone: true,
  imports: [ReactiveFormsModule, RouterLink, CategoryFilter, UiButton],
  templateUrl: './bulk-price-wizard.html',
  styleUrl: '../margin-tools.scss',
})
export class BulkPriceWizard implements OnInit, OnDestroy {
  private readonly fb = inject(FormBuilder);
  private readonly service = inject(BulkPriceService);
  private readonly suppliersService = inject(SuppliersService);
  private readonly levelsService = inject(PriceLevelsService);
  private readonly context = inject(ContextService);
  private readonly route = inject(ActivatedRoute);
  private readonly toast = inject(ToastService);

  readonly methods = METHOD_OPTIONS;
  readonly roundingModes = ROUNDING_MODE_OPTIONS;
  readonly roundingDirections = ROUNDING_DIRECTION_OPTIONS;
  readonly statusOptions = LINE_STATUS_OPTIONS;
  readonly methodHints = METHOD_HINTS;
  readonly money = formatMoney;
  readonly pct = formatPercent;
  readonly mrp = formatMrp;
  readonly lineStatusLabel = lineStatusLabel;
  readonly methodLabel = methodLabel;

  readonly step = signal<WizardStep>('setup');
  readonly levels = signal<PriceLevelOption[]>(PriceLevelsService.fallback());
  readonly suppliers = signal<SupplierItem[]>([]);
  readonly categoryId = signal<string | null>(null);
  readonly subcategoryId = signal<string | null>(null);

  readonly branches = computed(() => this.context.allowedBranches());
  /** DQ1: company prices are written only by all-branch members holding Inventory.Price company-level. */
  readonly canEditCompany = computed(() => this.context.canCompanyView('Inventory.Price') && this.context.accessScope() === 'CompanyWide');

  readonly form = this.fb.nonNullable.group({
    level: ['Retail' as PriceLevel],
    scopeId: [''],
    method: ['OverCost' as PriceChangeMethod],
    percent: [null as number | null],
    roundingMode: ['None' as MarkupRoundingMode],
    roundingDirection: ['Nearest' as RoundingDirection],
    uncategorised: [false],
    supplierId: [''],
    search: [''],
    reason: ['', [Validators.required, Validators.maxLength(300)]],
  });

  private readonly methodValue = signal<PriceChangeMethod>('OverCost');
  private readonly roundingValue = signal<MarkupRoundingMode>('None');
  private readonly uncategorisedValue = signal(false);
  readonly needsPercent = computed(() => methodNeedsPercent(this.methodValue()));
  readonly usesRounding = computed(() => methodUsesRounding(this.methodValue()));
  readonly showDirection = computed(() => this.usesRounding() && this.roundingValue() !== 'None');
  readonly uncategorisedOn = this.uncategorisedValue.asReadonly();
  readonly methodHint = computed(() => METHOD_HINTS[this.methodValue()]);

  // ---- the run
  readonly working = signal(false);
  readonly bannerError = signal<string | null>(null);
  readonly batchId = signal<string | null>(null);
  readonly batch = signal<BulkBatch | null>(null);
  readonly expiresAt = signal('');
  readonly counts = signal<BulkCounts | null>(null);
  readonly flags = signal<BulkFlags | null>(null);
  readonly lines = signal<BulkLine[]>([]);
  readonly hasCapped = computed(() => this.lines().some((l) => l.cappedAtMrp));
  readonly total = signal(0);
  readonly page = signal(1);
  readonly linesLoading = signal(false);
  readonly statusFilter = signal<PriceChangeLineStatus | ''>('');
  readonly flagFilter = signal<BulkLineFlag | ''>('');
  readonly acknowledged = signal(false);
  readonly applying = signal(false);
  readonly result = signal<BulkApplyResult | null>(null);
  readonly expiredByServer = signal(false);

  private readonly now = signal(Date.now());
  private timer: ReturnType<typeof setInterval> | null = null;
  readonly countdown = computed(() => countdownLabel(this.expiresAt(), this.now()));
  readonly expired = computed(() => this.expiredByServer() || (!!this.expiresAt() && isExpired(this.expiresAt(), this.now())));
  readonly hasMore = computed(() => this.page() * BULK_PAGE_SIZE < this.total());
  readonly lastPage = computed(() => Math.max(1, Math.ceil(this.total() / BULK_PAGE_SIZE)));
  readonly applyBlocked = computed(() =>
    applyBlockedReason({
      flagsBelowCost: this.flags()?.belowCost ?? 0,
      acknowledged: this.acknowledged(),
      changed: this.counts()?.changed ?? 0,
      expired: this.expired(),
      applying: this.applying(),
    }),
  );
  /** The summary shown on the result step (a fresh apply, or the stored counts of an applied run). */
  readonly resultView = computed(() => {
    const r = this.result();
    if (r) return r;
    const c = this.counts();
    return c ? { applied: c.applied, stale: c.stale, unchanged: c.unchanged, skipped: c.skipped, failed: [] } : null;
  });
  readonly resultText = computed(() => {
    const r = this.resultView();
    const failedCount = this.result() ? this.result()!.failed.length : (this.counts()?.failed ?? 0);
    return r ? resultSummary({ ...r, failed: new Array(failedCount) }) : '';
  });
  readonly levelLabel = computed(() => levelName(this.levels(), this.form.controls.level.value));

  ngOnInit(): void {
    this.levelsService.list().subscribe({ next: (l) => this.levels.set(l), error: () => undefined });
    this.suppliersService.list({ pageSize: 100 }).subscribe({ next: (r) => this.suppliers.set(r.items.filter((s) => s.isActive)), error: () => this.suppliers.set([]) });
    // Start on a scope the user may write: company when DQ1 allows it, else the working branch (or the first branch).
    this.form.controls.scopeId.setValue(this.canEditCompany() ? '' : (this.context.workingBranch()?.id ?? this.branches()[0]?.id ?? ''));
    this.form.controls.method.valueChanges.subscribe((m) => this.methodValue.set(m));
    this.form.controls.roundingMode.valueChanges.subscribe((m) => this.roundingValue.set(m));
    this.form.controls.uncategorised.valueChanges.subscribe((u) => {
      this.uncategorisedValue.set(u);
      if (u) {
        this.categoryId.set(null);
        this.subcategoryId.set(null);
      }
    });
    const run = this.route.snapshot.queryParamMap.get('run');
    if (run) this.openRun(run);
  }

  ngOnDestroy(): void {
    this.stopTimer();
  }

  private startTimer(): void {
    this.stopTimer();
    this.now.set(Date.now());
    this.timer = setInterval(() => this.now.set(Date.now()), 1000);
  }

  private stopTimer(): void {
    if (this.timer) clearInterval(this.timer);
    this.timer = null;
  }

  percentMessage(): string | null {
    const c = this.form.controls.percent;
    if (c.errors?.['server']) return c.errors['server'] as string;
    return c.touched || this.bannerError() ? percentError(this.form.controls.method.value, c.value === null || (c.value as unknown) === '' ? null : Number(c.value)) : null;
  }

  private openRun(id: string): void {
    this.working.set(true);
    this.service.get(id).subscribe({
      next: (b) => {
        this.working.set(false);
        this.applyBatch(b);
        this.step.set(b.status === 'Applied' ? 'result' : 'preview');
        if (b.status === 'Expired') this.expiredByServer.set(true);
        else if (b.status !== 'Applied') this.startTimer();
        this.loadLines(1);
      },
      error: (err) => {
        this.working.set(false);
        this.bannerError.set(problemText(err, 'Could not open this run.'));
      },
    });
  }

  private applyBatch(b: BulkBatch): void {
    this.batchId.set(b.batchId);
    this.batch.set(b);
    this.expiresAt.set(b.expiresAt);
    this.counts.set(b.counts);
    this.flags.set(b.flags);
  }

  // ---- step 1: setup

  createPreview(): void {
    if (this.working()) return;
    this.bannerError.set(null);
    const v = this.form.getRawValue();
    const setup = { ...v, categoryId: this.categoryId(), subcategoryId: this.subcategoryId(), percent: v.percent === null || (v.percent as unknown) === '' ? null : Number(v.percent) };
    const errors = validateSetup(setup);
    this.form.markAllAsTouched();
    if (Object.keys(errors).length > 0) {
      this.bannerError.set(errors['filters'] ?? null);
      for (const [field, message] of Object.entries(errors)) {
        const control = this.form.get(field);
        control?.setErrors({ ...(control.errors ?? {}), server: message });
      }
      return;
    }
    this.working.set(true);
    this.service.preview(buildPreviewRequest(setup)).subscribe({
      next: (p) => {
        this.working.set(false);
        this.batchId.set(p.batchId);
        this.batch.set(null);
        this.expiresAt.set(p.expiresAt);
        this.counts.set(p.counts);
        this.flags.set(p.flags);
        this.lines.set(p.page.items);
        this.total.set(p.page.total);
        this.page.set(1);
        this.statusFilter.set('');
        this.flagFilter.set('');
        this.acknowledged.set(false);
        this.result.set(null);
        this.expiredByServer.set(false);
        this.step.set('preview');
        this.startTimer();
      },
      error: (err) => {
        this.working.set(false);
        // percent / reason / level map onto their controls; `filters` (run too large, nothing matches) lands in the banner.
        this.bannerError.set(applyProblem(this.form, toProblem(err)));
      },
    });
  }

  backToSetup(): void {
    this.stopTimer();
    this.step.set('setup');
    this.bannerError.set(null);
  }

  newRun(): void {
    this.stopTimer();
    this.batchId.set(null);
    this.batch.set(null);
    this.result.set(null);
    this.lines.set([]);
    this.counts.set(null);
    this.flags.set(null);
    this.expiresAt.set('');
    this.expiredByServer.set(false);
    this.acknowledged.set(false);
    this.step.set('setup');
    this.bannerError.set(null);
  }

  // ---- step 2: preview lines

  onStatusFilter(value: string): void {
    this.statusFilter.set(value as PriceChangeLineStatus | '');
    this.loadLines(1);
  }

  onFlagFilter(value: string): void {
    this.flagFilter.set(value as BulkLineFlag | '');
    this.loadLines(1);
  }

  loadLines(page: number): void {
    const id = this.batchId();
    if (!id) return;
    this.linesLoading.set(true);
    this.service.lines(id, { status: this.statusFilter() || null, flag: this.flagFilter() || null, page, pageSize: BULK_PAGE_SIZE }).subscribe({
      next: (res) => {
        this.lines.set(res.items);
        this.total.set(res.total);
        this.page.set(res.page || page);
        this.linesLoading.set(false);
      },
      error: (err) => {
        this.linesLoading.set(false);
        this.bannerError.set(problemText(err, 'Could not load the preview lines.'));
      },
    });
  }

  // ---- apply

  apply(): void {
    const id = this.batchId();
    if (!id || this.applyBlocked() || this.applying()) return;
    this.applying.set(true);
    this.bannerError.set(null);
    this.service.apply(id, { acknowledgeBelowCost: this.acknowledged() }).subscribe({
      next: (r) => {
        this.applying.set(false);
        this.result.set(r);
        this.stopTimer();
        this.step.set('result');
        this.toast.show(`Price update applied: ${resultSummary(r)}.`);
        this.statusFilter.set('');
        this.flagFilter.set('');
        this.service.get(id).subscribe({ next: (b) => this.applyBatch(b), error: () => undefined });
        this.loadLines(1);
      },
      error: (err) => {
        this.applying.set(false);
        const problem = toProblem(err);
        // An expired run answers 400 on batchId: the preview must be taken again.
        if (problem?.errors && Object.keys(problem.errors).some((k) => k.toLowerCase() === 'batchid')) this.expiredByServer.set(true);
        this.bannerError.set(problemMessage(problem, 'Could not apply this run.'));
      },
    });
  }

  lineStatusTone(s: PriceChangeLineStatus): string {
    return s === 'Applied' ? 'good' : s === 'Failed' || s === 'Stale' ? 'bad' : s === 'Skipped' ? 'warn' : '';
  }
}
