import { TestBed } from '@angular/core/testing';
import { provideChargeStubs } from '../purchases-testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { of, throwError } from 'rxjs';
import { CashBankService } from '../../accounts/cash-bank/cash-bank.service';
import { AiAssistTracker } from '../../../shared/ai/ai-assist-tracker';
import { AuthService } from '../../../core/auth/auth.service';
import { provideScopeStubs } from '../../../shared/scope/scope-testing';
import { PurchasesService } from '../purchases.service';
import type { PurchaseDetail as Detail, PurchaseLine } from '../purchases.models';
import { PurchaseDetail } from './purchase-detail';

const line = {
  id: 'l1', productId: 'pr1', productName: 'Pen', productUnitId: 'pu1', unitLabel: 'Box', unitCode: 'BOX', conversionFactorToBase: 10, unitDecimalPlaces: 0, qty: 5, baseQty: 50,
  baseUnitLabel: 'pc', baseUnitDecimalPlaces: 0, rate: 10, taxRatePercent: 0, otherCharges: 0, discount: 0, taxableValue: 50, taxAmount: 0, lineTotal: 50, unitCost: 1,
  returnedBaseQty: 0, returnableBaseQty: 20, returnUnits: [], internalBatchNo: 'B-1', supplierBatchNumber: null, receivedDate: null,
  locationBalances: [
    { stockLocationId: 'loc-store', code: 'STORE', name: 'Main Store', baseQty: 20 },
    { stockLocationId: 'loc-van', code: 'VAN1', name: 'Van 1', baseQty: 30 },
  ],
} as unknown as PurchaseLine;

const purchase = {
  id: 'p1', purchaseNo: 'PUR-1', supplierId: 's', supplierName: 'Acme', purchaseDate: '2026-11-06', supplierInvoiceNumber: null, notes: null, paymentMethod: 'Cash',
  paidAmount: 0, dueAmount: 50, paymentStatus: 'Due', subtotal: 50, taxTotal: 0, otherChargesTotal: 0, discountTotal: 0, grandTotal: 50, status: 'Completed', createdByName: 'admin',
  createdAt: '2026-11-06T10:00:00Z', cancelledAt: null, currencyId: 'c', currencyCode: 'INR', currencySymbol: '₹', exchangeRateToBase: 1, originalGrandTotal: 50, originalPaidAmount: 0,
  originalDueAmount: 50, baseCurrencyCode: 'INR', baseCurrencySymbol: '₹', currencyDecimalPrecision: 2, baseCurrencyDecimalPrecision: 2, lines: [line], payments: [], returnedAmount: 0,
  originalReturnedAmount: 0, netTotal: 50, originalNetTotal: 50, originalRefundableAmount: 0, returns: [],
  branchId: 'b2', branchCode: 'NTH', branchName: 'North', stockLocationId: 'loc-store', stockLocationCode: 'STORE', stockLocationName: 'Main Store',
} as unknown as Detail;

function setup() {
  const get = vi.fn(() => of(purchase));
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      ...provideScopeStubs(),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 'p1' }), queryParamMap: convertToParamMap({}) } } },
      ...provideChargeStubs(),
      { provide: PurchasesService, useValue: { get } },
      { provide: AuthService, useValue: { hasPermission: () => false } },
    ],
  });
  const fixture = TestBed.createComponent(PurchaseDetail);
  fixture.detectChanges();
  return { c: fixture.componentInstance, get, el: fixture.nativeElement as HTMLElement };
}

describe('PurchaseDetail scope', () => {
  it('shows branch, location and the returnable quantity per location', () => {
    const { el, get } = setup();

    expect(get).toHaveBeenCalledWith('p1', null);
    expect(el.querySelector('[data-testid="scope-branch"]')?.textContent).toContain('North (NTH)');
    expect(el.querySelector('[data-testid="scope-location"]')?.textContent).toContain('Main Store (STORE)');
    const cell = (el.querySelector('[data-testid="location-balances"]')?.textContent ?? '').replace(/\s+/g, ' ');
    expect(cell).toContain('Main Store (STORE) 20 pc');
    expect(cell).toContain('Van 1 (VAN1) 30 pc');
    expect(cell).toContain('Returnable: 20 pc');
  });

  it('reloads with ?stockLocationId when another return location is chosen, keeping the page rendered', () => {
    const { c, get, el } = setup();

    c.onReturnLocationChange('loc-van');

    expect(get).toHaveBeenLastCalledWith('p1', 'loc-van');
    expect(el.querySelector('[data-testid="scope-branch"]')).not.toBeNull();
    c.onReturnLocationChange('loc-van');
    expect(get).toHaveBeenCalledTimes(2);
  });
});

describe('PurchaseDetail payment reference (CB-D9)', () => {
  const pay = (over: Record<string, unknown>) => ({
    id: 'p' + Math.random(), kind: 'Payment', paymentDate: '2026-11-06', amount: 20, exchangeRateToBase: 1, baseAmount: 20, paymentMethod: 'Cash', createdByName: 'admin',
    createdAt: '2026-11-06T10:00:00Z', isReversed: false, reason: null, returnNo: null, ...over,
  }) as unknown as Detail['payments'][number];

  function payingSetup(payments: Detail['payments'] = [], addPayment: (...a: unknown[]) => unknown = () => of(purchase)) {
    const add = vi.fn(addPayment);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        ...provideScopeStubs(),
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 'p1' }), queryParamMap: convertToParamMap({}) } } },
        ...provideChargeStubs(),
      { provide: PurchasesService, useValue: { get: () => of({ ...purchase, payments }), addPayment: add } },
        { provide: CashBankService, useValue: { options: () => of([{ id: 'cash', name: 'Till', kind: 'Cash' }, { id: 'bank', name: 'SBI', kind: 'Bank' }]) } },
        { provide: AuthService, useValue: { hasPermission: (c: string) => c === 'Purchase.Pay' } },
      ],
    });
    const fixture = TestBed.createComponent(PurchaseDetail);
    fixture.detectChanges();
    const c = fixture.componentInstance;
    return { fixture, c, add, el: fixture.nativeElement as HTMLElement };
  }

  it('shows the reference of each payment in the payment history', () => {
    const { el } = payingSetup([pay({ paymentMethod: 'BankTransfer', reference: 'NEFT-778' }), pay({ paymentMethod: 'Cash' })]);
    const cells = Array.from(el.querySelectorAll('[data-testid="pay-reference"]')).map((e) => e.textContent!.trim());
    expect(cells).toEqual(['NEFT-778', '']);
  });

  it('shows the Reference field for Card and BankTransfer only, and sends it trimmed (null when empty)', () => {
    const { c, fixture, add, el } = payingSetup();
    c.openPay();
    fixture.detectChanges();
    const field = () => el.querySelector('[data-testid="pay-reference-input"]');

    for (const [method, visible] of [['Cash', false], ['Upi', false], ['Credit', false], ['Card', true], ['BankTransfer', true]] as const) {
      c.payForm.controls.paymentMethod.setValue(method);
      fixture.detectChanges();
      expect(field() !== null).toBe(visible);
    }

    c.payForm.patchValue({ amount: 10, reference: '  NEFT-778  ' });
    c.submitPay();
    expect(add).toHaveBeenLastCalledWith('p1', expect.objectContaining({ paymentMethod: 'BankTransfer', reference: 'NEFT-778' }));

    c.payForm.patchValue({ reference: '   ' });
    c.submitPay();
    expect(add).toHaveBeenLastCalledWith('p1', expect.objectContaining({ reference: null }));
  });

  it('does not send a typed reference when the method is switched to Cash, and limits it to 50 characters', () => {
    const { c, fixture, add } = payingSetup();
    c.openPay();
    c.payForm.patchValue({ paymentMethod: 'Card', reference: 'SLIP1' });
    c.payForm.patchValue({ paymentMethod: 'Cash', amount: 10 });
    fixture.detectChanges();
    c.submitPay();
    expect(add).toHaveBeenCalledWith('p1', expect.objectContaining({ paymentMethod: 'Cash', reference: null }));

    c.payForm.controls.reference.setValue('x'.repeat(51));
    expect(c.payForm.controls.reference.hasError('maxlength')).toBe(true);
  });

  it('maps a server Reference error onto the field', () => {
    const { c, fixture, el } = payingSetup([], () => throwError(() => new HttpErrorResponse({ status: 400, error: { status: 400, title: 'Validation', errors: { Reference: ['Too long.'] } } })));
    c.openPay();
    c.payForm.patchValue({ paymentMethod: 'Card', amount: 10, reference: 'SLIP1' });
    fixture.detectChanges();
    c.submitPay();
    fixture.detectChanges();
    expect(c.payForm.controls.reference.errors).toEqual({ server: 'Too long.' });
    expect(el.querySelector('[data-testid="pay-reference-error"]')?.textContent).toContain('Too long.');
    expect(c.payError()).toBeNull();
  });
});

describe('PurchaseDetail AI assist payload', () => {
  const payment = { id: 'pay1', kind: 'Payment', amount: 20, isReversed: false } as unknown as Detail['payments'][number];
  const bad = () => throwError(() => new HttpErrorResponse({ status: 400, error: { status: 400, title: 'Validation', errors: { reason: ['No.'] } } }));

  function aiSetup(opts: { reverseFails?: boolean; headerFails?: boolean } = {}) {
    const reversePayment = vi.fn((..._a: unknown[]) => (opts.reverseFails ? bad() : of(purchase)));
    const updateHeader = vi.fn((..._a: unknown[]) => (opts.headerFails ? bad() : of(purchase)));
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        ...provideScopeStubs(),
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 'p1' }), queryParamMap: convertToParamMap({}) } } },
        ...provideChargeStubs(),
      { provide: PurchasesService, useValue: { get: () => of(purchase), reversePayment, updateHeader } },
        { provide: CashBankService, useValue: { options: () => of([]) } },
        { provide: AuthService, useValue: { hasPermission: () => true } },
      ],
    });
    const fixture = TestBed.createComponent(PurchaseDetail);
    fixture.detectChanges();
    const c = fixture.componentInstance;
    return { c, reversePayment, updateHeader, tracker: fixture.debugElement.injector.get(AiAssistTracker) };
  }
  const reverseMarkers = (h: ReturnType<typeof aiSetup>) => h.reversePayment.mock.calls[0][3] as unknown[] | undefined;
  const headerBody = (h: ReturnType<typeof aiSetup>) => h.updateHeader.mock.calls[0][1] as Record<string, unknown>;

  it('submitReverse_noAcceptedSuggestion_sendsNoMarkers', () => {
    const h = aiSetup();
    h.c.startReverse(payment);
    h.c.reverseReason.setValue('Wrong supplier');
    h.c.submitReverse();
    expect(h.reversePayment).toHaveBeenCalledTimes(1);
    expect(h.reversePayment.mock.calls[0].slice(0, 3)).toEqual(['p1', 'pay1', 'Wrong supplier']);
    expect(reverseMarkers(h) ?? []).toEqual([]);
  });

  it('submitReverse_reasonMarked_sendsMarkerAndClearsIt', () => {
    const h = aiSetup();
    h.c.startReverse(payment);
    h.c.reverseReason.setValue('Wrong supplier.');
    h.tracker.mark('reason', 'CorrectEnglish', 'en');
    h.c.submitReverse();
    expect(reverseMarkers(h)).toEqual([{ field: 'reason', mode: 'CorrectEnglish', language: 'en' }]);
    expect(h.tracker.count()).toBe(0);
  });

  it('submitReverse_serverError_keepsTheMarker', () => {
    const h = aiSetup({ reverseFails: true });
    h.c.startReverse(payment);
    h.c.reverseReason.setValue('Wrong supplier.');
    h.tracker.mark('reason', 'Shorter');
    h.c.submitReverse();
    expect(h.tracker.has('reason')).toBe(true);
  });

  it('saveEdit_noAcceptedSuggestion_sendsNoAiAssistedFieldsKey', () => {
    const h = aiSetup();
    h.c.startEdit();
    h.c.headerForm.patchValue({ notes: 'typed' });
    h.c.saveEdit();
    expect(headerBody(h)).not.toHaveProperty('aiAssistedFields');
    expect(headerBody(h)['notes']).toBe('typed');
  });

  it('saveEdit_notesMarked_sendsMarkerAndClearsIt', () => {
    const h = aiSetup();
    h.c.startEdit();
    h.c.headerForm.patchValue({ notes: 'Typed.' });
    h.tracker.mark('notes', 'CorrectEnglish', 'en');
    h.c.saveEdit();
    expect(headerBody(h)['aiAssistedFields']).toEqual([{ field: 'notes', mode: 'CorrectEnglish', language: 'en' }]);
    expect(h.tracker.count()).toBe(0);
  });

  it('saveEdit_serverError_keepsTheMarker', () => {
    const h = aiSetup({ headerFails: true });
    h.c.startEdit();
    h.c.headerForm.patchValue({ notes: 'Typed.' });
    h.tracker.mark('notes', 'Shorter');
    h.c.saveEdit();
    expect(h.tracker.has('notes')).toBe(true);
  });

  it('submitReverse_headerNotesMarkerPending_isNotSentWithTheReversal', () => {
    const h = aiSetup();
    h.c.startEdit();
    h.tracker.mark('notes', 'Shorter');
    h.c.startReverse(payment);
    h.c.reverseReason.setValue('Wrong supplier');
    h.c.submitReverse();
    expect(reverseMarkers(h) ?? []).toEqual([]);
    expect(h.tracker.has('notes')).toBe(true);
  });

  it('saveEdit_reverseReasonMarkerPending_isNotSentWithTheHeaderAndSurvivesIt', () => {
    const h = aiSetup();
    h.c.startReverse(payment);
    h.c.reverseReason.setValue('Wrong supplier.');
    h.tracker.mark('reason', 'Shorter');
    h.c.startEdit();
    h.c.headerForm.patchValue({ notes: 'Typed.' });
    h.c.saveEdit();
    expect(headerBody(h)).not.toHaveProperty('aiAssistedFields');
    expect(h.tracker.has('reason')).toBe(true);
  });

  it('cancelReverse_dropsTheReasonMarkerButKeepsTheNotesMarker', () => {
    const h = aiSetup();
    h.c.startReverse(payment);
    h.tracker.mark('reason', 'Shorter');
    h.tracker.mark('notes', 'Shorter');
    h.c.cancelReverse();
    expect(h.tracker.has('reason')).toBe(false);
    expect(h.tracker.has('notes')).toBe(true);
  });

  it('cancelEdit_dropsTheNotesMarkerButKeepsTheReasonMarker', () => {
    const h = aiSetup();
    h.c.startEdit();
    h.tracker.mark('notes', 'Shorter');
    h.tracker.mark('reason', 'Shorter');
    h.c.cancelEdit();
    expect(h.tracker.has('notes')).toBe(false);
    expect(h.tracker.has('reason')).toBe(true);
  });
});
