import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../../environments/environment';
import { GatewayAvailabilityService } from './gateway-availability.service';
import { GATEWAY_UNAVAILABLE, gatewayProviderLabel, gatewayReferenceText, openItemCounts } from './gateway.models';

describe('GatewayAvailabilityService', () => {
  let service: GatewayAvailabilityService;
  let http: HttpTestingController;
  const url = `${environment.apiBaseUrl}/payments/gateway/availability`;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    service = TestBed.inject(GatewayAvailabilityService);
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  it('starts unavailable (closed) before the first answer', () => {
    expect(service.current().available).toBe(false);
  });

  it('publishes the server answer', () => {
    service.load().subscribe();
    http.expectOne(url).flush({ available: true, provider: 'Razorpay', upiAtPos: true, paymentLinks: true, cards: false, qrValidityMinutes: 10, minAmount: 1, maxAmount: 100000, unavailableReason: null });
    expect(service.current()).toMatchObject({ available: true, upiAtPos: true, cards: false, qrValidityMinutes: 10 });
  });

  it('fails closed on any error', () => {
    service.load().subscribe();
    http.expectOne(url).flush({}, { status: 500, statusText: 'Server Error' });
    expect(service.current()).toEqual(GATEWAY_UNAVAILABLE);
  });
});

describe('gateway model helpers', () => {
  it('labels only real gateways', () => {
    expect(gatewayProviderLabel('Razorpay')).toBe('Razorpay');
    expect(gatewayProviderLabel('Manual')).toBe('');
    expect(gatewayProviderLabel(null)).toBe('');
  });

  it('shows provider and payment id where references are shown, nothing for manual payments', () => {
    expect(gatewayReferenceText({ provider: 'Razorpay', providerPaymentId: 'pay_A1' })).toBe('Razorpay pay_A1');
    expect(gatewayReferenceText({ provider: 'Manual', providerPaymentId: null })).toBe('');
    expect(gatewayReferenceText({})).toBe('');
  });

  it('reads open item counts only from an open_items problem', () => {
    expect(openItemCounts({ code: 'open_items', attempts: 2, links: 1, refunds: 0 })).toEqual({ attempts: 2, links: 1, refunds: 0 });
    expect(openItemCounts({ code: 'other' })).toBeNull();
    expect(openItemCounts(null)).toBeNull();
  });
});
