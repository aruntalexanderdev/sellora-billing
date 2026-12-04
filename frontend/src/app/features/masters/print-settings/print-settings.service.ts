import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../../environments/environment';
import type { EffectivePrintSettings, PrintLogoResult, PrintSettingsList, PrintSettingsRequest, PrintSettingsRow } from './print-settings.models';

const BASE_URL = `${environment.apiBaseUrl}/print-settings`;

/** `branchId` null = the company level. */
@Injectable({ providedIn: 'root' })
export class PrintSettingsService {
  private readonly http = inject(HttpClient);

  list(): Observable<PrintSettingsList> {
    return this.http.get<PrintSettingsList>(BASE_URL);
  }

  effective(branchId: string | null): Observable<EffectivePrintSettings> {
    return this.http.get<EffectivePrintSettings>(`${BASE_URL}/effective`, { params: this.params(branchId) });
  }

  save(branchId: string | null, body: PrintSettingsRequest): Observable<PrintSettingsRow> {
    return this.http.put<PrintSettingsRow>(branchId ? `${BASE_URL}/branches/${branchId}` : `${BASE_URL}/company`, body);
  }

  /** Branch only: removes every override (inherit all). */
  resetBranch(branchId: string): Observable<void> {
    return this.http.delete<void>(`${BASE_URL}/branches/${branchId}`);
  }

  uploadLogo(branchId: string | null, file: File): Observable<PrintLogoResult> {
    const body = new FormData();
    body.append('file', file, file.name);
    return this.http.post<PrintLogoResult>(`${BASE_URL}/logo`, body, { params: this.params(branchId) });
  }

  deleteLogo(branchId: string | null): Observable<void> {
    return this.http.delete<void>(`${BASE_URL}/logo`, { params: this.params(branchId) });
  }

  private params(branchId: string | null): HttpParams {
    return branchId ? new HttpParams().set('branchId', branchId) : new HttpParams();
  }
}
