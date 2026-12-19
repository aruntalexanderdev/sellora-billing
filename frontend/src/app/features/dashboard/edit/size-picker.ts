import { Component, input, output } from '@angular/core';
import { WIDGET_SIZE_LABEL, type WidgetSize } from '../dashboard.models';

/** Size choice for one widget: a button group limited to the sizes the catalogue allows. Keyboard: Tab + Enter/Space. */
@Component({
  selector: 'app-widget-size-picker',
  standalone: true,
  styles: [`
    .sp { display: inline-flex; border: 1px solid var(--color-border); border-radius: var(--radius-control); overflow: hidden; }
    .sp button { border: 0; background: var(--color-surface); padding: 4px 10px; font-size: 12px; font-weight: 600; cursor: pointer; color: var(--color-text-muted); }
    .sp button + button { border-left: 1px solid var(--color-border); }
    .sp button[aria-pressed='true'] { background: var(--color-accent); color: #fff; }
  `],
  template: `
    <div class="sp" role="group" [attr.aria-label]="'Size of ' + label()">
      @for (s of sizes(); track s) {
        <button type="button" [attr.aria-pressed]="s === size()" [attr.data-size]="s" [attr.aria-label]="sizeLabel[s]" [title]="sizeLabel[s]" (click)="pick(s)">{{ s }}</button>
      }
    </div>
  `,
})
export class WidgetSizePicker {
  readonly label = input.required<string>();
  readonly size = input.required<WidgetSize>();
  readonly sizes = input.required<readonly WidgetSize[]>();
  readonly sizeChange = output<WidgetSize>();
  readonly sizeLabel = WIDGET_SIZE_LABEL;

  pick(s: WidgetSize): void {
    if (s !== this.size()) this.sizeChange.emit(s);
  }
}
