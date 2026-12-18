import { Component, effect, inject, input, signal, untracked } from '@angular/core';
import { actionTypeLabel, relativeTime } from '../../notifications/notification-renderer';
import type { PendingActionsDto } from '../../notifications/notifications.models';
import { NotificationsService } from '../../notifications/notifications.service';
import { NotificationsStore } from '../../notifications/notifications.store';
import { WidgetFrame } from './widget-frame';
import type { WidgetError } from './dashboard-widget.base';

/**
 * R4-DQ2: "Pending actions" as a widget. Uses the existing notifications endpoint, always for the active branch
 * (the Company view does not apply), and shows "No pending actions" when there is nothing open.
 */
@Component({
  selector: 'app-pending-actions-widget',
  standalone: true,
  imports: [WidgetFrame],
  styles: [`
    .pa-total { margin-left: 6px; padding: 1px 8px; border-radius: 10px; background: #dc2626; color: #fff; font-size: 12px; }
    .pa-group + .pa-group { margin-top: 10px; }
    .pa-label { font-size: 13.5px; font-weight: 600; }
    ul { margin: 4px 0 0; padding: 0; list-style: none; display: flex; flex-wrap: wrap; gap: 6px 14px; }
    .pa-link { border: 0; background: none; padding: 0; color: var(--color-accent); cursor: pointer; font: inherit; font-size: 13px; }
    .pa-meta { margin-left: 6px; color: var(--color-text-muted); font-size: 11.5px; }
  `],
  template: `
    <app-widget-frame label="Pending actions" variant="section" [loading]="loading()" [error]="error()" (retry)="retry()">
      @if (data(); as d) {
        @if (d.total === 0) {
          <div class="dash-empty">No pending actions</div>
        } @else {
          <span class="pa-total" aria-label="{{ d.total }} pending">{{ d.total }}</span>
          @for (g of d.groups; track g.actionType) {
            <div class="pa-group">
              <div class="pa-label">{{ label(g.actionType, g.count) }}</div>
              <ul>
                @for (i of g.items; track i.notificationId) {
                  <li>
                    <button type="button" class="pa-link" (click)="open(i.notificationId, i.documentNo)">
                      {{ i.documentNo || 'Open' }}
                      @if (i.branchName) { <span class="pa-meta">{{ i.branchName }}</span> }
                      <span class="pa-meta">{{ when(i.publishedAt) }}</span>
                    </button>
                  </li>
                }
              </ul>
            </div>
          }
        }
      }
    </app-widget-frame>
  `,
})
export class PendingActionsWidget {
  private readonly api = inject(NotificationsService);
  private readonly store = inject(NotificationsStore);

  readonly refresh = input(0);
  /** Unused here (the endpoint has no permission); present so the page can pass the same inputs to every widget. */
  readonly onForbidden = input<(() => void) | null>(null);

  readonly data = signal<PendingActionsDto | null>(null);
  readonly loading = signal(true);
  readonly error = signal<WidgetError | null>(null);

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

  label(type: string, count: number): string {
    return actionTypeLabel(type, count);
  }

  when(iso: string): string {
    return relativeTime(iso);
  }

  open(notificationId: string, documentNo: string | null = null): void {
    void this.store.open({ id: notificationId, documentNo });
  }

  private load(): void {
    const seq = ++this.seq;
    this.loading.set(this.data() === null);
    this.error.set(null);
    this.api.pendingActions().subscribe({
      next: (d) => {
        if (seq !== this.seq) return;
        this.data.set(d);
        this.loading.set(false);
      },
      error: () => {
        if (seq !== this.seq) return;
        this.loading.set(false);
        this.error.set({ message: 'Could not load this widget.', retry: true });
      },
    });
  }
}
