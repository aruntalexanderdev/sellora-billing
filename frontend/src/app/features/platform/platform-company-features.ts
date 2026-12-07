import { HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, inject, input, output, signal } from '@angular/core';
import { problemMessage, toProblem } from '../../core/http/api-errors';
import { ReasonPrompt } from '../administration/access-ui/reason-prompt';
import { UiButton } from '../../shared/ui/button/button';
import { ToastService } from '../../shared/ui/toast/toast.service';
import type { CompanyFeature } from './platform.models';
import { PlatformService } from './platform.service';

/** Optional per-company features (BR15): lists the catalogue and switches one on/off with an audited reason, like the company status change. */
@Component({
  selector: 'app-platform-company-features',
  standalone: true,
  imports: [UiButton, ReasonPrompt],
  template: `
    <section class="features-panel" aria-label="Features">
      <div class="page-head">
        <div>
          <h2>Features: {{ companyName() }}</h2>
          <p>Optional modules for this company. Every change is audited and needs a reason.</p>
        </div>
        <ui-button (onClick)="closed.emit()">Close</ui-button>
      </div>
      @if (loadError(); as e) {
        <div class="server-error" role="alert">{{ e }}</div>
      }
      @if (target(); as t) {
        <app-reason-prompt
          [title]="(t.isEnabled ? 'Disable ' : 'Enable ') + t.label"
          [confirmLabel]="t.isEnabled ? 'Disable' : 'Enable'"
          [destructive]="t.isEnabled"
          [busy]="busy()"
          [error]="error()"
          (confirmed)="confirm(t, $event ?? '')"
          (cancelled)="target.set(null)"
        />
      }
      <ul class="feature-list" data-testid="feature-list">
        @for (f of features(); track f.code) {
          <li class="feature-row">
            <div>
              <strong>{{ f.label }}</strong>
              <span class="feature-state" [attr.data-enabled]="f.isEnabled">{{ f.isEnabled ? 'Enabled' : 'Disabled' }}</span>
              <div class="feature-desc">{{ f.description }}</div>
            </div>
            <ui-button [variant]="f.isEnabled ? 'secondary' : 'primary'" (onClick)="ask(f)">{{ f.isEnabled ? 'Disable' : 'Enable' }}</ui-button>
          </li>
        } @empty {
          @if (!loadError()) {
            <li class="feature-desc">No optional features.</li>
          }
        }
      </ul>
    </section>
  `,
  styles: [`
    .features-panel { border: 1px solid var(--color-border); border-radius: var(--radius-md, 10px); padding: 14px 16px; margin: 0 0 16px; background: #fff; }
    .feature-list { list-style: none; margin: 0; padding: 0; }
    .feature-row { display: flex; justify-content: space-between; align-items: center; gap: 12px; padding: 10px 0; border-top: 1px solid var(--color-border); }
    .feature-state { margin-left: 8px; font-size: 12px; color: var(--color-text-muted); }
    .feature-desc { font-size: 12.5px; color: var(--color-text-muted); }
  `],
})
export class PlatformCompanyFeatures implements OnInit {
  private readonly service = inject(PlatformService);
  private readonly toast = inject(ToastService);

  readonly companyId = input.required<string>();
  readonly companyName = input('');
  readonly closed = output<void>();

  readonly features = signal<CompanyFeature[]>([]);
  readonly target = signal<CompanyFeature | null>(null);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly loadError = signal<string | null>(null);

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.loadError.set(null);
    this.service.companyFeatures(this.companyId()).subscribe({
      next: (items) => this.features.set(items),
      error: (err: HttpErrorResponse) => this.loadError.set(problemMessage(toProblem(err))),
    });
  }

  ask(f: CompanyFeature): void {
    this.error.set(null);
    this.target.set(f);
  }

  /** The reason prompt blocks an empty reason; the guard here keeps the PUT from ever being sent without one. */
  confirm(f: CompanyFeature, reason: string): void {
    if (!reason.trim()) {
      this.error.set('A reason is required.');
      return;
    }
    this.busy.set(true);
    this.service.setCompanyFeature(this.companyId(), f.code, { isEnabled: !f.isEnabled, reason: reason.trim() }).subscribe({
      next: () => {
        this.busy.set(false);
        this.target.set(null);
        this.toast.show(`${f.label} ${f.isEnabled ? 'disabled' : 'enabled'}.`);
        this.load();
      },
      error: (err: HttpErrorResponse) => {
        this.busy.set(false);
        this.error.set(problemMessage(toProblem(err)));
      },
    });
  }
}
