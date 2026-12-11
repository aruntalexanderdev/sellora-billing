import { Component, OnInit, inject, signal } from '@angular/core';
import { UiCard } from '../../../shared/ui/card/card';
import { actionTypeLabel, relativeTime } from '../notification-renderer';
import type { PendingActionsDto } from '../notifications.models';
import { NotificationsService } from '../notifications.service';
import { NotificationsStore } from '../notifications.store';

/** Dashboard "Pending actions" (BR21): open work grouped by action type, regardless of read state (NT-D45). */
@Component({
  selector: 'app-pending-actions-card',
  standalone: true,
  imports: [UiCard],
  template: `
    @if (data(); as d) {
      @if (d.total > 0) {
        <ui-card class="pa-card">
          <div class="pa-head">Pending actions <span class="pa-total">{{ d.total }}</span></div>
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
        </ui-card>
      }
    }
  `,
  styles: [`
    .pa-card { display: block; padding: 14px 16px; margin-bottom: 18px; border-left: 4px solid #dc2626; }
    .pa-head { font-weight: 700; margin-bottom: 8px; }
    .pa-total { margin-left: 6px; padding: 1px 8px; border-radius: 10px; background: #dc2626; color: #fff; font-size: 12px; }
    .pa-group + .pa-group { margin-top: 10px; }
    .pa-label { font-size: 13.5px; font-weight: 600; }
    ul { margin: 4px 0 0; padding: 0; list-style: none; display: flex; flex-wrap: wrap; gap: 6px 14px; }
    .pa-link { border: 0; background: none; padding: 0; color: var(--color-accent); cursor: pointer; font: inherit; font-size: 13px; }
    .pa-meta { margin-left: 6px; color: var(--color-text-muted); font-size: 11.5px; }
  `],
})
export class PendingActionsCard implements OnInit {
  private readonly api = inject(NotificationsService);
  private readonly store = inject(NotificationsStore);

  readonly data = signal<PendingActionsDto | null>(null);

  ngOnInit(): void {
    this.api.pendingActions().subscribe({ next: (d) => this.data.set(d), error: () => this.data.set(null) });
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
}
