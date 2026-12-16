import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import type { GatewayPayment, GatewayRefund } from '../../../shared/payments/gateway.models';
import { GatewaySalesService } from '../gateway-sales.service';
import { GatewayRefundDialog } from './gateway-refund-dialog';

const payment = (over: Partial<GatewayPayment> = {}): GatewayPayment => ({
  id: 'g1', providerPaymentId: 'pay_ABC', method: 'Upi', amount: 500, applied: 500, excess: 0, refunded: 100, refundable: 400, utr: '412345678901', reviewStatus: 'None', matched: false,
  paidAt: '2026-12-15T10:00:00Z', ...over,
});
const refund = (over: Partial<GatewayRefund> = {}): GatewayRefund => ({
  id: 'r1', gatewayPaymentId: 'g1', salesInvoiceId: 's1', purpose: 'SaleRefund', amount: 100, status: 'Pending', failureMessage: null, manualNote: null, refundSalesPaymentId: null,
  salesReturnId: null, reason: 'x', requestedAt: '2026-12-15T11:00:00Z', processedAt: null, ...over,
});

function mount(opts: { payment?: GatewayPayment; create?: () => unknown; purpose?: 'SaleRefund' | 'Excess'; amountHint?: number } = {}) {
  const api = { createRefund: vi.fn(opts.create ?? (() => of(refund()))) };
  TestBed.configureTestingModule({ providers: [{ provide: GatewaySalesService, useValue: api }] });
  const f = TestBed.createComponent(GatewayRefundDialog);
  f.componentRef.setInput('invoiceId', 's1');
  f.componentRef.setInput('payment', opts.payment ?? payment());
  if (opts.purpose) f.componentRef.setInput('purpose', opts.purpose);
  if (opts.amountHint) f.componentRef.setInput('amountHint', opts.amountHint);
  const done = vi.fn();
  f.componentInstance.done.subscribe(done);
  f.detectChanges();
  return { f, c: f.componentInstance, api, done, el: f.nativeElement as HTMLElement };
}

describe('GatewayRefundDialog', () => {
  it('starts from the refundable amount and sends purpose, amount, reason, expected refundable and an Idempotency-Key', () => {
    const { c, api, done } = mount();
    expect(c.form.controls.amount.value).toBe(400);
    c.form.patchValue({ reason: 'Customer returned the goods' });
    c.submit();
    const [id, body, key] = api.createRefund.mock.calls[0] as unknown as [string, Record<string, unknown>, string];
    expect(id).toBe('s1');
    expect(body).toEqual({ gatewayPaymentId: 'g1', amount: 400, purpose: 'SaleRefund', reason: 'Customer returned the goods', expectedRefundable: 400 });
    expect(key).toBeTruthy();
    expect(done).toHaveBeenCalledWith(expect.objectContaining({ id: 'r1' }));
  });

  it('refuses an amount above what is refundable and a missing reason, without calling the server', () => {
    const { c, api } = mount();
    c.form.patchValue({ amount: 450, reason: '' });
    c.submit();
    expect(api.createRefund).not.toHaveBeenCalled();
    expect(c.form.controls.amount.errors).toMatchObject({ exceedsRefundable: true });
    expect(c.form.controls.reason.errors).toMatchObject({ required: true });
  });

  it('offers the Excess purpose only when the payment has an excess', () => {
    expect(mount().c.purposes()).toEqual(['SaleRefund']);
    TestBed.resetTestingModule();
    const ex = mount({ payment: payment({ excess: 80, refundable: 80 }), purpose: 'Excess', amountHint: 80 });
    expect(ex.c.purposes()).toEqual(['SaleRefund', 'Excess']);
    expect(ex.c.form.controls.purpose.value).toBe('Excess');
    expect(ex.c.form.controls.amount.value).toBe(80);
  });

  it('shows the server caps on the amount field and other problems as a banner', () => {
    const { c, f, el } = mount({ create: () => throwError(() => new HttpErrorResponse({ status: 400, error: { status: 400, title: 't', errors: { Amount: ['Only 300.00 is still refundable.'] } } })) });
    c.form.patchValue({ reason: 'x' });
    c.submit();
    f.detectChanges();
    expect(el.querySelector('[data-testid="gateway-refund-amount-error"]')!.textContent).toContain('Only 300.00');
    TestBed.resetTestingModule();
    const other = mount({ create: () => throwError(() => new HttpErrorResponse({ status: 502, error: { status: 502, title: 'The gateway rejected the refund.' } })) });
    other.c.form.patchValue({ reason: 'x' });
    other.c.submit();
    other.f.detectChanges();
    expect(other.el.querySelector('[data-testid="gateway-refund-error"]')!.textContent).toContain('rejected');
  });
});
