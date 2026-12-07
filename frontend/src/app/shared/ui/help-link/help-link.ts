import { Location } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import type { HelpTarget } from '../../../features/manuals/manuals.catalog';

/**
 * Small "How to set up" link to a manual section (MN-D7: opens in a new tab so the user keeps the current screen).
 * Targets come from HELP_TARGETS so a spec can check each one exists. A plain href (no RouterLink) because the link
 * always leaves this tab, so hosts need no router setup.
 */
@Component({
  selector: 'app-help-link',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <a
      class="help-link"
      data-testid="help-link"
      [href]="href()"
      target="_blank"
      rel="noopener"
      [attr.aria-label]="label() + ' (opens the manual in a new tab)'"
    >
      <svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true">
        <circle cx="8" cy="8" r="6.75" fill="none" stroke="currentColor" stroke-width="1.5" />
        <path d="M8 7.2v4" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" />
        <circle cx="8" cy="4.9" r="0.95" fill="currentColor" />
      </svg>
      <span>{{ label() }}</span>
    </a>
  `,
  styles: [`
    :host { display: inline-flex; }
    .help-link { display: inline-flex; align-items: center; gap: 5px; font-size: 12.5px; color: var(--color-accent); text-decoration: none; white-space: nowrap; }
    .help-link:hover, .help-link:focus-visible { text-decoration: underline; }
  `],
})
export class HelpLink {
  readonly target = input.required<HelpTarget>();
  readonly label = input('How to set up');

  private readonly location = inject(Location);
  protected readonly href = computed(() =>
    this.location.prepareExternalUrl(`/manuals/${encodeURIComponent(this.target().manual)}#${encodeURIComponent(this.target().section)}`),
  );
}
