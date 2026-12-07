import { Injectable, computed, inject, signal } from '@angular/core';
import { ContextService } from '../../core/context/context.service';
import { SEARCH_FEATURE_CODE } from '../../features/search/search.models';

/** Open/closed state of the global search palette, shared by the header trigger and the shell-level palette. */
@Injectable({ providedIn: 'root' })
export class GlobalSearchState {
  private readonly context = inject(ContextService);

  readonly isOpen = signal(false);
  /** BR15 / AC27: the bar, shortcut and mobile icon exist only when the company has the feature on (the server re-checks). */
  readonly enabled = computed(() => this.context.isFeatureEnabled(SEARCH_FEATURE_CODE));

  show(): void {
    if (this.enabled()) this.isOpen.set(true);
  }

  hide(): void {
    this.isOpen.set(false);
  }
}
