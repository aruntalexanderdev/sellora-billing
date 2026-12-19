import { Component, input, output } from '@angular/core';
import type { DashboardWidgetDefinition } from '../dashboard.models';

/** "Add widget" list: the catalogue the API returned minus what is already placed (AC-4). */
@Component({
  selector: 'app-widget-catalogue-picker',
  standalone: true,
  styles: [`
    :host { display: block; margin-bottom: 14px; padding: 12px 14px; border: 1px solid var(--color-border); border-radius: var(--radius-card); background: var(--color-surface); }
    h2 { margin: 0 0 8px; font-size: 13.5px; }
    ul { margin: 0; padding: 0; list-style: none; display: flex; flex-wrap: wrap; gap: 8px; }
    button { border: 1px solid var(--color-border); background: var(--color-surface); border-radius: var(--radius-control); padding: 6px 12px; font-size: 13px; cursor: pointer; }
    .none { font-size: 13px; color: var(--color-text-muted); margin: 0; }
  `],
  template: `
    <h2 id="widget-catalogue-title">Add widget</h2>
    @if (available().length === 0) {
      <p class="none">Every available widget is already on your dashboard.</p>
    } @else {
      <ul aria-labelledby="widget-catalogue-title">
        @for (d of available(); track d.key) {
          <li><button type="button" [attr.data-key]="d.key" (click)="add.emit(d)">+ {{ d.label }}</button></li>
        }
      </ul>
    }
  `,
})
export class WidgetCataloguePicker {
  readonly available = input.required<readonly DashboardWidgetDefinition[]>();
  readonly add = output<DashboardWidgetDefinition>();
}
