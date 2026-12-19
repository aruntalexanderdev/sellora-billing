import { Component } from '@angular/core';

import { DashboardWidgetBase } from './dashboard-widget.base';
import { WidgetFrame } from './widget-frame';
import { INR, plural } from './format';
import type { DashboardPurchaseSummary } from '../dashboard.models';

@Component({
  selector: 'app-today-purchases-widget',
  standalone: true,
  imports: [WidgetFrame],
  template: `
    <app-widget-frame label="Today's purchases" [loading]="loading()" [error]="error()" (retry)="retry()">
      @if (data(); as d) {
        <div class="dash-card-value">{{ INR(d.amount) }}</div>
        <div class="dash-card-sub">{{ plural(d.transactionCount, 'transaction') }}</div>
      }
    </app-widget-frame>
  `,
})
export class TodayPurchasesWidget extends DashboardWidgetBase<DashboardPurchaseSummary> {
  protected readonly key = 'today-purchases';
  readonly INR = INR;
  readonly plural = plural;
}
