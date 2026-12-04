import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, map } from 'rxjs';
import { environment } from '../../../environments/environment';
import { problemText } from '../../shared/scope/problem-text';
import type { PrintDocType, PrintDocumentDto, PrintLogDto, PrintOptions, PrintRequest } from './print.models';

const BASE_URL = `${environment.apiBaseUrl}/print`;

@Injectable({ providedIn: 'root' })
export class PrintService {
  private readonly http = inject(HttpClient);

  options(docType: PrintDocType | string, id: string): Observable<PrintOptions> {
    return this.http.get<PrintOptions>(`${BASE_URL}/${docType}/${id}/options`);
  }

  /** Authorises, builds and logs one print (Browser). */
  print(docType: PrintDocType | string, id: string, body: PrintRequest): Observable<PrintDocumentDto> {
    return this.http.post<PrintDocumentDto>(`${BASE_URL}/${docType}/${id}`, body);
  }

  /** Same model rendered server-side; logs one print (Pdf). */
  pdf(docType: PrintDocType | string, id: string, body: PrintRequest): Observable<{ blob: Blob; fileName: string | null }> {
    return this.http.post(`${BASE_URL}/${docType}/${id}/pdf`, body, { responseType: 'blob', observe: 'response' }).pipe(
      map((res) => ({ blob: res.body as Blob, fileName: fileNameFrom(res.headers.get('Content-Disposition')) })),
    );
  }

  logs(docType: PrintDocType | string, documentId: string): Observable<PrintLogDto[]> {
    return this.http.get<PrintLogDto[]>(`${BASE_URL}/logs`, { params: { docType, documentId } });
  }

  /** Authenticated logo fetch (PD-D21); caller turns it into an object URL and revokes it. */
  logo(logoId: string): Observable<Blob> {
    return this.http.get(`${BASE_URL}/logos/${logoId}`, { responseType: 'blob' });
  }
}

/** Filename from a Content-Disposition header (`filename*=UTF-8''x.pdf` or `filename="x.pdf"`); null when absent. */
export function fileNameFrom(header: string | null): string | null {
  if (!header) return null;
  const star = /filename\*\s*=\s*(?:UTF-8'')?([^;]+)/i.exec(header);
  if (star) {
    try { return decodeURIComponent(star[1].trim().replace(/^"|"$/g, '')); } catch { /* fall through */ }
  }
  const plain = /filename\s*=\s*("([^"]+)"|[^;]+)/i.exec(header);
  return plain ? (plain[2] ?? plain[1]).trim() : null;
}

/** Saves a Blob through a temporary link. */
export function saveBlob(blob: Blob, fileName: string): void {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = fileName;
  a.click();
  URL.revokeObjectURL(url);
}

/** The PDF endpoint answers errors as a Blob; read the ProblemDetails out of it and map it like any other error. */
export async function pdfErrorText(err: unknown, fallback: string): Promise<string> {
  const e = err as { error?: unknown; status?: number };
  if (e?.error instanceof Blob) {
    try {
      return problemText(new HttpErrorResponse({ status: e.status, error: JSON.parse(await e.error.text()) }), fallback);
    } catch { return fallback; }
  }
  return problemText(err, fallback);
}
