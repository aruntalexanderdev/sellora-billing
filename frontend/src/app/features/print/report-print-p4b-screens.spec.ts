import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { ActivatedRoute, provideRouter } from '@angular/router';
import { NEVER, of } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { provideScopeStubs } from '../../shared/scope/scope-testing';
import { ReportsService } from '../reports/reports.service';
import { AccountsReportsService } from '../accounts/reports/accounts-reports.service';
import { ExpensesService } from '../accounts/expenses/expenses.service';
import { PurchaseReport } from '../reports/purchase-report/purchase-report';
import { StockMovementReport } from '../reports/stock-movement-report/stock-movement-report';
import { HsnSummaryReport } from '../reports/hsn-summary-report/hsn-summary-report';
import { VatSummaryReport } from '../reports/vat-summary-report/vat-summary-report';
import { PaymentReport } from '../accounts/reports/payment-report/payment-report';
import { OutstandingReport } from '../accounts/reports/outstanding-report/outstanding-report';
import { ExpenseReport } from '../accounts/reports/expense-report/expense-report';
import { CashFlowReport } from '../accounts/reports/cash-flow-report/cash-flow-report';
import { CashBankReport } from '../accounts/reports/cash-bank-report/cash-bank-report';
import { PaymentMethodReport } from '../accounts/reports/payment-method-report/payment-method-report';
import { ReportPrintActions } from './report-print-actions';
import { defaultOrientation } from './report-print.models';

function mount(type: new () => unknown, side?: string) {
  const printSpy = vi.spyOn(window, 'print').mockImplementation(() => undefined);
  const reports = { purchases: () => NEVER, stockMovement: () => NEVER, hsnSummary: () => NEVER, vatSummary: () => NEVER };
  const accounts = { payments: () => NEVER, outstanding: () => NEVER, expenses: () => NEVER, cashFlow: () => NEVER, cashBank: () => NEVER, paymentMethods: () => NEVER };
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      ...provideScopeStubs(),
      { provide: ReportsService, useValue: reports },
      { provide: AccountsReportsService, useValue: accounts },
      { provide: ExpensesService, useValue: { categories: () => of([]), listCategories: () => of([]) } },
      { provide: AuthService, useValue: { hasPermission: () => false } },
      { provide: ActivatedRoute, useValue: { snapshot: { data: { side } } } },
    ],
  });
  const f = TestBed.createComponent(type);
  f.detectChanges();
  const actions = f.debugElement.query(By.directive(ReportPrintActions));
  return { el: f.nativeElement as HTMLElement, c: f.componentInstance as Record<string, unknown>, printSpy, actions: actions?.componentInstance as ReportPrintActions | undefined };
}

describe('P4b report screens use the report print actions', () => {
  afterEach(() => vi.restoreAllMocks());
  const cases: [string, new () => unknown, string | undefined, string, string][] = [
    ['purchases', PurchaseReport, undefined, 'purchases', 'Reports.Purchase'],
    ['stock-movement', StockMovementReport, undefined, 'stock-movement', 'Reports.Movement'],
    ['hsn-summary', HsnSummaryReport, undefined, 'hsn-summary', 'Reports.Tax'],
    ['vat-summary', VatSummaryReport, undefined, 'vat-summary', 'Reports.Tax'],
    ['purchase-payments', PaymentReport, 'purchase', 'purchase-payments', 'Reports.Accounts'],
    ['sales-payments', PaymentReport, 'sales', 'sales-payments', 'Reports.Accounts'],
    ['supplier-outstanding', OutstandingReport, 'supplier', 'supplier-outstanding', 'Reports.Accounts'],
    ['expenses', ExpenseReport, undefined, 'expenses', 'Reports.Accounts'],
    ['cash-flow', CashFlowReport, undefined, 'cash-flow', 'Reports.Accounts'],
    ['cash-bank', CashBankReport, undefined, 'cash-bank', 'Reports.Accounts'],
    ['payment-methods', PaymentMethodReport, undefined, 'payment-methods', 'Reports.Accounts'],
  ];
  for (const [name, type, side, key, permission] of cases) {
    it(`${name}: Print and PDF with key, permission and no window.print path`, () => {
      const { el, c, printSpy, actions } = mount(type, side);
      expect(actions).toBeDefined();
      expect(actions!.reportKey()).toBe(key);
      expect(actions!.permission()).toBe(permission);
      expect(el.querySelector('[data-testid="rpa-print"]')).not.toBeNull();
      expect(el.querySelector('[data-testid="rpa-pdf"]')).not.toBeNull();
      expect(Array.from(el.querySelectorAll('button')).filter((b) => b.textContent?.trim() === 'Print')).toHaveLength(1);
      expect(typeof c['print']).not.toBe('function');
      expect(printSpy).not.toHaveBeenCalled();
    });
  }

  it('default orientations: wide tables landscape, narrow ones portrait', () => {
    for (const k of ['purchases', 'stock-movement', 'hsn-summary', 'vat-summary', 'purchase-payments', 'sales-payments', 'supplier-outstanding', 'cash-flow', 'cash-bank']) expect(defaultOrientation(k)).toBe('A4Landscape');
    for (const k of ['expenses', 'payment-methods']) expect(defaultOrientation(k)).toBe('A4Portrait');
  });

  const set = (c: Record<string, unknown>, name: string, v: unknown) => (c[name] as { set(v: unknown): void }).set(v);
  const q = (c: Record<string, unknown>) => (c['printQuery'] as () => Record<string, unknown>)();

  it('purchases and stock-movement queries carry the screen filters', () => {
    let m = mount(PurchaseReport);
    set(m.c, 'search', 'abc'); set(m.c, 'dateFrom', '2026-11-01'); set(m.c, 'branchId', 'b1');
    expect(q(m.c)).toEqual({ search: 'abc', branchId: 'b1', dateFrom: '2026-11-01', dateTo: '' });
    TestBed.resetTestingModule();
    m = mount(StockMovementReport);
    set(m.c, 'type', 'Sale'); set(m.c, 'stockLocationId', 'l1');
    expect(q(m.c)).toMatchObject({ type: 'Sale', stockLocationId: 'l1' });
  });

  it('hsn query carries the direction; vat does not', () => {
    let m = mount(HsnSummaryReport);
    set(m.c, 'direction', 'Purchases');
    expect(q(m.c)).toMatchObject({ direction: 'Purchases' });
    TestBed.resetTestingModule();
    m = mount(VatSummaryReport);
    expect(Object.keys(q(m.c)).sort()).toEqual(['branchId', 'dateFrom', 'dateTo']);
  });

  it('payments, expenses and outstanding queries use the service param names', () => {
    let m = mount(PaymentReport, 'sales');
    set(m.c, 'method', 'Cash'); set(m.c, 'kind', 'Refund');
    expect(q(m.c)).toMatchObject({ paymentMethod: 'Cash', kind: 'Refund' });
    TestBed.resetTestingModule();
    m = mount(ExpenseReport);
    set(m.c, 'includeCancelled', true); set(m.c, 'categoryId', 'c1');
    expect(q(m.c)).toMatchObject({ includeCancelled: 'true', categoryId: 'c1' });
    TestBed.resetTestingModule();
    m = mount(OutstandingReport, 'supplier');
    set(m.c, 'onlyOutstanding', true);
    expect(q(m.c)).toMatchObject({ onlyOutstanding: 'true' });
  });

  it('date-only accounts reports pass dateFrom and dateTo', () => {
    for (const t of [CashFlowReport, CashBankReport, PaymentMethodReport]) {
      const m = mount(t as new () => unknown);
      set(m.c, 'dateFrom', '2026-11-01'); set(m.c, 'dateTo', '2026-11-30');
      expect(q(m.c)).toEqual({ dateFrom: '2026-11-01', dateTo: '2026-11-30' });
      TestBed.resetTestingModule();
    }
  });
});
