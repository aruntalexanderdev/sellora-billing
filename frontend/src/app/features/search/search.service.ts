import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { ContextService } from '../../core/context/context.service';
import type { SearchResponse, SearchType } from './search.models';

const BASE_URL = `${environment.apiBaseUrl}/search`;

/** Query params for GET /search; `scope=company` only while the header's Company view is on. */
export function searchParams(q: string, companyView: boolean, types?: SearchType[]): Record<string, string> {
  const params: Record<string, string> = { q };
  if (types?.length) params['types'] = types.join(',');
  if (companyView) params['scope'] = 'company';
  return params;
}

@Injectable({ providedIn: 'root' })
export class SearchService {
  private readonly http = inject(HttpClient);
  private readonly context = inject(ContextService);

  /** `companyView` overrides the header's Company view (pass false to retry without `scope=company`). */
  search(q: string, types?: SearchType[], companyView: boolean = this.context.companyView()): Observable<SearchResponse> {
    const params = new HttpParams({ fromObject: searchParams(q, companyView, types) });
    return this.http.get<SearchResponse>(BASE_URL, { params });
  }
}
