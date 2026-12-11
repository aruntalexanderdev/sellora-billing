import { ChangeDetectionStrategy, Component, DestroyRef, Injector, ViewEncapsulation, afterNextRender, inject, signal } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { A4Invoice } from '../../../print/a4-invoice';
import type { PrintDocumentDto } from '../../../print/print.models';
import { PrintService } from '../../../print/print.service';
import { ThermalReceipt } from '../../../print/thermal-receipt';
import { problemText } from '../../../../shared/scope/problem-text';
import { PRINT_TEST_KEY_PREFIX, PRINT_TEST_MAX_AGE_MS, type PrintTestHandoff } from '../print-settings-preview/print-settings-preview';
import type { PrintSettingsPreviewRequest } from '../print-settings.models';
import { PrintSettingsService } from '../print-settings.service';

/**
 * Shell-less test print (`/print/settings-test/:key`): the print settings preview sample sent to a real printer, to check paper width, alignment and the
 * logo. The request comes from the settings tab through localStorage (read once, then removed). Opens the print dialog on load; nothing is logged.
 */
@Component({
  selector: 'app-print-test-page',
  standalone: true,
  imports: [A4Invoice, ThermalReceipt],
  changeDetection: ChangeDetectionStrategy.OnPush,
  encapsulation: ViewEncapsulation.None,
  template: `
    <div class="print-toolbar">
      <strong>Test page</strong>
      <button type="button" (click)="print()" [disabled]="!doc()">Print again</button>
      <button type="button" (click)="close()">Close</button>
      @if (error()) { <span class="print-error" role="alert" data-testid="print-test-error">{{ error() }}</span> }
    </div>
    @if (doc(); as d) {
      @switch (d.format) {
        @case ('T80') { <app-thermal-receipt [doc]="d" [widthMm]="80" [logoUrl]="logoUrl()" /> }
        @case ('T112') { <app-thermal-receipt [doc]="d" [widthMm]="112" [logoUrl]="logoUrl()" /> }
        @case ('A5') { <app-a4-invoice [doc]="d" size="A5" [logoUrl]="logoUrl()" /> }
        @default { <app-a4-invoice [doc]="d" size="A4" [logoUrl]="logoUrl()" /> }
      }
    }
  `,
  styles: [`
    .print-toolbar { display: flex; gap: 8px; align-items: center; padding: 8px 12px; background: #f3f4f6; border-bottom: 1px solid #d1d5db; position: sticky; top: 0; z-index: 10; }
    .print-error { color: #b91c1c; }
    @media print { .print-toolbar { display: none !important; } }
  `],
})
export class PrintTestPage {
  private readonly service = inject(PrintSettingsService);
  private readonly printService = inject(PrintService);
  private readonly injector = inject(Injector);
  private objectUrl: string | null = null;

  protected readonly doc = signal<PrintDocumentDto | null>(null);
  protected readonly logoUrl = signal<string | null>(null);
  protected readonly error = signal<string | null>(null);

  constructor() {
    inject(DestroyRef).onDestroy(() => { if (this.objectUrl) URL.revokeObjectURL(this.objectUrl); });
    const key = PRINT_TEST_KEY_PREFIX + (inject(ActivatedRoute).snapshot.paramMap.get('key') ?? '');
    const request = readOnce(key);
    if (!request) { this.error.set('This test page has expired. Open it again from Print settings.'); return; }
    this.service.preview(request).subscribe({
      next: (doc) => {
        const logoId = doc.seller.logoId;
        if (!logoId) { this.show(doc); return; }
        // Wait for the logo so the print dialog does not open before it is drawn.
        this.printService.logo(logoId).subscribe({
          next: (blob) => { this.objectUrl = URL.createObjectURL(blob); this.logoUrl.set(this.objectUrl); this.show(doc); },
          error: () => this.show(doc),
        });
      },
      error: (err) => this.error.set(problemText(err, 'Could not build the test page.')),
    });
  }

  private show(doc: PrintDocumentDto): void {
    this.doc.set(doc);
    afterNextRender(() => window.print(), { injector: this.injector });
  }

  protected print(): void {
    window.print();
  }

  protected close(): void {
    window.close();
  }
}

function readOnce(key: string): PrintSettingsPreviewRequest | null {
  const raw = localStorage.getItem(key);
  localStorage.removeItem(key);
  if (!raw) return null;
  try {
    const handoff = JSON.parse(raw) as PrintTestHandoff;
    return Date.now() - handoff.at <= PRINT_TEST_MAX_AGE_MS ? handoff.request : null;
  } catch { return null; }
}
