import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { problemText } from '../../../shared/scope/problem-text';
import { LoadError } from '../../../shared/scope/load-error';
import { injectBranchColumnVisible } from '../../../shared/scope/list-scope';
import { ScopeFilters } from '../../../shared/scope/scope-filters';
import { UiCompanyViewToggle } from '../../../shared/ui/company-view-toggle/company-view-toggle';
import { UiDataTable } from '../../../shared/ui/data-table/data-table';
import type { DataTableColumn, DataTableRow, DataTableState } from '../../../shared/ui/data-table/data-table.types';
import { formatQuantity } from '../../../shared/units/unit-conversion';
import { formatMoney } from '../../inventory/margin-tools/margin-tools.helpers';
import type { CostVarianceRow, CostVarianceSourceType } from '../../inventory/margin-tools/margin-tools.models';
import { ReportsService } from '../reports.service';

const PAGE_SIZE = 20;

export const VARIANCE_SOURCE_LABEL: Record<CostVarianceSourceType, string> = {
  LandedCost: 'Landed cost',
  LandedCostReversal: 'Landed cost reversal',
  PurchaseReturn: 'Purchase return',
  SalesReturn: 'Sales return',
  SaleCancellation: 'Sale cancellation',
};

/** R3c: landed-cost write-offs and return gaps with their total (Reports.Profit). COGS is never changed by them. */
@Component({
  selector: 'app-cost-variance-report',
  standalone: true,
  imports: [UiCompanyViewToggle, UiDataTable, ScopeFilters, LoadError],
  templateUrl: './cost-variance-report.html',
  styleUrl: '../report-list.scss',
})
export class CostVarianceReport implements OnInit {
  private readonly reportsService = inject(ReportsService);

  readonly money = formatMoney;
  readonly sourceTypes = Object.entries(VARIANCE_SOURCE_LABEL) as [CostVarianceSourceType, string][];
  readonly showBranch = injectBranchColumnVisible();
  readonly dateFrom = signal('');
  readonly dateTo = signal('');
  readonly branchId = signal<string | null>(null);
  readonly sourceType = signal<CostVarianceSourceType | ''>('');
  readonly page = signal(1);
  readonly state = signal<DataTableState>('loading');
  readonly errorMessage = signal<string | null>(null);
  readonly items = signal<CostVarianceRow[]>([]);
  readonly total = signal(0);
  readonly totalAmount = signal(0);
  readonly hasMore = computed(() => this.page() * PAGE_SIZE < this.total());

  readonly cols = computed<DataTableColumn[]>(() => [
    { label: 'Date', align: 'left' },
    ...(this.showBranch() ? [{ label: 'Branch', align: 'left' as const }] : []),
    { label: 'Source', align: 'left' },
    { label: 'Document', align: 'left' },
    { label: 'Product', align: 'left' },
    { label: 'Qty (base)', align: 'right' },
    { label: 'Amount', align: 'right' },
    { label: 'User', align: 'left' },
  ]);

  readonly rows = computed<DataTableRow[]>(() =>
    this.items().map((r) => ({
      cells: [
        { kind: 'text', text: r.occurredAt.replace('T', ' ').slice(0, 16), color: 'var(--color-text-muted)' },
        ...(this.showBranch() ? [{ kind: 'text' as const, text: r.branchName ?? r.branchCode ?? '', color: 'var(--color-text-muted)' }] : []),
        { kind: 'text', text: VARIANCE_SOURCE_LABEL[r.sourceType] ?? r.sourceType },
        { kind: 'text', text: r.sourceNo, weight: '600' },
        { kind: 'text', text: r.productName },
        { kind: 'text', text: formatQuantity(r.baseQty, 3), align: 'right' },
        { kind: 'text', text: formatMoney(r.amount), align: 'right', weight: '650' },
        { kind: 'text', text: r.userName },
      ],
    })),
  );

  ngOnInit(): void {
    this.load();
  }

  setFrom(v: string): void { this.dateFrom.set(v); this.reload(); }
  setTo(v: string): void { this.dateTo.set(v); this.reload(); }
  setSource(v: string): void { this.sourceType.set(v as CostVarianceSourceType | ''); this.reload(); }
  onBranch(v: string | null): void { this.branchId.set(v); this.reload(); }
  onCompanyView(): void { this.reload(); }
  onPageChange(p: number): void { this.page.set(p); this.load(); }
  retry(): void { this.load(); }

  private reload(): void {
    this.page.set(1);
    this.load();
  }

  private load(): void {
    this.state.set('loading');
    this.errorMessage.set(null);
    this.reportsService
      .costVariances({ dateFrom: this.dateFrom() || undefined, dateTo: this.dateTo() || undefined, branchId: this.branchId(), sourceType: this.sourceType() || null, page: this.page(), pageSize: PAGE_SIZE })
      .subscribe({
        next: (res) => {
          this.items.set(res.page.items);
          this.total.set(res.page.total);
          this.totalAmount.set(res.totalAmount);
          this.state.set('ready');
        },
        error: (err) => {
          this.errorMessage.set(problemText(err, 'Could not load this report.'));
          this.state.set('error');
        },
      });
  }
}
