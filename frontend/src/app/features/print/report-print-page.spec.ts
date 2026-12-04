import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { Observable, of, throwError } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import { routes } from '../../app.routes';
import { PrintService } from './print.service';
import { ReportPrintPage } from './report-print-page';
import { ReportPrintService } from './report-print.service';
import type { ReportPrintDto, ReportPrintTable } from './report-print.models';

const table = (o: Partial<ReportPrintTable> = {}): ReportPrintTable => ({
  title: null,
  columns: [
    { key: 'name', label: 'Item', align: 'left', kind: 'text', widthHint: null, decimals: null },
    { key: 'qty', label: 'Qty', align: 'right', kind: 'qty', widthHint: null, decimals: 3 },
    { key: 'amt', label: 'Amount', align: 'right', kind: 'money', widthHint: null, decimals: null },
    { key: 'on', label: 'On', align: 'left', kind: 'date', widthHint: null, decimals: null },
  ],
  rows: [], groups: [], totals: null, ...o,
});
const dto = (o: Partial<ReportPrintDto> = {}): ReportPrintDto => ({
  reportKey: 'sales', title: 'Sales report', orientation: 'A4Landscape',
  header: { seller: { name: 'Sellora Mart', addressLines: ['1 High St'], gstin: '29ABCDE1234F1Z5', registrationType: 'Regular', logoId: null }, scopeLabel: 'Main branch' },
  filters: [{ label: 'Payment', value: 'Cash' }], period: { from: '2026-11-01', to: '2026-11-30' },
  generatedBy: 'alexa', generatedAt: '2026-12-04T10:00:00Z', generatedAtText: '04-12-2026 15:30 IST',
  currency: { code: 'INR', symbol: '₹', decimals: 2 }, summary: [{ label: 'Invoices', value: '3', kind: 'int' }],
  tables: [table()], notes: ['Cancelled invoices excluded'], rowCount: 0, ...o,
});

function setup(d: ReportPrintDto | Observable<ReportPrintDto>, query: Record<string, string> = {}, key = 'sales') {
  const report = vi.fn(() => (d instanceof Observable ? d : of(d)));
  const pdf = vi.fn(() => of({ blob: new Blob(['x']), fileName: 'r.pdf' }));
  const printSpy = vi.spyOn(window, 'print').mockImplementation(() => undefined);
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ key }), queryParamMap: convertToParamMap(query) } } },
      { provide: ReportPrintService, useValue: { report, pdf } },
      { provide: PrintService, useValue: { logo: () => of(new Blob()) } },
    ],
  });
  const fixture = TestBed.createComponent(ReportPrintPage);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, el, report, pdf, printSpy, q: (id: string) => Array.from(el.querySelectorAll(`[data-testid="${id}"]`)) as HTMLElement[] };
}
const texts = (e: HTMLElement) => Array.from(e.querySelectorAll('td')).map((c) => c.textContent?.trim());

describe('ReportPrintPage', () => {
  afterEach(() => { vi.restoreAllMocks(); document.querySelectorAll('style[data-print-page]').forEach((s) => s.remove()); });

  it('forwards the screen filters and orientation, but not autoprint', () => {
    const { report } = setup(dto(), { dateFrom: '2026-11-01', branchId: 'b1', orientation: 'A4Portrait', autoprint: '0' });
    expect(report).toHaveBeenCalledWith('sales', { dateFrom: '2026-11-01', branchId: 'b1' }, 'A4Portrait');
  });

  it('defaults the orientation per report', () => {
    expect(setup(dto(), {}, 'profit').report).toHaveBeenCalledWith('profit', {}, 'A4Portrait');
  });

  it('renders the header, title, scope, filters, period, generated text, summary and notes', () => {
    const { el, q } = setup(dto());
    expect(el.textContent).toContain('Sellora Mart');
    expect(el.textContent).toContain('1 High St');
    expect(el.textContent).toContain('GSTIN: 29ABCDE1234F1Z5');
    expect(q('rp-title')[0].textContent).toBe('Sales report');
    expect(q('rp-scope')[0].textContent).toBe('Main branch');
    expect(q('rp-filters')[0].textContent).toContain('Payment');
    expect(q('rp-filters')[0].textContent).toContain('Cash');
    expect(q('rp-period')[0].textContent).toBe('01-11-2026 to 30-11-2026');
    expect(q('rp-generated')[0].textContent).toContain('04-12-2026 15:30 IST');
    expect(q('rp-summary')[0].textContent).toContain('Invoices');
    expect(q('rp-notes')[0].textContent).toContain('Cancelled invoices excluded');
  });

  it('formats money at the currency decimals, qty at its own decimals (override wins, never rounded further) and dates', () => {
    const t = table({
      columns: [
        { key: 'q', label: 'Qty', align: 'right', kind: 'qty', widthHint: null, decimals: 3 },
        { key: 'm', label: 'Amount', align: 'right', kind: 'money', widthHint: null, decimals: null },
        { key: 'd', label: 'On', align: 'left', kind: 'date', widthHint: null, decimals: null },
        { key: 'p', label: '%', align: 'right', kind: 'percent', widthHint: null, decimals: null },
      ],
      rows: [
        { cells: { q: 1.5, m: 1234567.5, d: '2026-11-06', p: 12.5 }, group: null, decimalsOverride: null },
        { cells: { q: 7, m: 10, d: null, p: 0 }, group: null, decimalsOverride: { q: 0 } },
      ],
    });
    const { q } = setup(dto({ tables: [t], currency: { code: 'KWD', symbol: 'KD', decimals: 3 } }));
    const rows = q('rp-row');
    expect(texts(rows[0])).toEqual(['1.500', '12,34,567.500', '06-11-2026', '12.50%']);
    expect(texts(rows[1])).toEqual(['7', '10.000', '', '0.00%']);
  });

  it('renders money with 2 decimals and Indian grouping by default', () => {
    const t = table({ rows: [{ cells: { name: 'Pen', qty: 2, amt: 1234567.891, on: null }, group: null, decimalsOverride: null }] });
    const { q } = setup(dto({ tables: [t] }));
    expect(texts(q('rp-row')[0])).toEqual(['Pen', '2.000', '12,34,567.89', '']);
  });

  it('renders group headers with subtotals and a totals row', () => {
    const t = table({
      columns: [
        { key: 'name', label: 'Item', align: 'left', kind: 'text', widthHint: null, decimals: null },
        { key: 'amt', label: 'Amount', align: 'right', kind: 'money', widthHint: null, decimals: null },
      ],
      rows: [
        { cells: { name: 'A', amt: 10 }, group: 'g1', decimalsOverride: null },
        { cells: { name: 'B', amt: 5 }, group: 'g1', decimalsOverride: null },
        { cells: { name: 'C', amt: 7 }, group: 'g2', decimalsOverride: null },
      ],
      groups: [{ key: 'g1', label: 'GSTIN 1', subtotals: { amt: 15 } }, { key: 'g2', label: 'GSTIN 2', subtotals: { amt: 7 } }],
      totals: { amt: 22 },
    });
    const { q } = setup(dto({ tables: [t] }));
    expect(q('rp-group').map((g) => g.textContent?.trim())).toEqual(['GSTIN 1', 'GSTIN 2']);
    expect(q('rp-subtotal').map((g) => texts(g))).toEqual([['Subtotal: GSTIN 1', '15.00'], ['Subtotal: GSTIN 2', '7.00']]);
    expect(texts(q('rp-total')[0])).toEqual(['Total', '22.00']);
    // order: group, rows, subtotal
    const order = Array.from(q('rp-table')[0].querySelectorAll('tbody tr')).map((r) => r.getAttribute('data-testid'));
    expect(order).toEqual(['rp-group', 'rp-row', 'rp-row', 'rp-subtotal', 'rp-group', 'rp-row', 'rp-subtotal', 'rp-total']);
  });

  it('shows "No data" with the header and filters when a table has no rows; thead repeats on every page', () => {
    const { el, q } = setup(dto());
    expect(q('rp-nodata')[0].textContent).toContain('No data');
    expect(el.querySelectorAll('thead th')).toHaveLength(4);
    expect(q('rp-filters')[0].textContent).toContain('Cash');
    expect(q('rp-title')[0].textContent).toBe('Sales report');
  });

  it('installs @page for the orientation with the page counter', () => {
    setup(dto({ orientation: 'A4Landscape' }));
    const css = document.querySelector('style[data-print-page]')?.textContent ?? '';
    expect(css).toContain('size: A4 landscape');
    expect(css).toContain('@bottom-right');
    expect(css).toContain('counter(page)');
    expect(css).toContain('counter(pages)');
  });

  it('uses portrait @page for a portrait report', () => {
    setup(dto({ orientation: 'A4Portrait' }), { orientation: 'A4Portrait' });
    expect(document.querySelector('style[data-print-page]')?.textContent).toContain('size: A4 portrait');
  });

  it('autoprint opens the print dialog once rendered', async () => {
    const a = setup(dto(), { autoprint: '1' });
    await a.fixture.whenStable();
    expect(a.printSpy).toHaveBeenCalledTimes(1);
  });

  it('without autoprint nothing prints', async () => {
    const b = setup(dto());
    await b.fixture.whenStable();
    expect(b.printSpy).not.toHaveBeenCalled();
  });

  it('shows the friendly too-large message instead of the report', async () => {
    const err = new HttpErrorResponse({ status: 400, error: { type: 'report_too_large', code: 'report_too_large', rowCount: 7000, maxRows: 5000 } });
    const { fixture, q } = setup(throwError(() => err));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(q('rp-error')[0].textContent).toBe('Too many rows (7000, max 5000). Narrow the filters.');
    expect(q('rp-doc')).toHaveLength(0);
  });

  it('downloads the PDF in the report orientation', () => {
    const { q, pdf } = setup(dto({ orientation: 'A4Portrait' }), { branchId: 'b1', orientation: 'A4Portrait' });
    URL.createObjectURL = vi.fn(() => 'blob:x');
    URL.revokeObjectURL = vi.fn();
    q('rp-pdf')[0].click();
    expect(pdf).toHaveBeenCalledWith('sales', { branchId: 'b1' }, 'A4Portrait');
  });
});

describe('print routes', () => {
  it('declares print/report/:key before print/:docType/:id, and the first match for print/report/x is the report page', async () => {
    const paths = routes.map((r) => r.path);
    expect(paths.indexOf('print/report/:key')).toBeGreaterThanOrEqual(0);
    expect(paths.indexOf('print/report/:key')).toBeLessThan(paths.indexOf('print/:docType/:id'));
    const first = routes.find((r) => r.path === 'print/report/:key' || r.path === 'print/:docType/:id');
    expect(first?.path).toBe('print/report/:key');
    const cmp = await (first!.loadComponent as () => Promise<unknown>)();
    expect(cmp).toBe(ReportPrintPage);
  });

  it('the router resolves /print/report/sales to the report route', () => {
    TestBed.configureTestingModule({ providers: [provideRouter(routes)] });
    const tree = TestBed.inject(Router).parseUrl('/print/report/sales?orientation=A4Landscape');
    expect(tree.root.children['primary'].segments.map((s) => s.path)).toEqual(['print', 'report', 'sales']);
    const idx = routes.findIndex((r) => r.path === 'print/report/:key');
    expect(idx).toBeLessThan(routes.findIndex((r) => r.path === 'print/:docType/:id'));
  });
});
