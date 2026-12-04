import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { PrintService } from './print.service';
import { ReportPrintPage } from './report-print-page';
import { formatReportCell } from './report-print.format';
import { ReportPrintService } from './report-print.service';
import type { ReportPrintDto } from './report-print.models';

/**
 * Browser/PDF cell parity for reports (print-documents P4a, AC41/AC42, PD-D50). The fixture and the expected strings below are the SAME literals asserted against the backend ReportFormat in
 * backend/tests/Sellora.Tests/Reports/ReportParityTests.cs (ReportFormat_FormatsTheSharedFixtureLikeTheBrowser). If one side changes, both specs must.
 */
const fixture: ReportPrintDto = {
  reportKey: 'sales', title: 'Parity', orientation: 'A4Landscape',
  header: { seller: { name: 'Sellora Mart', addressLines: [], gstin: null, registrationType: 'Regular', logoId: null }, scopeLabel: null },
  filters: [], period: { from: null, to: null }, generatedBy: 'x', generatedAt: '2026-09-20T20:15:00Z', generatedAtText: '21-09-2026 01:45 IST',
  currency: { code: 'INR', symbol: '₹', decimals: 2 }, summary: [], notes: [], rowCount: 4,
  tables: [{
    title: null,
    columns: [
      { key: 'money', label: 'Money', align: 'right', kind: 'money', widthHint: null, decimals: null },
      { key: 'qty', label: 'Qty', align: 'right', kind: 'qty', widthHint: null, decimals: 3 },
      { key: 'date', label: 'Date', align: 'left', kind: 'date', widthHint: null, decimals: null },
      { key: 'pct', label: 'Pct', align: 'right', kind: 'percent', widthHint: null, decimals: null },
      { key: 'int', label: 'Int', align: 'right', kind: 'int', widthHint: null, decimals: null },
    ],
    rows: [
      { cells: { money: 1234567.5, qty: 1.5, date: '2026-11-06', pct: 12.5, int: 1234567 }, group: null, decimalsOverride: null },
      { cells: { money: 2.5, qty: 7, date: '2026-01-31', pct: 0, int: 0 }, group: null, decimalsOverride: { qty: 0 } },
      { cells: { money: -1234.5, qty: 0.5, date: null, pct: 5, int: 100 }, group: null, decimalsOverride: { qty: 0 } },
      { cells: { money: -0.001, qty: 50.5, date: '2026-12-04', pct: 18, int: 12345 }, group: null, decimalsOverride: { qty: 3 } },
    ],
    groups: [], totals: { money: 1233336.674 },
  }],
};

/** Expected cell texts per row (money, qty, date, pct, int) . */
const EXPECTED_ROWS = [
  ['12,34,567.50', '1.500', '06-11-2026', '12.50%', '12,34,567'],
  ['2.50', '7', '31-01-2026', '0.00%', '0'],
  ['-1,234.50', '1', '', '5.00%', '100'],
  ['0.00', '50.500', '04-12-2026', '18.00%', '12,345'],
];

function render(d: ReportPrintDto): HTMLElement {
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ key: d.reportKey }), queryParamMap: convertToParamMap({}) } } },
      { provide: ReportPrintService, useValue: { report: () => of(d), pdf: () => of({ blob: new Blob(['x']), fileName: 'r.pdf' }) } },
      { provide: PrintService, useValue: { logo: () => of(new Blob()) } },
    ],
  });
  const f = TestBed.createComponent(ReportPrintPage);
  f.detectChanges();
  return f.nativeElement as HTMLElement;
}
const cells = (row: Element) => Array.from(row.querySelectorAll('td')).map((c) => c.textContent?.trim());
const byId = (el: HTMLElement, id: string) => Array.from(el.querySelectorAll(`[data-testid="${id}"]`));

describe('report print page: browser and PDF data parity', () => {
  afterEach(() => { vi.restoreAllMocks(); document.querySelectorAll('style[data-print-page]').forEach((s) => s.remove()); });

  it('renders the shared fixture to the same cell strings as the backend ReportFormat', () => {
    vi.spyOn(window, 'print').mockImplementation(() => undefined);
    const el = render({ ...fixture, tables: [{ ...fixture.tables[0], totals: { money: 1233336.674 } }] });
    expect(byId(el, 'rp-row').map(cells)).toEqual(EXPECTED_ROWS);
  });
});

describe('report print page: money rounding', () => {
  // Money rounds half away from zero on the decimal text, like the backend (binary-double rounding would give 2.67).
  it('formats 2.675 as 2.68 like the backend ReportFormat.Money', () => {
    const col = { key: 'm', label: 'm', align: 'right', kind: 'money', widthHint: null, decimals: null } as const;
    expect(formatReportCell(2.675, col, { code: 'INR', symbol: '₹', decimals: 2 })).toBe('2.68');
  });
});

describe('report print page: summary-only report (profit)', () => {
  afterEach(() => { vi.restoreAllMocks(); document.querySelectorAll('style[data-print-page]').forEach((s) => s.remove()); });

  it('renders the header, filters and summary with tables: [] and no table, no "No data" row and no error', () => {
    vi.spyOn(window, 'print').mockImplementation(() => undefined);
    const profit: ReportPrintDto = {
      ...fixture, reportKey: 'profit', title: 'Profit Summary', orientation: 'A4Portrait', filters: [{ label: 'Branch', value: 'Bengaluru' }],
      period: { from: '2026-09-01', to: '2026-09-30' }, tables: [], rowCount: 0,
      summary: [
        { label: 'Invoices', value: '5', kind: 'int' }, { label: 'Sales revenue', value: '12,34,567.50', kind: 'money' },
        { label: 'Gross margin', value: '-', kind: 'percent' },
      ],
      notes: ['Completed invoices only.'],
    };

    const el = render(profit);

    expect(byId(el, 'rp-error')).toHaveLength(0);
    expect(byId(el, 'rp-doc')).toHaveLength(1);
    expect(byId(el, 'rp-title')[0].textContent).toBe('Profit Summary');
    expect(byId(el, 'rp-period')[0].textContent).toBe('01-09-2026 to 30-09-2026');
    expect(byId(el, 'rp-filters')[0].textContent).toContain('Bengaluru');
    expect(byId(el, 'rp-summary')[0].textContent).toContain('12,34,567.50');
    expect(byId(el, 'rp-summary')[0].textContent).toContain('Gross margin');
    expect(byId(el, 'rp-table')).toHaveLength(0);
    expect(byId(el, 'rp-nodata')).toHaveLength(0);
    expect(byId(el, 'rp-notes')[0].textContent).toContain('Completed invoices only.');
    expect(document.querySelector('style[data-print-page]')?.textContent).toContain('size: A4 portrait');
  });
});
