import { ChangeDetectionStrategy, Component, DestroyRef, Injector, ViewEncapsulation, afterNextRender, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { A4Invoice } from './a4-invoice';
import { PRINT_FORMATS, type PrintDocumentDto, type PrintFormat, type PrintOptions } from './print.models';
import { PrintService, pdfErrorText, saveBlob } from './print.service';
import { problemText } from '../../shared/scope/problem-text';
import { ThermalReceipt } from './thermal-receipt';

const isFormat = (v: string | null): v is PrintFormat => !!v && (PRINT_FORMATS as readonly string[]).includes(v);

/**
 * Shell-less print page (`/print/:docType/:id?format=&copies=&autoprint=1`). PD-D31: load = options() then a PREVIEW
 * (no log row); a format switch is another preview. Only the Print button (and autoprint) writes a log row
 * (preview=false) and then opens the OS print dialog; Download PDF always logs.
 */
@Component({
  selector: 'app-print-page',
  standalone: true,
  imports: [ThermalReceipt, A4Invoice],
  changeDetection: ChangeDetectionStrategy.OnPush,
  encapsulation: ViewEncapsulation.None,
  template: `
    <div class="print-toolbar">
      <label>Format
        <select [value]="format()" (change)="switchFormat($any($event.target).value)" [disabled]="loading()">
          @for (f of formats(); track f) { <option [value]="f" [selected]="f === format()">{{ f }}</option> }
        </select>
      </label>
      <button type="button" (click)="print()" [disabled]="!doc() || loading() || printing()">Print</button>
      <button type="button" (click)="download()" [disabled]="!doc() || loading()">Download PDF</button>
      <button type="button" (click)="close()">Close</button>
      @if (doc()?.isReprint) { <span class="print-note" data-testid="reprint-note">Reprint - copy no. {{ doc()!.copyNo }}</span> }
      @if (error()) { <span class="print-error" role="alert">{{ error() }}</span> }
    </div>
    @if (loading()) { <div class="print-state">Preparing document...</div> }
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
    .print-state, .print-error { padding: 12px; }
    .print-error { color: #b91c1c; }
    .print-note { color: #92400e; font-weight: 600; }
    @media print { .print-toolbar, .print-note, .print-state { display: none !important; } }
  `],
})
export class PrintPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly service = inject(PrintService);
  private readonly injector = inject(Injector);

  private readonly docType = this.route.snapshot.paramMap.get('docType') ?? '';
  private readonly id = this.route.snapshot.paramMap.get('id') ?? '';
  private readonly query = this.route.snapshot.queryParamMap;
  private readonly autoprint = this.query.get('autoprint') === '1';
  private objectUrl: string | null = null;
  private readonly copies: number | undefined = Number(this.query.get('copies')) > 0 ? Number(this.query.get('copies')) : undefined;

  protected readonly doc = signal<PrintDocumentDto | null>(null);
  protected readonly options = signal<PrintOptions | null>(null);
  protected readonly format = signal<PrintFormat>(isFormat(this.query.get('format')) ? (this.query.get('format') as PrintFormat) : 'A4');
  protected readonly logoUrl = signal<string | null>(null);
  protected readonly loading = signal(true);
  protected readonly printing = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly formats = computed(() => this.options()?.allowedFormats ?? [this.format()]);

  constructor() {
    inject(DestroyRef).onDestroy(() => this.revokeLogo());
    this.service.options(this.docType, this.id).subscribe({
      next: (o) => {
        this.options.set(o);
        const wanted = this.query.get('format');
        this.format.set(isFormat(wanted) && o.allowedFormats.includes(wanted) ? wanted : o.defaultFormat);
        if (this.autoprint) {
          // Review Major 2: drop autoprint from the URL so reloading the tab does not log another copy.
          void this.router.navigate([], { relativeTo: this.route, queryParams: { autoprint: null }, queryParamsHandling: 'merge', replaceUrl: true });
          this.logAndPrint();
        }
        else this.load(true);
      },
      error: (err) => this.fail(problemText(err, 'Could not load print options.')),
    });
  }

  protected switchFormat(value: string): void {
    if (!isFormat(value) || value === this.format()) return;
    this.format.set(value);
    this.load(true);
  }

  /** Logs this print (copy no., reprint) and re-renders with the returned model, then opens the OS print dialog. */
  protected print(): void {
    if (this.printing()) return;
    this.logAndPrint();
  }

  private logAndPrint(): void {
    this.printing.set(true);
    this.load(false, () => {
      this.printing.set(false);
      afterNextRender(() => window.print(), { injector: this.injector });
    }, () => this.printing.set(false));
  }

  protected download(): void {
    this.error.set(null);
    this.service.pdf(this.docType, this.id, { format: this.format(), copies: this.copies }).subscribe({
      next: ({ blob, fileName }) => {
        saveBlob(blob, fileName ?? `${this.doc()?.meta.number ?? this.docType}.pdf`);
      },
      error: (err) => pdfErrorText(err, 'Could not download the PDF.').then((m) => this.error.set(m)),
    });
  }

  protected close(): void {
    window.close();
    if (!window.closed) void this.router.navigateByUrl('/');
  }

  private load(preview: boolean, done?: () => void, failed?: () => void): void {
    this.loading.set(true);
    this.error.set(null);
    this.service.print(this.docType, this.id, { format: this.format(), copies: this.copies, preview }).subscribe({
      next: (d) => {
        this.doc.set(d);
        this.loadLogo(d.seller.logoId ?? null, () => {
          this.loading.set(false);
          done?.();
        });
      },
      error: (err) => { failed?.(); this.fail(problemText(err, 'Could not load this document.')); },
    });
  }

  /** Logo failure is silent: the header prints without it (AC15). */
  private loadLogo(logoId: string | null, done: () => void): void {
    this.revokeLogo();
    if (!logoId) { done(); return; }
    this.service.logo(logoId).subscribe({
      next: (blob) => { this.objectUrl = URL.createObjectURL(blob); this.logoUrl.set(this.objectUrl); done(); },
      error: () => done(),
    });
  }

  private revokeLogo(): void {
    if (this.objectUrl) URL.revokeObjectURL(this.objectUrl);
    this.objectUrl = null;
    this.logoUrl.set(null);
  }

  private fail(message: string): void {
    this.loading.set(false);
    this.error.set(message);
  }
}
