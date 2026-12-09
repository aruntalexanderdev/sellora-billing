import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, timeout } from 'rxjs';
import { environment } from '../../../environments/environment';
import type { AiCapabilities, AiSettings, ImproveTextRequest, ImproveTextResponse, UpdateAiSettingsRequest } from './ai.models';

const BASE_URL = `${environment.apiBaseUrl}/ai`;
const SETTINGS_URL = `${environment.apiBaseUrl}/settings/ai`;

/** Client-side ceiling for an improve call (the server's provider timeout is ~15 s). A timeout surfaces as rxjs `TimeoutError`. */
export const AI_CLIENT_TIMEOUT_MS = 20_000;

@Injectable({ providedIn: 'root' })
export class AiService {
  private readonly http = inject(HttpClient);

  capabilities(): Observable<AiCapabilities> {
    return this.http.get<AiCapabilities>(`${BASE_URL}/capabilities`);
  }

  improve(request: ImproveTextRequest): Observable<ImproveTextResponse> {
    return this.http.post<ImproveTextResponse>(`${BASE_URL}/text/improve`, request).pipe(timeout(AI_CLIENT_TIMEOUT_MS));
  }

  settings(): Observable<AiSettings> {
    return this.http.get<AiSettings>(SETTINGS_URL);
  }

  updateSettings(request: UpdateAiSettingsRequest): Observable<AiSettings> {
    return this.http.put<AiSettings>(SETTINGS_URL, request);
  }
}
