import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../../environments/environment';
import { ContextService } from '../../../core/context/context.service';
import { idempotencyHeaders } from '../../../core/idempotency';
import type { ReceiveSendBackRequest, SendBack, SendBackStatus } from '../shipments/shipments.models';

const BASE_URL = `${environment.apiBaseUrl}/send-backs`;

export interface SendBackQuery {
  view?: 'returning' | 'sending' | 'all';
  status?: SendBackStatus;
  returnShipmentId?: string;
}

export function sendBackParams(query: SendBackQuery, companyView: boolean): Record<string, string> {
  const params: Record<string, string> = {};
  if (query.view) params['view'] = query.view;
  if (query.status) params['status'] = query.status;
  if (query.returnShipmentId) params['returnShipmentId'] = query.returnShipmentId;
  if (companyView) params['scope'] = 'company';
  return params;
}

/** FI-D58: damaged / rejected goods riding back to the warehouse on a van's return trip. */
@Injectable({ providedIn: 'root' })
export class SendBacksService {
  private readonly http = inject(HttpClient);
  private readonly context = inject(ContextService);

  list(query: SendBackQuery): Observable<SendBack[]> {
    return this.http.get<SendBack[]>(BASE_URL, { params: sendBackParams(query, this.context.companyViewActive('Shipments.View')) });
  }

  /** The warehouse counts what came back (every line; 0 = nothing arrived). */
  receive(id: string, request: ReceiveSendBackRequest, idempotencyKey: string): Observable<SendBack> {
    return this.http.post<SendBack>(`${BASE_URL}/${id}/receive`, request, { headers: idempotencyHeaders(idempotencyKey) });
  }

  /** The sending branch takes it off the van before the van leaves. */
  cancel(id: string): Observable<SendBack> {
    return this.http.post<SendBack>(`${BASE_URL}/${id}/cancel`, null);
  }
}
