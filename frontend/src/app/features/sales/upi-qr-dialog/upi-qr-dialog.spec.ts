import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { SalesService } from '../sales.service';
import { UpiQrDialog, attemptPhase } from './upi-qr-dialog';
import type { SalesInvoiceDetail, UpiPaymentAttempt } from '../sales.models';

function attempt(patch: Partial<UpiPaymentAttempt> = {}): UpiPaymentAttempt {
  const now = Date.now();
  return {
    id: 'a1', salesInvoiceId: 's1', invoiceNo: 'INV-1', status: 'Pending', provider: 'Manual', amount: 500,
    accountId: 'acc', accountName: 'HDFC', payeeVpa: 'shop@okhdfc', payeeName: 'Shop',
    expiresAt: new Date(now + 15 * 60_000).toISOString(), createdAt: new Date(now).toISOString(), serverNow: new Date(now).toISOString(),
    intentUri: 'upi://pay?pa=shop@okhdfc&pn=Shop&am=500.00&cu=INR&tr=INV-1&tn=INV-1', confirmedSalesPaymentId: null,
    ...patch,
  };
}

const problem = (status: number, errors?: Record<string, string[]>) =>
  new HttpErrorResponse({ status, error: { status, title: 'Problem', errors } });

type Call = (...args: unknown[]) => unknown;
const mockApi = () => ({
  createUpiAttempt: vi.fn<Call>(() => of(attempt())),
  confirmUpiAttempt: vi.fn<Call>(() => of({ id: 's1', dueAmount: 0 } as SalesInvoiceDetail)),
  cancelUpiAttempt: vi.fn<Call>(() => of(attempt({ status: 'Cancelled' }))),
  getUpiAttempt: vi.fn<Call>(() => of(attempt())),
});

function setup(overrides: Partial<ReturnType<typeof mockApi>> = {}) {
  const api = { ...mockApi(), ...overrides };
  TestBed.configureTestingModule({ imports: [UpiQrDialog], providers: [{ provide: SalesService, useValue: api }] });
  const fixture = TestBed.createComponent(UpiQrDialog);
  fixture.componentRef.setInput('invoiceId', 's1');
  fixture.componentRef.setInput('accountId', 'acc');
  fixture.componentRef.setInput('amount', 500);
  fixture.componentRef.setInput('expectedDue', 500);
  const confirmed = vi.fn();
  const closed = vi.fn();
  fixture.componentInstance.confirmed.subscribe(confirmed);
  fixture.componentInstance.closed.subscribe(closed);
  fixture.detectChanges();
  return { fixture, cmp: fixture.componentInstance, el: fixture.nativeElement as HTMLElement, api, confirmed, closed };
}

describe('attemptPhase', () => {
  it('maps status and time left to what the dialog shows', () => {
    expect(attemptPhase(null, 0, true)).toBe('creating');
    expect(attemptPhase(null, 0, false)).toBe('failed');
    expect(attemptPhase(attempt(), 1000, false)).toBe('pending');
    expect(attemptPhase(attempt(), 0, false)).toBe('expired');
    expect(attemptPhase(attempt({ status: 'Expired' }), 99999, false)).toBe('expired');
    expect(attemptPhase(attempt({ status: 'Cancelled' }), 99999, false)).toBe('cancelled');
    expect(attemptPhase(attempt({ status: 'Confirmed' }), 99999, false)).toBe('confirmed');
  });
});

describe('UpiQrDialog', () => {
  it('creates the attempt with an idempotency key and shows the QR, payee, amount and countdown', () => {
    const { api, el, cmp } = setup();
    const [id, body, key] = api.createUpiAttempt.mock.calls[0] as [string, unknown, string];
    expect(id).toBe('s1');
    expect(body).toEqual({ accountId: 'acc', amount: 500, expectedDue: 500 });
    expect(key).toBeTruthy();
    expect(cmp.phase()).toBe('pending');
    expect(el.querySelector('[data-testid="upi-qr"] path')).not.toBeNull();
    expect(el.querySelector('[data-testid="upi-payee"]')!.textContent).toContain('Shop');
    expect(el.querySelector('[data-testid="upi-vpa"]')!.textContent).toContain('shop@okhdfc');
    expect(el.querySelector('[data-testid="upi-amount"]')!.textContent).toContain('500.00');
    expect(el.querySelector('[data-testid="upi-countdown"]')!.textContent).toContain('15:00');
  });

  it('shows a creation failure and lets the cashier try again', () => {
    const { cmp, api, el, fixture } = setup({ createUpiAttempt: vi.fn(() => throwError(() => problem(400, { AccountId: ['This account has no UPI VPA.'] }))) });
    expect(cmp.phase()).toBe('failed');
    expect(el.querySelector('[data-testid="upi-error"]')!.textContent).toContain('no UPI VPA');
    api.createUpiAttempt.mockReturnValueOnce(of(attempt()));
    cmp.generate();
    fixture.detectChanges();
    expect(cmp.phase()).toBe('pending');
  });

  it('expires on the server clock and offers a new QR (AC13)', () => {
    const { cmp, fixture, el, api } = setup();
    cmp.now.set(Date.now() + 15 * 60_000 + 1000);
    fixture.detectChanges();
    expect(cmp.phase()).toBe('expired');
    expect(el.querySelector('[data-testid="upi-qr"]')).toBeNull();
    expect(el.querySelector('[data-testid="upi-utr"]')).toBeNull();

    api.createUpiAttempt.mockReturnValueOnce(of(attempt({ id: 'a2' })));
    (el.querySelector('[data-testid="upi-regenerate"] button') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(cmp.attempt()!.id).toBe('a2');
    expect(cmp.phase()).toBe('pending');
    const keys = api.createUpiAttempt.mock.calls.map((c) => (c as string[])[2]);
    expect(keys[0]).not.toBe(keys[1]);
  });

  it('keeps counting on the server clock when the browser clock is off', () => {
    const now = Date.now();
    const { cmp } = setup({
      createUpiAttempt: vi.fn(() =>
        of(attempt({ serverNow: new Date(now + 10 * 60_000).toISOString(), expiresAt: new Date(now + 15 * 60_000).toISOString() })),
      ),
    });
    expect(cmp.countdown()).toBe('05:00');
  });

  it('refuses a bad UTR without calling the server', () => {
    const { cmp, api } = setup();
    cmp.utr.setValue('123');
    cmp.confirm();
    expect(api.confirmUpiAttempt).not.toHaveBeenCalled();
    expect(cmp.utr.errors).toEqual({ utr: true });
  });

  it('confirms with the UTR and emits the updated sale', () => {
    const { cmp, api, confirmed } = setup();
    cmp.utr.setValue(' 412345678901 ');
    cmp.confirm();
    const [id, attemptId, utr, key] = api.confirmUpiAttempt.mock.calls[0] as string[];
    expect([id, attemptId, utr]).toEqual(['s1', 'a1', '412345678901']);
    expect(key).toBeTruthy();
    expect(confirmed).toHaveBeenCalledWith(expect.objectContaining({ id: 's1' }));
  });

  it('puts a server UTR error (duplicate) on the field and stays pending', () => {
    const { cmp, fixture, el } = setup({
      confirmUpiAttempt: vi.fn(() => throwError(() => problem(400, { Utr: ['This UTR is already used by another UPI payment.'] }))),
    });
    cmp.utr.setValue('412345678901');
    cmp.confirm();
    fixture.detectChanges();
    expect(cmp.phase()).toBe('pending');
    expect(el.querySelector('[data-testid="upi-utr-error"]')!.textContent).toContain('already used');
  });

  it('refreshes on 409 and shows the real state', () => {
    const { cmp, api, fixture, el } = setup({ confirmUpiAttempt: vi.fn(() => throwError(() => problem(409))) });
    api.getUpiAttempt.mockReturnValueOnce(of(attempt({ status: 'Expired' })));
    cmp.utr.setValue('412345678901');
    cmp.confirm();
    fixture.detectChanges();
    expect(api.getUpiAttempt).toHaveBeenCalledWith('s1', 'a1');
    expect(cmp.phase()).toBe('expired');
    expect(el.querySelector('[data-testid="upi-error"]')!.textContent).toContain('no longer');
  });

  it('on 409 with a Confirmed attempt, tells the parent to reload when closed', () => {
    const { cmp, api, closed } = setup({ confirmUpiAttempt: vi.fn(() => throwError(() => problem(409))) });
    api.getUpiAttempt.mockReturnValueOnce(of(attempt({ status: 'Confirmed' })));
    cmp.utr.setValue('412345678901');
    cmp.confirm();
    expect(cmp.phase()).toBe('confirmed');
    cmp.close();
    expect(closed).toHaveBeenCalledWith(true);
  });

  it('cancels the pending attempt and closes (AC14)', () => {
    const { cmp, api, closed } = setup();
    cmp.cancel();
    expect(api.cancelUpiAttempt).toHaveBeenCalledWith('s1', 'a1');
    expect(closed).toHaveBeenCalledWith(false);
  });

  it('closes without a server call once the QR is no longer pending', () => {
    const { cmp, fixture, api, closed } = setup();
    cmp.now.set(Date.now() + 16 * 60_000);
    fixture.detectChanges();
    cmp.cancel();
    expect(api.cancelUpiAttempt).not.toHaveBeenCalled();
    expect(closed).toHaveBeenCalledWith(false);
  });
});
