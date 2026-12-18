import { formatMrp } from '../../../../shared/units/mrp';
import { problemMessage, toProblem } from '../../../../core/http/api-errors';
import { DatePipe } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { ContextService } from '../../../../core/context/context.service';
import { ConfirmDialogService } from '../../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { PriceLevelsService, canClearPrice, levelName, priceSourceLabel, type PriceLevel, type PriceLevelOption } from '../../../../shared/pricing/price-levels';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { PricingService } from '../pricing.service';
import type { PricingProductGroup, PricingRow, SellingPriceHistoryEntry } from '../pricing.models';

const INR = (n: number) => '₹' + n.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

/** Display a stored conversion factor as-is (no rounding to a fixed number of decimals). */
const FACTOR = (n: number) => n.toLocaleString('en-IN', { maximumFractionDigits: 10 });

/**
 * Groups pricing rows by product (first-seen product order from the server) and orders each
 * product's units by `sortOrder`, i.e. the configured unit hierarchy.
 */
export function groupPricingRows(rows: readonly PricingRow[]): PricingProductGroup[] {
  const groups = new Map<string, PricingProductGroup>();
  for (const row of rows) {
    let group = groups.get(row.productId);
    if (!group) {
      group = { productId: row.productId, productSku: row.productSku, productName: row.productName, rows: [] };
      groups.set(row.productId, group);
    }
    group.rows.push(row);
  }
  for (const group of groups.values()) {
    group.rows.sort((a, b) => a.sortOrder - b.sortOrder);
  }
  return [...groups.values()];
}

/**
 * Ordered scopes to try when the pricing page opens ('' = company): the working branch when Inventory.Price is held there,
 * else the company scope when it is editable, then the remaining branches in order.
 */
export function startingScopes(o: { workingBranchId: string | null; holdsPriceAtWorkingBranch: boolean; canEditCompany: boolean; branchIds: readonly string[] }): string[] {
  const out: string[] = [];
  if (o.workingBranchId && o.holdsPriceAtWorkingBranch) out.push(o.workingBranchId);
  if (o.canEditCompany) out.push('');
  for (const id of o.branchIds) if (!out.includes(id)) out.push(id);
  return out;
}

@Component({
  selector: 'app-pricing-page',
  standalone: true,
  imports: [DatePipe, RouterLink],
  templateUrl: './pricing-page.html',
  styleUrl: './pricing-page.scss',
})
export class PricingPage implements OnInit {
  private readonly pricingService = inject(PricingService);
  private readonly toast = inject(ToastService);
  private readonly route = inject(ActivatedRoute);
  private readonly context = inject(ContextService);
  private readonly confirm = inject(ConfirmDialogService);
  private readonly levelsService = inject(PriceLevelsService);

  readonly INR = INR;
  readonly FACTOR = FACTOR;
  readonly search = signal('');
  readonly rows = signal<PricingRow[]>([]);
  readonly groups = computed(() => groupPricingRows(this.rows()));
  readonly loading = signal(true);
  readonly savingUnitId = signal<string | null>(null);

  /** R3b: the level and scope the grid is shown for. '' = company prices, else a branch id. */
  readonly levels = signal<PriceLevelOption[]>(PriceLevelsService.fallback());
  readonly level = signal<PriceLevel>('Retail');
  readonly scopeId = signal<string>('');
  readonly branches = computed(() => this.context.allowedBranches());
  /** Company prices are visible to users holding Inventory.Price company-level. */
  readonly canCompany = computed(() => this.context.canCompanyView('Inventory.Price'));
  /** DQ1: company prices are edited only by all-branch members holding Inventory.Price company-level. */
  readonly canEditCompany = computed(() => this.canCompany() && this.context.accessScope() === 'CompanyWide');
  /** Company scope needs the DQ1 rule; a branch scope is checked per branch by the server (403/400 are shown). */
  readonly canEdit = computed(() => (this.scopeId() ? true : this.canEditCompany()));
  readonly scopeIsBranch = computed(() => this.scopeId() !== '');
  readonly levelLabel = computed(() => levelName(this.levels(), this.level()));
  readonly scopeLabel = computed(() => {
    const id = this.scopeId();
    return id ? (this.branches().find((b) => b.id === id)?.name ?? 'Branch') : 'Company';
  });
  readonly sourceLabel = (row: PricingRow): string => priceSourceLabel(this.levels(), row.effectiveLevel, row.effectiveScope);
  readonly canClear = (row: PricingRow): boolean =>
    this.canEdit() && row.currentPrice != null && canClearPrice(this.level(), this.scopeId() || null);

  readonly historyRow = signal<PricingRow | null>(null);
  readonly historyLevel = signal<PriceLevel | ''>('');
  readonly historyAllScopes = signal(false);
  readonly historyEntries = signal<SellingPriceHistoryEntry[]>([]);
  readonly historyLoading = signal(false);

  ngOnInit(): void {
    const preselect = this.route.snapshot.queryParamMap.get('search');
    if (preselect) this.search.set(preselect);
    this.levelsService.list().subscribe({ next: (l) => this.levels.set(l), error: () => undefined });
    // Start at the first scope the user can use (the client only knows the working branch's permissions;
    // a 403 on the first load moves on to the next candidate).
    this.startCandidates = startingScopes({
      workingBranchId: this.context.workingBranch()?.id ?? null,
      holdsPriceAtWorkingBranch: this.context.hasPermission('Inventory.Price'),
      canEditCompany: this.canEditCompany(),
      branchIds: this.branches().map((b) => b.id),
    });
    this.scopeId.set(this.startCandidates.shift() ?? '');
    this.load();
  }

  private startCandidates: string[] = [];

  onLevelChange(event: Event): void {
    this.level.set((event.target as HTMLSelectElement).value as PriceLevel);
    this.load();
  }

  onScopeChange(event: Event): void {
    this.scopeId.set((event.target as HTMLSelectElement).value);
    this.load();
  }

  onSearch(event: Event): void {
    this.search.set((event.target as HTMLInputElement).value);
    this.load();
  }

  /** R3a (AC-21): the unit whose price was just saved; after the reload a warning shows when it is above the MRP. */
  private justSavedUnitId: string | null = null;
  readonly formatMrp = formatMrp;

  private load(): void {
    this.loading.set(true);
    this.pricingService.list(this.search(), this.level(), this.scopeId() || null).subscribe({
      next: (rows) => {
        this.startCandidates = [];
        this.rows.set(rows);
        const saved = rows.find((r) => r.productUnitId === this.justSavedUnitId);
        this.justSavedUnitId = null;
        if (saved?.aboveMrp) this.toast.warning(`${saved.productName} · ${saved.unitLabel}: the price is above the MRP (${formatMrp(saved.mrp)}). It was saved; the till will ask for a reason.`);
        this.loading.set(false);
      },
      error: (err) => {
        const next = this.startCandidates.shift();
        if (err?.status === 403 && next !== undefined) {
          this.scopeId.set(next);
          this.load();
          return;
        }
        this.startCandidates = [];
        this.loading.set(false);
      },
    });
  }

  onPriceChange(row: PricingRow, event: Event): void {
    const input = event.target as HTMLInputElement;
    const value = input.value === '' ? null : Number(input.value);
    this.savePrice(row, value, input);
  }

  /** Prefills and saves the server-suggested price (base price x factor). The user can still edit it afterwards. */
  applySuggested(row: PricingRow, input: HTMLInputElement): void {
    if (row.suggestedPrice === null) return;
    input.value = row.suggestedPrice.toString();
    this.savePrice(row, row.suggestedPrice, input);
  }

  async clear(row: PricingRow): Promise<void> {
    if (!this.canClear(row)) return;
    const ok = await this.confirm.ask({
      title: 'Clear price',
      body: `Remove the ${this.scopeLabel()} ${this.levelLabel()} price of ${row.productName} · ${row.unitLabel}? ${
        this.scopeIsBranch() ? 'This branch will use the company price again.' : 'Bills at this level fall back to Retail.'
      }`,
      confirmLabel: 'Clear price',
      destructive: true,
    });
    if (!ok) return;
    this.savingUnitId.set(row.productUnitId);
    this.pricingService.clearPrice(row.productUnitId, this.level(), this.scopeId() || null).subscribe({
      next: () => {
        this.savingUnitId.set(null);
        this.toast.show(`${row.productName} · ${row.unitLabel} price cleared.`);
        this.load();
      },
      error: (err) => {
        this.savingUnitId.set(null);
        this.toast.error(problemMessage(toProblem(err), 'Could not clear this price.'));
      },
    });
  }

  /** R3c: sets the markup rule's suggestion as the price, labelled `source: Rule` (same scope and permission gating as a typed price). */
  applyRule(row: PricingRow, input: HTMLInputElement): void {
    if (!this.canEdit() || row.rulePrice == null) return;
    input.value = row.rulePrice.toString();
    this.savePrice(row, row.rulePrice, input, 'Rule');
  }

  private savePrice(row: PricingRow, value: number | null, input: HTMLInputElement, source?: 'Rule'): void {
    if (value === null || Number.isNaN(value) || value < 0) {
      this.toast.show('Enter a price of 0 or more.');
      input.value = row.currentPrice?.toString() ?? '';
      return;
    }
    if (value === row.currentPrice) return;

    this.savingUnitId.set(row.productUnitId);
    const save = source
      ? this.pricingService.setPrice(row.productUnitId, value, this.level(), this.scopeId() || null, source)
      : this.pricingService.setPrice(row.productUnitId, value, this.level(), this.scopeId() || null);
    save.subscribe({
      next: () => {
        this.savingUnitId.set(null);
        this.toast.show(`${row.productName} · ${row.unitLabel} price updated to ${INR(value)}${source ? ' (markup rule)' : ''}.`);
        this.justSavedUnitId = row.productUnitId;
        this.load();
      },
      error: (err) => {
        this.savingUnitId.set(null);
        this.toast.error(problemMessage(toProblem(err), 'Could not update this price.'));
        input.value = row.currentPrice?.toString() ?? '';
      },
    });
  }

  viewHistory(row: PricingRow): void {
    this.historyRow.set(row);
    this.historyLevel.set('');
    this.historyAllScopes.set(false);
    this.loadHistory();
  }

  onHistoryLevel(event: Event): void {
    this.historyLevel.set((event.target as HTMLSelectElement).value as PriceLevel | '');
    this.loadHistory();
  }

  onHistoryScope(event: Event): void {
    this.historyAllScopes.set((event.target as HTMLSelectElement).value === 'all');
    this.loadHistory();
  }

  private loadHistory(): void {
    const row = this.historyRow();
    if (!row) return;
    this.historyLoading.set(true);
    this.pricingService.history(row.productUnitId, { level: this.historyLevel() || null, branchId: this.scopeId() || null, all: this.historyAllScopes() }).subscribe({
      next: (entries) => {
        this.historyEntries.set(entries);
        this.historyLoading.set(false);
      },
      error: () => this.historyLoading.set(false),
    });
  }

  historyScopeLabel(entry: SellingPriceHistoryEntry): string {
    return entry.branchId ? (entry.branchName ?? 'Branch') : 'Company';
  }

  historyLevelLabel(entry: SellingPriceHistoryEntry): string {
    return levelName(this.levels(), entry.level ?? 'Retail');
  }

  closeHistory(): void {
    this.historyRow.set(null);
    this.historyEntries.set([]);
  }
}
