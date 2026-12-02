import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import type { PagedResult } from '../../core/api.models';
import type {
  MarkReadRequest,
  NotificationCountDto,
  NotificationDto,
  NotificationTab,
  NotificationTargetDto,
  PendingActionsDto,
  ReadAllRequest,
} from './notifications.models';

const BASE_URL = `${environment.apiBaseUrl}/notifications`;

@Injectable({ providedIn: 'root' })
export class NotificationsService {
  private readonly http = inject(HttpClient);

  list(tab: NotificationTab = 'all', page = 1, pageSize = 50): Observable<PagedResult<NotificationDto>> {
    return this.http.get<PagedResult<NotificationDto>>(BASE_URL, { params: { tab, page, pageSize } });
  }

  get(id: string): Observable<NotificationDto> {
    return this.http.get<NotificationDto>(`${BASE_URL}/${id}`);
  }

  unreadCount(): Observable<NotificationCountDto> {
    return this.http.get<NotificationCountDto>(`${BASE_URL}/unread-count`);
  }

  markRead(id: string): Observable<void> {
    return this.http.post<void>(`${BASE_URL}/${id}/read`, {});
  }

  markManyRead(ids: string[]): Observable<void> {
    const body: MarkReadRequest = { ids };
    return this.http.post<void>(`${BASE_URL}/read`, body);
  }

  /** `upTo` = newest PublishedAt the client has seen, so items that arrived meanwhile stay unread. */
  readAll(upTo: string | null): Observable<void> {
    const body: ReadAllRequest = { upTo };
    return this.http.post<void>(`${BASE_URL}/read-all`, body);
  }

  pendingActions(): Observable<PendingActionsDto> {
    return this.http.get<PendingActionsDto>(`${BASE_URL}/pending-actions`);
  }

  target(id: string): Observable<NotificationTargetDto> {
    return this.http.get<NotificationTargetDto>(`${BASE_URL}/${id}/target`);
  }
}
