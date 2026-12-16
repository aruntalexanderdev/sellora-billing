import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../../../environments/environment';
import type { GatewayConnection, GatewayTestQr, GatewayTestResult, SaveGatewayConnectionRequest } from '../../../../shared/payments/gateway.models';

const BASE_URL = `${environment.apiBaseUrl}/settings/payment-gateway`;

/**
 * Company payment gateway settings (Payments.GatewayManage + feature PaymentGateway). Responses carry only last-4 hints:
 * the key id, key secret and webhook secret are sent here and never read back.
 */
@Injectable({ providedIn: 'root' })
export class PaymentGatewaySettingsService {
  private readonly http = inject(HttpClient);

  /** 404 = nothing saved yet. */
  get(): Observable<GatewayConnection> {
    return this.http.get<GatewayConnection>(BASE_URL);
  }

  save(request: SaveGatewayConnectionRequest): Observable<GatewayConnection> {
    return this.http.put<GatewayConnection>(BASE_URL, request);
  }

  test(): Observable<GatewayTestResult> {
    return this.http.post<GatewayTestResult>(`${BASE_URL}/test`, {});
  }

  enable(): Observable<GatewayConnection> {
    return this.http.post<GatewayConnection>(`${BASE_URL}/enable`, {});
  }

  disable(): Observable<GatewayConnection> {
    return this.http.post<GatewayConnection>(`${BASE_URL}/disable`, {});
  }

  createTestQr(): Observable<GatewayTestQr> {
    return this.http.post<GatewayTestQr>(`${BASE_URL}/test-qr`, {});
  }

  testQr(): Observable<GatewayTestQr> {
    return this.http.get<GatewayTestQr>(`${BASE_URL}/test-qr`);
  }
}
