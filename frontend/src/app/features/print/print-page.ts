import { ChangeDetectionStrategy, Component, DestroyRef, Injector, ViewEncapsulation, afterNextRender, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { A4Invoice } from './a4-invoice';
import { PRINT_FORMATS, type PrintDocumentDto, type PrintFormat, type PrintOptions } from './print.models';
import { PrintService } from './print.service';
import { ThermalReceipt } from './thermal-receipt';

const isFormat = (v: string | null): v is PrintFormat => !!v && (PRINT_FORMATS as readonly string[]).includes(v);

/**
 * Shell-less print page (`/print/:docType/:id?format=&copies=&autoprint=1`). One print request on load (one log row,
 * PD-D22); switching format requests a new print. Options are fetched once to limit the format switch.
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
      <button type="button" (click)="print()" [disabled]="!doc()">Print</button>
      <button type="button" (click)="download()" [disabled]="!doc() || loading()">Download PDF</button>
      <button type="button" (click)="close()">Close</button>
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
    @media print { .print-toolbar, .print-state { display: none !important; } }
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
  private autoprinted = false;
  private objectUrl: string | null = null;

  protected readonly doc = signal<PrintDocumentDto | null>(null);
  protected readonly options = signal<PrintOptions | null>(null);
  protected readonly format = signal<PrintFormat>(isFormat(this.query.get('format')) ? (this.query.get('format') as PrintFormat) : 'A4');
  protected readonly logoUrl = signal<string | null>(null);
  protected readonly loading = signal(true);
  protected readonly error = signal<string | null>(null);
  protected readonly formats = computed(() => this.options()?.allowedFormats ?? [this.format()]);
  private copies: number | undefined = Number(this.query.get('copies')) > 0 ? Number(this.query.get('copies')) : undefined;

  constructor() {
    inject(DestroyRef).onDestroy(() => this.revokeLogo());
    const wanted = isFormat(this.query.get('format'));
    this.service.options(this.docType, this.id).subscribe({
      next: (o) => {
        this.options.set(o);
        if (!wanted) { this.format.set(o.defaultFormat); this.copies ??= o.copies; this.load(); }
      },
      error: () => { if (!wanted) this.fail('Could not load print options.'); },
    });
    if (wanted) this.load();
  }

  protected switchFormat(value: string): void {
    if (!isFormat(value) || value === this.format()) return;
    this.format.set(value);
    this.load();
  }

  protected print(): void { window.print(); }

  protected download(): void {
    this.service.pdf(this.docType, this.id, { format: this.format(), copies: this.copies }).subscribe({
      next: (blob) => {
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = `${this.doc()?.meta.number ?? this.docType}.pdf`;
        a.click();
        URL.revokeObjectURL(url);
      },
      error: () => this.error.set('Could not download the PDF.'),
    });
  }

  protected close(): void {
    window.close();
    if (!window.closed) void this.router.navigateByUrl('/');
  }

  private load(): void {
    this.loading.set(true);
    this.error.set(null);
    this.service.print(this.docType, this.id, { format: this.format(), copies: this.copies }).subscribe({
      next: (d) => {
        this.doc.set(d);
        this.loadLogo(d.seller.logoId ?? null, () => {
          this.loading.set(false);
          this.maybeAutoprint();
        });
      },
      error: () => this.fail('Could not load this document.'),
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

  private maybeAutoprint(): void {
    if (!this.autoprint || this.autoprinted) return;
    this.autoprinted = true;
    afterNextRender(() => window.print(), { injector: this.injector });
  }

  private fail(message: string): void {
    this.loading.set(false);
    this.error.set(message);
  }
}
