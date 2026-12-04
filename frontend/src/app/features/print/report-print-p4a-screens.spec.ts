import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ActivatedRoute } from '@angular/router';
import { NEVER } from 'rxjs';
import { of } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { provideScopeStubs } from '../../shared/scope/scope-testing';
import { ProductCategoriesService } from '../../shared/product-categories/product-categories.service';
import { ReportsService } from '../reports/reports.service';
import { AccountsReportsService } from '../accounts/reports/accounts-reports.service';
import { SalesReport } from '../reports/sales-report/sales-report';
import { CurrentStockReport } from '../reports/current-stock-report/current-stock-report';
import { ProfitSummaryReport } from '../reports/profit-summary-report/profit-summary-report';
import { GstSummaryReport } from '../reports/gst-summary-report/gst-summary-report';
import { OutstandingReport } from '../accounts/reports/outstanding-report/outstanding-report';

function mount(type: new () => unknown, extra: unknown[] = []) {
  const printSpy = vi.spyOn(window, 'print').mockImplementation(() => undefined);
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      ...provideScopeStubs(),
      { provide: ProductCategoriesService, useValue: { list: () => of([]) } },
      { provide: ReportsService, useValue: { sales: () => NEVER, currentStock: () => NEVER, profitSummary: () => NEVER, gstSummary: () => NEVER } },
      { provide: AccountsReportsService, useValue: { outstanding: () => NEVER } },
      { provide: AuthService, useValue: { hasPermission: () => false } },
      { provide: ActivatedRoute, useValue: { snapshot: { data: { side: 'customer' } } } },
      ...(extra as never[]),
    ],
  });
  const f = TestBed.createComponent(type);
  f.detectChanges();
  return { el: f.nativeElement as HTMLElement, c: f.componentInstance as Record<string, unknown>, printSpy };
}

describe('P4a report screens use the report print actions', () => {
  afterEach(() => vi.restoreAllMocks());
  const cases: [string, new () => unknown, string][] = [
    ['sales', SalesReport, 'sales'],
    ['current-stock', CurrentStockReport, 'current-stock'],
    ['profit', ProfitSummaryReport, 'profit'],
    ['gst-summary', GstSummaryReport, 'gst-summary'],
    ['customer-outstanding', OutstandingReport, 'customer-outstanding'],
  ];
  for (const [name, type] of cases) {
    it(`${name} shows Print and PDF, and has no window.print path`, () => {
      const { el, c, printSpy } = mount(type);
      expect(el.querySelector('app-report-print-actions')).not.toBeNull();
      expect(el.querySelector('[data-testid="rpa-print"]')).not.toBeNull();
      expect(el.querySelector('[data-testid="rpa-pdf"]')).not.toBeNull();
      expect(Array.from(el.querySelectorAll('button')).filter((b) => b.textContent?.trim() === 'Print')).toHaveLength(1);
      // The shared outstanding page keeps print() for its supplier side (P4b); everything else lost it.
      if (name !== 'customer-outstanding') expect(typeof c['print']).not.toBe('function');
      expect(printSpy).not.toHaveBeenCalled();
    });
  }

  it('print query carries the screen filters', () => {
    const { c } = mount(SalesReport);
    (c['dateFrom'] as { set(v: string): void }).set('2026-11-01');
    (c['paymentMethod'] as { set(v: string): void }).set('Cash');
    expect((c['printQuery'] as () => unknown)()).toMatchObject({ dateFrom: '2026-11-01', paymentMethod: 'Cash' });
  });
});
