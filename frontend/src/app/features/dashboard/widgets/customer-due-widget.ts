import { Component } from '@angular/core';

import { DashboardWidgetBase } from './dashboard-widget.base';
import { WidgetFrame } from './widget-frame';
import { INR, plural } from './format';
import type { DashboardAmount } from '../dashboard.models';

@Component({
  selector: 'app-customer-due-widget',
  standalone: true,
  imports: [WidgetFrame],
  template: `
    <app-widget-frame label="Outstanding customer due" [loading]="loading()" [error]="error()" (retry)="retry()">
      @if (data(); as d) {
        <div class="dash-card-value" [class.dash-card-value-warn]="d.amount > 0">{{ INR(d.amount) }}</div>
      }
    </app-widget-frame>
  `,
})
export class CustomerDueWidget extends DashboardWidgetBase<DashboardAmount> {
  protected readonly key = 'customer-due';
  readonly INR = INR;
  readonly plural = plural;
}
