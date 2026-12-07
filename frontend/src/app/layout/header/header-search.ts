import { Component, inject } from '@angular/core';
import { GlobalSearchState } from './global-search.state';

/** Header entry point of the global search (GS-D1): a search bar on desktop, an icon on mobile. Opens the shell's palette. */
@Component({
  selector: 'app-header-search',
  standalone: true,
  template: `
    @if (state.enabled()) {
      <button
        type="button"
        class="hs-bar"
        data-testid="gs-open-bar"
        aria-haspopup="dialog"
        aria-keyshortcuts="Control+K Meta+K"
        (click)="state.show()"
      >
        <span class="hs-icon" aria-hidden="true">&#128269;</span>
        <span class="hs-text">Search invoices, products, customers…</span>
        <kbd class="hs-kbd" aria-hidden="true">Ctrl K</kbd>
      </button>
      <button type="button" class="hs-icon-btn" data-testid="gs-open-icon" aria-label="Search" aria-haspopup="dialog" (click)="state.show()">
        <span aria-hidden="true">&#128269;</span>
      </button>
    }
  `,
  styles: [`
    :host { display: contents; }
    .hs-bar {
      display: flex; align-items: center; gap: 8px; width: 320px; max-width: 34vw; height: 32px; padding: 0 10px;
      border: 1px solid var(--color-border-strong); border-radius: var(--radius-sm); background: #fff;
      color: var(--color-text-muted); font: inherit; font-size: 13px; cursor: text; text-align: left;
    }
    .hs-bar:hover { background: #f9fafb; }
    .hs-text { flex: 1; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .hs-kbd { font: inherit; font-size: 11px; padding: 1px 5px; border: 1px solid var(--color-border-strong); border-radius: 4px; }
    .hs-icon-btn {
      display: none; flex: none; width: 32px; height: 32px; align-items: center; justify-content: center;
      border: 1px solid var(--color-border-strong); border-radius: var(--radius-sm); background: #fff; cursor: pointer;
    }
    @media (max-width: 900px) {
      .hs-bar { display: none; }
      .hs-icon-btn { display: inline-flex; }
    }
  `],
})
export class HeaderSearch {
  readonly state = inject(GlobalSearchState);
}
