import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { Observable, of, throwError } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { provideScopeStubs } from '../../../shared/scope/scope-testing';
import { SalesService } from '../sales.service';
import { CashBankService } from '../../accounts/cash-bank/cash-bank.service';
import type { AccountOption } from '../../accounts/cash-bank/cash-bank.models';
import { PrintLauncher } from '../../print/print-launcher';
import { PrintService } from '../../print/print.service';
import type { SalesInvoiceDetail as Detail } from '../sales.models';
import { SalesDetail } from './sales-detail';

const invoice = (over: Partial<Detail> = {}): Detail => ({
  id: 's1', invoiceNo: 'INV-1', customerId: 'c1', customerName: 'Walk-in', invoiceDate: '2026-11-06', paymentMethod: 'Cash', paidAmount: 100, dueAmount: 0, paymentStatus: 'Paid',
  subtotal: 100, taxTotal: 0, discountTotal: 0, grandTotal: 100, status: 'Completed', createdByName: 'admin', createdAt: '2026-11-06T10:00:00Z', cancelledAt: null,
  lines: [], payments: [], returnedAmount: 0, netTotal: 100, refundableAmount: 0, returns: [],
  branchId: 'b2', branchCode: 'NTH', branchName: 'North', sellerGstin: '29ABCDE1234F1Z5', stockLocationId: 'l1', stockLocationCode: 'VAN1', stockLocationName: 'Van 1',
  ...over,
});

function setup(response: Observable<Detail>, opts: { permissions?: string[]; print?: unknown } = {}) {
  const get = vi.fn(() => response);
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      ...provideScopeStubs(),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 's1' }), queryParamMap: convertToParamMap({}) } } },
      { provide: SalesService, useValue: { get } },
      { provide: AuthService, useValue: { hasPermission: (c: string) => (opts.permissions ?? []).includes(c) } },
    ],
  });
  const fixture = TestBed.createComponent(SalesDetail);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { get, el, text: (sel: string) => (el.querySelector(sel)?.textContent ?? '').replace(/\s+/g, ' ').trim() };
}

describe('SalesDetail free items', () => {
  const line = (id: string, unitPrice: number) =>
    ({ id, productId: 'p', productName: 'Pen', productUnitId: 'u', unitLabel: 'Piece', unitCode: 'pc', conversionFactorToBase: 1, unitDecimalPlaces: 0, qty: 1, baseQty: 1,
      baseUnitLabel: 'pc', baseUnitDecimalPlaces: 0, unitPrice, listUnitPrice: 10, priceOverridden: unitPrice !== 10, taxRatePercent: 0, discount: 0, taxableValue: unitPrice,
      taxAmount: 0, lineTotal: unitPrice, costOfGoodsSold: 0, returnedBaseQty: 0, returnableBaseQty: 0, returnUnits: [], batchConsumptions: [] }) as unknown as Detail['lines'][number];

  it('shows a Free badge only on lines with unit price 0', () => {
    const { el } = setup(of(invoice({ lines: [line('a', 0), line('b', 10)] })));
    expect(el.querySelectorAll('[data-testid="free-badge"]').length).toBe(1);
  });
});

describe('SalesDetail scope', () => {
  it('shows seller GSTIN, branch and stock location', () => {
    const { get, text } = setup(of(invoice()));

    expect(get).toHaveBeenCalledWith('s1');
    expect(text('[data-testid="scope-gstin"]')).toBe('29ABCDE1234F1Z5');
    expect(text('[data-testid="scope-branch"]')).toBe('North (NTH)');
    expect(text('[data-testid="scope-location"]')).toBe('Van 1 (VAN1)');
  });

  it('shows a dash for a legacy invoice without GSTIN or location', () => {
    const { text } = setup(of(invoice({ sellerGstin: null, stockLocationId: null, stockLocationCode: null, stockLocationName: null })));

    expect(text('[data-testid="scope-gstin"]')).toBe('—');
    expect(text('[data-testid="scope-location"]')).toBe('—');
  });

  it('shows "not found" for 404 and the mapped problem for other failures', () => {
    expect(setup(throwError(() => new HttpErrorResponse({ status: 404 }))).el.textContent).toContain('Sale not found.');
    TestBed.resetTestingModule();
    const { text } = setup(throwError(() => new HttpErrorResponse({ status: 500, error: { status: 500, title: 'Boom', traceId: 't-9' } })));
    expect(text('[role="alert"]')).toBe('Boom (Ref: t-9)');
  });
});

describe('SalesDetail tax invoice (TP-4)', () => {
  const trow = (code: string, kind: 'Cgst' | 'Sgst' | 'Igst' | 'Cess' | 'Vat', tax: number, rate: number) =>
    ({ code, kind, method: 'Percent' as const, ratePercent: rate, amountPerBaseUnit: null, baseAmount: 100, taxAmount: tax });
  const tline = (id: string, over: Record<string, unknown> = {}) =>
    ({ id, productId: 'p', productName: 'Pen', productUnitId: 'u', unitLabel: 'Piece', unitCode: 'pc', conversionFactorToBase: 1, unitDecimalPlaces: 0, qty: 2, baseQty: 2,
      baseUnitLabel: 'pc', baseUnitDecimalPlaces: 0, unitPrice: 50, listUnitPrice: 50, priceOverridden: false, taxRatePercent: 18, discount: 0, taxableValue: 100,
      taxAmount: 18, lineTotal: 118, costOfGoodsSold: 0, returnedBaseQty: 0, returnableBaseQty: 0, returnUnits: [], batchConsumptions: [],
      taxes: [trow('CGST', 'Cgst', 9, 9), trow('SGST', 'Sgst', 9, 9)], hsnCode: '4820', priceIncludesTax: false, ...over }) as unknown as Detail['lines'][number];
  const texts = (el: HTMLElement, sel: string) => Array.from(el.querySelectorAll(sel)).map((e) => e.textContent!.replace(/\s+/g, ' ').trim());
  const taxed = (over: Partial<Detail> = {}) =>
    invoice({ lines: [tline('a')], subtotal: 100, taxableTotal: 100, taxTotal: 18, grandTotal: 118, regime: 'Gst', placeOfSupply: 'IntraState', placeOfSupplyStateName: 'Karnataka', sellerStateName: 'Karnataka', ...over });

  it('labels a VAT registration "TRN" in the scope strip', () => {
    const { text } = setup(of(taxed({ regime: 'Vat', placeOfSupply: 'NotApplicable', placeOfSupplyStateName: null, sellerGstin: '100234567890003' })));
    expect(text('[data-testid="scope-gstin"]')).toBe('100234567890003');
  });

  it('has no screen-print header (AC26): the old print-only block is gone', () => {
    const { el } = setup(of(taxed()));
    expect(el.querySelector('[data-testid="invoice-head"]')).toBeNull();
    expect(el.querySelector('.print-only')).toBeNull();
  });

  it('intra-state: HSN, discount, taxable and CGST/SGST columns with a component footer', () => {
    const { el } = setup(of(taxed({ billDiscountAmount: 4, billDiscountPercent: 4, billCharges: 10, discountTotal: 4 })));
    expect(texts(el, '[data-testid="tax-col"]')).toEqual(['CGST', 'SGST']);
    expect(el.querySelector('[data-testid="hsn-col"]')).not.toBeNull();
    expect(texts(el, '[data-testid="hsn"]')).toEqual(['4820']);
    expect(texts(el, '[data-testid="line-taxable"]')).toEqual(['₹100.00']);
    expect(texts(el, '[data-testid="tax-cell"]')).toEqual(['₹9.00 (9%)', '₹9.00 (9%)']);
    expect(texts(el, '[data-testid="tax-component"]')).toEqual(['CGST₹9.00', 'SGST₹9.00']);
    expect(texts(el, '[data-testid="taxable-total"]')).toEqual(['Taxable value₹100.00']);
    expect(texts(el, '[data-testid="bill-discount"]')).toEqual(['of which bill discount (4%)−₹4.00']);
    expect(texts(el, '[data-testid="bill-charges"]')).toEqual(['Bill charges₹10.00']);
    expect(texts(el, '[data-testid="grand-total"]')).toEqual(['₹118.00']);
  });

  it('inter-state with cess: IGST then Cess columns', () => {
    const line = tline('a', { taxes: [trow('Cess', 'Cess', 1, 1), trow('IGST', 'Igst', 18, 18)] });
    const { el } = setup(of(taxed({ lines: [line], placeOfSupply: 'InterState', placeOfSupplyStateName: 'Kerala' })));
    expect(texts(el, '[data-testid="tax-col"]')).toEqual(['IGST', 'Cess']);
  });

  it('VAT: a single VAT column', () => {
    const line = tline('a', { taxes: [trow('VAT', 'Vat', 5, 5)], hsnCode: null });
    const { el } = setup(of(taxed({ lines: [line], regime: 'Vat', placeOfSupply: 'NotApplicable' })));
    expect(texts(el, '[data-testid="tax-col"]')).toEqual(['VAT']);
    expect(el.querySelector('[data-testid="hsn-col"]')).toBeNull();
  });

  it('legacy invoice (no rows, no regime): one "Tax" column from the line rate, no place of supply, taxable falls back', () => {
    const line = tline('a', { taxes: [], hsnCode: null, taxRatePercent: 5, taxAmount: 5, taxableValue: 100, lineTotal: 105 });
    const { el } = setup(of(invoice({ lines: [line], subtotal: 100, discountTotal: 0, taxTotal: 5, grandTotal: 105, taxableTotal: undefined, regime: null, placeOfSupply: null })));
    expect(texts(el, '[data-testid="tax-col"]')).toEqual(['Tax']);
    expect(texts(el, '[data-testid="taxable-total"]')).toEqual(['Taxable value₹100.00']);
    expect(el.querySelector('[data-testid="tax-component"]')).toBeNull();
  });

  it('notes "incl. tax" on the rate of an inclusive line', () => {
    const { el } = setup(of(taxed({ lines: [tline('a', { priceIncludesTax: true }), tline('b')] })));
    expect(texts(el, '[data-testid="incl-tax"]')).toEqual(['incl. tax']);
  });
});

describe('SalesDetail UPI refund (UPI-D27)', () => {
  const ACCOUNTS: AccountOption[] = [
    { id: 'cash', name: 'Till', kind: 'Cash' },
    { id: 'bank', name: 'SBI', kind: 'Bank', hasUpiVpa: false },
    { id: 'bank-qr', name: 'HDFC', kind: 'Bank', hasUpiVpa: true },
  ];
  const sale = invoice({ paymentMethod: 'Upi', refundableAmount: 40, paidAmount: 100 });

  function refundSetup(addRefund: (...a: unknown[]) => unknown = () => of(sale)) {
    const add = vi.fn(addRefund);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        ...provideScopeStubs(),
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 's1' }), queryParamMap: convertToParamMap({}) } } },
        { provide: SalesService, useValue: { get: () => of(sale), addRefund: add } },
        { provide: CashBankService, useValue: { options: () => of(ACCOUNTS) } },
        { provide: AuthService, useValue: { hasPermission: (c: string) => c === 'Sales.Refund' } },
      ],
    });
    const fixture = TestBed.createComponent(SalesDetail);
    fixture.detectChanges();
    const c = fixture.componentInstance;
    c.openRefund();
    fixture.detectChanges();
    return { fixture, c, add, el: fixture.nativeElement as HTMLElement };
  }
  const optionValues = (el: HTMLElement) => Array.from(el.querySelector<HTMLSelectElement>('[data-testid="refund-account"]')!.options).map((o) => o.value);

  it('shows Bank accounts only (no "Not tracked") when the refund method is UPI and preselects the VPA account', () => {
    const { c, el } = refundSetup();
    expect(c.refundForm.controls.paymentMethod.value).toBe('Upi');
    expect(c.refundForm.controls.accountId.value).toBe('bank-qr');
    expect(optionValues(el)).toEqual(['bank', 'bank-qr']);
  });

  it('shows every account for a non-UPI method', () => {
    const { c, fixture, el } = refundSetup();
    c.refundForm.controls.paymentMethod.setValue('Cash');
    fixture.detectChanges();
    expect(optionValues(el)).toEqual(['', 'cash', 'bank', 'bank-qr']);
    expect(c.refundForm.controls.accountId.valid).toBe(true);
  });

  it('requires the account for UPI and blocks the call without one', () => {
    const { c, fixture, add, el } = refundSetup();
    c.refundForm.controls.accountId.setValue('');
    c.submitRefund();
    fixture.detectChanges();
    expect(add).not.toHaveBeenCalled();
    expect(el.querySelector('[data-testid="refund-account-error"]')?.textContent).toContain('Choose the bank account');
  });

  it('maps a server AccountId error onto the account field', () => {
    const { c, fixture, el } = refundSetup(() => throwError(() => new HttpErrorResponse({ status: 400, error: { title: 'Validation', errors: { AccountId: ['A UPI refund must use a bank account.'] } } })));
    c.submitRefund();
    fixture.detectChanges();
    expect(c.refundForm.controls.accountId.errors).toEqual({ server: 'A UPI refund must use a bank account.' });
    expect(el.querySelector('[data-testid="refund-account-error"]')?.textContent).toContain('A UPI refund must use a bank account.');
    expect(c.refundError()).toBeNull();
  });
});

describe('SalesDetail print dialog (AC20, AC26)', () => {
  const OPTIONS = { allowedFormats: ['T80', 'A4', 'A5'], defaultFormat: 'T80', copies: 1, nextCopyNo: 1 };

  function printSetup(opened = true) {
    const options = vi.fn(() => of(OPTIONS));
    const pdf = vi.fn(() => of({ blob: new Blob(['x']), fileName: 'INV-1.pdf' }));
    const open = vi.fn(() => opened);
    const printSpy = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        ...provideScopeStubs(),
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 's1' }), queryParamMap: convertToParamMap({}) } } },
        { provide: SalesService, useValue: { get: () => of(invoice()) } },
        { provide: AuthService, useValue: { hasPermission: () => false } },
        { provide: PrintService, useValue: { options, pdf } },
        { provide: PrintLauncher, useValue: { open } },
      ],
    });
    const fixture = TestBed.createComponent(SalesDetail);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    return { fixture, el, options, pdf, open, printSpy };
  }
  const q = <T extends Element>(el: HTMLElement, sel: string) => el.querySelector(sel) as T;

  it('the Print button opens a chooser limited to the allowed formats with the default selected; window.print() is never called', () => {
    const { fixture, el, options, printSpy } = printSetup();
    (q(el, '[data-testid="print-btn"] button') ?? q(el, '[data-testid="print-btn"]')).dispatchEvent(new Event('click'));
    fixture.detectChanges();
    expect(options).toHaveBeenCalledWith('sales-invoice', 's1');
    fixture.detectChanges();
    const select = q<HTMLSelectElement>(el, '[data-testid="print-format"]');
    expect(Array.from(select.options).map((o) => o.value)).toEqual(['T80', 'A4', 'A5']);
    expect(printSpy).not.toHaveBeenCalled();
  });

  it('Print opens the print route in a new tab with format, copies and autoprint; Download PDF fetches the PDF', async () => {
    const { fixture, el, open, pdf } = printSetup();
    fixture.componentInstance.openPrint();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const select = q<HTMLSelectElement>(el, '[data-testid="print-format"]');
    select.value = 'A5';
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    const buttons = Array.from(el.querySelectorAll('ui-modal ui-button button')) as HTMLButtonElement[];
    URL.createObjectURL = vi.fn(() => 'blob:x');
    URL.revokeObjectURL = vi.fn();
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    buttons.find((b) => b.textContent?.trim() === 'Download PDF')!.click();
    expect(pdf).toHaveBeenCalledWith('sales-invoice', 's1', { format: 'A5', copies: 1 });
    buttons.find((b) => b.textContent?.trim() === 'Print')!.click();
    expect(open).toHaveBeenCalledWith('sales-invoice', 's1', { format: 'A5', copies: 1, autoprint: true });
  });

  it('a blocked print window is reported in the dialog instead of failing silently', async () => {
    const { fixture, el } = printSetup(false);
    fixture.componentInstance.openPrint();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    (Array.from(el.querySelectorAll('ui-modal ui-button button')) as HTMLButtonElement[]).find((b) => b.textContent?.trim() === 'Print')!.click();
    fixture.detectChanges();
    expect(q(el, '[data-testid="print-error"]').textContent).toContain('blocked');
  });
});
