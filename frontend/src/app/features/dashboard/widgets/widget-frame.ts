import { Component, ViewEncapsulation, input, output } from '@angular/core';
import { UiCard } from '../../../shared/ui/card/card';
import type { WidgetError } from './dashboard-widget.base';

/**
 * Card chrome and state handling shared by every widget (loading, inline error with Retry). Also carries the dashboard
 * figure/table styles (`dash-*`), unencapsulated so the projected widget content picks them up.
 */
@Component({
  selector: 'app-widget-frame',
  standalone: true,
  imports: [UiCard],
  encapsulation: ViewEncapsulation.None,
  styleUrl: './widget-frame.scss',
  template: `
    <ui-card [class]="variant() === 'stat' ? 'dash-card' : 'dash-section'">
      <div [class]="variant() === 'stat' ? 'dash-card-label' : 'dash-section-head'">{{ label() }}</div>
      @if (error(); as e) {
        <div class="dash-widget-error" role="alert">
          {{ e.message }}
          @if (e.retry) {
            <button type="button" class="dash-retry" (click)="retry.emit()">Retry</button>
          }
        </div>
      } @else if (loading()) {
        <div class="dash-empty">Loading…</div>
      } @else {
        <ng-content />
      }
    </ui-card>
  `,
})
export class WidgetFrame {
  readonly label = input.required<string>();
  readonly variant = input<'stat' | 'section'>('stat');
  readonly loading = input(false);
  readonly error = input<WidgetError | null>(null);
  readonly retry = output<void>();
}
