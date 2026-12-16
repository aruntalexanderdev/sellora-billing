import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { AuthService } from '../../../core/auth/auth.service';
import { problemMessage, toProblem } from '../../../core/http/api-errors';
import { UiDataTable } from '../../../shared/ui/data-table/data-table';
import type { DataTableColumn, DataTableRow, DataTableState } from '../../../shared/ui/data-table/data-table.types';
import { LoadError } from '../../../shared/scope/load-error';
import { ScopeFilters } from '../../../shared/scope/scope-filters';
import { injectBranchColumnVisible } from '../../../shared/scope/list-scope';
import { UiCompanyViewToggle } from '../../../shared/ui/company-view-toggle/company-view-toggle';
import { formatMrp } from '../../../shared/units/mrp';
import { formatQuantity } from '../../../shared/units/unit-conversion';
import { UsersService } from '../../administration/users/users.service';
import type { UserListItem } from '../../administration/users/users.models';
import { ReportsService } from '../reports.service';
import type { AboveMrpSalesRow } from '../reports.models';

const PAGE_SIZE = 20;
const USER_PERMISSIONS = ['Users.View', 'Branch.Users.View'];

/** R3a (D-O9): the exception report of sales lines saved above their MRP. */
@Component({
  selector: 'app-above-mrp-sales-report',
  standalone: true,
  imports: [UiCompanyViewToggle, UiDataTable, ScopeFilters, LoadError],
  templateUrl: './above-mrp-sales-report.html',
  styleUrl: '../report-list.scss',
})
export class AboveMrpSalesReport implements OnInit {
  private readonly reportsService = inject(ReportsService);
  private readonly usersService = inject(UsersService);
  private readonly auth = inject(AuthService);

  readonly showBranch = injectBranchColumnVisible();
  readonly cols = computed<DataTableColumn[]>(() => [
    { label: 'Invoice', align: 'left' },
    { label: 'Date', align: 'left' },
    ...(this.showBranch() ? [{ label: 'Branch', align: 'left' as const }] : []),
    { label: 'User', align: 'left' },
    { label: 'Product', align: 'left' },
    { label: 'Unit', align: 'left' },
    { label: 'Qty', align: 'right' },
    { label: 'MRP', align: 'right' },
    { label: 'Price', align: 'right' },
    { label: 'Excess / unit', align: 'right' },
    { label: 'Excess amount', align: 'right' },
    { label: 'Reason', align: 'left' },
  ]);

  readonly branchId = signal<string | null>(null);
  readonly userId = signal('');
  readonly users = signal<UserListItem[]>([]);
  readonly errorMessage = signal<string | null>(null);
  readonly search = signal('');
  readonly dateFrom = signal('');
  readonly dateTo = signal('');
  readonly page = signal(1);
  readonly state = signal<DataTableState>('loading');
  readonly items = signal<AboveMrpSalesRow[]>([]);
  readonly total = signal(0);

  readonly hasDateFilter = computed(() => !!this.dateFrom() || !!this.dateTo());
  readonly hasMore = computed(() => this.page() * PAGE_SIZE < this.total());
  /** The user list needs a users permission; without it the filter is hidden (the search box still finds invoices and products). */
  readonly canFilterUsers = computed(() => this.users().length > 0);

  readonly rows = computed<DataTableRow[]>(() =>
    this.items().map((r) => ({
      cells: [
        { kind: 'text', text: r.invoiceNo, weight: '600', color: r.status === 'Cancelled' ? 'var(--color-text-fainter)' : 'var(--color-text)', sub: r.status === 'Cancelled' ? 'Cancelled' : undefined },
        { kind: 'text', text: r.invoiceDate, color: 'var(--color-text-muted)' },
        ...(this.showBranch() ? [{ kind: 'text' as const, text: r.branchName, color: 'var(--color-text-muted)' }] : []),
        { kind: 'text', text: r.userName },
        { kind: 'text', text: r.productName },
        { kind: 'text', text: r.unitCode, color: 'var(--color-text-muted)' },
        { kind: 'text', text: formatQuantity(r.qty, 0), align: 'right' },
        { kind: 'text', text: formatMrp(r.mrp), align: 'right' },
        { kind: 'text', text: formatMrp(r.price), align: 'right' },
        { kind: 'text', text: formatMrp(r.excessPerUnit), align: 'right', color: 'var(--color-danger)' },
        { kind: 'text', text: formatMrp(r.excessAmount), align: 'right', weight: '650', color: 'var(--color-danger)' },
        { kind: 'text', text: r.reason ?? '—', color: 'var(--color-text-muted)', wrap: 'normal' },
      ],
    })),
  );

  ngOnInit(): void {
    if (this.auth.hasAnyPermission(USER_PERMISSIONS)) {
      this.usersService.list({ pageSize: 100 }).subscribe({ next: (res) => this.users.set(res.items), error: () => this.users.set([]) });
    }
    this.load();
  }

  onSearch(value: string): void {
    this.search.set(value);
    this.reload();
  }

  onDateFromChange(value: string): void {
    this.dateFrom.set(value);
    this.reload();
  }

  onDateToChange(value: string): void {
    this.dateTo.set(value);
    this.reload();
  }

  clearDates(): void {
    this.dateFrom.set('');
    this.dateTo.set('');
    this.reload();
  }

  onBranchChange(value: string | null): void {
    this.branchId.set(value);
    this.reload();
  }

  onUserChange(value: string): void {
    this.userId.set(value);
    this.reload();
  }

  onPageChange(page: number): void {
    this.page.set(page);
    this.load();
  }

  onCompanyViewChange(): void {
    this.reload();
  }

  retry(): void {
    this.load();
  }

  private reload(): void {
    this.page.set(1);
    this.load();
  }

  private load(): void {
    this.state.set('loading');
    this.errorMessage.set(null);
    this.reportsService
      .aboveMrpSales({
        search: this.search(),
        userId: this.userId() || null,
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
          this.state.set('ready');
        },
        error: (err) => {
          this.errorMessage.set(problemMessage(toProblem(err)));
          this.state.set('error');
        },
      });
  }
}
