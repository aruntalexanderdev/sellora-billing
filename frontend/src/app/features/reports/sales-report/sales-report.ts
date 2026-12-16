import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { ContextService } from '../../../core/context/context.service';
import { UiDataTable } from '../../../shared/ui/data-table/data-table';
import type { DataTableColumn, DataTableFilter, DataTableRow, DataTableState } from '../../../shared/ui/data-table/data-table.types';
import { problemMessage, toProblem } from '../../../core/http/api-errors';
import { LoadError } from '../../../shared/scope/load-error';
import { ScopeFilters } from '../../../shared/scope/scope-filters';
import { injectBranchColumnVisible, placeLabel } from '../../../shared/scope/list-scope';
import { ReportsService } from '../reports.service';
import type { PaymentMethod, SalesReportRow } from '../reports.models';
import { reportTaxKinds, reportTaxLabel } from '../purchase-report/purchase-report';
import { ReportPrintActions } from '../../print/report-print-actions';
import { UiCompanyViewToggle } from '../../../shared/ui/company-view-toggle/company-view-toggle';

const HEAD_COLS: DataTableColumn[] = [
  { label: 'Invoice', align: 'left' },
  { label: 'Date', align: 'left' },
  { label: 'Customer', align: 'left' },
  { label: 'Subtotal', align: 'right' },
  { label: 'Discount', align: 'right' },
  { label: 'Taxable', align: 'right' },
  { label: 'Tax', align: 'right' },
];
const TAIL_COLS: DataTableColumn[] = [
  { label: 'Total', align: 'right' },
  { label: 'Paid', align: 'right' },
  { label: 'Due', align: 'right' },
];

const INR = (n: number) => '₹' + Math.round(n).toLocaleString('en-IN');
const ALL = 'All';
const PAGE_SIZE = 20;

@Component({
  selector: 'app-sales-report',
  standalone: true,
  imports: [ReportPrintActions, UiCompanyViewToggle, UiDataTable, ScopeFilters, LoadError],
  templateUrl: './sales-report.html',
  styleUrl: '../report-list.scss',
})
export class SalesReport implements OnInit {
  private readonly reportsService = inject(ReportsService);

  readonly showBranch = injectBranchColumnVisible();
  readonly taxKinds = computed(() => reportTaxKinds(this.items()));
  readonly cols = computed<DataTableColumn[]>(() => [
    ...HEAD_COLS,
    ...this.taxKinds().map((k) => ({ label: reportTaxLabel(k), align: 'right' as const })),
    ...TAIL_COLS,
    ...(this.showBranch() ? [{ label: 'Branch', align: 'left' as const }] : []),
  ]);
  readonly branchId = signal<string | null>(null);
  readonly errorMessage = signal<string | null>(null);
  readonly search = signal('');
  readonly paymentMethod = signal<'All' | PaymentMethod>(ALL);
  readonly dateFrom = signal('');
  readonly dateTo = signal('');
  readonly page = signal(1);
  readonly state = signal<DataTableState>('loading');
  readonly items = signal<SalesReportRow[]>([]);
  readonly total = signal(0);

  /** Screen filters handed to the print/PDF endpoints (no paging). */
  readonly printQuery = computed<Record<string, string | null | undefined>>(() => ({
    search: this.search(),
    paymentMethod: this.paymentMethod() === ALL ? undefined : this.paymentMethod(),
    branchId: this.branchId(),
    dateFrom: this.dateFrom(),
    dateTo: this.dateTo(),
  }));
  readonly hasDateFilter = computed(() => !!this.dateFrom() || !!this.dateTo());
  readonly hasMore = computed(() => this.page() * PAGE_SIZE < this.total());
  readonly isPartialTotals = computed(() => this.page() > 1 || this.hasMore());

  readonly filters = computed<DataTableFilter[]>(() => [
    {
      value: this.paymentMethod(),
      options: [ALL, 'Cash', 'Upi', 'Card', 'Credit', 'BankTransfer'],
      onChange: (v) => this.onPaymentMethodChange(v as 'All' | PaymentMethod),
    },
  ]);

  private readonly context = inject(ContextService);

  /** R1b: Company view of a user limited to some branches: one totals bar per branch, never a total across them. */
  readonly perBranchTotals = signal(false);

  readonly totalGroups = computed(() => {
    const rows = this.items();
    if (!this.perBranchTotals()) return [{ label: null as string | null, totals: this.sum(rows) }];
    const byBranch = new Map<string, SalesReportRow[]>();
    for (const r of rows) {
      const key = r.branchCode ?? r.branchName ?? 'Branch';
      byBranch.set(key, [...(byBranch.get(key) ?? []), r]);
    }
    return [...byBranch.keys()].sort().map((label) => ({ label: label as string | null, totals: this.sum(byBranch.get(label)!) }));
  });

  private sum(rows: readonly SalesReportRow[]) {
    return {
      subtotal: rows.reduce((s, r) => s + r.subtotal, 0),
      tax: rows.reduce((s, r) => s + r.taxTotal, 0),
      discount: rows.reduce((s, r) => s + r.discountTotal, 0),
      grandTotal: rows.reduce((s, r) => s + r.grandTotal, 0),
      due: rows.reduce((s, r) => s + r.dueAmount, 0),
    };
  }

  readonly rows = computed<DataTableRow[]>(() =>
    this.items().map((s) => ({
      cells: [
        { kind: 'text', text: s.invoiceNo, weight: '600', color: s.status === 'Cancelled' ? 'var(--color-text-fainter)' : 'var(--color-text)' },
        { kind: 'text', text: s.invoiceDate, color: 'var(--color-text-muted)' },
        { kind: 'text', text: s.customerName },
        { kind: 'text', text: INR(s.subtotal), align: 'right', color: 'var(--color-text-muted)' },
        { kind: 'text', text: INR(s.discountTotal), align: 'right', color: 'var(--color-text-muted)' },
        { kind: 'text', text: INR(s.taxableTotal ?? s.subtotal - s.discountTotal), align: 'right', color: 'var(--color-text-muted)' },
        { kind: 'text', text: INR(s.taxTotal), align: 'right', color: 'var(--color-text-muted)' },
        ...this.taxKinds().map((k) => ({
          kind: 'text' as const,
          text: INR((s.taxByKind ?? []).filter((t) => t.kind === k).reduce((sum, t) => sum + t.taxAmount, 0)),
          align: 'right' as const,
          color: 'var(--color-text-muted)',
        })),
        { kind: 'text', text: INR(s.grandTotal), align: 'right', weight: '650' },
        { kind: 'text', text: INR(s.paidAmount), align: 'right', color: 'var(--color-text-muted)' },
        { kind: 'text', text: INR(s.dueAmount), align: 'right', color: s.dueAmount > 0 ? 'var(--color-danger)' : 'var(--color-text-muted)' },
        ...(this.showBranch() ? [{ kind: 'text' as const, text: placeLabel(s.branchCode, s.branchName), color: 'var(--color-text-muted)' }] : []),
      ],
    })),
  );

  ngOnInit(): void {
    this.load();
  }

  onSearch(value: string): void {
    this.search.set(value);
    this.page.set(1);
    this.load();
  }

  onPaymentMethodChange(value: 'All' | PaymentMethod): void {
    this.paymentMethod.set(value);
    this.page.set(1);
    this.load();
  }

  onDateFromChange(value: string): void {
    this.dateFrom.set(value);
    this.page.set(1);
    this.load();
  }

  onDateToChange(value: string): void {
    this.dateTo.set(value);
    this.page.set(1);
    this.load();
  }

  clearDates(): void {
    this.dateFrom.set('');
    this.dateTo.set('');
    this.page.set(1);
    this.load();
  }

  onBranchChange(value: string | null): void {
    this.branchId.set(value);
    this.page.set(1);
    this.load();
  }

  onPageChange(page: number): void {
    this.page.set(page);
    this.load();
  }

  onCompanyViewChange(): void {
    this.page.set(1);
    this.load();
  }

  retry(): void {
    this.load();
  }

  private load(): void {
    this.state.set('loading');
    this.errorMessage.set(null);
    const paymentMethod = this.paymentMethod();
    // R1b: the scope this request is sent with (the service adds scope=company from the same state).
    const perBranch = this.context.companyViewActive('Reports.Sales') && this.context.accessScope() !== 'CompanyWide';
    this.reportsService
      .sales({
        search: this.search(),
        paymentMethod: paymentMethod === ALL ? undefined : paymentMethod,
        branchId: this.branchId(),
        dateFrom: this.dateFrom() || undefined,
        dateTo: this.dateTo() || undefined,
        page: this.page(),
        pageSize: PAGE_SIZE,
      })
      .subscribe({
        next: (res) => {
          this.items.set(res.items);
          this.total.set(res.total);
          this.perBranchTotals.set(perBranch);
          this.state.set('ready');
        },
        error: (err) => {
          this.errorMessage.set(problemMessage(toProblem(err)));
          this.state.set('error');
        },
      });
  }
}
