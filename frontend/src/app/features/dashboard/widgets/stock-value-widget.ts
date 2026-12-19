import { Component } from '@angular/core';

import { DashboardWidgetBase } from './dashboard-widget.base';
import { WidgetFrame } from './widget-frame';
import { INR, plural } from './format';
import type { DashboardAmount } from '../dashboard.models';

@Component({
  selector: 'app-stock-value-widget',
  standalone: true,
  imports: [WidgetFrame],
  template: `
    <app-widget-frame label="Current stock value" [loading]="loading()" [error]="error()" (retry)="retry()">
      @if (data(); as d) {
        <div class="dash-card-value">{{ INR(d.amount) }}</div>
      }
    </app-widget-frame>
  `,
})
export class StockValueWidget extends DashboardWidgetBase<DashboardAmount> {
  protected readonly key = 'stock-value';
  readonly INR = INR;
  readonly plural = plural;
}
