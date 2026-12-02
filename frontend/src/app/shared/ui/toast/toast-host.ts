import { Component, inject } from '@angular/core';
import { ToastKind, ToastService } from './toast.service';

const ICON: Record<ToastKind, string> = { success: '✓', error: '!', warning: '!', info: 'i' };

@Component({
  selector: 'ui-toast-host',
  standalone: true,
  template: `
    @for (msg of toast.messages(); track msg.id) {
      <div [class]="'toast toast-' + msg.kind" [attr.role]="msg.kind === 'error' || msg.kind === 'warning' ? 'alert' : 'status'">
        <span class="toast-dot" aria-hidden="true">{{ icon[msg.kind] }}</span>
        <div class="toast-body">
          <div class="toast-text">{{ msg.text }}</div>
          @if (msg.ref) {
            <div class="toast-ref">Ref: {{ msg.ref }}</div>
          }
        </div>
        @if (msg.kind !== 'success') {
          <button type="button" class="toast-close" aria-label="Dismiss" (click)="toast.dismiss(msg.id)">×</button>
        }
      </div>
    }
  `,
  styles: [`
    :host {
      position: fixed;
      right: 24px;
      bottom: 24px;
      z-index: 60;
      display: flex;
      flex-direction: column;
      gap: 10px;
      max-width: calc(100vw - 32px);
    }
    @media (max-width: 640px) {
      :host { right: 16px; left: 16px; bottom: 16px; }
    }
    .toast {
      display: flex;
      align-items: flex-start;
      gap: 10px;
      max-width: 380px;
      padding: 12px 14px;
      border-radius: 9px;
      background: var(--color-sidebar-bg);
      color: #e8eef0;
      box-shadow: 0 12px 30px rgba(12, 32, 36, .26);
      animation: sl-rise .2s ease-out;
      border-left: 4px solid var(--tone-good-fg);
    }
    .toast-error { border-left-color: var(--tone-bad-fg); }
    .toast-warning { border-left-color: var(--tone-warn-fg); }
    .toast-info { border-left-color: var(--tone-info-fg); }
    .toast-dot {
      width: 16px;
      height: 16px;
      border-radius: 50%;
      background: var(--tone-good-fg);
      color: #fff;
      font-size: 10px;
      font-weight: 800;
      display: flex;
      align-items: center;
      justify-content: center;
      flex: none;
      margin-top: 1px;
    }
    .toast-error .toast-dot { background: var(--tone-bad-fg); }
    .toast-warning .toast-dot { background: var(--tone-warn-fg); }
    .toast-info .toast-dot { background: var(--tone-info-fg); }
    .toast-body { flex: 1; min-width: 0; }
    .toast-text {
      font-size: 13px;
      line-height: 1.45;
      overflow-wrap: anywhere;
    }
    .toast-ref {
      margin-top: 3px;
      font-size: 11px;
      opacity: .7;
      user-select: all;
    }
    .toast-close {
      flex: none;
      background: none;
      border: 0;
      color: inherit;
      opacity: .7;
      font-size: 16px;
      line-height: 1;
      cursor: pointer;
      padding: 0 2px;
    }
    .toast-close:hover, .toast-close:focus-visible { opacity: 1; }
  `],
})
export class UiToastHost {
  readonly toast = inject(ToastService);
  readonly icon = ICON;
}
