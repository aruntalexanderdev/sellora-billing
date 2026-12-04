import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, map } from 'rxjs';
import { environment } from '../../../environments/environment';
import { problemText } from '../../shared/scope/problem-text';
import { fileNameFrom } from './print.service';
import type { ReportOrientation, ReportPrintDto } from './report-print.models';

const BASE_URL = `${environment.apiBaseUrl}/reports/print`;

export type ReportQuery = Record<string, string>;

export const REPORT_TOO_LARGE = 'report_too_large';

/** The `report_too_large` problem -> "Too many rows (N, max M). Narrow the filters."; null for any other error. */
export function tooLargeText(err: unknown, parsedBody?: unknown): string | null {
  const body = (parsedBody ?? (err as { error?: unknown })?.error) as Record<string, unknown> | null | undefined;
  if (!body || typeof body !== 'object') return null;
  const ext = (body['extensions'] && typeof body['extensions'] === 'object' ? body['extensions'] : {}) as Record<string, unknown>;
  const type = String(body['code'] ?? ext['code'] ?? body['type'] ?? '');
  if (!type.endsWith(REPORT_TOO_LARGE)) return null;
  const rows = body['rowCount'] ?? ext['rowCount'];
  const max = body['maxRows'] ?? ext['maxRows'];
  return `Too many rows (${rows ?? '?'}, max ${max ?? '?'}). Narrow the filters.`;
}

/** Message for a failed print/PDF call; reads the ProblemDetails out of a Blob body (PDF endpoint). */
export async function reportErrorText(err: unknown, fallback: string): Promise<string> {
  const e = err as { error?: unknown; status?: number };
  if (e?.error instanceof Blob) {
    try {
      const parsed = JSON.parse(await e.error.text());
      return tooLargeText(err, parsed) ?? problemText(new HttpErrorResponse({ status: e.status, error: parsed }), fallback);
    } catch { return fallback; }
  }
  return tooLargeText(err) ?? problemText(err, fallback);
}

@Injectable({ providedIn: 'root' })
export class ReportPrintService {
  private readonly http = inject(HttpClient);

  /** `query` = the screen's filters (incl. `scope=company` when the company view is on). */
  report(key: string, query: ReportQuery, orientation: ReportOrientation): Observable<ReportPrintDto> {
    return this.http.get<ReportPrintDto>(`${BASE_URL}/${key}`, { params: { ...query, orientation } });
  }

  pdf(key: string, query: ReportQuery, orientation: ReportOrientation): Observable<{ blob: Blob; fileName: string | null }> {
    return this.http.get(`${BASE_URL}/${key}/pdf`, { params: { ...query, orientation }, responseType: 'blob', observe: 'response' }).pipe(
      map((res) => ({ blob: res.body as Blob, fileName: fileNameFrom(res.headers.get('Content-Disposition')) })),
    );
  }
}
