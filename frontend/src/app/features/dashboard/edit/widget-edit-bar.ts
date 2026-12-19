import { CdkDragHandle } from '@angular/cdk/drag-drop';
import { Component, input, output } from '@angular/core';
import type { WidgetSize } from '../dashboard.models';
import { WidgetSizePicker } from './size-picker';

/** Edit-mode toolbar of one widget: drag handle, move up/down, size and remove. All native buttons, so keyboard-operable. */
@Component({
  selector: 'app-widget-edit-bar',
  standalone: true,
  imports: [CdkDragHandle, WidgetSizePicker],
  styles: [`
    :host { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; padding: 6px 8px; margin-bottom: 6px; background: var(--color-surface-subtle); border: 1px dashed var(--color-border); border-radius: var(--radius-control); }
    .name { font-size: 12px; font-weight: 650; margin-right: auto; }
    button.ic { border: 1px solid var(--color-border); background: var(--color-surface); border-radius: var(--radius-control); padding: 3px 9px; font-size: 12px; cursor: pointer; }
    button.ic:disabled { opacity: .45; cursor: not-allowed; }
    .handle { cursor: grab; }
    .remove { color: var(--color-danger); }
  `],
  template: `
    <span class="name">{{ label() }}</span>
    <button type="button" class="ic handle" cdkDragHandle [attr.aria-label]="'Drag ' + label()" title="Drag to reorder">&#8942;&#8942;</button>
    <button type="button" class="ic" data-action="up" [disabled]="!canMoveUp()" [attr.aria-label]="'Move ' + label() + ' up'" (click)="moveUp.emit()">&#8593;</button>
    <button type="button" class="ic" data-action="down" [disabled]="!canMoveDown()" [attr.aria-label]="'Move ' + label() + ' down'" (click)="moveDown.emit()">&#8595;</button>
    @if (sizes().length > 1) {
      <app-widget-size-picker [label]="label()" [size]="size()" [sizes]="sizes()" (sizeChange)="sizeChange.emit($event)" />
    }
    <button type="button" class="ic remove" data-action="remove" [attr.aria-label]="'Remove ' + label()" (click)="remove.emit()">Remove</button>
  `,
})
export class WidgetEditBar {
  readonly label = input.required<string>();
  readonly size = input.required<WidgetSize>();
  readonly sizes = input.required<readonly WidgetSize[]>();
  readonly canMoveUp = input(true);
  readonly canMoveDown = input(true);
  readonly moveUp = output<void>();
  readonly moveDown = output<void>();
  readonly sizeChange = output<WidgetSize>();
  readonly remove = output<void>();
}
