import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import type { PlatformGateway, PlatformGatewayCompany } from '../../shared/payments/gateway.models';
import { ToastService } from '../../shared/ui/toast/toast.service';
import { PlatformPaymentGateways } from './platform-payment-gateways';
import { PlatformService } from './platform.service';

const gateways: PlatformGateway[] = [
  { provider: 'Razorpay', label: 'Razorpay', isOffered: true, isPlanned: false },
  { provider: 'Cashfree', label: 'Cashfree', isOffered: false, isPlanned: true },
  { provider: 'PhonePe', label: 'PhonePe PG', isOffered: false, isPlanned: true },
];
const company = (over: Partial<PlatformGatewayCompany> = {}): PlatformGatewayCompany => ({
  companyId: 'co1', name: 'Acme Retail', featureEnabled: true, provider: 'Razorpay', mode: 'Live', status: 'Enabled', lastWebhookAt: '2026-12-10T10:00:00Z',
  lastWebhookFailed: false, paymentsThisMonth: 42, openItems: 3, ...over,
});

function mount(opts: { gateways?: PlatformGateway[]; companies?: PlatformGatewayCompany[]; setFeature?: () => unknown; setOffered?: () => unknown } = {}) {
  const service = {
    paymentGateways: vi.fn(() => of(opts.gateways ?? gateways)),
    paymentGatewayCompanies: vi.fn(() => of(opts.companies ?? [company(), company({ companyId: 'co2', name: 'Beta Mart', featureEnabled: false, provider: null, mode: null, status: null, lastWebhookAt: null, paymentsThisMonth: 0, openItems: 0 })])),
    setPaymentGatewayOffered: vi.fn(opts.setOffered ?? (() => of(undefined))),
    setCompanyFeature: vi.fn(opts.setFeature ?? (() => of(undefined))),
  };
  const toast = { show: vi.fn(), error: vi.fn() };
  TestBed.configureTestingModule({ providers: [{ provide: PlatformService, useValue: service }, { provide: ToastService, useValue: toast }] });
  const f = TestBed.createComponent(PlatformPaymentGateways);
  f.detectChanges();
  const el = f.nativeElement as HTMLElement;
  return { f, c: f.componentInstance, el, service, toast };
}

describe('PlatformPaymentGateways', () => {
  it('lists Razorpay as offered and the others as Planned without an action', () => {
    const { c } = mount();
    const rows = c.gatewayRows();
    expect(rows[0].cells[1]).toMatchObject({ kind: 'badge', text: 'Offered' });
    expect(rows[0].cells[2]).toMatchObject({ kind: 'actions' });
    expect(rows[1].cells[1]).toMatchObject({ kind: 'badge', text: 'Planned' });
    expect((rows[1].cells[2] as { actions: unknown[] }).actions).toEqual([]);
    expect((rows[2].cells[2] as { actions: unknown[] }).actions).toEqual([]);
  });

  it('shows the company table: feature, gateway, mode, status, last webhook, payments this month and open items', () => {
    const { c } = mount();
    const cells = c.companyRows()[0].cells;
    expect(cells[0]).toMatchObject({ text: 'Acme Retail' });
    expect(cells[1]).toMatchObject({ text: 'On' });
    expect(cells[2]).toMatchObject({ text: 'Razorpay' });
    expect(cells[3]).toMatchObject({ text: 'Live' });
    expect(cells[4]).toMatchObject({ text: 'Enabled' });
    expect(cells[6]).toMatchObject({ text: '42' });
    expect(cells[7]).toMatchObject({ text: '3' });
    expect(c.companyRows()[1].cells[1]).toMatchObject({ text: 'Off' });
  });

  it('renders no key or secret fields (platform admins never see merchant keys)', () => {
    const { el } = mount();
    expect(el.querySelectorAll('input[type="password"]').length).toBe(0);
    expect(el.textContent).not.toMatch(/secret|key id/i);
    expect(el.textContent).toContain('never shown here');
  });

  it('switches the feature through the existing company feature endpoint with a reason', () => {
    const { c, service, toast } = mount();
    c.ask({ kind: 'company', item: company({ featureEnabled: false }) });
    c.confirm('Pilot customer');
    expect(service.setCompanyFeature).toHaveBeenCalledWith('co1', 'PaymentGateway', { isEnabled: true, reason: 'Pilot customer' });
    expect(toast.show).toHaveBeenCalled();
    expect(c.target()).toBeNull();
  });

  it('switches the offered flag of a gateway with a reason', () => {
    const { c, service } = mount();
    c.ask({ kind: 'gateway', item: gateways[0] });
    c.confirm('Maintenance');
    expect(service.setPaymentGatewayOffered).toHaveBeenCalledWith('Razorpay', false, 'Maintenance');
  });

  it('cannot switch a company on while no gateway is offered, and shows the server refusal', () => {
    const none = mount({ gateways: gateways.map((g) => ({ ...g, isOffered: false })), companies: [company({ featureEnabled: false })] });
    const action = (none.c.companyRows()[0].cells[8] as { actions: { disabled?: boolean }[] }).actions[0];
    expect(action.disabled).toBe(true);
    TestBed.resetTestingModule();
    const refused = mount({ setFeature: () => throwError(() => new HttpErrorResponse({ status: 400, error: { status: 400, title: 'No gateway is offered.' } })) });
    refused.c.ask({ kind: 'company', item: company({ featureEnabled: false }) });
    refused.c.confirm('x');
    expect(refused.c.error()).toContain('No gateway is offered');
    expect(refused.c.target()).not.toBeNull();
  });
});
