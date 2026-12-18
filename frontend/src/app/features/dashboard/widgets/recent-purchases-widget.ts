import { Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { DashboardRecentPurchase } from '../dashboard.models';
import { DashboardWidgetBase } from './dashboard-widget.base';
import { WidgetFrame } from './widget-frame';
import { INR, formatTime } from './format';

@Component({
  selector: 'app-recent-purchases-widget',
  standalone: true,
  imports: [WidgetFrame, RouterLink],
  template: `
    <app-widget-frame label="Recent purchases" variant="section" [loading]="loading()" [error]="error()" (retry)="retry()">
      @if (data(); as rows) {
        @if (rows.length === 0) {
          <div class="dash-empty">No purchases recorded yet.</div>
        } @else {
          <div class="dash-table-scroll">
            <table class="dash-table">
              <thead>
                <tr>
                  <th>Purchase No</th>
                  <th>Supplier</th>
                  <th class="num">Amount</th>
                  <th>Time</th>
                </tr>
              </thead>
              <tbody>
                @for (p of rows; track p.id) {
                  <tr [routerLink]="['/purchases', p.id]" class="dash-row-link">
                    <td class="strong">{{ p.purchaseNo }}</td>
                    <td>{{ p.supplierName }}</td>
                    <td class="num">{{ INR(p.grandTotal) }}</td>
                    <td class="muted">{{ formatTime(p.createdAt) }}</td>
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
export class RecentPurchasesWidget extends DashboardWidgetBase<DashboardRecentPurchase[]> {
  protected readonly key = 'recent-purchases';
  readonly INR = INR;
  readonly formatTime = formatTime;
}
