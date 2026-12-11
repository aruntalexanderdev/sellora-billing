import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import type { PrintDocumentDto } from '../../../print/print.models';
import { PrintService } from '../../../print/print.service';
import { requestFromFormValue, formValueFromRow } from '../print-settings.mapping';
import { PrintSettingsService } from '../print-settings.service';
import { PRINT_TEST_KEY_PREFIX, PRINT_TEST_MAX_AGE_MS, PrintSettingsPreview, sweepStaleTestRequests } from './print-settings-preview';

const DOC = {
  documentType: 'sales-invoice', format: 'A4', title: 'Tax Invoice', copyLabels: [], copyNo: 1, isReprint: false, isCancelled: false,
  seller: { name: 'Sellora Mart', addressLines: [], registrationType: 'Regular', logoId: 'logo-1' },
  meta: { number: 'SAMPLE-0001', date: '2026-12-11', branchName: 'Main', references: [], createdBy: 'Sample user' },
  lines: [], taxSummary: [], totals: { taxable: 0, tax: 0, billDiscount: 0, charges: 0, net: 0, paid: 0, due: 0 },
  currency: { code: 'INR', symbol: '₹', rate: 1, decimals: 2, baseCode: 'INR' }, amountInWords: '', columns: { hsn: true, mrp: false, discount: false, youSaved: false },
  footer: 'Draft footer', poweredBy: true,
} as PrintDocumentDto;

function setup(preview = vi.fn(() => of(DOC))) {
  const svc = { preview, previewPdf: vi.fn(() => of(new Blob(['%PDF']))) };
  const logo = vi.fn(() => of(new Blob()));
  TestBed.configureTestingModule({
    imports: [PrintSettingsPreview],
    providers: [provideRouter([]), { provide: PrintSettingsService, useValue: svc }, { provide: PrintService, useValue: { logo } }],
  });
  URL.createObjectURL = vi.fn(() => 'blob:logo');
  URL.revokeObjectURL = vi.fn();
  const fixture = TestBed.createComponent(PrintSettingsPreview);
  fixture.componentRef.setInput('settings', requestFromFormValue(formValueFromRow(null)));
  fixture.componentRef.setInput('defaultFormats', { SalesInvoice: 'T80', Purchase: 'A5' });
  fixture.detectChanges();
  return { fixture, c: fixture.componentInstance, el: fixture.nativeElement as HTMLElement, svc, logo };
}

describe('PrintSettingsPreview', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('builds the preview once after the debounce, with the level default format, and renders it with the logo', async () => {
    const { fixture, svc, el, logo } = setup();
    expect(svc.preview).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(450);
    fixture.detectChanges();
    expect(svc.preview).toHaveBeenCalledTimes(1);
    expect(svc.preview).toHaveBeenCalledWith(expect.objectContaining({ branchId: null, documentType: 'SalesInvoice', format: 'T80' }));
    expect(logo).toHaveBeenCalledWith('logo-1');
    expect(el.querySelector('app-thermal-receipt')).not.toBeNull();
  });

  it('rebuilds when the settings change, and coalesces quick edits into one call', async () => {
    const { fixture, svc } = setup();
    await vi.advanceTimersByTimeAsync(450);
    fixture.componentRef.setInput('settings', { ...requestFromFormValue(formValueFromRow(null)), footerText: 'A' });
    fixture.detectChanges();
    await vi.advanceTimersByTimeAsync(100);
    fixture.componentRef.setInput('settings', { ...requestFromFormValue(formValueFromRow(null)), footerText: 'AB' });
    fixture.detectChanges();
    await vi.advanceTimersByTimeAsync(450);
    expect(svc.preview).toHaveBeenCalledTimes(2);
    expect(svc.preview).toHaveBeenLastCalledWith(expect.objectContaining({ settings: expect.objectContaining({ footerText: 'AB' }) }));
  });

  it('switching document type uses that type default format and only its allowed formats', async () => {
    const { fixture, c, svc } = setup();
    c.selectType('Purchase');
    fixture.detectChanges();
    expect(c.formats()).toEqual(['A4', 'A5']);
    expect(c.format()).toBe('A5');
    c.selectFormat('A4');
    expect(c.format()).toBe('A4');
    c.selectType('SalesInvoice'); // A4 is allowed there too, so the explicit pick stays
    expect(c.format()).toBe('A4');
    await vi.advanceTimersByTimeAsync(450);
    expect(svc.preview).toHaveBeenLastCalledWith(expect.objectContaining({ documentType: 'SalesInvoice', format: 'A4' }));
  });

  it('a logo change elsewhere (revision) rebuilds the preview', async () => {
    const { fixture, svc } = setup();
    await vi.advanceTimersByTimeAsync(450);
    fixture.componentRef.setInput('revision', 1);
    fixture.detectChanges();
    await vi.advanceTimersByTimeAsync(450);
    expect(svc.preview).toHaveBeenCalledTimes(2);
  });

  it('shows the server error and keeps working', async () => {
    const err = new HttpErrorResponse({ status: 400, error: { title: 'x', detail: 'A5 is not available for this document.' } });
    const { fixture, el } = setup(vi.fn(() => throwError(() => err)));
    await vi.advanceTimersByTimeAsync(450);
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="ps-preview-error"]')).not.toBeNull();
  });

  it('Print test page hands the request to the test tab through localStorage', () => {
    const { c } = setup();
    const open = vi.spyOn(window, 'open').mockImplementation(() => ({}) as Window);
    c.printTest();
    const url = open.mock.calls[0][0] as string;
    const key = url.split('/').pop()!;
    expect(url).toContain('/print/settings-test/');
    expect(JSON.parse(localStorage.getItem(PRINT_TEST_KEY_PREFIX + key)!).request).toMatchObject({ documentType: 'SalesInvoice', format: 'T80' });
    localStorage.removeItem(PRINT_TEST_KEY_PREFIX + key);
    open.mockRestore();
  });

  it('a blocked test print tab leaves no draft (bank details) in localStorage and says so', () => {
    const { c, fixture, el } = setup();
    const open = vi.spyOn(window, 'open').mockImplementation(() => null);
    c.printTest();
    fixture.detectChanges();
    expect(Object.keys(localStorage).filter((k) => k.startsWith(PRINT_TEST_KEY_PREFIX))).toEqual([]);
    expect(el.querySelector('[data-testid="ps-preview-error"]')?.textContent).toContain('blocked');
    open.mockRestore();
  });

  it('sweeps test print handoffs that were never picked up', () => {
    localStorage.setItem(PRINT_TEST_KEY_PREFIX + 'old', JSON.stringify({ at: 1000, request: {} }));
    localStorage.setItem(PRINT_TEST_KEY_PREFIX + 'new', JSON.stringify({ at: 1000 + PRINT_TEST_MAX_AGE_MS, request: {} }));
    localStorage.setItem('other', 'x');
    sweepStaleTestRequests(1000 + PRINT_TEST_MAX_AGE_MS + 1);
    expect(localStorage.getItem(PRINT_TEST_KEY_PREFIX + 'old')).toBeNull();
    expect(localStorage.getItem(PRINT_TEST_KEY_PREFIX + 'new')).not.toBeNull();
    expect(localStorage.getItem('other')).toBe('x');
    localStorage.clear();
  });

  it('Preview PDF opens the server-rendered sample', () => {
    const { c, svc } = setup();
    const tab = { location: { href: '' }, close: vi.fn() };
    const open = vi.spyOn(window, 'open').mockImplementation(() => tab as unknown as Window);
    c.openPdf();
    // The tab is opened inside the click, before the PDF arrives, so popup blockers allow it.
    expect(open).toHaveBeenCalledWith('about:blank', '_blank');
    expect(svc.previewPdf).toHaveBeenCalledWith(expect.objectContaining({ documentType: 'SalesInvoice' }));
    expect(tab.location.href).toBe('blob:logo');
    open.mockRestore();
  });
});
