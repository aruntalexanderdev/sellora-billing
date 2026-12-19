import { Component, computed } from '@angular/core';
import { RouterLink } from '@angular/router';
import { QuantityPipe } from '../../../shared/units/quantity.pipe';
import { UiBadge } from '../../../shared/ui/badge/badge';
import { lowStockIsBranchWise, lowStockKey, type DashboardLowStockItem } from '../dashboard.models';
import { DashboardWidgetBase } from './dashboard-widget.base';
import { WidgetFrame } from './widget-frame';

/** R3b: in the Company view the list is one row per product per branch (Branch column) and has no total row. */
@Component({
  selector: 'app-low-stock-widget',
  standalone: true,
  imports: [WidgetFrame, RouterLink, UiBadge, QuantityPipe],
  template: `
    <app-widget-frame label="Low stock items" variant="section" [loading]="loading()" [error]="error()" (retry)="retry()">
      @if (data(); as items) {
        @if (items.length === 0) {
          <div class="dash-empty">Nothing is low on stock right now.</div>
        } @else {
          <div class="dash-table-scroll">
            <table class="dash-table">
              <thead>
                <tr>
                  <th>Item</th>
                  @if (branchWise()) {
                    <th>Branch</th>
                  }
                  <th class="num">Available qty</th>
                  <th class="num">Minimum qty</th>
                  <th>Status</th>
                </tr>
              </thead>
              <tbody>
                @for (item of items; track lowStockKey(item)) {
                  <tr [routerLink]="['/inventory/stock', item.productId]" class="dash-row-link">
                    <td class="strong">{{ item.name }}</td>
                    @if (branchWise()) {
                      <td data-testid="low-stock-branch">{{ item.branchName ?? '—' }}</td>
                    }
                    <td class="num">{{ item.quantityOnHand | quantity: item.baseDecimalPlaces }} {{ item.baseUnitLabel }}</td>
                    <td class="num">{{ item.reorderLevel | quantity: item.baseDecimalPlaces }} {{ item.baseUnitLabel }}</td>
                    <td><ui-badge [text]="item.status === 'OutOfStock' ? 'Out of stock' : item.status" [tone]="item.status === 'Low' ? 'warn' : 'bad'" /></td>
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
export class LowStockWidget extends DashboardWidgetBase<DashboardLowStockItem[]> {
  protected readonly key = 'low-stock';
  readonly lowStockKey = lowStockKey;
  readonly branchWise = computed(() => lowStockIsBranchWise(this.data() ?? []));
}
