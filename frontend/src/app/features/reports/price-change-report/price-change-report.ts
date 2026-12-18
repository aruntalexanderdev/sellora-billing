import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { AuthService } from '../../../core/auth/auth.service';
import { problemText } from '../../../shared/scope/problem-text';
import { toLocalDate } from '../../../shared/dates/local-date';
import { PriceLevelsService, levelName, type PriceLevel, type PriceLevelOption } from '../../../shared/pricing/price-levels';
import { CategoryFilter } from '../../../shared/product-categories/category-filter';
import { LoadError } from '../../../shared/scope/load-error';
import { injectBranchColumnVisible } from '../../../shared/scope/list-scope';
import { ScopeFilters } from '../../../shared/scope/scope-filters';
import { UiDataTable } from '../../../shared/ui/data-table/data-table';
import type { DataTableColumn, DataTableRow, DataTableState } from '../../../shared/ui/data-table/data-table.types';
import { formatMrp } from '../../../shared/units/mrp';
import { UsersService } from '../../administration/users/users.service';
import type { UserListItem } from '../../administration/users/users.models';
import { MAX_REPORT_DAYS, SOURCE_FILTER_OPTIONS, rangeHint, sourceLabel } from '../../inventory/margin-tools/margin-tools.helpers';
import type { PriceChangeRow, PriceChangeSource } from '../../inventory/margin-tools/margin-tools.models';
import { ReportsService } from '../reports.service';

const PAGE_SIZE = 20;
const USER_PERMISSIONS = ['Users.View', 'Branch.Users.View'];

/** Default range: the last 30 days (the server allows at most 92, R3c-DQ7). */
export function defaultRange(now: Date = new Date()): { from: string; to: string } {
  const from = new Date(now);
  from.setDate(from.getDate() - 29);
  return { from: toLocalDate(from), to: toLocalDate(now) };
}

/** R3c: every selling-price change (replacement or clear), newest first. Needs Inventory.Price. */
@Component({
  selector: 'app-price-change-report',
  standalone: true,
  imports: [UiDataTable, ScopeFilters, LoadError, CategoryFilter],
  templateUrl: './price-change-report.html',
  styleUrl: '../report-list.scss',
})
export class PriceChangeReport implements OnInit {
  private readonly reportsService = inject(ReportsService);
  private readonly usersService = inject(UsersService);
  private readonly auth = inject(AuthService);
  private readonly route = inject(ActivatedRoute);
  private readonly levelsService = inject(PriceLevelsService);

  readonly maxDays = MAX_REPORT_DAYS;
  readonly sourceOptions = SOURCE_FILTER_OPTIONS;
  readonly showBranch = injectBranchColumnVisible();
  readonly levels = signal<PriceLevelOption[]>(PriceLevelsService.fallback());

  readonly dateFrom = signal(defaultRange().from);
  readonly dateTo = signal(defaultRange().to);
  readonly level = signal<PriceLevel | ''>('');
  readonly scope = signal<'company' | 'branch' | ''>('');
  readonly source = signal<PriceChangeSource | ''>('');
  readonly branchId = signal<string | null>(null);
  readonly userId = signal('');
  readonly batchId = signal('');
  readonly categoryId = signal<string | null>(null);
  readonly subcategoryId = signal<string | null>(null);
  readonly users = signal<UserListItem[]>([]);
  readonly page = signal(1);
  readonly state = signal<DataTableState>('loading');
  readonly errorMessage = signal<string | null>(null);
  readonly items = signal<PriceChangeRow[]>([]);
  readonly total = signal(0);

  readonly rangeHint = computed(() => rangeHint(this.dateFrom(), this.dateTo()));
  readonly hasMore = computed(() => this.page() * PAGE_SIZE < this.total());
  readonly canFilterUsers = computed(() => this.users().length > 0);

  readonly cols = computed<DataTableColumn[]>(() => [
    { label: 'When', align: 'left' },
    { label: 'User', align: 'left' },
    { label: 'Product', align: 'left' },
    { label: 'Unit', align: 'left' },
    { label: 'Level', align: 'left' },
    { label: 'Scope', align: 'left' },
    { label: 'Old price', align: 'right' },
    { label: 'New price', align: 'right' },
    { label: 'Change', align: 'right' },
    { label: 'Source', align: 'left' },
    { label: 'Reason', align: 'left' },
  ]);

  readonly rows = computed<DataTableRow[]>(() =>
    this.items().map((r) => ({
      cells: [
        { kind: 'text', text: r.changedAt.replace('T', ' ').slice(0, 16), color: 'var(--color-text-muted)' },
        { kind: 'text', text: r.userName || '—' },
        { kind: 'text', text: r.productName, sub: r.productSku, weight: '600' },
        { kind: 'text', text: r.unitLabel, color: 'var(--color-text-muted)' },
        { kind: 'text', text: levelName(this.levels(), r.level) },
        { kind: 'text', text: r.scope === 'Branch' || r.branchId ? (r.branchName ?? 'Branch') : 'Company' },
        { kind: 'text', text: formatMrp(r.oldPrice), align: 'right' },
        r.cleared
          ? { kind: 'badge', text: 'Cleared', tone: 'warn', align: 'right' }
          : { kind: 'text', text: formatMrp(r.newPrice), align: 'right', weight: '650' },
        { kind: 'text', text: r.changePercent == null ? '—' : `${r.changePercent}%`, align: 'right' },
        { kind: 'text', text: sourceLabel(r.source), sub: r.batchId ? 'Bulk run' : undefined },
        { kind: 'text', text: r.reason ?? '—', color: 'var(--color-text-muted)', wrap: 'normal' },
      ],
    })),
  );

  ngOnInit(): void {
    this.levelsService.list().subscribe({ next: (l) => this.levels.set(l), error: () => undefined });
    if (this.auth.hasAnyPermission(USER_PERMISSIONS)) {
      this.usersService.list({ pageSize: 100 }).subscribe({ next: (res) => this.users.set(res.items), error: () => this.users.set([]) });
    }
    const batch = this.route.snapshot.queryParamMap.get('batchId');
    if (batch) this.batchId.set(batch);
    this.load();
  }

  setFrom(v: string): void { this.dateFrom.set(v); this.reload(); }
  setTo(v: string): void { this.dateTo.set(v); this.reload(); }
  setLevel(v: string): void { this.level.set(v as PriceLevel | ''); this.reload(); }
  setScope(v: string): void { this.scope.set(v as 'company' | 'branch' | ''); this.reload(); }
  setSource(v: string): void { this.source.set(v as PriceChangeSource | ''); this.reload(); }
  setUser(v: string): void { this.userId.set(v); this.reload(); }
  setBatch(v: string): void { this.batchId.set(v.trim()); this.reload(); }
  onBranch(v: string | null): void { this.branchId.set(v); this.reload(); }
  onCategory(): void { this.reload(); }
  onPageChange(p: number): void { this.page.set(p); this.load(); }
  retry(): void { this.load(); }

  private reload(): void {
    this.page.set(1);
    this.load();
  }

  private load(): void {
    this.errorMessage.set(null);
    if (!this.dateFrom() || !this.dateTo()) {
      this.items.set([]);
      this.total.set(0);
      this.errorMessage.set('Choose a start and an end date.');
      this.state.set('ready');
      return;
    }
    const hint = this.rangeHint();
    if (hint) {
      this.errorMessage.set(hint);
      this.state.set('ready');
      return;
    }
    this.state.set('loading');
    this.reportsService
      .priceChanges({
        dateFrom: this.dateFrom(),
        dateTo: this.dateTo(),
        level: this.level() || null,
        priceScope: this.scope() || null,
        source: this.source() || null,
        branchId: this.branchId(),
        userId: this.userId() || null,
        batchId: this.batchId() || null,
        categoryId: this.categoryId(),
        subcategoryId: this.subcategoryId(),
        page: this.page(),
        pageSize: PAGE_SIZE,
      })
      .subscribe({
        next: (res) => {
          this.items.set(res.items);
          this.total.set(res.total);
          this.state.set('ready');
        },
        error: (err) => {
          this.errorMessage.set(problemText(err, 'Could not load this report.'));
          this.state.set('error');
        },
      });
  }
}
