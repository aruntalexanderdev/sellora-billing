import { DatePipe } from '@angular/common';
import { Component, effect, inject, input, signal } from '@angular/core';
import { RolesService } from '../roles.service';
import { describeRoleEvent } from '../roles.logic';
import type { RoleHistoryEvent } from '../roles.models';

const PAGE_SIZE = 20;

/** R2: the role's history — who created, edited, duplicated, deactivated or reactivated it, and what changed. */
@Component({
  selector: 'app-role-history',
  standalone: true,
  imports: [DatePipe],
  template: `
    <section class="form-card role-history" data-testid="role-history">
      <h2>History</h2>
      @if (failed()) {
        <div class="server-error">The history could not be loaded.</div>
      } @else if (loaded() && events().length === 0) {
        <p class="empty">No changes recorded yet.</p>
      } @else {
        <ol>
          @for (e of events(); track e.id) {
            <li>
              <div class="head">
                <strong>{{ describe(e).title }}</strong>
                <span class="meta">{{ e.actorName ?? 'Unknown user' }} · {{ e.occurredAt | date: 'medium' }}</span>
              </div>
              @for (d of describe(e).details; track d) {
                <div class="detail">{{ d }}</div>
              }
            </li>
          }
        </ol>
        @if (moreFailed()) {
          <div class="server-error">Older changes could not be loaded.</div>
        }
        @if (hasMore()) {
          <button type="button" class="link-button" [disabled]="loading()" (click)="more()">Show older changes</button>
        }
      }
    </section>
  `,
  styles: `
    .role-history { margin-top: 16px; }
    h2 { font-size: 1rem; margin: 0 0 8px; }
    ol { list-style: none; margin: 0; padding: 0; }
    li { padding: 8px 0; border-top: 1px solid var(--color-border-subtle); }
    li:first-child { border-top: none; }
    .head { display: flex; flex-wrap: wrap; gap: 8px; align-items: baseline; }
    .meta, .empty { color: var(--color-text-muted); font-size: 0.85em; }
    .detail { color: var(--color-text-muted); font-size: 0.9em; overflow-wrap: anywhere; }
    .link-button { background: none; border: none; color: var(--color-accent); cursor: pointer; padding: 4px 0; font: inherit; }
  `,
})
export class RoleHistory {
  private readonly service = inject(RolesService);

  readonly roleId = input.required<string>();

  readonly events = signal<RoleHistoryEvent[]>([]);
  readonly loaded = signal(false);
  readonly failed = signal(false);
  readonly hasMore = signal(false);
  readonly loading = signal(false);
  readonly moreFailed = signal(false);
  private page = 1;
  /** Ignores a response for an earlier role or request (the role id input can change). */
  private request = 0;
  readonly describe = describeRoleEvent;

  constructor() {
    effect(() => this.load(this.roleId(), 1));
  }

  more(): void {
    if (!this.loading()) this.load(this.roleId(), this.page + 1);
  }

  private load(id: string, page: number): void {
    const request = ++this.request;
    this.loading.set(true);
    this.moreFailed.set(false);
    this.service.history(id, page, PAGE_SIZE).subscribe({
      next: (res) => {
        if (request !== this.request) return;
        this.page = page;
        this.events.set(page === 1 ? res.items : [...this.events(), ...res.items]);
        this.hasMore.set(page * PAGE_SIZE < res.total);
        this.loaded.set(true);
        this.failed.set(false);
        this.loading.set(false);
      },
      error: () => {
        if (request !== this.request) return;
        this.loading.set(false);
        // An older page failing keeps what is already shown.
        if (page === 1) this.failed.set(true);
        else this.moreFailed.set(true);
      },
    });
  }
}
