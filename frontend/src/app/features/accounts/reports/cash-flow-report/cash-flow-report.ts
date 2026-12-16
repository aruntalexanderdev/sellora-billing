import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { ReportPrintActions } from '../../../print/report-print-actions';
import { AccountsReportsService } from '../accounts-reports.service';
import { ReportDateFilter } from '../report-date-filter/report-date-filter';
import type { CashFlowReport as CashFlowReportModel } from '../accounts-reports.models';
import { FUNDING_SOURCE_LABEL } from '../../cash-bank/cash-bank.models';
import { UiCompanyViewToggle } from '../../../../shared/ui/company-view-toggle/company-view-toggle';
import { UiBranchSwitch } from '../../../../shared/ui/branch-switch/branch-switch';
import { isSplit, sectionReport } from '../../../../shared/scope/branch-scope';

const money = (n: number) => n.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

@Component({
  selector: 'app-cash-flow-report',
  standalone: true,
  imports: [ReportPrintActions, UiCompanyViewToggle, UiBranchSwitch, ReportDateFilter],
  templateUrl: './cash-flow-report.html',
  styleUrl: '../accounts-report.scss',
})
export class CashFlowReport implements OnInit {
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
  readonly raw = signal<CashFlowReportModel | null>(null);
  readonly branch = signal<string | null>(null);
  readonly branches = computed(() => (isSplit(this.raw()) ? this.raw()!.branches! : []));
  /** The figures shown: the selected branch's report when the report is per branch, else the report itself. */
  readonly report = computed(() => sectionReport(this.raw(), this.branch()));

  readonly symbol = computed(() => this.report()?.baseCurrency.symbol ?? '₹');
  readonly fmt = (n: number) => this.symbol() + money(n);
  readonly sourceLabel = (s: string) => FUNDING_SOURCE_LABEL[s] ?? s;
  readonly period = (p: string) => `${MONTHS[Number(p.slice(5)) - 1]} ${p.slice(0, 4)}`;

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
    this.service.cashFlow({ dateFrom: this.dateFrom(), dateTo: this.dateTo() }).subscribe({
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
