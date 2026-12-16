import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../../../../environments/environment';
import { PaymentGatewaySettingsService } from './payment-gateway.service';

describe('PaymentGatewaySettingsService', () => {
  let service: PaymentGatewaySettingsService;
  let http: HttpTestingController;
  const url = `${environment.apiBaseUrl}/settings/payment-gateway`;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    service = TestBed.inject(PaymentGatewaySettingsService);
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  it('talks to the settings routes', () => {
    service.get().subscribe();
    expect(http.expectOne({ method: 'GET', url }).request.method).toBe('GET');
    const calls: [() => { subscribe: () => unknown }, string][] = [
      [() => service.test(), '/test'], [() => service.enable(), '/enable'], [() => service.disable(), '/disable'], [() => service.createTestQr(), '/test-qr'],
    ];
    for (const [call, path] of calls) {
      call().subscribe();
      expect(http.expectOne({ method: 'POST', url: url + path }).request.method).toBe('POST');
    }
    service.testQr().subscribe();
    http.expectOne({ method: 'GET', url: `${url}/test-qr` }).flush({});
  });

  it('sends the secrets only in the PUT body', () => {
    service.save({ provider: 'Razorpay', mode: 'Test', keyId: 'rzp_test_1', keySecret: null, webhookSecret: null, settlementAccountId: 'a1', qrValidityMinutes: 15, useForPosUpi: false, useForPaymentLinks: true, useForCards: true, version: 3 }).subscribe();
    const req = http.expectOne({ method: 'PUT', url });
    expect(req.request.body).toMatchObject({ keyId: 'rzp_test_1', keySecret: null, version: 3 });
    expect(req.request.url).not.toContain('rzp_test_1');
  });
});
