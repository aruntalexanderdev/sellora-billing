import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { idempotencyHeaders } from '../../core/idempotency';
import type { PagedResult } from '../../core/api.models';
import type {
  ApplyGatewayExcessRequest, CreateGatewayRefundRequest, GatewayExcessRow, GatewayPayment, GatewayRefund, PaymentLink, RecordManualGatewayRefundRequest,
} from '../../shared/payments/gateway.models';
import type { SalesInvoiceDetail, UpiPaymentAttempt } from './sales.models';

const BASE_URL = `${environment.apiBaseUrl}/sales`;
const PAYMENTS_URL = `${environment.apiBaseUrl}/payments`;

/** Gateway calls of a sale (docs/features/payment-gateway.md, API contract). Create calls carry an Idempotency-Key. */
@Injectable({ providedIn: 'root' })
export class GatewaySalesService {
  private readonly http = inject(HttpClient);

  /** Gateway QR for the full due (UPI-D26). 502 `gateway_error` + `fallbackAvailable` = switch to the manual QR. */
  createQr(id: string, expectedDue: number | null, idempotencyKey: string): Observable<UpiPaymentAttempt> {
    return this.http.post<UpiPaymentAttempt>(`${BASE_URL}/${id}/gateway-qr`, { expectedDue }, { headers: idempotencyHeaders(idempotencyKey) });
  }

  paymentLinks(id: string): Observable<PaymentLink[]> {
    return this.http.get<PaymentLink[]>(`${BASE_URL}/${id}/payment-links`);
  }

  createPaymentLink(id: string, amount: number, expectedDue: number | null, idempotencyKey: string): Observable<PaymentLink> {
    return this.http.post<PaymentLink>(`${BASE_URL}/${id}/payment-links`, { amount, expectedDue }, { headers: idempotencyHeaders(idempotencyKey) });
  }

  cancelPaymentLink(id: string, linkId: string): Observable<PaymentLink> {
    return this.http.post<PaymentLink>(`${BASE_URL}/${id}/payment-links/${linkId}/cancel`, {});
  }

  gatewayPayments(id: string): Observable<GatewayPayment[]> {
    return this.http.get<GatewayPayment[]>(`${BASE_URL}/${id}/gateway-payments`);
  }

  gatewayRefunds(id: string): Observable<GatewayRefund[]> {
    return this.http.get<GatewayRefund[]>(`${BASE_URL}/${id}/gateway-refunds`);
  }

  createRefund(id: string, request: CreateGatewayRefundRequest, idempotencyKey: string): Observable<GatewayRefund> {
    return this.http.post<GatewayRefund>(`${BASE_URL}/${id}/gateway-refunds`, request, { headers: idempotencyHeaders(idempotencyKey) });
  }

  retryRefund(id: string, refundId: string): Observable<GatewayRefund> {
    return this.http.post<GatewayRefund>(`${BASE_URL}/${id}/gateway-refunds/${refundId}/retry`, {});
  }

  recordRefundManually(id: string, refundId: string, request: RecordManualGatewayRefundRequest): Observable<SalesInvoiceDetail> {
    return this.http.post<SalesInvoiceDetail>(`${BASE_URL}/${id}/gateway-refunds/${refundId}/record-manual`, request);
  }

  excess(status: 'Open' | 'Resolved' = 'Open', page = 1): Observable<PagedResult<GatewayExcessRow>> {
    return this.http.get<PagedResult<GatewayExcessRow>>(`${PAYMENTS_URL}/gateway-excess`, { params: { status, page: String(page) } });
  }

  /** Books the excess of a gateway payment on a due invoice of the same customer; answers that invoice's detail. */
  applyExcess(gatewayPaymentId: string, request: ApplyGatewayExcessRequest, idempotencyKey: string): Observable<SalesInvoiceDetail> {
    return this.http.post<SalesInvoiceDetail>(`${PAYMENTS_URL}/gateway-payments/${gatewayPaymentId}/apply`, request, { headers: idempotencyHeaders(idempotencyKey) });
  }
}
