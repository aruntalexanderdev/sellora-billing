import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/**
 * "Powered by Sellora" print footer (print setting ShowPoweredBy) with the S mark of `public/favicon.svg`, drawn inline so it is ready when the print
 * dialog opens. Flat colours only: teal on A4 / A5, one-colour black on thermal paper (`mono`). Same text and mark as the PDF templates (SelloraMark.cs).
 */
@Component({
  selector: 'app-powered-by',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <span class="powered-by" data-testid="powered-by">
      <svg class="mark" viewBox="0 0 64 64" aria-hidden="true">
        <rect width="64" height="64" rx="15" [attr.fill]="mono() ? '#000' : '#0d7f8c'" />
        <path d="M43 18H27a6.5 6.5 0 0 0 0 13h5" fill="none" stroke="#fff" stroke-width="6.5" stroke-linecap="round" stroke-linejoin="round" />
        <path d="M32 31h5a6.5 6.5 0 0 1 0 13H21" fill="none" stroke="#fff" stroke-width="6.5" stroke-linecap="round" stroke-linejoin="round" />
      </svg>
      Powered by Sellora
    </span>
  `,
  styles: [`
    :host { display: block; text-align: center; margin-top: 2mm; }
    .powered-by { display: inline-flex; align-items: center; gap: 1.2mm; font-size: 8px; color: #555; }
    .mark { width: 3mm; height: 3mm; -webkit-print-color-adjust: exact; print-color-adjust: exact; }
  `],
})
export class PoweredBy {
  readonly mono = input(false);
}
