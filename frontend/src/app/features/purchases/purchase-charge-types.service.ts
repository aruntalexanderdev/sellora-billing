import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import type { PurchaseChargeType, SavePurchaseChargeTypeRequest } from './purchase-charges.models';

const BASE_URL = `${environment.apiBaseUrl}/purchase-charge-types`;

@Injectable({ providedIn: 'root' })
export class PurchaseChargeTypesService {
  private readonly http = inject(HttpClient);

  /** GET needs Purchase.View; `includeInactive` is for the master screen (pickers list active types only). */
  list(includeInactive = false): Observable<PurchaseChargeType[]> {
    return this.http.get<PurchaseChargeType[]>(BASE_URL, { params: includeInactive ? { includeInactive: 'true' } : {} });
  }

  /** Writes need Masters.Edit. */
  create(request: SavePurchaseChargeTypeRequest): Observable<PurchaseChargeType> {
    return this.http.post<PurchaseChargeType>(BASE_URL, request);
  }

  update(id: string, request: SavePurchaseChargeTypeRequest): Observable<PurchaseChargeType> {
    return this.http.put<PurchaseChargeType>(`${BASE_URL}/${id}`, request);
  }
}
