import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { SalesReturnForm } from './sales-return-form';
import { SalesService } from '../../sales.service';
import { CashBankService } from '../../../accounts/cash-bank/cash-bank.service';
import { AiAssistTracker } from '../../../../shared/ai/ai-assist-tracker';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import type { AccountOption } from '../../../accounts/cash-bank/cash-bank.models';
import { HttpErrorResponse } from '@angular/common/http';
import { throwError } from 'rxjs';
import type { SalesInvoiceDetail, SalesInvoiceLine, SaleReturnUnit } from '../../sales.models';

const ru = (id: string, code: string, factor: number, maxQty: number, isLineUnit = false, decimalPlaces = 0): SaleReturnUnit => ({
  productUnitId: id, unitCode: code, displayName: code, decimalPlaces, conversionFactorToBase: factor, isLineUnit, maxQty,
});

// 3 Box (30 pc) sold for 270; 4 pc already returned, so 26 pc can still come back.
const LINE: SalesInvoiceLine = {
  id: 'l1', productId: 'pen', productName: 'Pen', productUnitId: 'pu-box', unitLabel: 'Box', unitCode: 'box',
  conversionFactorToBase: 10, unitDecimalPlaces: 0, qty: 3, baseQty: 30, baseUnitLabel: 'pc', baseUnitDecimalPlaces: 0,
  unitPrice: 90, listUnitPrice: 90, priceOverridden: false, taxRatePercent: 0, discount: 0, taxableValue: 270, taxAmount: 0,
  lineTotal: 270, costOfGoodsSold: 150, returnedBaseQty: 4, returnableBaseQty: 26, batchConsumptions: [],
  returnUnits: [ru('pu-pc', 'pc', 1, 26), ru('pu-box', 'box', 10, 2, true)],
};

function setup(line: SalesInvoiceLine = LINE, accounts: AccountOption[] = [], paymentMethod = 'Cash', failCreate = false) {
  const createReturn = vi.fn<(...a: unknown[]) => unknown>(() => (failCreate ? throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { reason: ['No.'] } } })) : of({ id: 'r1', returnNo: 'SR-1' })));
  const invoice = {
    id: 'inv', invoiceNo: 'INV-1', customerName: 'Walk-in', invoiceDate: '2026-11-01', paymentMethod, paidAmount: 270,
    netTotal: 270, lines: [line],
  } as unknown as SalesInvoiceDetail;
  TestBed.configureTestingModule({
    imports: [SalesReturnForm],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 'inv' }) } } },
      { provide: SalesService, useValue: { get: () => of(invoice), createReturn } },
      { provide: CashBankService, useValue: { options: () => of(accounts) } },
      { provide: ToastService, useValue: { show: vi.fn() } },
    ],
  });
  vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const fixture = TestBed.createComponent(SalesReturnForm);
  fixture.detectChanges();
  return { fixture, c: fixture.componentInstance, createReturn, tracker: fixture.debugElement.injector.get(AiAssistTracker) };
}

describe('SalesReturnForm', () => {
  it('starts in the line unit and switching the unit changes the step and the max', () => {
    const { fixture, c } = setup();
    expect(c.unitFor(LINE)?.productUnitId).toBe('pu-box');
    expect(c.quantityStep(c.unitFor(LINE)?.decimalPlaces)).toBe('1');
    c.setUnit('l1', 'pu-pc');
    fixture.detectChanges();
    expect(c.unitFor(LINE)?.maxQty).toBe(26);
    const input = (fixture.nativeElement as HTMLElement).querySelector<HTMLInputElement>('[data-testid="return-qty"]')!;
    expect(input.max).toBe('26');
    c.setQty('l1', '27');
    expect(c.qtyError(LINE)).toContain('At most 26');
    c.setQty('l1', '26');
    expect(c.qtyError(LINE)).toBeNull();
    c.setUnit('l1', 'pu-box');
    expect(c.qtyError(LINE)).toContain('At most 2');
  });

  it('prorates the credit by base quantity', () => {
    const { c } = setup();
    c.setUnit('l1', 'pu-pc');
    c.setQty('l1', '5');
    // 5 pc of 30 pc worth 270.
    expect(c.credit()).toBeCloseTo(45);
    c.setUnit('l1', 'pu-box');
    c.setQty('l1', '2');
    expect(c.credit()).toBeCloseTo(180);
  });

  it('sends the chosen productUnitId and quantity', () => {
    const { c, createReturn } = setup();
    c.setUnit('l1', 'pu-pc');
    c.setQty('l1', '6');
    c.submit();
    expect(createReturn).toHaveBeenCalledOnce();
    const body = (createReturn.mock.calls[0] as unknown[])[0] as { lines: unknown[] };
    expect(body.lines).toEqual([{ salesInvoiceLineId: 'l1', productUnitId: 'pu-pc', qty: 6 }]);
  });

  it('"return everything" picks a unit that fits the remaining base quantity', () => {
    const { c } = setup();
    c.returnAll();
    // 26 pc is not a whole number of Box, so it falls back to the base unit.
    expect(c.unitFor(LINE)?.productUnitId).toBe('pu-pc');
    expect(c.qty()['l1']).toBe(26);
  });

  it('sends one Idempotency-Key per form and no location (the server resolves the restock location)', () => {
    const { c, createReturn } = setup();
    c.setQty('l1', '2');
    c.submit();
    const [req, key] = createReturn.mock.calls[0] as unknown as [Record<string, unknown>, string];
    expect(req).not.toHaveProperty('stockLocationId');
    expect(typeof key).toBe('string');
    expect(key.length).toBeGreaterThan(8);
  });
});

describe('SalesReturnForm tax estimate (TP-4)', () => {
  const row = (code: string, kind: 'Cgst' | 'Sgst', tax: number) =>
    ({ code, kind, method: 'Percent' as const, ratePercent: 9, amountPerBaseUnit: null, baseAmount: 270, taxAmount: tax });
  const TAXED: SalesInvoiceLine = { ...LINE, taxRatePercent: 18, taxAmount: 48.6, lineTotal: 318.6, taxes: [row('CGST', 'Cgst', 24.3), row('SGST', 'Sgst', 24.3)] };

  it('estimates the tax of the entered quantity from the original rows (half the line = half the tax)', () => {
    const { fixture, c } = setup(TAXED);
    expect(c.estimateFor(TAXED)).toBeNull();
    c.setUnit('l1', 'pu-pc');
    c.setQty('l1', '15');
    fixture.detectChanges();
    expect(c.estimateFor(TAXED)).toEqual({ taxable: 135, tax: 24.3 });
    expect(c.taxEstimate()).toBe(24.3);
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('[data-testid="return-tax-estimate"]')?.textContent).toContain('≈');
    expect(el.querySelector('[data-testid="return-tax-total"]')?.textContent).toContain('estimate');
    expect(c.credit()).toBe(159.3);
  });

  it('estimates a legacy line (no rows) from its tax amount', () => {
    const legacy: SalesInvoiceLine = { ...LINE, taxRatePercent: 18, taxAmount: 48.6, lineTotal: 318.6, taxes: [] };
    const { c } = setup(legacy);
    c.setUnit('l1', 'pu-pc');
    c.setQty('l1', '15');
    expect(c.estimateFor(legacy)).toEqual({ taxable: 135, tax: 24.3 });
  });
});

describe('SalesReturnForm UPI refund (UPI-D27)', () => {
  const ACCOUNTS: AccountOption[] = [
    { id: 'cash', name: 'Till', kind: 'Cash' },
    { id: 'bank', name: 'SBI', kind: 'Bank', hasUpiVpa: false },
    { id: 'bank-qr', name: 'HDFC', kind: 'Bank', hasUpiVpa: true },
  ];
  const ids = (c: SalesReturnForm) => c.refundAccountOptions().map((a) => a.id);
  const startRefund = (method: string) => {
    const t = setup(LINE, ACCOUNTS, method);
    t.c.setQty('l1', '1');
    t.c.toggleRefund(true);
    t.fixture.detectChanges();
    return t;
  };

  it('offers Bank accounts only for UPI, no "Not tracked", and preselects the VPA account', () => {
    const { c, fixture } = startRefund('Upi');
    expect(c.isUpiRefund()).toBe(true);
    expect(ids(c)).toEqual(['bank', 'bank-qr']);
    expect(c.refundForm.controls.accountId.value).toBe('bank-qr');
    const select = (fixture.nativeElement as HTMLElement).querySelector<HTMLSelectElement>('[data-testid="return-refund-account"]')!;
    expect(Array.from(select.options).map((o) => o.value)).toEqual(['bank', 'bank-qr']);
  });

  it('offers every account (and "Not tracked") for other methods', () => {
    const { c, fixture } = startRefund('Cash');
    expect(ids(c)).toEqual(['cash', 'bank', 'bank-qr']);
    const select = (fixture.nativeElement as HTMLElement).querySelector<HTMLSelectElement>('[data-testid="return-refund-account"]')!;
    expect(select.options[0].value).toBe('');
    expect(c.refundForm.controls.accountId.valid).toBe(true);
  });

  it('requires an account for UPI and does not submit without one', () => {
    const { c, fixture, createReturn } = startRefund('Upi');
    c.refundForm.controls.accountId.setValue('');
    expect(c.refundForm.controls.accountId.errors).toEqual({ required: true });
    c.submit();
    fixture.detectChanges();
    expect(createReturn).not.toHaveBeenCalled();
    expect(c.error()).toBe(c.upiRefundAccountMessage);
  });

  it('switching the method between UPI and Cash moves the options and the requirement', () => {
    const { c } = startRefund('Cash');
    c.refundForm.controls.paymentMethod.setValue('Upi');
    expect(ids(c)).toEqual(['bank', 'bank-qr']);
    expect(c.refundForm.controls.accountId.hasError('required')).toBe(false);
    expect(c.refundForm.controls.accountId.value).toBe('bank-qr');
    c.refundForm.controls.accountId.setValue('');
    expect(c.refundForm.controls.accountId.hasError('required')).toBe(true);
    c.refundForm.controls.paymentMethod.setValue('Cash');
    expect(c.refundForm.controls.accountId.hasError('required')).toBe(false);
  });

  it('sends the chosen Bank account and maps a server AccountId error onto the field', () => {
    const { c, fixture, createReturn } = startRefund('Upi');
    c.submit();
    expect(createReturn.mock.calls[0][0]).toMatchObject({ refund: { paymentMethod: 'Upi', accountId: 'bank-qr' } });

    createReturn.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 400, error: { title: 'Validation', errors: { AccountId: ['A UPI refund must use a bank account.'] } } })));
    c.submit();
    fixture.detectChanges();
    expect(c.refundForm.controls.accountId.errors).toEqual({ server: 'A UPI refund must use a bank account.' });
    expect((fixture.nativeElement as HTMLElement).querySelector('[data-testid="return-refund-account-error"]')?.textContent).toContain('A UPI refund must use a bank account.');
  });
});

describe('SalesReturnForm card and bank transfer refund (CB rule 10)', () => {
  const ACCOUNTS: AccountOption[] = [
    { id: 'cash', name: 'Till', kind: 'Cash' },
    { id: 'bank', name: 'SBI', kind: 'Bank', hasUpiVpa: false },
    { id: 'bank-qr', name: 'HDFC', kind: 'Bank', hasUpiVpa: true },
  ];
  const ids = (c: SalesReturnForm) => c.refundAccountOptions().map((a) => a.id);
  const startRefund = (method: string, accounts = ACCOUNTS) => {
    const t = setup(LINE, accounts, method);
    t.c.setQty('l1', '1');
    t.c.toggleRefund(true);
    t.fixture.detectChanges();
    return t;
  };
  const select = (fixture: { nativeElement: unknown }) => (fixture.nativeElement as HTMLElement).querySelector<HTMLSelectElement>('[data-testid="return-refund-account"]')!;

  it.each(['Card', 'BankTransfer'])('a %s refund offers Bank accounts only (no "Not tracked") and preselects a Bank account', (method) => {
    const { c, fixture } = startRefund(method);
    expect(ids(c)).toEqual(['bank', 'bank-qr']);
    expect(c.refundForm.controls.accountId.value).toBe('bank');
    expect(Array.from(select(fixture).options).map((o) => o.value)).toEqual(['bank', 'bank-qr']);
  });

  it.each(['Card', 'BankTransfer'])('a %s refund requires the account and does not submit without one', (method) => {
    const { c, fixture, createReturn } = startRefund(method);
    c.refundForm.controls.accountId.setValue('');
    expect(c.refundForm.controls.accountId.errors).toEqual({ required: true });
    c.submit();
    fixture.detectChanges();
    expect(createReturn).not.toHaveBeenCalled();
    expect(c.error()).toBe(c.refundAccountMessage());
    expect(c.error()).toContain('bank account');
  });

  it('with no Bank account it explains instead of an empty picker', () => {
    const { c, fixture, createReturn } = startRefund('Card', [ACCOUNTS[0]]);
    expect((fixture.nativeElement as HTMLElement).querySelector('[data-testid="return-refund-no-bank"]')?.textContent).toContain('bank account');
    c.submit();
    expect(createReturn).not.toHaveBeenCalled();
  });

  it('switching to Cash restores every account and drops the requirement', () => {
    const { c } = startRefund('BankTransfer');
    c.refundForm.controls.paymentMethod.setValue('Cash');
    expect(ids(c)).toEqual(['cash', 'bank', 'bank-qr']);
    c.refundForm.controls.accountId.setValue('');
    expect(c.refundForm.controls.accountId.hasError('required')).toBe(false);
  });

  it('sends the Bank account and the optional reference', () => {
    const { c, createReturn } = startRefund('BankTransfer');
    c.refundForm.patchValue({ reference: ' NEFT778 ' });
    c.submit();
    expect(createReturn.mock.calls[0][0]).toMatchObject({ refund: { paymentMethod: 'BankTransfer', accountId: 'bank', reference: 'NEFT778' } });
  });
});

describe('SalesReturnForm AI assist payload', () => {
  const body = (fn: ReturnType<typeof vi.fn>) => fn.mock.calls[0][0] as Record<string, unknown>;

  it('submit_noAcceptedSuggestion_sendsNoAiAssistedFieldsKey', () => {
    const { c, createReturn } = setup();
    c.setQty('l1', '1');
    c.form.patchValue({ reason: 'typed' });
    c.submit();
    expect(createReturn).toHaveBeenCalledTimes(1);
    expect(body(createReturn)).not.toHaveProperty('aiAssistedFields');
    expect(body(createReturn)['reason']).toBe('typed');
  });

  it('submit_reasonMarked_sendsMarkerAndResetsTracker', () => {
    const { c, createReturn, tracker } = setup();
    c.setQty('l1', '1');
    c.form.patchValue({ reason: 'Damaged goods.' });
    tracker.mark('reason', 'CorrectEnglish', 'en');
    c.submit();
    expect(body(createReturn)['aiAssistedFields']).toEqual([{ field: 'reason', mode: 'CorrectEnglish', language: 'en' }]);
    expect(tracker.count()).toBe(0);
  });

  it('submit_markerButReasonBlank_omitsAiAssistedFields', () => {
    const { c, createReturn, tracker } = setup();
    c.setQty('l1', '1');
    tracker.mark('reason', 'Shorter');
    c.submit();
    expect(body(createReturn)).not.toHaveProperty('aiAssistedFields');
  });

  it('submit_serverError_keepsTheMarker', () => {
    const { c, createReturn, tracker } = setup(LINE, [], 'Cash', true);
    c.setQty('l1', '1');
    c.form.patchValue({ reason: 'Damaged goods.' });
    tracker.mark('reason', 'Shorter');
    c.submit();
    expect(createReturn).toHaveBeenCalledTimes(1);
    expect(tracker.count()).toBe(1);
  });
});
