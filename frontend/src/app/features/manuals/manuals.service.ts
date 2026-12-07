import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, map } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { MANUALS, findManual, type ManualDef } from './manuals.catalog';
import { renderMarkdown, type MdDocument } from './markdown';

export const MANUALS_BASE = 'manuals/en/';

@Injectable({ providedIn: 'root' })
export class ManualsService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);

  canRead(manual: ManualDef): boolean {
    return manual.permission === '' || this.auth.hasPermission(manual.permission);
  }

  /** Manuals the current user may see, in catalogue order. */
  visible(): ManualDef[] {
    return MANUALS.filter((m) => this.canRead(m));
  }

  /** Readable manual for a slug, or undefined (unknown slug or no permission). */
  get(slug: string): ManualDef | undefined {
    const m = findManual(slug);
    return m && this.canRead(m) ? m : undefined;
  }

  /** Fetches and renders a manual. Errors when the file is missing, including the SPA index.html fallback. */
  load(manual: ManualDef): Observable<MdDocument> {
    return this.http.get(`${MANUALS_BASE}${manual.file}`, { responseType: 'text' }).pipe(
      map((text) => {
        if (/^\s*<(!doctype|html)/i.test(text)) throw new Error('manual_missing');
        return renderMarkdown(text, `/${MANUALS_BASE}`);
      }),
    );
  }
}
