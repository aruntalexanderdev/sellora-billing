import { Location } from '@angular/common';
import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, input, signal } from '@angular/core';
import { toObservable } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { catchError, debounceTime, distinctUntilChanged, of, switchMap, tap } from 'rxjs';
import { A4Invoice } from '../../../print/a4-invoice';
import type { PrintDocumentDto, PrintFormat } from '../../../print/print.models';
import { PrintService, pdfErrorText } from '../../../print/print.service';
import { ThermalReceipt } from '../../../print/thermal-receipt';
import { problemText } from '../../../../shared/scope/problem-text';
import { DOC_TYPE_ROWS } from '../print-settings.mapping';
import type { PrintSettingsPreviewRequest, PrintSettingsRequest } from '../print-settings.models';
import { PrintSettingsService } from '../print-settings.service';

/** localStorage handoff of the test print request to the shell-less test print tab (read once, then removed). */
export const PRINT_TEST_KEY_PREFIX = 'sellora.print-test.';
/** A handed-over test print request older than this is removed unread. */
export const PRINT_TEST_MAX_AGE_MS = 5 * 60_000;
const POPUP_BLOCKED = 'The browser blocked the new tab. Allow pop-ups for Sellora and try again.';

/** Stored shape of a test print handoff. */
export interface PrintTestHandoff {
  at: number;
  request: PrintSettingsPreviewRequest;
}

/** Removes test print handoffs that were never picked up (closed tab, crash). */
export function sweepStaleTestRequests(now = Date.now()): void {
  for (let i = localStorage.length - 1; i >= 0; i--) {
    const key = localStorage.key(i);
    if (!key?.startsWith(PRINT_TEST_KEY_PREFIX)) continue;
    let at = 0;
    try { at = (JSON.parse(localStorage.getItem(key) ?? '{}') as Partial<PrintTestHandoff>).at ?? 0; } catch { at = 0; }
    if (now - at > PRINT_TEST_MAX_AGE_MS) localStorage.removeItem(key);
  }
}

/**
 * Live preview of the unsaved print settings on a built-in sample document. The server applies the draft exactly as a real print (same merge, same
 * builder rules) and the existing print templates render it, so what is shown is what prints. Nothing is saved or logged.
 */
@Component({
  selector: 'app-print-settings-preview',
  standalone: true,
  imports: [A4Invoice, ThermalReceipt],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './print-settings-preview.html',
  styleUrl: './print-settings-preview.scss',
})
export class PrintSettingsPreview {
  private readonly service = inject(PrintSettingsService);
  private readonly printService = inject(PrintService);
  private readonly router = inject(Router);
  private readonly location = inject(Location);

  /** The unsaved form of the level being edited, as a PUT body. */
  readonly settings = input.required<PrintSettingsRequest>();
  /** null = company level. */
  readonly branchId = input<string | null>(null);
  /** Effective default format per document type for the level (form value, else inherited). */
  readonly defaultFormats = input<Record<string, PrintFormat>>({});
  /** Bumped by the page when something outside the form changes the print (logo upload / removal), to rebuild the preview. */
  readonly revision = input(0);

  readonly docTypes = DOC_TYPE_ROWS;
  readonly docType = signal<string>('SalesInvoice');
  private readonly chosenFormat = signal<PrintFormat | null>(null);
  readonly formats = computed(() => DOC_TYPE_ROWS.find((d) => d.type === this.docType())?.formats ?? (['A4'] as PrintFormat[]));
  /** The format picked here, else the level's default for the type, else the first allowed. */
  readonly format = computed<PrintFormat>(() => {
    const allowed = this.formats();
    const chosen = this.chosenFormat();
    if (chosen && allowed.includes(chosen)) return chosen;
    const fallback = this.defaultFormats()[this.docType()];
    return fallback && allowed.includes(fallback) ? fallback : allowed[0];
  });

  readonly doc = signal<PrintDocumentDto | null>(null);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly pdfBusy = signal(false);
  readonly logoUrl = signal<string | null>(null);
  readonly isThermal = computed(() => this.format() === 'T80' || this.format() === 'T112');

  private readonly logoUrls = new Map<string, string>();

  private readonly request = computed<PrintSettingsPreviewRequest>(() => ({
    branchId: this.branchId(),
    documentType: this.docType(),
    format: this.format(),
    settings: this.settings(),
  }));

  constructor() {
    const destroyRef = inject(DestroyRef);
    destroyRef.onDestroy(() => this.logoUrls.forEach((url) => URL.revokeObjectURL(url)));
    const trigger = computed(() => JSON.stringify([this.request(), this.revision()]));
    toObservable(trigger).pipe(
      distinctUntilChanged(),
      debounceTime(400),
      tap(() => { this.loading.set(true); this.error.set(null); }),
      switchMap(() => this.service.preview(this.request()).pipe(
        catchError((err) => { this.error.set(problemText(err, 'Could not build the preview.')); return of(null); }),
      )),
    ).subscribe((doc) => {
      this.loading.set(false);
      if (doc) { this.doc.set(doc); this.loadLogo(doc.seller.logoId ?? null); }
    });
  }

  selectType(type: string): void {
    this.docType.set(type);
  }

  selectFormat(format: string): void {
    this.chosenFormat.set(format as PrintFormat);
  }

  /** Server-rendered PDF of the same sample, opened in a new tab. */
  openPdf(): void {
    if (this.pdfBusy()) return;
    this.error.set(null);
    // Open the tab inside the click (user activation), then point it at the PDF once it arrives; a late window.open is popup-blocked.
    const tab = window.open('about:blank', '_blank');
    if (!tab) { this.error.set(POPUP_BLOCKED); return; }
    this.pdfBusy.set(true);
    this.service.previewPdf(this.request()).subscribe({
      next: (blob) => {
        this.pdfBusy.set(false);
        const url = URL.createObjectURL(blob);
        tab.location.href = url;
        setTimeout(() => URL.revokeObjectURL(url), 60_000);
      },
      error: (err) => {
        this.pdfBusy.set(false);
        tab.close();
        void pdfErrorText(err, 'Could not build the PDF preview.').then((m) => this.error.set(m));
      },
    });
  }

  /** Opens the sample in the shell-less test print tab, which prints it on load (check paper width and alignment; nothing is logged). */
  printTest(): void {
    sweepStaleTestRequests();
    const key = crypto.randomUUID();
    localStorage.setItem(PRINT_TEST_KEY_PREFIX + key, JSON.stringify({ at: Date.now(), request: this.request() }));
    const url = this.location.prepareExternalUrl(this.router.serializeUrl(this.router.createUrlTree(['/print/settings-test', key])));
    // The draft holds bank details: never leave it behind when the tab does not open.
    if (!window.open(url, '_blank')) {
      localStorage.removeItem(PRINT_TEST_KEY_PREFIX + key);
      this.error.set(POPUP_BLOCKED);
    }
  }

  private loadLogo(logoId: string | null): void {
    if (!logoId) { this.logoUrl.set(null); return; }
    const cached = this.logoUrls.get(logoId);
    if (cached) { this.logoUrl.set(cached); return; }
    this.printService.logo(logoId).subscribe({
      next: (blob) => {
        const url = URL.createObjectURL(blob);
        this.logoUrls.set(logoId, url);
        if (this.doc()?.seller.logoId === logoId) this.logoUrl.set(url);
      },
      error: () => this.logoUrl.set(null),
    });
  }
}
