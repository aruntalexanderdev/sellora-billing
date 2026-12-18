import { Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { DashboardRecentSale } from '../dashboard.models';
import { DashboardWidgetBase } from './dashboard-widget.base';
import { WidgetFrame } from './widget-frame';
import { INR, formatTime } from './format';

@Component({
  selector: 'app-recent-sales-widget',
  standalone: true,
  imports: [WidgetFrame, RouterLink],
  template: `
    <app-widget-frame label="Recent sales" variant="section" [loading]="loading()" [error]="error()" (retry)="retry()">
      @if (data(); as rows) {
        @if (rows.length === 0) {
          <div class="dash-empty">No sales recorded yet.</div>
        } @else {
          <div class="dash-table-scroll">
            <table class="dash-table">
              <thead>
                <tr>
                  <th>Invoice</th>
                  <th>Customer</th>
                  <th class="num">Amount</th>
                  <th>Time</th>
                </tr>
              </thead>
              <tbody>
                @for (s of rows; track s.id) {
                  <tr [routerLink]="['/sales', s.id]" class="dash-row-link">
                    <td class="strong">{{ s.invoiceNo }}</td>
                    <td>{{ s.customerName }}</td>
                    <td class="num">{{ INR(s.grandTotal) }}</td>
                    <td class="muted">{{ formatTime(s.createdAt) }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }
      }
    </app-widget-frame>
  `,
})
export class RecentSalesWidget extends DashboardWidgetBase<DashboardRecentSale[]> {
  protected readonly key = 'recent-sales';
  readonly INR = INR;
  readonly formatTime = formatTime;
}
