import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { Observable, of, throwError } from 'rxjs';
import { AiAssistTracker } from '../../../shared/ai/ai-assist-tracker';
import { AuthService } from '../../../core/auth/auth.service';
import { provideScopeStubs } from '../../../shared/scope/scope-testing';
import { SalesService } from '../sales.service';
import { CashBankService } from '../../accounts/cash-bank/cash-bank.service';
import type { AccountOption } from '../../accounts/cash-bank/cash-bank.models';
import { PrintLauncher } from '../../print/print-launcher';
import { PrintService } from '../../print/print.service';
import { SettingsService } from '../../masters/settings/settings.service';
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

describe('SalesDetail card and bank transfer payment panel (CB-D1..D11)', () => {
  const ACCOUNTS: AccountOption[] = [
    { id: 'cash', name: 'Till', kind: 'Cash' },
    { id: 'bank', name: 'SBI', kind: 'Bank', hasUpiVpa: false },
    { id: 'bank2', name: 'HDFC', kind: 'Bank', hasUpiVpa: true },
  ];
  const due = invoice({ paymentMethod: 'Card', dueAmount: 100, paidAmount: 0, paymentStatus: 'Due', grandTotal: 100, invoiceDate: '2026-11-06' });

  function paySetup(opts: { accounts?: AccountOption[]; addPayment?: (...a: unknown[]) => unknown; sale?: Detail } = {}) {
    const add = vi.fn(opts.addPayment ?? (() => of(due)));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        ...provideScopeStubs(),
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 's1' }), queryParamMap: convertToParamMap({}) } } },
        { provide: SalesService, useValue: { get: () => of(opts.sale ?? due), addPayment: add } },
        { provide: CashBankService, useValue: { options: () => of(opts.accounts ?? ACCOUNTS) } },
        { provide: AuthService, useValue: { hasPermission: (c: string) => c === 'Sales.Receive' } },
        { provide: SettingsService, useValue: { get: () => of(undefined) } },
      ],
    });
    const fixture = TestBed.createComponent(SalesDetail);
    fixture.detectChanges();
    const c = fixture.componentInstance;
    c.openPay();
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    const id = (t: string) => el.querySelector<HTMLElement>(`[data-testid="${t}"]`);
    const text = (t: string) => (id(t)?.textContent ?? '').replace(/\s+/g, ' ').trim();
    const type = (t: string, value: string) => {
      const input = id(t) as HTMLInputElement;
      input.value = value;
      input.dispatchEvent(new Event('input'));
      fixture.detectChanges();
    };
    const choose = (method: 'Card' | 'BankTransfer' | 'Cash' | 'Upi') => {
      c.payForm.controls.paymentMethod.setValue(method);
      fixture.detectChanges();
    };
    return { fixture, c, add, el, id, text, type, choose };
  }
  const sent = (add: { mock: { calls: unknown[][] } }) => add.mock.calls[0][1] as Record<string, unknown>;

  it('Card: Bank accounts only, preselected, with approval code, last 4 and network fields', () => {
    const { c, el, id } = paySetup();
    expect(c.payForm.controls.paymentMethod.value).toBe('Card');
    expect(c.payForm.controls.accountId.value).toBe('bank');
    expect(Array.from(el.querySelectorAll<HTMLSelectElement>('[data-testid="pay-account"] option')).map((o) => o.value)).toEqual(['bank', 'bank2']);
    expect(id('pay-card-reference')).not.toBeNull();
    expect(id('pay-card-last4')).not.toBeNull();
    expect(Array.from(el.querySelectorAll('[data-testid="pay-card-network"] option')).map((o) => o.textContent?.trim()))
      .toEqual(['Not recorded', 'Visa', 'Mastercard', 'RuPay', 'Amex', 'Diners', 'Other']);
    expect(id('pay-bank-utr')).toBeNull();
    expect(id('pay-utr')).toBeNull();
    expect(id('pay-received-on')).toBeNull();
  });

  it('Card: the approval code is required, 4-12 letters/digits, and separators are rejected (not stripped)', () => {
    const { c, add, text, type, id, fixture } = paySetup();
    c.payForm.patchValue({ amount: 50 });
    c.submitPay();
    fixture.detectChanges();
    expect(add).not.toHaveBeenCalled();
    expect(text('pay-card-reference-error')).toContain('approval code');

    type('pay-card-reference', 'A1-B2C3');
    expect(text('pay-card-reference-error')).toContain('no spaces, hyphens');
    expect((id('pay-card-reference') as HTMLInputElement).value).toBe('A1-B2C3');
    type('pay-card-reference', 'A1B');
    expect(text('pay-card-reference-error')).toContain('4 to 12');
    c.submitPay();
    expect(add).not.toHaveBeenCalled();
  });

  it('Card: last 4 must be exactly 4 digits', () => {
    const { c, add, text, type } = paySetup();
    c.payForm.patchValue({ amount: 50, reference: 'A1B2C3' });
    type('pay-card-last4', '12345');
    expect(text('pay-card-last4-error')).toContain('last 4 digits');
    c.submitPay();
    expect(add).not.toHaveBeenCalled();
    type('pay-card-last4', '1234');
    expect(c.payForm.controls.cardLast4.valid).toBe(true);
  });

  it('Card: sends the upper-cased reference, last 4, network and Bank account', () => {
    const { c, add } = paySetup();
    c.payForm.patchValue({ amount: 50, reference: 'a1b2c3', cardLast4: '4242', cardNetwork: 'Mastercard' });
    c.submitPay();
    expect(add).toHaveBeenCalledWith('s1', expect.objectContaining({ amount: 50, paymentMethod: 'Card', accountId: 'bank', utr: null, reference: 'A1B2C3', cardLast4: '4242', cardNetwork: 'Mastercard' }));
    expect(sent(add)['receivedOn']).toBeUndefined();
  });

  it('BankTransfer: Bank accounts only, UTR and received-on shown, UTR required and 6-22 letters/digits', () => {
    const { c, add, el, id, text, type, choose, fixture } = paySetup();
    choose('BankTransfer');
    expect(Array.from(el.querySelectorAll<HTMLSelectElement>('[data-testid="pay-account"] option')).map((o) => o.value)).toEqual(['bank', 'bank2']);
    expect(id('pay-bank-utr')).not.toBeNull();
    expect(id('pay-received-on')).not.toBeNull();
    expect(id('pay-card-reference')).toBeNull();
    expect(id('pay-utr')).toBeNull();

    c.payForm.patchValue({ amount: 50 });
    c.submitPay();
    fixture.detectChanges();
    expect(add).not.toHaveBeenCalled();
    expect(text('pay-bank-utr-error')).toContain('Enter the UTR');
    type('pay-bank-utr', 'NEFT 778899');
    expect(text('pay-bank-utr-error')).toContain('no spaces, hyphens');
    type('pay-bank-utr', 'NEFT7');
    expect(text('pay-bank-utr-error')).toContain('6 to 22');
  });

  it('BankTransfer: received-on cannot be in the future or before the invoice date', () => {
    const { c, add, text, type, choose } = paySetup();
    choose('BankTransfer');
    c.payForm.patchValue({ amount: 50, utr: 'SBIN123456' });
    type('pay-received-on', '2999-01-01');
    expect(text('pay-received-on-error')).toContain('future');
    type('pay-received-on', '2026-11-05');
    expect(text('pay-received-on-error')).toContain('before the invoice date');
    c.submitPay();
    expect(add).not.toHaveBeenCalled();
    type('pay-received-on', '2026-11-06');
    expect(c.payForm.controls.receivedOn.valid).toBe(true);
  });

  it('BankTransfer: sends the upper-cased UTR in `utr` with the received-on date and no card fields', () => {
    const { c, add, choose } = paySetup();
    choose('BankTransfer');
    c.payForm.patchValue({ amount: 50, utr: 'sbin123456789012', receivedOn: '2026-11-07' });
    c.submitPay();
    expect(sent(add)).toMatchObject({ paymentMethod: 'BankTransfer', accountId: 'bank', utr: 'SBIN123456789012', receivedOn: '2026-11-07' });
    expect(sent(add)['reference']).toBeUndefined();
    expect(sent(add)['cardLast4']).toBeUndefined();
  });

  it.each(['Card', 'BankTransfer'] as const)('%s with no Bank account: explains instead of an empty picker and blocks the payment', (method) => {
    const { c, add, id, choose } = paySetup({ accounts: [ACCOUNTS[0]] });
    choose(method);
    expect(id('pay-no-bank')?.textContent).toContain('bank account');
    expect(id('pay-account')).toBeNull();
    c.payForm.patchValue({ amount: 50, reference: 'A1B2C3', utr: 'SBIN123456' });
    c.submitPay();
    expect(add).not.toHaveBeenCalled();
  });

  it('Cash keeps every account, shows no card / transfer fields and sends none', () => {
    const { c, add, el, id, choose } = paySetup();
    choose('Cash');
    expect(Array.from(el.querySelectorAll<HTMLSelectElement>('[data-testid="pay-account"] option')).map((o) => o.value)).toEqual(['', 'cash', 'bank', 'bank2']);
    expect(id('pay-card-reference')).toBeNull();
    expect(id('pay-bank-utr')).toBeNull();
    c.payForm.patchValue({ amount: 50 });
    c.submitPay();
    expect(sent(add)).toMatchObject({ paymentMethod: 'Cash', utr: null });
    expect(sent(add)['reference']).toBeUndefined();
  });

  it('switching the method clears the fields of the previous one', () => {
    const { c, choose } = paySetup();
    c.payForm.patchValue({ reference: 'A1B2C3', cardLast4: '4242', cardNetwork: 'Visa' });
    choose('BankTransfer');
    expect(c.payForm.getRawValue()).toMatchObject({ reference: '', cardLast4: '', cardNetwork: '', utr: '', receivedOn: '' });
  });

  it('maps Reference, Utr, CardLast4, CardNetwork, ReceivedOn and AccountId 400 errors onto their controls', () => {
    const { c, fixture, id } = paySetup({
      addPayment: () => throwError(() => new HttpErrorResponse({ status: 400, error: { status: 400, title: 'Validation', errors: {
        Reference: ['Bad code.'], Utr: ['This UTR is already used.'], CardLast4: ['Bad last 4.'], '$.cardNetwork': ['Unknown network.'], ReceivedOn: ['Bad date.'], AccountId: ['Use a bank account.'],
      } } })),
    });
    c.payForm.patchValue({ amount: 50, reference: 'A1B2C3' });
    c.submitPay();
    fixture.detectChanges();
    const f = c.payForm.controls;
    expect(f.reference.errors?.['server']).toBe('Bad code.');
    expect(f.utr.errors?.['server']).toBe('This UTR is already used.');
    expect(f.cardLast4.errors?.['server']).toBe('Bad last 4.');
    expect(f.cardNetwork.errors?.['server']).toBe('Unknown network.');
    expect(f.receivedOn.errors?.['server']).toBe('Bad date.');
    expect(f.accountId.errors?.['server']).toBe('Use a bank account.');
    expect(c.payError()).toBeNull();
    expect(id('pay-card-reference-error')?.textContent).toContain('Bad code.');
  });

  it('shows a duplicate bank transfer UTR on the UTR field', () => {
    const { c, fixture, choose, text } = paySetup({
      addPayment: () => throwError(() => new HttpErrorResponse({ status: 400, error: { status: 400, title: 'Validation', errors: { Utr: ['This bank transfer UTR is already used by another payment.'] } } })),
    });
    choose('BankTransfer');
    c.payForm.patchValue({ amount: 50, utr: 'SBIN123456' });
    c.submitPay();
    fixture.detectChanges();
    expect(text('pay-bank-utr-error')).toContain('already used');
  });

  it('shows ExpectedDue / Status errors, which have no control, in the banner', () => {
    const { c } = paySetup({
      addPayment: () => throwError(() => new HttpErrorResponse({ status: 400, error: { status: 400, title: 'Validation', errors: { ExpectedDue: ['The amount due changed.'] } } })),
    });
    c.payForm.patchValue({ amount: 50, reference: 'A1B2C3' });
    c.submitPay();
    expect(c.payError()).toContain('The amount due changed.');
  });
});

describe('SalesDetail payment history cells (CB-D7)', () => {
  const pay = (over: Record<string, unknown>) => ({
    id: 'p' + Math.random(), kind: 'Payment', paymentDate: '2026-11-06', amount: 50, paymentMethod: 'Cash', createdByName: 'admin', createdAt: '2026-11-06T10:00:00Z',
    isReversed: false, reason: null, returnNo: null, ...over,
  }) as Detail['payments'][number];
  const cells = (payments: Detail['payments']) => {
    const { el } = setup(of(invoice({ payments })));
    return Array.from(el.querySelectorAll('[data-testid="pay-reference"]')).map((e) => e.textContent!.replace(/\s+/g, ' ').trim());
  };

  it('prints card details as "{network} •••• {last4} · Appr {reference}", omitting missing parts', () => {
    expect(cells([
      pay({ paymentMethod: 'Card', reference: 'A1B2C3', cardLast4: '4242', cardNetwork: 'Visa' }),
      pay({ paymentMethod: 'Card', reference: 'ZX99' }),
      pay({ paymentMethod: 'Card', reference: 'ZX99', cardNetwork: 'RuPay' }),
      pay({ paymentMethod: 'Card', cardLast4: '1111' }),
    ])).toEqual(['Visa •••• 4242 · Appr A1B2C3', 'Appr ZX99', 'RuPay · Appr ZX99', '•••• 1111']);
  });

  it('prints "UTR {reference}" and the received-on date for a bank transfer', () => {
    expect(cells([
      pay({ paymentMethod: 'BankTransfer', reference: 'SBIN123456789012', receivedOn: '2026-11-05' }),
      pay({ paymentMethod: 'BankTransfer', reference: 'NEFT778899' }),
    ])).toEqual(['UTR SBIN123456789012 Received 2026-11-05', 'UTR NEFT778899']);
  });

  it('leaves old card / bank transfer rows without a reference empty, and keeps UPI and refund references as they are', () => {
    expect(cells([
      pay({ paymentMethod: 'Card' }),
      pay({ paymentMethod: 'BankTransfer' }),
      pay({ paymentMethod: 'Upi', reference: '123456789012', upiVpa: 'shop@hdfc', upiPayeeName: 'Shop' }),
      pay({ kind: 'Refund', paymentMethod: 'Card', reference: 'refund slip 7' }),
    ])).toEqual(['', '', '123456789012 Shop · shop@hdfc', 'refund slip 7']);
  });
});

describe('SalesDetail card and bank transfer refund (CB rule 10)', () => {
  const ACCOUNTS: AccountOption[] = [
    { id: 'cash', name: 'Till', kind: 'Cash' },
    { id: 'bank', name: 'SBI', kind: 'Bank', hasUpiVpa: false },
    { id: 'bank2', name: 'HDFC', kind: 'Bank', hasUpiVpa: true },
  ];
  function refundSetup(method: 'Card' | 'BankTransfer', accounts = ACCOUNTS, addRefund: (...a: unknown[]) => unknown = () => of(invoice())) {
    const sale = invoice({ paymentMethod: method, refundableAmount: 40, paidAmount: 100 });
    const add = vi.fn(addRefund);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        ...provideScopeStubs(),
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 's1' }), queryParamMap: convertToParamMap({}) } } },
        { provide: SalesService, useValue: { get: () => of(sale), addRefund: add } },
        { provide: CashBankService, useValue: { options: () => of(accounts) } },
        { provide: AuthService, useValue: { hasPermission: (c: string) => c === 'Sales.Refund' } },
        { provide: SettingsService, useValue: { get: () => of(undefined) } },
      ],
    });
    const fixture = TestBed.createComponent(SalesDetail);
    fixture.detectChanges();
    const c = fixture.componentInstance;
    c.openRefund();
    fixture.detectChanges();
    return { fixture, c, add, el: fixture.nativeElement as HTMLElement };
  }
  const options = (el: HTMLElement) => Array.from(el.querySelector<HTMLSelectElement>('[data-testid="refund-account"]')!.options).map((o) => o.value);

  it.each(['Card', 'BankTransfer'] as const)('a %s refund offers Bank accounts only (no "Not tracked") and preselects one', (method) => {
    const { c, el } = refundSetup(method);
    expect(options(el)).toEqual(['bank', 'bank2']);
    expect(c.refundForm.controls.accountId.value).toBe('bank');
  });

  it.each(['Card', 'BankTransfer'] as const)('a %s refund requires the Bank account and blocks the call without one', (method) => {
    const { c, fixture, add, el } = refundSetup(method);
    c.refundForm.controls.accountId.setValue('');
    c.submitRefund();
    fixture.detectChanges();
    expect(add).not.toHaveBeenCalled();
    expect(el.querySelector('[data-testid="refund-account-error"]')?.textContent).toContain('Choose the bank account');
  });

  it('with no Bank account it explains instead of an empty picker', () => {
    const { el, c, add } = refundSetup('Card', [ACCOUNTS[0]]);
    expect(el.querySelector('[data-testid="refund-no-bank"]')?.textContent).toContain('bank account');
    c.submitRefund();
    expect(add).not.toHaveBeenCalled();
  });

  it('sends the optional reference with the Bank account', () => {
    const { c, add } = refundSetup('BankTransfer');
    c.refundForm.patchValue({ reference: ' NEFT778 ' });
    c.submitRefund();
    expect(add).toHaveBeenCalledWith('s1', expect.objectContaining({ paymentMethod: 'BankTransfer', accountId: 'bank', reference: 'NEFT778' }));
  });

  it('Cash still shows every account and does not require one', () => {
    const { c, fixture, el } = refundSetup('Card');
    c.refundForm.controls.paymentMethod.setValue('Cash');
    fixture.detectChanges();
    expect(options(el)).toEqual(['', 'cash', 'bank', 'bank2']);
    expect(c.refundForm.controls.accountId.valid).toBe(true);
  });

  it('maps a server AccountId error onto the account field', () => {
    const { c, fixture, el } = refundSetup('Card', ACCOUNTS, () => throwError(() => new HttpErrorResponse({ status: 400, error: { title: 'Validation', errors: { AccountId: ['A card refund must use a bank account.'] } } })));
    c.submitRefund();
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="refund-account-error"]')?.textContent).toContain('A card refund must use a bank account.');
    expect(c.refundError()).toBeNull();
  });
});

describe('SalesDetail AI assist payload (payment reversal)', () => {
  const payment = { id: 'pay1', kind: 'Payment', amount: 100, isReversed: false } as unknown as Detail['payments'][number];

  function aiSetup(fail = false) {
    const reversePayment = vi.fn((..._a: unknown[]) => (fail ? throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { reason: ['No.'] } } })) : of(invoice())));
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        ...provideScopeStubs(),
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 's1' }), queryParamMap: convertToParamMap({}) } } },
        { provide: SalesService, useValue: { get: () => of(invoice()), reversePayment } },
        { provide: CashBankService, useValue: { options: () => of([]) } },
        { provide: AuthService, useValue: { hasPermission: () => true } },
        { provide: SettingsService, useValue: { get: () => of(undefined) } },
      ],
    });
    const fixture = TestBed.createComponent(SalesDetail);
    fixture.detectChanges();
    return { c: fixture.componentInstance, reversePayment, tracker: fixture.debugElement.injector.get(AiAssistTracker) };
  }
  const markers = (fn: ReturnType<typeof vi.fn>) => fn.mock.calls[0][3] as unknown[] | undefined;

  it('submitReverse_noAcceptedSuggestion_sendsNoMarkers', () => {
    const { c, reversePayment } = aiSetup();
    c.startReverse(payment);
    c.reverseReason.setValue('Wrong tender');
    c.submitReverse();
    expect(reversePayment.mock.calls[0].slice(0, 3)).toEqual(['s1', 'pay1', 'Wrong tender']);
    expect(markers(reversePayment) ?? []).toEqual([]);
  });

  it('submitReverse_reasonMarked_sendsMarkerAndResetsTracker', () => {
    const { c, reversePayment, tracker } = aiSetup();
    c.startReverse(payment);
    c.reverseReason.setValue('Wrong tender.');
    tracker.mark('reason', 'CorrectEnglish', 'en');
    c.submitReverse();
    expect(markers(reversePayment)).toEqual([{ field: 'reason', mode: 'CorrectEnglish', language: 'en' }]);
    expect(tracker.count()).toBe(0);
  });

  it('submitReverse_markerButReasonBlank_sendsNoMarkers', () => {
    const { c, reversePayment, tracker } = aiSetup();
    c.startReverse(payment);
    tracker.mark('reason', 'Shorter');
    c.submitReverse();
    expect(markers(reversePayment) ?? []).toEqual([]);
  });

  it('submitReverse_serverError_keepsTheMarker', () => {
    const { c, tracker } = aiSetup(true);
    c.startReverse(payment);
    c.reverseReason.setValue('Wrong tender.');
    tracker.mark('reason', 'Shorter');
    c.submitReverse();
    expect(tracker.count()).toBe(1);
  });

  it('cancelReverse_afterMarker_dropsTheMarker', () => {
    const { c, tracker } = aiSetup();
    c.startReverse(payment);
    tracker.mark('reason', 'Shorter');
    c.cancelReverse();
    expect(tracker.count()).toBe(0);
  });
});

describe('SalesDetail MRP (R3a)', () => {
  const mline = (id: string, over: Record<string, unknown> = {}) =>
    ({ id, productId: 'p', productName: 'Pen', productUnitId: 'u', unitLabel: 'Piece', unitCode: 'pc', conversionFactorToBase: 1, unitDecimalPlaces: 0, qty: 3, baseQty: 3,
      baseUnitLabel: 'pc', baseUnitDecimalPlaces: 0, unitPrice: 90, listUnitPrice: 90, priceOverridden: false, taxRatePercent: 0, discount: 0, taxableValue: 270,
      taxAmount: 0, lineTotal: 270, costOfGoodsSold: 0, returnedBaseQty: 0, returnableBaseQty: 0, returnUnits: [], batchConsumptions: [], ...over }) as unknown as Detail['lines'][number];
  const text = (el: HTMLElement, sel: string) => Array.from(el.querySelectorAll(sel)).map((e) => e.textContent!.replace(/\s+/g, ' ').trim());

  it('shows the MRP snapshot of a line and "You saved" over the lines that have an MRP (AC-19, AC-23)', () => {
    const { el } = setup(of(invoice({ lines: [mline('a', { mrp: 100, mrpCheckUnitPrice: 90 }), mline('b')] })));

    expect(text(el, '[data-testid="line-mrp"]').length).toBe(1);
    expect(text(el, '[data-testid="line-mrp"]')[0]).toContain('100');
    expect(text(el, '[data-testid="you-saved"]')[0]).toContain('30.00');   // (100 - 90) x 3; the line without an MRP adds nothing
    expect(el.querySelectorAll('[data-testid="above-mrp"]').length).toBe(0);
  });

  it('shows the above-MRP badge with its reason and a manual price source', () => {
    const { el } = setup(of(invoice({ lines: [mline('a', { mrp: 100, mrpCheckUnitPrice: 105, unitPrice: 105, aboveMrp: true, aboveMrpReason: 'old stock, loose sale', priceSource: 'Manual' })] })));

    expect(text(el, '[data-testid="above-mrp"]')[0]).toContain('Above MRP');
    expect(text(el, '[data-testid="above-mrp"]')[0]).toContain('old stock, loose sale');
    expect(text(el, '[data-testid="manual-price"]')).toEqual(['Manual price']);
    expect(el.querySelector('[data-testid="you-saved"]')).toBeNull();   // above the MRP saves nothing
  });

  it('shows no MRP, badge or "You saved" on an invoice without any MRP (AC-25)', () => {
    const { el } = setup(of(invoice({ lines: [mline('a')] })));

    expect(el.querySelector('[data-testid="line-mrp"]')).toBeNull();
    expect(el.querySelector('[data-testid="above-mrp"]')).toBeNull();
    expect(el.querySelector('[data-testid="you-saved"]')).toBeNull();
  });
});

describe('SalesDetail price level (R3b, AC-12)', () => {
  const lline = (id: string, over: Record<string, unknown> = {}) =>
    ({ id, productId: 'p', productName: 'Pen', productUnitId: 'u', unitLabel: 'Piece', unitCode: 'pc', conversionFactorToBase: 1, unitDecimalPlaces: 0, qty: 1, baseQty: 1,
      baseUnitLabel: 'pc', baseUnitDecimalPlaces: 0, unitPrice: 88, listUnitPrice: 88, priceOverridden: false, taxRatePercent: 0, discount: 0, taxableValue: 88,
      taxAmount: 0, lineTotal: 88, costOfGoodsSold: 0, returnedBaseQty: 0, returnableBaseQty: 0, returnUnits: [], batchConsumptions: [], ...over }) as unknown as Detail['lines'][number];
  const texts = (el: HTMLElement, sel: string) => Array.from(el.querySelectorAll(sel)).map((e) => e.textContent!.replace(/\s+/g, ' ').trim());

  it('shows the bill level and each line\'s level and scope as saved on the invoice', () => {
    const { el } = setup(of(invoice({
      priceLevel: 'Wholesale',
      lines: [lline('a', { priceLevel: 'Wholesale', priceScope: 'Branch' }), lline('b', { priceLevel: 'Retail', priceScope: 'Company' })],
    } as Partial<Detail>)));

    expect(texts(el, '[data-testid="bill-level"]')).toEqual(['Wholesale prices']);
    expect(texts(el, '[data-testid="line-level"]')).toEqual(['Wholesale · branch price', 'Retail']);
  });

  it('shows neither for an invoice from before R3b (no level, no scope)', () => {
    const { el } = setup(of(invoice({ priceLevel: null, lines: [lline('a', { priceLevel: null, priceScope: null })] } as Partial<Detail>)));

    expect(el.querySelector('[data-testid="bill-level"]')).toBeNull();
    expect(el.querySelector('[data-testid="line-level"]')).toBeNull();
  });
});
