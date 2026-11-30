import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../../environments/environment';
import { ContextService } from '../../../core/context/context.service';
import type { VehicleTripBoardItem, VehicleTripFilter } from '../shipments/shipments.models';

const BASE_URL = `${environment.apiBaseUrl}/vehicle-trips`;

export interface VehicleTripQuery {
  state?: VehicleTripFilter;
  search?: string;
}

/** `scope=company` only while the Company view is active for Shipments.View. */
export function vehicleTripParams(query: VehicleTripQuery, companyView: boolean): Record<string, string> {
  const params: Record<string, string> = {};
  if (query.state) params['state'] = query.state;
  if (query.search) params['search'] = query.search;
  if (companyView) params['scope'] = 'company';
  return params;
}

@Injectable({ providedIn: 'root' })
export class VehicleTripsService {
  private readonly http = inject(HttpClient);
  private readonly context = inject(ContextService);

  list(query: VehicleTripQuery): Observable<VehicleTripBoardItem[]> {
    return this.http.get<VehicleTripBoardItem[]>(BASE_URL, { params: vehicleTripParams(query, this.context.companyViewActive('Shipments.View')) });
  }
}
