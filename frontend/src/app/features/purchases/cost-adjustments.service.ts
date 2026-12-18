import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { primaryLoad } from '../../core/http/request-context';
import type { PagedResult } from '../../core/api.models';
import type {
  CostAdjustmentDetail,
  CostAdjustmentListItem,
  CostAdjustmentListQuery,
  CostAdjustmentPreview,
  CostAdjustmentRequest,
  ReverseCostAdjustmentRequest,
} from './purchase-charges.models';

const API = environment.apiBaseUrl;

/** R3c: late landed-cost adjustments of a purchase. Create/preview need Purchase.Edit at the purchase's branch; reverse needs Purchase.Cancel. */
@Injectable({ providedIn: 'root' })
export class CostAdjustmentsService {
  private readonly http = inject(HttpClient);

  /** Writes nothing. */
  preview(purchaseId: string, request: CostAdjustmentRequest): Observable<CostAdjustmentPreview> {
    return this.http.post<CostAdjustmentPreview>(`${API}/purchases/${purchaseId}/cost-adjustments/preview`, request);
  }

  /** `request.idempotencyKey` makes a retry return the adjustment the first request created. */
  create(purchaseId: string, request: CostAdjustmentRequest): Observable<CostAdjustmentDetail> {
    return this.http.post<CostAdjustmentDetail>(`${API}/purchases/${purchaseId}/cost-adjustments`, request);
  }

  listForPurchase(purchaseId: string): Observable<CostAdjustmentListItem[]> {
    return this.http.get<CostAdjustmentListItem[]>(`${API}/purchases/${purchaseId}/cost-adjustments`);
  }

  list(query: CostAdjustmentListQuery = {}): Observable<PagedResult<CostAdjustmentListItem>> {
    const params: Record<string, string> = { page: String(query.page ?? 1), pageSize: String(query.pageSize ?? 20) };
    if (query.purchaseId) params['purchaseId'] = query.purchaseId;
    if (query.dateFrom) params['dateFrom'] = query.dateFrom;
    if (query.dateTo) params['dateTo'] = query.dateTo;
    if (query.kind) params['kind'] = query.kind;
    if (query.branchId) params['branchId'] = query.branchId;
    return this.http.get<PagedResult<CostAdjustmentListItem>>(`${API}/purchase-cost-adjustments`, { params });
  }

  get(id: string): Observable<CostAdjustmentDetail> {
    return this.http.get<CostAdjustmentDetail>(`${API}/purchase-cost-adjustments/${id}`, { context: primaryLoad() });
  }

  /** A second reversal answers 400. */
  reverse(id: string, request: ReverseCostAdjustmentRequest): Observable<CostAdjustmentDetail> {
    return this.http.post<CostAdjustmentDetail>(`${API}/purchase-cost-adjustments/${id}/reverse`, request);
  }
}
