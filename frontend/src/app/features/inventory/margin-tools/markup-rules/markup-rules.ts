import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ContextService } from '../../../../core/context/context.service';
import { applyProblem, problemMessage, toProblem } from '../../../../core/http/api-errors';
import { PriceLevelsService, levelName, type PriceLevel, type PriceLevelOption } from '../../../../shared/pricing/price-levels';
import { ProductCategoriesService } from '../../../../shared/product-categories/product-categories.service';
import type { ProductCategory } from '../../../../shared/product-categories/product-categories.models';
import { UiBadge } from '../../../../shared/ui/badge/badge';
import { UiButton } from '../../../../shared/ui/button/button';
import { ConfirmDialogService } from '../../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { LoadError } from '../../../../shared/scope/load-error';
import { ROUNDING_DIRECTION_OPTIONS, ROUNDING_MODE_OPTIONS, roundingLabel } from '../margin-tools.helpers';
import type { MarkupRule, MarkupRoundingMode, RoundingDirection } from '../margin-tools.models';
import { MarkupRulesService } from '../markup-rules.service';

/** Server limit of a rule's markup (MarkupRuleService): 0 to 1000 with at most 4 decimals. */
export const MARKUP_MAX = 1000;

/**
 * R3c: markup rules per category / subcategory (and optional price level). View needs Inventory.Price; creating, editing and
 * deactivating needs company-level Inventory.Price held by an all-branch member (R3b-DQ1).
 */
@Component({
  selector: 'app-markup-rules',
  standalone: true,
  imports: [ReactiveFormsModule, UiBadge, UiButton, LoadError],
  templateUrl: './markup-rules.html',
  styleUrl: '../margin-tools.scss',
})
export class MarkupRules implements OnInit {
  private readonly fb = inject(FormBuilder);
  private readonly service = inject(MarkupRulesService);
  private readonly categoriesService = inject(ProductCategoriesService);
  private readonly levelsService = inject(PriceLevelsService);
  private readonly context = inject(ContextService);
  private readonly toast = inject(ToastService);
  private readonly confirm = inject(ConfirmDialogService);

  readonly roundingModes = ROUNDING_MODE_OPTIONS;
  readonly roundingDirections = ROUNDING_DIRECTION_OPTIONS;
  readonly roundingLabel = roundingLabel;

  readonly rules = signal<MarkupRule[]>([]);
  readonly categories = signal<ProductCategory[]>([]);
  readonly levels = signal<PriceLevelOption[]>(PriceLevelsService.fallback());
  readonly loading = signal(true);
  readonly loadError = signal<string | null>(null);
  readonly saving = signal(false);
  readonly serverError = signal<string | null>(null);
  readonly showInactive = signal(false);
  readonly filterCategoryId = signal('');
  /** null = form closed; '' = creating; else the id being edited. */
  readonly editingId = signal<string | null>(null);

  /** DQ1: only all-branch members holding Inventory.Price company-level write rules. */
  readonly canEdit = computed(() => this.context.canCompanyView('Inventory.Price') && this.context.accessScope() === 'CompanyWide');
  readonly formOpen = computed(() => this.editingId() !== null);
  readonly isEditing = computed(() => !!this.editingId());

  readonly form = this.fb.nonNullable.group({
    categoryId: ['', Validators.required],
    subcategoryId: [''],
    priceLevel: [''],
    markupPercent: [null as number | null, [Validators.required, Validators.min(0), Validators.max(MARKUP_MAX)]],
    roundingMode: ['None' as MarkupRoundingMode],
    roundingDirection: ['Nearest' as RoundingDirection],
  });

  private readonly categoryValue = signal('');
  readonly subcategoryOptions = computed(() => this.categories().find((c) => c.id === this.categoryValue())?.subcategories.filter((s) => s.isActive) ?? []);
  readonly activeCategories = computed(() => this.categories().filter((c) => c.isActive));

  readonly levelLabel = (level: PriceLevel | null): string => (level ? levelName(this.levels(), level) : 'All levels');

  ngOnInit(): void {
    this.levelsService.list().subscribe({ next: (l) => this.levels.set(l), error: () => undefined });
    this.categoriesService.list(true).subscribe({ next: (c) => this.categories.set(c), error: () => undefined });
    this.form.controls.categoryId.valueChanges.subscribe((id) => {
      this.categoryValue.set(id);
      this.form.controls.subcategoryId.setValue('');
    });
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.loadError.set(null);
    this.service.list({ categoryId: this.filterCategoryId() || null, active: this.showInactive() ? null : true }).subscribe({
      next: (rules) => {
        this.rules.set(rules);
        this.loading.set(false);
      },
      error: (err) => {
        this.loadError.set(problemMessage(toProblem(err), 'Could not load the markup rules.'));
        this.loading.set(false);
      },
    });
  }

  onFilterCategory(value: string): void {
    this.filterCategoryId.set(value);
    this.load();
  }

  onShowInactive(checked: boolean): void {
    this.showInactive.set(checked);
    this.load();
  }

  startAdd(): void {
    this.serverError.set(null);
    this.editingId.set('');
    this.categoryValue.set('');
    this.form.reset({ categoryId: '', subcategoryId: '', priceLevel: '', markupPercent: null, roundingMode: 'None', roundingDirection: 'Nearest' }, { emitEvent: false });
    this.form.controls.categoryId.enable({ emitEvent: false });
    this.form.controls.subcategoryId.enable();
    this.form.controls.priceLevel.enable();
  }

  startEdit(rule: MarkupRule): void {
    this.serverError.set(null);
    this.editingId.set(rule.id);
    this.categoryValue.set(rule.categoryId);
    this.form.reset({
      categoryId: rule.categoryId,
      subcategoryId: rule.subcategoryId ?? '',
      priceLevel: rule.priceLevel ?? '',
      markupPercent: rule.markupPercent,
      roundingMode: rule.roundingMode,
      roundingDirection: rule.roundingDirection,
    }, { emitEvent: false });
    // The key (category, subcategory, level) cannot change on an edit.
    this.form.controls.categoryId.disable({ emitEvent: false });
    this.form.controls.subcategoryId.disable({ emitEvent: false });
    this.form.controls.priceLevel.disable({ emitEvent: false });
  }

  cancel(): void {
    this.editingId.set(null);
    this.serverError.set(null);
  }

  submit(): void {
    if (this.saving() || !this.canEdit()) return;
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }
    const v = this.form.getRawValue();
    const request = {
      categoryId: v.categoryId,
      subcategoryId: v.subcategoryId || null,
      priceLevel: (v.priceLevel || null) as PriceLevel | null,
      markupPercent: Number(v.markupPercent),
      roundingMode: v.roundingMode,
      roundingDirection: v.roundingDirection,
    };
    const id = this.editingId();
    this.saving.set(true);
    this.serverError.set(null);
    (id ? this.service.update(id, request) : this.service.create(request)).subscribe({
      next: () => {
        this.saving.set(false);
        this.toast.show(id ? 'Markup rule updated.' : 'Markup rule added.');
        this.editingId.set(null);
        this.load();
      },
      error: (err) => {
        this.saving.set(false);
        this.serverError.set(applyProblem(this.form, toProblem(err)));
      },
    });
  }

  async deactivate(rule: MarkupRule): Promise<void> {
    if (!this.canEdit()) return;
    const ok = await this.confirm.ask({
      title: 'Deactivate markup rule',
      body: `Stop using the ${rule.markupPercent}% rule for ${rule.categoryName}${rule.subcategoryName ? ' · ' + rule.subcategoryName : ''}? Prices already set are not changed.`,
      confirmLabel: 'Deactivate',
      destructive: true,
    });
    if (!ok) return;
    this.service.deactivate(rule.id).subscribe({
      next: () => {
        this.toast.show('Markup rule deactivated.');
        this.load();
      },
      error: (err) => this.toast.error(problemMessage(toProblem(err), 'Could not deactivate this rule.')),
    });
  }
}
