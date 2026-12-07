import { HttpErrorResponse } from '@angular/common/http';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { ContextService } from '../../core/context/context.service';
import { ReportPrintActions } from './report-print-actions';
import { ReportPrintService, reportErrorText, tooLargeText } from './report-print.service';

@Component({
  standalone: true,
  imports: [ReportPrintActions],
  template: `<app-report-print-actions [reportKey]="key" permission="Reports.Sales" [query]="query" />`,
})
class Host {
  key = 'sales';
  query: Record<string, string | null | undefined> = { dateFrom: '2026-11-01', branchId: null, search: '', paymentMethod: 'Cash' };
}

function setup(over: { pdf?: unknown; company?: boolean; key?: string } = {}) {
  const pdf = vi.fn(() => over.pdf ?? of({ blob: new Blob(['x']), fileName: 'sales.pdf' }));
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: ReportPrintService, useValue: { pdf } },
      { provide: ContextService, useValue: { companyViewActive: () => !!over.company } },
    ],
  });
  const fixture = TestBed.createComponent(Host);
  if (over.key) fixture.componentInstance.key = over.key;
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, el, pdf, q: (id: string) => el.querySelector(`[data-testid="${id}"]`) as HTMLElement };
}

describe('ReportPrintActions', () => {
  afterEach(() => vi.restoreAllMocks());

  it('Print opens the report route in a new tab with the filters, the orientation and autoprint', () => {
    const open = vi.spyOn(window, 'open').mockReturnValue({} as Window);
    const { q } = setup();
    q('rpa-print').click();
    const url = new URL(open.mock.calls[0][0] as string, 'http://x');
    expect(url.pathname).toBe('/print/report/sales');
    expect(Object.fromEntries(url.searchParams)).toEqual({ dateFrom: '2026-11-01', paymentMethod: 'Cash', orientation: 'A4Landscape', autoprint: '1' });
    expect(open.mock.calls[0][1]).toBe('_blank');
  });

  it('Preview opens the same report route with the filters and orientation but without autoprint', () => {
    const open = vi.spyOn(window, 'open').mockReturnValue({} as Window);
    const { q } = setup();
    q('rpa-preview').click();
    const url = new URL(open.mock.calls[0][0] as string, 'http://x');
    expect(url.pathname).toBe('/print/report/sales');
    expect(Object.fromEntries(url.searchParams)).toEqual({ dateFrom: '2026-11-01', paymentMethod: 'Cash', orientation: 'A4Landscape' });
    expect(open.mock.calls[0][1]).toBe('_blank');
  });

  it('tells the user when the preview tab was blocked', () => {
    vi.spyOn(window, 'open').mockReturnValue(null);
    const { fixture, q } = setup();
    q('rpa-preview').click();
    fixture.detectChanges();
    expect(q('rpa-error').textContent).toContain('blocked');
  });

  it('adds scope=company when the company view is on', () => {
    const open = vi.spyOn(window, 'open').mockReturnValue({} as Window);
    setup({ company: true }).q('rpa-print').click();
    expect(new URL(open.mock.calls[0][0] as string, 'http://x').searchParams.get('scope')).toBe('company');
  });

  it('defaults to landscape, portrait for profit, and the picker overrides it', () => {
    const open = vi.spyOn(window, 'open').mockReturnValue({} as Window);
    const a = setup({ key: 'profit' });
    expect((a.q('rpa-orientation') as HTMLSelectElement).value).toBe('A4Portrait');
    const sel = a.q('rpa-orientation') as HTMLSelectElement;
    sel.value = 'A4Landscape';
    sel.dispatchEvent(new Event('change'));
    a.fixture.detectChanges();
    a.q('rpa-print').click();
    expect(new URL(open.mock.calls[0][0] as string, 'http://x').searchParams.get('orientation')).toBe('A4Landscape');
  });

  it('tells the user when the tab was blocked', () => {
    vi.spyOn(window, 'open').mockReturnValue(null);
    const { fixture, q } = setup();
    q('rpa-print').click();
    fixture.detectChanges();
    expect(q('rpa-error').textContent).toContain('blocked');
  });

  it('PDF downloads with the filters (without autoprint) and the orientation', () => {
    URL.createObjectURL = vi.fn(() => 'blob:x');
    URL.revokeObjectURL = vi.fn();
    const { q, pdf } = setup();
    q('rpa-pdf').click();
    expect(pdf).toHaveBeenCalledWith('sales', { dateFrom: '2026-11-01', paymentMethod: 'Cash' }, 'A4Landscape');
    expect(URL.createObjectURL).toHaveBeenCalled();
  });

  it('shows the too-large message from a blob ProblemDetails on PDF', async () => {
    const body = new Blob([JSON.stringify({ code: 'report_too_large', rowCount: 9000, maxRows: 5000 })]);
    const err = new HttpErrorResponse({ status: 400, error: body });
    const { fixture, q } = setup({ pdf: throwError(() => err) });
    q('rpa-pdf').click();
    await fixture.whenStable();
    await new Promise((r) => setTimeout(r));
    fixture.detectChanges();
    expect(q('rpa-error').textContent).toBe('Too many rows (9000, max 5000). Narrow the filters.');
  });
});

describe('report error mapping', () => {
  it('maps report_too_large from top-level, extensions and type', () => {
    const msg = 'Too many rows (1, max 2). Narrow the filters.';
    expect(tooLargeText({ error: { code: 'report_too_large', rowCount: 1, maxRows: 2 } })).toBe(msg);
    expect(tooLargeText({ error: { type: 'https://x/report_too_large', extensions: { rowCount: 1, maxRows: 2 } } })).toBe(msg);
    expect(tooLargeText({ error: { code: 'other' } })).toBeNull();
  });

  it('falls back to the generic problem text for other errors', async () => {
    const err = new HttpErrorResponse({ status: 500, error: {} });
    expect(await reportErrorText(err, 'fallback')).toBeTruthy();
  });
});

describe('ReportPrintService', () => {
  it('is injectable', () => {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
    expect(() => TestBed.inject(ReportPrintService)).not.toThrow();
  });
});
