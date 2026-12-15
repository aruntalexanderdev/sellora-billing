import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ReportPrintActions } from '../../../print/report-print-actions';
import { AccountsReportsService } from '../accounts-reports.service';
import { ReportDateFilter } from '../report-date-filter/report-date-filter';
import type { CashBankReport as CashBankReportModel } from '../accounts-reports.models';
import { UiCompanyViewToggle } from '../../../../shared/ui/company-view-toggle/company-view-toggle';
import { UiBranchSwitch } from '../../../../shared/ui/branch-switch/branch-switch';
import { isSplit, sectionReport } from '../../../../shared/scope/branch-scope';
import { HIDDEN_BALANCE_HINT } from '../../cash-bank/cash-bank.models';

const money = (n: number) => n.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

@Component({
  selector: 'app-cash-bank-report',
  standalone: true,
  imports: [ReportPrintActions, UiCompanyViewToggle, UiBranchSwitch, RouterLink, ReportDateFilter],
  templateUrl: './cash-bank-report.html',
  styleUrl: '../accounts-report.scss',
})
export class CashBankReport implements OnInit {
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
  readonly raw = signal<CashBankReportModel | null>(null);
  readonly branch = signal<string | null>(null);
  readonly branches = computed(() => (isSplit(this.raw()) ? this.raw()!.branches! : []));
  /** The figures shown: the selected branch's report when the report is per branch, else the report itself. */
  readonly report = computed(() => sectionReport(this.raw(), this.branch()));

  readonly symbol = computed(() => this.report()?.baseCurrency.symbol ?? '₹');
  readonly fmt = (n: number | null) => (n === null ? '—' : this.symbol() + money(n));
  readonly hiddenHint = HIDDEN_BALANCE_HINT;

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
    this.service.cashBank({ dateFrom: this.dateFrom(), dateTo: this.dateTo() }).subscribe({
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
