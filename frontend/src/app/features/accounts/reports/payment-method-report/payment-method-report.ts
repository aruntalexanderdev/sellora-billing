import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { ReportPrintActions } from '../../../print/report-print-actions';
import { AccountsReportsService } from '../accounts-reports.service';
import { ReportDateFilter } from '../report-date-filter/report-date-filter';
import type { PaymentMethodSummary } from '../accounts-reports.models';
import { UiCompanyViewToggle } from '../../../../shared/ui/company-view-toggle/company-view-toggle';
import { UiBranchSwitch } from '../../../../shared/ui/branch-switch/branch-switch';
import { isSplit, sectionReport } from '../../../../shared/scope/branch-scope';

const money = (n: number) => n.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const LABEL: Record<string, string> = { Cash: 'Cash', Upi: 'UPI', Card: 'Card', Credit: 'Credit', BankTransfer: 'Bank transfer' };

@Component({
  selector: 'app-payment-method-report',
  standalone: true,
  imports: [ReportPrintActions, UiCompanyViewToggle, UiBranchSwitch, ReportDateFilter],
  templateUrl: './payment-method-report.html',
  styleUrl: '../accounts-report.scss',
})
export class PaymentMethodReport implements OnInit {
  private readonly service = inject(AccountsReportsService);

  readonly dateFrom = signal('');
  readonly dateTo = signal('');
  readonly printQuery = computed<Record<string, string | null | undefined>>(() => ({
    dateFrom: this.dateFrom(),
    dateTo: this.dateTo(),
  }));
  readonly loading = signal(true);
  readonly failed = signal(false);
  /** R1b: as returned; per branch (no combined figure) in the Company view of a user limited to some branches. */
  readonly raw = signal<PaymentMethodSummary | null>(null);
  readonly branch = signal<string | null>(null);
  readonly branches = computed(() => (isSplit(this.raw()) ? this.raw()!.branches! : []));
  /** The figures shown: the selected branch's report when the report is per branch, else the report itself. */
  readonly report = computed(() => sectionReport(this.raw(), this.branch()));

  readonly symbol = computed(() => this.report()?.baseCurrency.symbol ?? '₹');
  readonly fmt = (n: number) => this.symbol() + money(n);
  readonly totalTransactions = computed(() => (this.report()?.items ?? []).reduce((n, m) => n + m.transactions, 0));
  readonly label = (m: string) => LABEL[m] ?? m;

  ngOnInit(): void {
    this.load();
  }

  onDates(from: string | null, to: string | null): void {
    if (from !== null) this.dateFrom.set(from);
    if (to !== null) this.dateTo.set(to);
    this.load();
  }

  onCompanyViewChange(): void {
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.failed.set(false);
    this.service.paymentMethods({ dateFrom: this.dateFrom(), dateTo: this.dateTo() }).subscribe({
      next: (r) => {
        this.raw.set(r);
        this.loading.set(false);
      },
      error: () => {
        this.failed.set(true);
        this.loading.set(false);
      },
    });
  }
}
