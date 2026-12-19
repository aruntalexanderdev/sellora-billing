import { Directive, effect, inject, input, signal, untracked } from '@angular/core';
import { toProblem } from '../../../core/http/api-errors';
import { DashboardService } from '../dashboard.service';

export const SCOPE_DENIED_MESSAGE =
  'Company view is not available for your branch access. Turn off Company view to see the active branch.';
const LOAD_FAILED_MESSAGE = 'Could not load this widget.';

export interface WidgetError {
  message: string;
  /** False for a denial: retrying cannot help. */
  retry: boolean;
}

/**
 * Shared load behaviour of the data widgets (EC-5): each widget loads on its own, shows its own error + Retry and reloads
 * whenever the page bumps `refresh` (Refresh button, Company view toggle). A 403 without a code means the permission
 * changed mid-session: the widget asks the page to hide it (BR-3); `company_scope_denied` shows the denial message.
 */
@Directive()
export abstract class DashboardWidgetBase<T> {
  protected readonly service = inject(DashboardService);

  /** Bumped by the page to request a reload. */
  readonly refresh = input(0);
  /** Called with no arguments when the server answers 403 (permission lost): the page hides the widget. */
  readonly onForbidden = input<(() => void) | null>(null);

  readonly data = signal<T | null>(null);
  readonly loading = signal(true);
  readonly error = signal<WidgetError | null>(null);

  /** The widget key, i.e. the route segment under `/dashboard/widgets/`. */
  protected abstract readonly key: string;

  private seq = 0;

  constructor() {
    effect(() => {
      this.refresh();
      untracked(() => this.load());
    });
  }

  retry(): void {
    this.load();
  }

  protected load(): void {
    const seq = ++this.seq;
    // Keep what is on screen while reloading; only the first load shows the loading state.
    this.loading.set(this.data() === null);
    this.error.set(null);
    this.service.widget<T>(this.key).subscribe({
      next: (res) => {
        if (seq !== this.seq) return;
        this.data.set(res);
        this.loading.set(false);
      },
      error: (err: unknown) => {
        if (seq !== this.seq) return;
        this.loading.set(false);
        const problem = toProblem(err);
        if (problem?.status === 403 && problem.code === 'company_scope_denied') {
          this.data.set(null);
          this.error.set({ message: SCOPE_DENIED_MESSAGE, retry: false });
        } else if (problem?.status === 403) {
          this.onForbidden()?.();
        } else {
          this.error.set({ message: LOAD_FAILED_MESSAGE, retry: true });
        }
      },
    });
  }
}
