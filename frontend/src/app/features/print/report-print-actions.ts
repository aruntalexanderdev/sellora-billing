import { Location } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { Router } from '@angular/router';
import { ContextService } from '../../core/context/context.service';
import { HelpLink } from '../../shared/ui/help-link/help-link';
import { HELP_TARGETS } from '../manuals/manuals.catalog';
import { saveBlob } from './print.service';
import { REPORT_ORIENTATIONS, defaultOrientation, type ReportOrientation } from './report-print.models';
import { ReportPrintService, reportErrorText, type ReportQuery } from './report-print.service';

const LABELS: Record<ReportOrientation, string> = { A4Portrait: 'A4 portrait', A4Landscape: 'A4 landscape' };

/**
 * Print / PDF actions of a report screen. `query` = the screen's current filters (empty values are dropped);
 * `scope=company` is added when the Company view is on for `permission`. Print opens the shell-less report page
 * in a new tab with autoprint; Preview opens the same page without autoprint; PDF downloads the server-rendered file.
 */
@Component({
  selector: 'app-report-print-actions',
  standalone: true,
  imports: [HelpLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="rpa">
      <label class="rpa-orient">Paper
        <select data-testid="rpa-orientation" [value]="orientation()" (change)="picked.set($any($event.target).value)">
          @for (o of orientations; track o) { <option [value]="o" [selected]="o === orientation()">{{ label(o) }}</option> }
        </select>
      </label>
      <button type="button" class="report-print-btn" data-testid="rpa-preview" (click)="preview()">Preview</button>
      <button type="button" class="report-print-btn" data-testid="rpa-print" (click)="print()">Print</button>
      <button type="button" class="report-print-btn" data-testid="rpa-pdf" [disabled]="busy()" (click)="pdf()">PDF</button>
      <app-help-link [target]="help" label="Print help" />
      @if (error()) { <span class="rpa-error" role="alert" data-testid="rpa-error">{{ error() }}</span> }
    </div>
  `,
  styles: [`
    .rpa { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
    .rpa-orient { display: flex; gap: 6px; align-items: center; font-size: 13px; font-weight: 600; color: var(--color-text-muted); }
    .rpa-orient select {
      padding: 7px 8px; border: 1px solid var(--color-border-strong); border-radius: var(--radius-control);
      background: var(--color-surface); color: var(--color-text); font-size: 13px;
    }
    /* Same look as the shared .report-print-btn (_report-filters.scss), which does not reach this component's view. */
    .report-print-btn {
      padding: 7px 14px; border-radius: var(--radius-control); font-size: 13px; font-weight: 600; cursor: pointer;
      border: 1px solid var(--color-border-strong); background: var(--color-surface); color: var(--color-text);
    }
    .report-print-btn:hover:not(:disabled) { background: #f4f6f7; }
    .report-print-btn:disabled { opacity: .55; cursor: not-allowed; }
    .rpa-error { color: var(--color-danger, #b91c1c); font-size: 13px; }
    /* Phone (≤ 640px = bp.phone): paper picker on its own line, the three actions share the row. */
    @media (max-width: 640px) {
      .rpa { width: 100%; }
      .rpa-orient { flex: 1 1 100%; }
      .rpa-orient select { flex: 1; min-width: 0; }
      .report-print-btn { flex: 1 1 0; min-height: 40px; }
    }
  `],
})
export class ReportPrintActions {
  private readonly router = inject(Router);
  private readonly location = inject(Location);
  private readonly context = inject(ContextService);
  private readonly service = inject(ReportPrintService);

  readonly reportKey = input.required<string>();
  readonly query = input<Record<string, string | null | undefined>>({});
  /** Permission whose company-level view adds `scope=company` (same rule as the screen's service). */
  readonly permission = input<string | null>(null);

  protected readonly orientations = REPORT_ORIENTATIONS;
  protected readonly help = HELP_TARGETS.reportPrint;
  protected readonly picked = signal<ReportOrientation | null>(null);
  protected readonly orientation = computed(() => this.picked() ?? defaultOrientation(this.reportKey()));
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly label = (o: ReportOrientation) => LABELS[o];

  private cleanQuery(): ReportQuery {
    const out: ReportQuery = {};
    for (const [k, v] of Object.entries(this.query())) if (v !== null && v !== undefined && v !== '') out[k] = v;
    const p = this.permission();
    if (p && this.context.companyViewActive(p)) out['scope'] = 'company';
    return out;
  }

  url(autoprint = true): string {
    const queryParams: Record<string, string> = { ...this.cleanQuery(), orientation: this.orientation() };
    if (autoprint) queryParams['autoprint'] = '1';
    const tree = this.router.createUrlTree(['/print', 'report', this.reportKey()], { queryParams });
    return this.location.prepareExternalUrl(this.router.serializeUrl(tree));
  }

  /** The print page without autoprint: the user sees exactly what prints (rows, totals, filters) before printing. */
  protected preview(): void {
    this.error.set(null);
    try {
      if (!window.open(this.url(false), '_blank')) this.error.set('The browser blocked the preview tab. Allow pop-ups and try again.');
    } catch {
      this.error.set('Could not open the preview.');
    }
  }

  protected print(): void {
    this.error.set(null);
    try {
      if (!window.open(this.url(), '_blank')) this.error.set('The browser blocked the print tab. Allow pop-ups and try again.');
    } catch {
      this.error.set('Could not open the print view.');
    }
  }

  protected pdf(): void {
    this.error.set(null);
    this.busy.set(true);
    this.service.pdf(this.reportKey(), this.cleanQuery(), this.orientation()).subscribe({
      next: ({ blob, fileName }) => { this.busy.set(false); saveBlob(blob, fileName ?? `${this.reportKey()}.pdf`); },
      error: (err) => reportErrorText(err, 'Could not download the PDF.').then((m) => { this.busy.set(false); this.error.set(m); }),
    });
  }
}
