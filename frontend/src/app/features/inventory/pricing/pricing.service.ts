import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../../environments/environment';
import type { PriceLevel } from '../../../shared/pricing/price-levels';
import type { PriceHistoryQuery, PricingRow, SellingPriceHistoryEntry } from './pricing.models';

const BASE_URL = `${environment.apiBaseUrl}/pricing`;

@Injectable({ providedIn: 'root' })
export class PricingService {
  private readonly http = inject(HttpClient);

  /** R3b: `level` (default Retail) and `branchId` (null = company view; also fills the effective price at that branch). */
  list(search?: string, level: PriceLevel = 'Retail', branchId: string | null = null): Observable<PricingRow[]> {
    const params: Record<string, string> = { level };
    if (search) params['search'] = search;
    if (branchId) params['branchId'] = branchId;
    return this.http.get<PricingRow[]>(BASE_URL, { params });
  }

  history(productUnitId: string, query: PriceHistoryQuery = {}): Observable<SellingPriceHistoryEntry[]> {
    const params: Record<string, string> = {};
    if (query.level) params['level'] = query.level;
    if (query.branchId) params['branchId'] = query.branchId;
    if (query.all) params['all'] = 'true';
    return this.http.get<SellingPriceHistoryEntry[]>(`${BASE_URL}/${productUnitId}/history`, { params });
  }

  /** R3c-DQ8: `source` is `Rule` when the user applied a markup rule's suggestion; omitted (Manual) otherwise. `Bulk` is refused by the server. */
  setPrice(productUnitId: string, price: number, level: PriceLevel = 'Retail', branchId: string | null = null, source?: 'Rule'): Observable<void> {
    return this.http.put<void>(`${BASE_URL}/${productUnitId}`, source ? { price, level, branchId, source } : { price, level, branchId });
  }

  /** Removes a branch price or a company Wholesale/Special price (idempotent). The company Retail price cannot be removed. */
  clearPrice(productUnitId: string, level: PriceLevel, branchId: string | null = null): Observable<void> {
    const params: Record<string, string> = { level };
    if (branchId) params['branchId'] = branchId;
    return this.http.delete<void>(`${BASE_URL}/${productUnitId}`, { params });
  }
}
