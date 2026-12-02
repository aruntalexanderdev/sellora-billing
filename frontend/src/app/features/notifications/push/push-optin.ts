import { Component, inject } from '@angular/core';
import { WebPushService } from './web-push.service';

/** "Enable desktop notifications" row shown in the bell panel. Hidden when unsupported or push is not configured. */
@Component({
  selector: 'app-push-optin',
  standalone: true,
  template: `
    @let s = push.state();
    @if (s !== 'hidden' && s !== 'checking') {
      <div class="po" data-testid="push-optin">
        @switch (s) {
          @case ('ios-install') {
            <span data-testid="push-ios">Add Sellora to your Home Screen to get notifications.</span>
          }
          @case ('blocked') {
            <span data-testid="push-blocked">Desktop notifications are blocked by your browser. Allow them in the site settings to turn them on.</span>
          }
          @case ('enabled') {
            <span>Desktop notifications are on.</span>
            <button type="button" class="po-btn" data-testid="push-off" [disabled]="push.busy()" (click)="push.disable()">Turn off</button>
          }
          @default {
            <button type="button" class="po-btn" data-testid="push-on" [disabled]="push.busy()" (click)="push.enable()">Enable desktop notifications</button>
          }
        }
        @if (push.error()) { <span class="po-err" role="alert">{{ push.error() }}</span> }
      </div>
    }
  `,
  styles: `
    .po { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; padding: 10px 14px; border-top: 1px solid var(--color-border); font-size: 12.5px; color: #4b5563; }
    .po-btn { border: 0; background: none; color: #2563eb; cursor: pointer; font-size: 13px; padding: 0; }
    .po-btn:disabled { color: #9ca3af; cursor: default; }
    .po-err { color: #b91c1c; width: 100%; }
  `,
})
export class PushOptIn {
  readonly push = inject(WebPushService);
}
