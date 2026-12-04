import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { Observable, of, throwError } from 'rxjs';
import { PrintPage } from './print-page';
import type { PrintDocumentDto, PrintOptions } from './print.models';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { FORBIDDEN_MESSAGE, NOT_FOUND_MESSAGE } from '../../core/http/api-errors';
import { PrintService, fileNameFrom, pdfErrorText } from './print.service';

const doc = (o: Partial<PrintDocumentDto> = {}): PrintDocumentDto => ({
  documentType: 'sales-invoice', format: 'T80', title: 'Tax Invoice', copyLabels: [], copyNo: 1, isReprint: false, isCancelled: false,
  seller: { name: 'Sellora Mart', addressLines: [], registrationType: 'Regular', logoId: null },
  party: null,
  meta: { number: 'INV-1', date: '2026-12-04', branchName: 'Main', references: [], createdBy: 'alexa' },
  lines: [], taxSummary: [],
  totals: { taxable: 0, tax: 0, billDiscount: 0, charges: 0, net: 0, paid: 0, due: 0 },
  currency: { code: 'INR', symbol: '₹', rate: 1, decimals: 2, baseCode: 'INR' }, amountInWords: '',
  columns: { hsn: false, mrp: false, discount: false, youSaved: false }, ...o,
});
const OPTIONS: PrintOptions = { allowedFormats: ['T80', 'A4', 'A5'], defaultFormat: 'T80', copies: 1, nextCopyNo: 1 };

function setup(query: Record<string, string> = {}, over: { options?: Observable<PrintOptions>; print?: (...a: unknown[]) => Observable<PrintDocumentDto>; pdf?: () => Observable<unknown> } = {}) {
  const options = vi.fn(() => over.options ?? of(OPTIONS));
  const print = vi.fn(over.print ?? ((_t: unknown, _i: unknown, body: { format: PrintDocumentDto['format']; preview?: boolean }) => of(doc({ format: body.format, copyNo: body.preview ? 1 : 2, isReprint: !body.preview }))));
  const pdf = vi.fn(over.pdf ?? (() => of({ blob: new Blob(['x']), fileName: 'INV-1.pdf' })));
  const printSpy = vi.spyOn(window, 'print').mockImplementation(() => undefined);
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ docType: 'sales-invoice', id: 's1' }), queryParamMap: convertToParamMap(query) } } },
      { provide: PrintService, useValue: { options, print, pdf, logo: () => of(new Blob()) } },
    ],
  });
  const fixture = TestBed.createComponent(PrintPage);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const button = (label: string) => Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.trim() === label) as HTMLButtonElement;
  return { fixture, el, options, print, pdf, printSpy, button };
}

describe('PrintPage (PD-D31)', () => {
  afterEach(() => vi.restoreAllMocks());

  it('loads options then a preview (no log) in the default format', () => {
    const { options, print, printSpy } = setup();
    expect(options).toHaveBeenCalledWith('sales-invoice', 's1');
    expect(print).toHaveBeenCalledTimes(1);
    expect(print).toHaveBeenCalledWith('sales-invoice', 's1', { format: 'T80', copies: undefined, preview: true });
    expect(printSpy).not.toHaveBeenCalled();
  });

  it('a format switch is another preview, never a logged print', () => {
    const { fixture, el, print } = setup();
    const select = el.querySelector('select') as HTMLSelectElement;
    select.value = 'A4';
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(print).toHaveBeenCalledTimes(2);
    expect(print.mock.calls[1][2]).toEqual({ format: 'A4', copies: undefined, preview: true });
  });

  it('a query format that is not allowed falls back to the default; an allowed one is used', () => {
    expect(setup({ format: 'T112' }).print.mock.calls[0][2]).toMatchObject({ format: 'T80' });
    TestBed.resetTestingModule();
    expect(setup({ format: 'A5', copies: '2' }).print.mock.calls[0][2]).toEqual({ format: 'A5', copies: 2, preview: true });
  });

  it('Print logs (preview false), shows the reprint banner for the returned model and then opens the print dialog', () => {
    const { fixture, el, print, printSpy, button } = setup();
    button('Print').click();
    fixture.detectChanges();
    expect(print).toHaveBeenCalledTimes(2);
    expect(print.mock.calls[1][2]).toEqual({ format: 'T80', copies: undefined, preview: false });
    expect(el.textContent).toContain('DUPLICATE / REPRINT');
    fixture.detectChanges();
    expect(printSpy).toHaveBeenCalledTimes(1);
  });

  it('autoprint=1 makes one logged print (no preview first) and opens the print dialog', () => {
    const { fixture, print, printSpy } = setup({ autoprint: '1' });
    fixture.detectChanges();
    expect(print).toHaveBeenCalledTimes(1);
    expect(print.mock.calls[0][2]).toEqual({ format: 'T80', copies: undefined, preview: false });
    expect(printSpy).toHaveBeenCalledTimes(1);
  });

  it('autoprint=1 is dropped from the URL once used, so reloading the tab does not log another copy (review Major 2)', () => {
    const navigate = vi.spyOn(Router.prototype, 'navigate').mockResolvedValue(true);
    const { fixture } = setup({ autoprint: '1' });
    fixture.detectChanges();
    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { autoprint: null }, queryParamsHandling: 'merge', replaceUrl: true }));
    navigate.mockRestore();
  });

  it('Download PDF saves with the Content-Disposition filename and sends the format', () => {
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { (globalThis as Record<string, unknown>)['__dl'] = this.download; });
    URL.createObjectURL = vi.fn(() => 'blob:x');
    URL.revokeObjectURL = vi.fn();
    const { pdf, button } = setup();
    button('Download PDF').click();
    expect(pdf).toHaveBeenCalledWith('sales-invoice', 's1', { format: 'T80', copies: undefined });
    expect(click).toHaveBeenCalled();
    expect((globalThis as Record<string, unknown>)['__dl']).toBe('INV-1.pdf');
  });

  it('shows the mapped server problem for a failed options / print call', () => {
    const forbidden = new HttpErrorResponse({ status: 403, error: { status: 403, title: 'Forbidden' } });
    const a = setup({}, { options: throwError(() => forbidden) });
    expect(a.el.querySelector('[role="alert"]')?.textContent).toBeTruthy();
    expect(a.print).not.toHaveBeenCalled();
    TestBed.resetTestingModule();
    const bad = new HttpErrorResponse({ status: 400, error: { status: 400, title: 'Validation', errors: { format: ['Format A5 is not allowed.'] } } });
    const b = setup({}, { print: () => throwError(() => bad) });
    expect(b.el.querySelector('[role="alert"]')?.textContent).toContain('Format A5 is not allowed.');
  });
});

describe('PrintPage error states and PDF filename', () => {
  afterEach(() => vi.restoreAllMocks());

  it('403 and 404 on the options call show the permission / not-found text and never request a document', () => {
    const forbidden = setup({}, { options: throwError(() => new HttpErrorResponse({ status: 403, error: {} })) });
    expect(forbidden.el.querySelector('[role="alert"]')?.textContent).toContain(FORBIDDEN_MESSAGE);
    expect(forbidden.print).not.toHaveBeenCalled();
    TestBed.resetTestingModule();
    const missing = setup({}, { options: throwError(() => new HttpErrorResponse({ status: 404 })) });
    expect(missing.el.querySelector('[role="alert"]')?.textContent).toContain(NOT_FOUND_MESSAGE);
    expect(missing.print).not.toHaveBeenCalled();
  });

  it('403 and 404 on the document call show the same texts and no document body', () => {
    const forbidden = setup({}, { print: () => throwError(() => new HttpErrorResponse({ status: 403, error: {} })) });
    expect(forbidden.el.querySelector('[role="alert"]')?.textContent).toContain(FORBIDDEN_MESSAGE);
    expect(forbidden.printSpy).not.toHaveBeenCalled();
    TestBed.resetTestingModule();
    const missing = setup({}, { print: () => throwError(() => new HttpErrorResponse({ status: 404 })) });
    expect(missing.el.querySelector('[role="alert"]')?.textContent).toContain(NOT_FOUND_MESSAGE);
  });

  it('a failed logged print (autoprint) does not open the print dialog', () => {
    const { printSpy, el } = setup({ autoprint: '1' }, { print: () => throwError(() => new HttpErrorResponse({ status: 403, error: {} })) });
    expect(el.querySelector('[role="alert"]')?.textContent).toContain(FORBIDDEN_MESSAGE);
    expect(printSpy).not.toHaveBeenCalled();
  });

  it('Download PDF without a Content-Disposition name falls back to <invoice number>.pdf', () => {
    (globalThis as Record<string, unknown>)['__dl'] = undefined;
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) { (globalThis as Record<string, unknown>)['__dl'] = this.download; });
    URL.createObjectURL = vi.fn(() => 'blob:x');
    URL.revokeObjectURL = vi.fn();
    const { button } = setup({}, { pdf: () => of({ blob: new Blob(['x']), fileName: null }) });
    button('Download PDF').click();
    expect((globalThis as Record<string, unknown>)['__dl']).toBe('INV-1.pdf');
  });

  it('a failed PDF download shows the problem read out of the Blob body', async () => {
    const blob = new Blob([JSON.stringify({ status: 403, title: 'No print access' })], { type: 'application/json' });
    const text = await pdfErrorText(new HttpErrorResponse({ status: 403, error: blob }), 'fallback');
    expect(text).toContain('No print access');
    expect(await pdfErrorText(new HttpErrorResponse({ status: 500, error: new Blob(['not json']) }), 'fallback')).toBe('fallback');
  });
});

describe('PrintService.pdf', () => {
  function service() {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    return { svc: TestBed.inject(PrintService), http: TestBed.inject(HttpTestingController) };
  }

  it('returns a null filename when the response has no Content-Disposition, and the parsed one when it has', () => {
    const { svc, http } = service();
    const names: (string | null)[] = [];
    svc.pdf('sales-invoice', 's1', { format: 'A4' }).subscribe((r) => names.push(r.fileName));
    http.expectOne((r) => r.url.endsWith('/sales-invoice/s1/pdf')).flush(new Blob(['%PDF']));
    svc.pdf('sales-invoice', 's1', { format: 'A4' }).subscribe((r) => names.push(r.fileName));
    http.expectOne((r) => r.url.endsWith('/sales-invoice/s1/pdf')).flush(new Blob(['%PDF']), { headers: { 'Content-Disposition': 'attachment; filename=INV-9.pdf' } });
    expect(names).toEqual([null, 'INV-9.pdf']);
    http.verify();
  });
});

describe('fileNameFrom', () => {
  it('reads plain, quoted and RFC 5987 filenames', () => {
    expect(fileNameFrom('attachment; filename=INV-1.pdf')).toBe('INV-1.pdf');
    expect(fileNameFrom('attachment; filename="INV 1.pdf"; filename*=UTF-8\'\'INV%201.pdf')).toBe('INV 1.pdf');
    expect(fileNameFrom(null)).toBeNull();
  });
});
