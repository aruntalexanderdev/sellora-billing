import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import type { GatewayPayment, GatewayRefund } from '../../../shared/payments/gateway.models';
import { ToastService } from '../../../shared/ui/toast/toast.service';
import { CashBankService } from '../../accounts/cash-bank/cash-bank.service';
import { GatewaySalesService } from '../gateway-sales.service';
import { SalesService } from '../sales.service';
import { GatewayExcessCard } from './gateway-excess-card';

const payment = (over: Partial<GatewayPayment> = {}): GatewayPayment => ({
  id: 'g1', providerPaymentId: 'pay_ABC123', method: 'Upi', amount: 500, applied: 300, excess: 200, refunded: 0, refundable: 500, utr: '412345678901', reviewStatus: 'Open', matched: false,
  paidAt: '2026-12-15T10:00:00Z', ...over,
});
const refund = (over: Partial<GatewayRefund> = {}): GatewayRefund => ({
  id: 'r1', gatewayPaymentId: 'g1', salesInvoiceId: 's1', purpose: 'SaleRefund', amount: 100, status: 'Failed', failureMessage: 'The gateway rejected the refund.', manualNote: null,
  refundSalesPaymentId: null, salesReturnId: null, reason: 'x', requestedAt: '2026-12-15T11:00:00Z', processedAt: null, ...over,
});

function mount(opts: { payments?: GatewayPayment[]; refunds?: GatewayRefund[]; perms?: string[]; due?: number; apply?: () => unknown; manual?: () => unknown; retry?: () => unknown; others?: unknown[] } = {}) {
  const api = {
    gatewayPayments: vi.fn(() => of(opts.payments ?? [payment()])),
    gatewayRefunds: vi.fn(() => of(opts.refunds ?? [])),
    applyExcess: vi.fn(opts.apply ?? (() => of({ id: 's1', invoiceNo: 'INV-1' }))),
    recordRefundManually: vi.fn(opts.manual ?? (() => of({ id: 's1' }))),
    retryRefund: vi.fn(opts.retry ?? (() => of(refund({ status: 'Pending', failureMessage: null })))),
  };
  const sales = { list: vi.fn(() => of({ items: opts.others ?? [], total: 0, page: 1, pageSize: 100 })) };
  const toast = { show: vi.fn(), error: vi.fn(), warning: vi.fn() };
  const perms = opts.perms ?? ['Sales.Receive', 'Sales.Refund'];
  TestBed.configureTestingModule({
    providers: [
      { provide: GatewaySalesService, useValue: api },
      { provide: SalesService, useValue: sales },
      { provide: CashBankService, useValue: { options: () => of([{ id: 'bank1', name: 'HDFC', kind: 'Bank', branchId: null }]) } },
      { provide: AuthService, useValue: { hasPermission: (c: string) => perms.includes(c) } },
      { provide: ToastService, useValue: toast },
    ],
  });
  const f = TestBed.createComponent(GatewayExcessCard);
  f.componentRef.setInput('invoiceId', 's1');
  f.componentRef.setInput('customerId', 'c1');
  f.componentRef.setInput('invoiceNo', 'INV-1');
  f.componentRef.setInput('dueAmount', opts.due ?? 150);
  const changed = vi.fn();
  f.componentInstance.changed.subscribe(changed);
  f.detectChanges();
  const el = f.nativeElement as HTMLElement;
  const q = (id: string) => el.querySelector(`[data-testid="${id}"]`) as HTMLElement | null;
  const click = (id: string) => {
    (q(id)!.querySelector('button') ?? q(id)!).dispatchEvent(new Event('click'));
    f.detectChanges();
  };
  return { f, c: f.componentInstance, el, q, click, api, sales, toast, changed };
}

describe('GatewayExcessCard', () => {
  it('renders nothing when the sale has no gateway payments or refunds', () => {
    expect(mount({ payments: [] }).q('gateway-payments')).toBeNull();
  });

  it('lists the gateway payments with provider payment id, UTR, applied, excess and refunded', () => {
    const { q } = mount({ payments: [payment({ excess: 0, reviewStatus: 'None', refunded: 50 })] });
    const row = q('gateway-payment-list')!.querySelector('tbody tr')!.textContent!;
    expect(row).toContain('pay_ABC123');
    expect(row).toContain('412345678901');
    expect(row).toContain('₹300.00');
    expect(row).toContain('₹50.00');
    expect(q('excess-card')).toBeNull();
  });

  it('shows the Excess payment to review card with the three choices and no customer advance (PG-D14)', () => {
    const { q, el } = mount();
    expect(q('excess-card')!.textContent).toContain('Excess payment to review');
    expect(q('excess-refund')).not.toBeNull();
    expect(q('excess-apply-here')).not.toBeNull();
    expect(q('excess-apply-other')).not.toBeNull();
    expect(el.textContent!.toLowerCase()).not.toContain('advance');
  });

  it('hides "apply to this invoice" when nothing is due and the refund choice without Sales.Refund', () => {
    expect(mount({ due: 0 }).q('excess-apply-here')).toBeNull();
    TestBed.resetTestingModule();
    const noRefund = mount({ perms: ['Sales.Receive'] });
    expect(noRefund.q('excess-refund')).toBeNull();
    expect(noRefund.q('excess-apply-here')).not.toBeNull();
  });

  it('applies the excess to this invoice up to the due, with an Idempotency-Key, then asks the sale to reload', () => {
    const { c, api, changed, f } = mount();
    c.startApplyHere(c.payments()[0]);
    f.detectChanges();
    expect(c.applyAmount.value).toBe(150);
    c.submitApply();
    const [id, body, key] = api.applyExcess.mock.calls[0] as unknown as [string, Record<string, unknown>, string];
    expect(id).toBe('g1');
    expect(body).toMatchObject({ salesInvoiceId: 's1', amount: 150 });
    expect(key).toBeTruthy();
    expect(changed).toHaveBeenCalled();
  });

  it('applies to another due invoice of the same customer only', () => {
    const others = [
      { id: 's1', invoiceNo: 'INV-1', dueAmount: 150 }, { id: 's2', invoiceNo: 'INV-2', dueAmount: 80 }, { id: 's3', invoiceNo: 'INV-3', dueAmount: 0 },
    ];
    const { c, sales, f, q } = mount({ others });
    c.startApplyOther(c.payments()[0]);
    f.detectChanges();
    expect(sales.list).toHaveBeenCalledWith(expect.objectContaining({ customerId: 'c1' }));
    expect(c.otherInvoices().map((i) => i.id)).toEqual(['s2']);
    c.applyInvoiceId.setValue('s2');
    c.onOtherChosen();
    expect(c.applyAmount.value).toBe(80);
    expect(q('apply-invoice')).not.toBeNull();
  });

  it('shows the server refusal when applying fails (other customer, no due)', () => {
    const { c, f, q } = mount({ apply: () => throwError(() => new HttpErrorResponse({ status: 400, error: { status: 400, title: 't', errors: { SalesInvoiceId: ['That invoice belongs to another customer.'] } } })) });
    c.startApplyHere(c.payments()[0]);
    c.submitApply();
    f.detectChanges();
    expect(q('apply-error')!.textContent).toContain('another customer');
  });

  it('lists gateway refunds with Retry and Record manually for a Failed refund', () => {
    const { q, c, api, toast } = mount({ refunds: [refund()] });
    expect(q('gateway-refund-list')!.textContent).toContain('Failed');
    expect(q('refund-retry')).not.toBeNull();
    expect(q('refund-manual')).not.toBeNull();
    c.retry(c.refunds()[0]);
    expect(api.retryRefund).toHaveBeenCalledWith('s1', 'r1');
    expect(toast.show).toHaveBeenCalled();
  });

  it('offers no retry for a processed refund', () => {
    expect(mount({ refunds: [refund({ status: 'Processed' })] }).q('refund-retry')).toBeNull();
  });

  it('requires a note to record a refund manually and sends the account, method and note', () => {
    const { c, api, f, q } = mount({ refunds: [refund()] });
    c.startManual(c.refunds()[0]);
    f.detectChanges();
    c.submitManual();
    f.detectChanges();
    expect(api.recordRefundManually).not.toHaveBeenCalled();
    expect(q('manual-note-error')).not.toBeNull();
    c.manualNote.setValue('Refunded from the Razorpay dashboard on 15 Dec');
    c.submitManual();
    expect(api.recordRefundManually).toHaveBeenCalledWith('s1', 'r1', { accountId: 'bank1', paymentMethod: 'BankTransfer', note: 'Refunded from the Razorpay dashboard on 15 Dec' });
  });

  it('opens the refund dialog for a payment (also used from the payment history in place of Reverse)', () => {
    const { c, f, el } = mount();
    c.openRefund('g1');
    f.detectChanges();
    expect(el.querySelector('app-gateway-refund-dialog')).not.toBeNull();
    expect(c.refundTarget()?.payment.id).toBe('g1');
  });
});
