import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../../environments/environment';
import { primaryLoad } from '../../../core/http/request-context';
import type { OfferDetail, OfferList, OfferListQuery, OfferPickerQuery, OfferPickerResult, SaveOfferRequest } from './offers.models';

const BASE_URL = `${environment.apiBaseUrl}/offers`;

@Injectable({ providedIn: 'root' })
export class OffersService {
  private readonly http = inject(HttpClient);

  list(query: OfferListQuery): Observable<OfferList> {
    const params: Record<string, string> = { page: String(query.page ?? 1), pageSize: String(query.pageSize ?? 20) };
    if (query.status) params['status'] = query.status;
    if (query.search?.trim()) params['search'] = query.search.trim();
    return this.http.get<OfferList>(BASE_URL, { params });
  }

  get(id: string): Observable<OfferDetail> {
    return this.http.get<OfferDetail>(`${BASE_URL}/${id}`, { context: primaryLoad() });
  }

  /** The item picker: categories, subcategories, products and barcodes in one search; no search = browse. */
  items(query: OfferPickerQuery): Observable<OfferPickerResult> {
    const params: Record<string, string> = { byUnit: String(query.byUnit), page: String(query.page ?? 1) };
    if (query.search?.trim()) params['search'] = query.search.trim();
    if (query.categoryId) params['categoryId'] = query.categoryId;
    return this.http.get<OfferPickerResult>(`${BASE_URL}/items`, { params });
  }

  create(request: SaveOfferRequest): Observable<OfferDetail> {
    return this.http.post<OfferDetail>(BASE_URL, request);
  }

  update(id: string, request: SaveOfferRequest): Observable<OfferDetail> {
    return this.http.put<OfferDetail>(`${BASE_URL}/${id}`, request);
  }

  delete(id: string): Observable<void> {
    return this.http.delete<void>(`${BASE_URL}/${id}`);
  }

  command(id: string, command: 'submit' | 'approve' | 'pause' | 'resume' | 'end', version: number): Observable<OfferDetail> {
    return this.http.post<OfferDetail>(`${BASE_URL}/${id}/${command}`, { version });
  }

  reject(id: string, version: number, reason: string): Observable<OfferDetail> {
    return this.http.post<OfferDetail>(`${BASE_URL}/${id}/reject`, { version, reason });
  }
}
