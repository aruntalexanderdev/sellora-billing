import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../../environments/environment';
import type { MarkupRule, SaveMarkupRuleRequest } from './margin-tools.models';

const BASE_URL = `${environment.apiBaseUrl}/markup-rules`;

@Injectable({ providedIn: 'root' })
export class MarkupRulesService {
  private readonly http = inject(HttpClient);

  list(query: { categoryId?: string | null; active?: boolean | null } = {}): Observable<MarkupRule[]> {
    const params: Record<string, string> = {};
    if (query.categoryId) params['categoryId'] = query.categoryId;
    if (query.active != null) params['active'] = String(query.active);
    return this.http.get<MarkupRule[]>(BASE_URL, { params });
  }

  create(request: SaveMarkupRuleRequest): Observable<MarkupRule> {
    return this.http.post<MarkupRule>(BASE_URL, request);
  }

  /** The rule's key (category, subcategory, level) cannot change; the server rejects a different key. */
  update(id: string, request: SaveMarkupRuleRequest): Observable<MarkupRule> {
    return this.http.put<MarkupRule>(`${BASE_URL}/${id}`, request);
  }

  /** Deactivates the rule (204). */
  deactivate(id: string): Observable<void> {
    return this.http.delete<void>(`${BASE_URL}/${id}`);
  }
}
