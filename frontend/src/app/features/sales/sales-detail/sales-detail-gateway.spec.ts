import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { GatewayAvailabilityService } from '../../../shared/payments/gateway-availability.service';
import { GATEWAY_UNAVAILABLE, type GatewayAvailability, type PaymentLink } from '../../../shared/payments/gateway.models';
import { provideScopeStubs } from '../../../shared/scope/scope-testing';
import { CashBankService } from '../../accounts/cash-bank/cash-bank.service';
import { GatewaySalesService } from '../gateway-sales.service';
import { SalesService } from '../sales.service';
import type { SalesInvoiceDetail as Detail, SalesPayment } from '../sales.models';
import { SalesDetail } from './sales-detail';

const pay = (over: Partial<SalesPayment> = {}): SalesPayment => ({
  id: 'p1', kind: 'Payment', paymentDate: '2026-12-15', amount: 100, paymentMethod: 'Upi', createdByName: 'admin', createdAt: '2026-12-15T10:00:00Z', isReversed: false, reason: null,
  returnNo: null, ...over,
});
const invoice = (over: Partial<Detail> = {}): Detail => ({
  id: 's1', invoiceNo: 'INV-1', customerId: 'c1', customerName: 'Asha', invoiceDate: '2026-12-15', paymentMethod: 'Upi', paidAmount: 100, dueAmount: 50, paymentStatus: 'PartiallyPaid',
  subtotal: 150, taxTotal: 0, discountTotal: 0, grandTotal: 150, status: 'Completed', createdByName: 'admin', createdAt: '2026-12-15T10:00:00Z', cancelledAt: null,
  lines: [], payments: [], returnedAmount: 0, netTotal: 150, refundableAmount: 100, returns: [], branchId: 'b1', branchCode: 'MAIN', branchName: 'Main', sellerGstin: null, stockLocationId: null, stockLocationCode: null, stockLocationName: null, ...over,
});
const link = (): PaymentLink => ({ id: 'l1', status: 'Active', amount: 50, shortUrl: 'https://rzp.io/i/x', expiresAt: '2026-12-22T10:00:00Z', allowedMethods: 'upi', createdAt: '2026-12-15T10:00:00Z', createdByName: 'admin' });

function mount(opts: { inv?: Detail; availability?: Partial<GatewayAvailability>; links?: PaymentLink[]; accounts?: unknown[] } = {}) {
  const perms = ['Sales.Receive', 'Sales.Refund', 'Sales.View'];
  const gateway = {
    paymentLinks: vi.fn(() => of(opts.links ?? [])),
    gatewayPayments: vi.fn(() => of([])),
    gatewayRefunds: vi.fn(() => of([])),
  };
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      ...provideScopeStubs(),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 's1' }), queryParamMap: convertToParamMap({}) } } },
      { provide: SalesService, useValue: { get: () => of(opts.inv ?? invoice()) } },
      { provide: GatewaySalesService, useValue: gateway },
      { provide: GatewayAvailabilityService, useValue: { current: signal({ ...GATEWAY_UNAVAILABLE, ...(opts.availability ?? {}) }), load: () => of(GATEWAY_UNAVAILABLE) } },
      { provide: CashBankService, useValue: { options: () => of(opts.accounts ?? []) } },
      { provide: AuthService, useValue: { hasPermission: (c: string) => perms.includes(c) } },
    ],
  });
  const f = TestBed.createComponent(SalesDetail);
  f.detectChanges();
  const el = f.nativeElement as HTMLElement;
  return { f, c: f.componentInstance, el, gateway, q: (id: string) => el.querySelector(`[data-testid="${id}"]`) as HTMLElement | null };
}

describe('SalesDetail gateway payments', () => {
  it('hides Reverse for a gateway payment and points to the gateway refund (reversal is refused with 400 PaymentId)', () => {
    const { q, el, c } = mount({ inv: invoice({ payments: [pay({ gatewayPaymentId: 'g1', provider: 'Razorpay', providerPaymentId: 'pay_ABC123' })] }) });
    expect(c.canReverse(c.invoice()!.payments[0])).toBe(false);
    expect(Array.from(el.querySelectorAll('a.link')).some((a) => a.textContent!.trim() === 'Reverse')).toBe(false);
    expect(q('pay-gateway-refund')).not.toBeNull();
    expect(q('pay-gateway-ref')!.textContent).toContain('Razorpay · pay_ABC123');
  });

  it('keeps Reverse for a manual payment', () => {
    const { el, c, q } = mount({ inv: invoice({ payments: [pay({ reference: '412345678901' })] }) });
    expect(c.canReverse(c.invoice()!.payments[0])).toBe(true);
    expect(Array.from(el.querySelectorAll('a.link')).some((a) => a.textContent!.trim() === 'Reverse')).toBe(true);
    expect(q('pay-gateway-refund')).toBeNull();
    expect(q('pay-gateway-ref')).toBeNull();
  });

  it('shows the payment link panel only when the gateway is available with the links switch on', () => {
    expect(mount({ availability: { available: true, paymentLinks: true, minAmount: 1 } }).q('payment-links')).not.toBeNull();
    TestBed.resetTestingModule();
    expect(mount({ availability: { available: true, paymentLinks: false } }).q('payment-links')).toBeNull();
    TestBed.resetTestingModule();
    expect(mount({}).q('payment-links')).toBeNull();
  });

  it('keeps showing existing links when the feature is off', () => {
    const { q } = mount({ availability: {}, links: [link()] });
    expect(q('payment-links')).not.toBeNull();
    expect(q('link-create')).toBeNull();
  });

  it('offers the gateway QR for the full due when UPI at POS is on, without needing a VPA account', () => {
    const { c } = mount({ availability: { available: true, upiAtPos: true } });
    c.openPay();
    expect(c.gatewayUpi()).toBe(true);
    c.payForm.patchValue({ paymentMethod: 'Upi', amount: 10 });
    expect(c.canShowQr()).toBe(true);
    c.showQr();
    expect(c.qr()).toMatchObject({ amount: 50, useGateway: true });
  });

  it('does not offer the gateway QR when the switch is off', () => {
    const { c } = mount({ availability: { available: true, upiAtPos: false } });
    c.openPay();
    c.payForm.patchValue({ paymentMethod: 'Upi' });
    expect(c.gatewayUpi()).toBe(false);
    expect(c.canShowQr()).toBe(false);
  });
});
