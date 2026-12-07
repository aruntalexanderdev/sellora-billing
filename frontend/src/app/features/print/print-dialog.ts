import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { UiButton } from '../../shared/ui/button/button';
import { HelpLink } from '../../shared/ui/help-link/help-link';
import { UiModal } from '../../shared/ui/modal/modal';
import { problemText } from '../../shared/scope/problem-text';
import { PrintLauncher } from './print-launcher';
import { HELP_TARGETS } from '../manuals/manuals.catalog';
import type { PrintDocType, PrintFormat, PrintOptions } from './print.models';
import { PrintService, pdfErrorText, saveBlob } from './print.service';

const FORMAT_LABELS: Record<string, string> = { T80: 'Thermal 80 mm', T112: 'Thermal 112 mm', A4: 'A4', A5: 'A5' };

/**
 * Print / reprint chooser for a saved document (AC20): only the formats allowed for the document type, the branch
 * default preselected. Print opens the shell-less print route in a new tab (it logs and prints there); Preview opens the
 * same route without autoprint (PD-D31 preview: no log row until the user prints from it); Download PDF fetches the
 * server PDF. No screen printing (AC26).
 */
@Component({
  selector: 'app-print-dialog',
  standalone: true,
  imports: [FormsModule, UiButton, UiModal, HelpLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ui-modal title="Print" (closed)="closed.emit()">
      @if (error()) { <div class="server-error" role="alert" data-testid="print-error">{{ error() }}</div> }
      @if (options(); as o) {
        <div class="print-fields">
          <label>Format
            <select data-testid="print-format" [ngModel]="format()" (ngModelChange)="format.set($event)">
              @for (f of o.allowedFormats; track f) { <option [value]="f">{{ label(f) }}</option> }
            </select>
          </label>
          <label>Copies
            <input data-testid="print-copies" type="number" min="1" max="3" step="1" [ngModel]="copies()" (ngModelChange)="copies.set($event)" />
          </label>
        </div>
        @if (o.nextCopyNo > 1) { <p class="muted" data-testid="reprint-hint">Already printed {{ o.nextCopyNo - 1 }} time(s); this will be marked DUPLICATE / REPRINT.</p> }
        <p class="print-help"><app-help-link [target]="help" label="Printer and browser settings" /></p>
      } @else if (!error()) {
        <p class="muted">Loading...</p>
      }
      <div modal-footer>
        <ui-button variant="secondary" (onClick)="closed.emit()">Close</ui-button>
        <ui-button variant="secondary" data-testid="print-preview" [disabled]="!options()" (onClick)="preview()">Preview</ui-button>
        <ui-button variant="secondary" [disabled]="!options() || busy()" (onClick)="download()">Download PDF</ui-button>
        <ui-button variant="primary" [disabled]="!options()" (onClick)="print()">Print</ui-button>
      </div>
    </ui-modal>
  `,
  styles: [`
    .print-fields { display: flex; gap: 16px; }
    .print-fields label { display: flex; flex-direction: column; gap: 4px; font-size: 13px; }
    .server-error { color: #b91c1c; margin-bottom: 8px; }
    .muted { color: var(--color-text-faint, #6b7280); font-size: 12.5px; }
    .print-help { margin: 12px 0 0; }
  `],
})
export class PrintDialog implements OnInit {
  private readonly service = inject(PrintService);
  private readonly launcher = inject(PrintLauncher);

  readonly docType = input.required<PrintDocType>();
  readonly documentId = input.required<string>();
  readonly closed = output<void>();
  protected readonly help = HELP_TARGETS.printDialog;

  readonly options = signal<PrintOptions | null>(null);
  readonly format = signal<PrintFormat>('A4');
  readonly copies = signal<number>(1);
  readonly error = signal<string | null>(null);
  readonly busy = signal(false);
  readonly label = (f: string) => FORMAT_LABELS[f] ?? f;

  ngOnInit(): void {
    this.service.options(this.docType(), this.documentId()).subscribe({
      next: (o) => {
        this.options.set(o);
        this.format.set(o.defaultFormat);
        this.copies.set(o.copies);
      },
      error: (err) => this.error.set(problemText(err, 'Could not load print options.')),
    });
  }

  private validCopies(): number {
    return Math.min(3, Math.max(1, Math.trunc(Number(this.copies())) || 1));
  }

  print(): void {
    this.error.set(null);
    const opened = this.launcher.open(this.docType(), this.documentId(), { format: this.format(), copies: this.validCopies(), autoprint: true });
    if (opened) this.closed.emit();
    else this.error.set('The browser blocked the print window. Allow pop-ups for this site and try again.');
  }

  /** Same page as Print, without autoprint: the user checks the layout and data, then prints or downloads from there. */
  preview(): void {
    this.error.set(null);
    const opened = this.launcher.open(this.docType(), this.documentId(), { format: this.format(), copies: this.validCopies() });
    if (opened) this.closed.emit();
    else this.error.set('The browser blocked the preview window. Allow pop-ups for this site and try again.');
  }

  download(): void {
    this.error.set(null);
    this.busy.set(true);
    this.service.pdf(this.docType(), this.documentId(), { format: this.format(), copies: this.validCopies() }).subscribe({
      next: ({ blob, fileName }) => {
        this.busy.set(false);
        saveBlob(blob, fileName ?? `${this.documentId()}.pdf`);
      },
      error: (err) => {
        this.busy.set(false);
        void pdfErrorText(err, 'Could not download the PDF.').then((m) => this.error.set(m));
      },
    });
  }
}
