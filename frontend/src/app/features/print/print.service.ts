import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import type { PrintDocType, PrintDocumentDto, PrintOptions, PrintRequest } from './print.models';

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
  pdf(docType: PrintDocType | string, id: string, body: PrintRequest): Observable<Blob> {
    return this.http.post(`${BASE_URL}/${docType}/${id}/pdf`, body, { responseType: 'blob' });
  }

  /** Authenticated logo fetch (PD-D21); caller turns it into an object URL and revokes it. */
  logo(logoId: string): Observable<Blob> {
    return this.http.get(`${BASE_URL}/logos/${logoId}`, { responseType: 'blob' });
  }
}
