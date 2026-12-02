import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../../environments/environment';
import { idempotencyHeaders } from '../../../core/idempotency';
import type { PagedResult } from '../../../core/api.models';
import type {
  AnnouncementDto,
  AnnouncementPreviewDto,
  AnnouncementTargetsRequest,
  CreateAnnouncementRequest,
  RecallRequest,
} from './announcements.models';

const BASE_URL = `${environment.apiBaseUrl}/announcements`;

@Injectable({ providedIn: 'root' })
export class AnnouncementsService {
  private readonly http = inject(HttpClient);

  list(page = 1, pageSize = 25): Observable<PagedResult<AnnouncementDto>> {
    return this.http.get<PagedResult<AnnouncementDto>>(BASE_URL, { params: { page, pageSize } });
  }

  get(id: string): Observable<AnnouncementDto> {
    return this.http.get<AnnouncementDto>(`${BASE_URL}/${id}`);
  }

  preview(targets: AnnouncementTargetsRequest): Observable<AnnouncementPreviewDto> {
    return this.http.post<AnnouncementPreviewDto>(`${BASE_URL}/preview`, targets);
  }

  create(request: CreateAnnouncementRequest, idempotencyKey?: string): Observable<AnnouncementDto> {
    return this.http.post<AnnouncementDto>(BASE_URL, request, { headers: idempotencyHeaders(idempotencyKey) });
  }

  recall(id: string, request: RecallRequest): Observable<AnnouncementDto> {
    return this.http.post<AnnouncementDto>(`${BASE_URL}/${id}/recall`, request);
  }
}
