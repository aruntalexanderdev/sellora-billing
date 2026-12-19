import { Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { DashboardWidgetBase } from './dashboard-widget.base';
import { WidgetFrame } from './widget-frame';
import { INR, plural } from './format';
import type { DashboardAboveMrpSummary } from '../dashboard.models';

@Component({
  selector: 'app-above-mrp-sales-widget',
  standalone: true,
  imports: [WidgetFrame, RouterLink],
  template: `
    <app-widget-frame label="Above-MRP sales (today)" [loading]="loading()" [error]="error()" (retry)="retry()">
      @if (data(); as d) {
        <div class="dash-card-value" [class.dash-card-value-warn]="d.excessAmount > 0">{{ INR(d.excessAmount) }}</div>
        <div class="dash-card-sub">{{ plural(d.lineCount, 'line') }} on {{ plural(d.invoiceCount, 'invoice') }} above MRP</div>
        <a class="dash-card-link" routerLink="/reports/above-mrp-sales">Open report</a>
      }
    </app-widget-frame>
  `,
})
export class AboveMrpSalesWidget extends DashboardWidgetBase<DashboardAboveMrpSummary> {
  protected readonly key = 'above-mrp-sales';
  readonly INR = INR;
  readonly plural = plural;
}
