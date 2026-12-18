import { Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { DashboardWidgetBase } from './dashboard-widget.base';
import { WidgetFrame } from './widget-frame';
import { INR, plural } from './format';
import type { DashboardCostVarianceSummary } from '../dashboard.models';

@Component({
  selector: 'app-cost-variance-widget',
  standalone: true,
  imports: [WidgetFrame, RouterLink],
  template: `
    <app-widget-frame label="Cost variance (this month)" [loading]="loading()" [error]="error()" (retry)="retry()">
      @if (data(); as d) {
        <div class="dash-card-value">{{ INR(d.amount) }}</div>
        <div class="dash-card-sub">{{ plural(d.count, 'variance') }} since {{ d.from }}</div>
        <a class="dash-card-link" routerLink="/reports/cost-variances">Open report</a>
      }
    </app-widget-frame>
  `,
})
export class CostVarianceWidget extends DashboardWidgetBase<DashboardCostVarianceSummary> {
  protected readonly key = 'cost-variance';
  readonly INR = INR;
  readonly plural = plural;
}
