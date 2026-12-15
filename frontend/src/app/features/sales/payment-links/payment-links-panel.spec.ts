import { HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { GatewayAvailabilityService } from '../../../shared/payments/gateway-availability.service';
import { GATEWAY_UNAVAILABLE, type GatewayAvailability, type PaymentLink } from '../../../shared/payments/gateway.models';
import { ConfirmDialogService } from '../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ToastService } from '../../../shared/ui/toast/toast.service';
import { GatewaySalesService } from '../gateway-sales.service';
import { PaymentLinksPanel, defaultLinkAmount } from './payment-links-panel';

const link = (over: Partial<PaymentLink> = {}): PaymentLink => ({
  id: 'l1', status: 'Active', amount: 400, shortUrl: 'https://rzp.io/i/abc', expiresAt: '2026-12-22T10:00:00Z', allowedMethods: 'upi,card,netbanking',
  createdAt: '2026-12-15T10:00:00Z', createdByName: 'Asha', ...over,
});
const on: Partial<GatewayAvailability> = { available: true, provider: 'Razorpay', paymentLinks: true, minAmount: 1, maxAmount: 100000 };

function mount(opts: { due?: number; links?: PaymentLink[]; availability?: Partial<GatewayAvailability>; perms?: string[]; create?: () => unknown; confirm?: boolean } = {}) {
  const api = {
    paymentLinks: vi.fn(() => of(opts.links ?? [])),
    createPaymentLink: vi.fn(opts.create ?? ((id: string, amount: number) => of(link({ id: 'new', amount })))),
    cancelPaymentLink: vi.fn(() => of(link({ status: 'Cancelled' }))),
  };
  const toast = { show: vi.fn(), error: vi.fn(), warning: vi.fn() };
  const ask = vi.fn(() => Promise.resolve(opts.confirm ?? true));
  TestBed.configureTestingModule({
    providers: [
      { provide: GatewaySalesService, useValue: api },
      { provide: GatewayAvailabilityService, useValue: { current: signal({ ...GATEWAY_UNAVAILABLE, ...(opts.availability ?? on) }) } },
      { provide: AuthService, useValue: { hasPermission: (c: string) => (opts.perms ?? ['Sales.Receive']).includes(c) } },
      { provide: ToastService, useValue: toast },
      { provide: ConfirmDialogService, useValue: { ask } },
    ],
  });
  const f = TestBed.createComponent(PaymentLinksPanel);
  f.componentRef.setInput('invoiceId', 's1');
  f.componentRef.setInput('dueAmount', opts.due ?? 1000);
  f.detectChanges();
  const el = f.nativeElement as HTMLElement;
  const q = (id: string) => el.querySelector(`[data-testid="${id}"]`) as HTMLElement | null;
  return { f, c: f.componentInstance, el, q, api, toast, ask };
}

describe('defaultLinkAmount', () => {
  it('is the due less the open links, never negative; paid and cancelled links do not count', () => {
    expect(defaultLinkAmount(1000, [])).toBe(1000);
    expect(defaultLinkAmount(1000, [link({ amount: 400 }), link({ id: 'p', status: 'Paid', amount: 100 }), link({ id: 'c', status: 'Cancelled', amount: 300 })])).toBe(600);
    expect(defaultLinkAmount(300, [link({ amount: 400 })])).toBe(0);
  });
});

describe('PaymentLinksPanel', () => {
  it('is hidden when the Payment links switch is off (or the gateway is unavailable) and nothing exists yet', () => {
    expect(mount({ availability: { ...on, paymentLinks: false } }).q('payment-links')).toBeNull();
    TestBed.resetTestingModule();
    expect(mount({ availability: {} }).q('payment-links')).toBeNull();
    TestBed.resetTestingModule();
    expect(mount({ perms: [] }).q('payment-links')).toBeNull();
  });

  it('keeps showing existing links, without a create form, when the switch is off (PG-D16)', () => {
    const { q } = mount({ availability: { ...on, paymentLinks: false }, links: [link()] });
    expect(q('payment-links')).not.toBeNull();
    expect(q('link-create')).toBeNull();
    expect(q('link-amount')).toBeNull();
    expect(q('link-list')!.textContent).toContain('Active');
    expect(q('link-cancel')).not.toBeNull();
  });

  it('defaults the amount to the due less the open links and allows a partial amount', () => {
    const { c } = mount({ links: [link({ amount: 400 })] });
    expect(c.amount.value).toBe(600);
    c.amount.setValue(250);
    expect(c.amount.valid).toBe(true);
    c.amount.setValue(700);
    expect(c.amount.errors).toMatchObject({ exceedsDue: true });
    c.amount.setValue(10.123);
    expect(c.amount.errors).toMatchObject({ maxDecimals: true });
    c.amount.setValue(0.5);
    expect(c.amount.errors).toMatchObject({ belowMin: true });
  });

  it('creates a link with the amount and the due the user saw, and lists it first', () => {
    const { c, api, toast } = mount();
    c.amount.setValue(400);
    c.create();
    const [id, amount, due, key] = api.createPaymentLink.mock.calls[0] as unknown as [string, number, number, string];
    expect([id, amount, due]).toEqual(['s1', 400, 1000]);
    expect(key).toBeTruthy();
    expect(c.links()[0].id).toBe('new');
    expect(toast.show).toHaveBeenCalledWith('Payment link created.');
  });

  it('puts a server Amount error on the amount field and other errors in a banner', () => {
    const bad = mount({ create: () => throwError(() => new HttpErrorResponse({ status: 400, error: { status: 400, title: 'x', errors: { Amount: ['The amount is above the due.'] } } })) });
    bad.c.create();
    bad.f.detectChanges();
    expect(bad.q('link-amount-error')!.textContent).toContain('above the due');
    TestBed.resetTestingModule();
    const gw = mount({ create: () => throwError(() => new HttpErrorResponse({ status: 502, error: { status: 502, title: 'The gateway is not reachable.', code: 'gateway_error' } })) });
    gw.c.create();
    gw.f.detectChanges();
    expect(gw.q('link-error')!.textContent).toContain('not reachable');
  });

  it('copies the link, and shows Share only when the Web Share API exists', async () => {
    const writeText = vi.fn(() => Promise.resolve());
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    const { c, q, toast } = mount({ links: [link()] });
    await c.copy(c.links()[0]);
    expect(writeText).toHaveBeenCalledWith('https://rzp.io/i/abc');
    expect(toast.show).toHaveBeenCalledWith('Link copied.');
    expect(q('link-share')).toBeNull();
  });

  it('shares through the Web Share API when available', async () => {
    const share = vi.fn(() => Promise.resolve());
    Object.defineProperty(navigator, 'share', { value: share, configurable: true });
    try {
      const { c, f, q } = mount({ links: [link()] });
      f.detectChanges();
      expect(q('link-share')).not.toBeNull();
      await c.share(c.links()[0]);
      expect(share).toHaveBeenCalledWith(expect.objectContaining({ url: 'https://rzp.io/i/abc' }));
    } finally {
      delete (navigator as unknown as Record<string, unknown>)['share'];
    }
  });

  it('cancels a link after confirmation and updates its status', async () => {
    const { c, api, ask } = mount({ links: [link()] });
    await c.cancel(c.links()[0]);
    expect(ask).toHaveBeenCalled();
    expect(api.cancelPaymentLink).toHaveBeenCalledWith('s1', 'l1');
    expect(c.links()[0].status).toBe('Cancelled');
    TestBed.resetTestingModule();
    const declined = mount({ links: [link()], confirm: false });
    await declined.c.cancel(declined.c.links()[0]);
    expect(declined.api.cancelPaymentLink).not.toHaveBeenCalled();
  });

  it('tells the parent when a link became Paid on refresh', () => {
    const { c, api } = mount({ links: [link()] });
    const paid = vi.fn();
    c.paid.subscribe(paid);
    api.paymentLinks.mockReturnValueOnce(of([link({ status: 'Paid' })]));
    c.reload();
    expect(paid).toHaveBeenCalled();
  });
});
