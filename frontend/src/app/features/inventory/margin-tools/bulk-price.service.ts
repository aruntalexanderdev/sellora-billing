import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../../environments/environment';
import type { PagedResult } from '../../../core/api.models';
import type { BulkApplyRequest, BulkApplyResult, BulkBatch, BulkLine, BulkLinesQuery, BulkPreview, BulkPreviewRequest } from './margin-tools.models';

const BASE_URL = `${environment.apiBaseUrl}/pricing/bulk`;

@Injectable({ providedIn: 'root' })
export class BulkPriceService {
  private readonly http = inject(HttpClient);

  /** Creates a preview run (writes no price). 400 on `filters` when the run is larger than the cap. */
  preview(request: BulkPreviewRequest): Observable<BulkPreview> {
    return this.http.post<BulkPreview>(`${BASE_URL}/previews`, request);
  }

  lines(batchId: string, query: BulkLinesQuery = {}): Observable<PagedResult<BulkLine>> {
    const params: Record<string, string> = { page: String(query.page ?? 1), pageSize: String(Math.min(query.pageSize ?? 100, 100)) };
    if (query.status) params['status'] = query.status;
    if (query.flag) params['flag'] = query.flag;
    return this.http.get<PagedResult<BulkLine>>(`${BASE_URL}/previews/${batchId}/lines`, { params });
  }

  /** Applies the run. Calling it again returns the stored result; an expired run gets 400 on `batchId`. */
  apply(batchId: string, request: BulkApplyRequest): Observable<BulkApplyResult> {
    return this.http.post<BulkApplyResult>(`${BASE_URL}/${batchId}/apply`, request);
  }

  list(page = 1, pageSize = 20): Observable<PagedResult<BulkBatch>> {
    return this.http.get<PagedResult<BulkBatch>>(BASE_URL, { params: { page: String(page), pageSize: String(pageSize) } });
  }

  get(batchId: string): Observable<BulkBatch> {
    return this.http.get<BulkBatch>(`${BASE_URL}/${batchId}`);
  }
}
