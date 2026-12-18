import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { AuthService } from '../../core/auth/auth.service';
import { ContextService } from '../../core/context/context.service';
import type { DashboardLayout, DashboardWidgetPlacement, SaveDashboardLayoutRequest } from './dashboard.models';

const BASE_URL = `${environment.apiBaseUrl}/dashboard`;

@Injectable({ providedIn: 'root' })
export class DashboardService {
  private readonly http = inject(HttpClient);
  private readonly context = inject(ContextService);

  private readonly auth = inject(AuthService);

  /**
   * Unsaved edit-mode layout. A branch switch re-creates the dashboard page (shell contextKey); keeping the draft here
   * lets edit mode survive it (EC-8). Cleared on save, cancel, reset and when the page is left. It is tagged with the
   * user and company it was made for (BR-8) and is only handed back to that same user and company.
   */
  private readonly stored = signal<{ owner: string; placements: DashboardWidgetPlacement[] } | null>(null);

  /** The unsaved layout for the current user and company, or null. A draft of another user/company is dropped. */
  draft(): DashboardWidgetPlacement[] | null {
    const s = this.stored();
    if (!s) return null;
    if (s.owner === this.owner()) return s.placements;
    this.stored.set(null);
    return null;
  }

  setDraft(placements: DashboardWidgetPlacement[] | null): void {
    this.stored.set(placements ? { owner: this.owner(), placements } : null);
  }

  private owner(): string {
    const user = this.auth.currentUser();
    return JSON.stringify([user?.id ?? null, user?.companyId ?? null]);
  }

  layout(): Observable<DashboardLayout> {
    return this.http.get<DashboardLayout>(`${BASE_URL}/layout`);
  }

  saveLayout(request: SaveDashboardLayoutRequest): Observable<DashboardLayout> {
    return this.http.put<DashboardLayout>(`${BASE_URL}/layout`, request);
  }

  /** BR-10: deletes the saved layout; the next GET returns the system default. */
  resetLayout(): Observable<void> {
    return this.http.delete<void>(`${BASE_URL}/layout`);
  }

  /**
   * One widget's data. FI-D11: Company view adds `scope=company` (needs company-level `Reports.Sales`); the server
   * refuses it (403 `company_scope_denied`) to users who do not work in every branch.
   */
  widget<T>(key: string): Observable<T> {
    const params: Record<string, string> = this.context.companyViewActive('Reports.Sales') ? { scope: 'company' } : {};
    return this.http.get<T>(`${BASE_URL}/widgets/${key}`, { params });
  }
}
