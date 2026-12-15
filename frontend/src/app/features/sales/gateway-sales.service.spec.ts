import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../../environments/environment';
import { GatewaySalesService } from './gateway-sales.service';

describe('GatewaySalesService', () => {
  let service: GatewaySalesService;
  let http: HttpTestingController;
  const api = environment.apiBaseUrl;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    service = TestBed.inject(GatewaySalesService);
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  it('creates a gateway QR with the expected due and an Idempotency-Key', () => {
    service.createQr('s1', 500, 'key-1').subscribe();
    const req = http.expectOne(`${api}/sales/s1/gateway-qr`);
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ expectedDue: 500 });
    expect(req.request.headers.get('Idempotency-Key')).toBe('key-1');
    req.flush({});
  });

  it('creates a payment link with amount, expected due and an Idempotency-Key, lists and cancels', () => {
    service.createPaymentLink('s1', 400, 1000, 'k2').subscribe();
    const create = http.expectOne(`${api}/sales/s1/payment-links`);
    expect(create.request.body).toEqual({ amount: 400, expectedDue: 1000 });
    expect(create.request.headers.get('Idempotency-Key')).toBe('k2');
    create.flush({});

    service.paymentLinks('s1').subscribe();
    http.expectOne({ method: 'GET', url: `${api}/sales/s1/payment-links` }).flush([]);

    service.cancelPaymentLink('s1', 'l1').subscribe();
    expect(http.expectOne(`${api}/sales/s1/payment-links/l1/cancel`).request.method).toBe('POST');
  });

  it('reads gateway payments and refunds, requests, retries and records a refund manually', () => {
    service.gatewayPayments('s1').subscribe();
    http.expectOne(`${api}/sales/s1/gateway-payments`).flush([]);
    service.gatewayRefunds('s1').subscribe();
    http.expectOne(`${api}/sales/s1/gateway-refunds`).flush([]);

    service.createRefund('s1', { gatewayPaymentId: 'g1', amount: 50, purpose: 'SaleRefund', reason: 'x', expectedRefundable: 100 }, 'k3').subscribe();
    const refund = http.expectOne(`${api}/sales/s1/gateway-refunds`);
    expect(refund.request.method).toBe('POST');
    expect(refund.request.headers.get('Idempotency-Key')).toBe('k3');
    expect(refund.request.body).toMatchObject({ gatewayPaymentId: 'g1', amount: 50, purpose: 'SaleRefund' });
    refund.flush({});

    service.retryRefund('s1', 'r1').subscribe();
    expect(http.expectOne(`${api}/sales/s1/gateway-refunds/r1/retry`).request.method).toBe('POST');

    service.recordRefundManually('s1', 'r1', { accountId: 'a1', paymentMethod: 'BankTransfer', note: 'done in dashboard' }).subscribe();
    const manual = http.expectOne(`${api}/sales/s1/gateway-refunds/r1/record-manual`);
    expect(manual.request.body).toEqual({ accountId: 'a1', paymentMethod: 'BankTransfer', note: 'done in dashboard' });
  });

  it('lists excess under /payments and applies it with an Idempotency-Key', () => {
    service.excess('Open', 2).subscribe();
    const list = http.expectOne((r) => r.url === `${api}/payments/gateway-excess`);
    expect(list.request.params.get('status')).toBe('Open');
    expect(list.request.params.get('page')).toBe('2');
    list.flush({ items: [], total: 0, page: 2, pageSize: 20 });

    service.applyExcess('g1', { salesInvoiceId: 's2', amount: 30 }, 'k4').subscribe();
    const apply = http.expectOne(`${api}/payments/gateway-payments/g1/apply`);
    expect(apply.request.headers.get('Idempotency-Key')).toBe('k4');
    expect(apply.request.body).toEqual({ salesInvoiceId: 's2', amount: 30 });
  });
});
