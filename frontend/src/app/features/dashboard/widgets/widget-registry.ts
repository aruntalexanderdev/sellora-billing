import type { Type } from '@angular/core';
import { AboveMrpSalesWidget } from './above-mrp-sales-widget';
import { CostVarianceWidget } from './cost-variance-widget';
import { CustomerDueWidget } from './customer-due-widget';
import { LowStockWidget } from './low-stock-widget';
import { PendingActionsWidget } from './pending-actions-widget';
import { RecentPurchasesWidget } from './recent-purchases-widget';
import { RecentSalesWidget } from './recent-sales-widget';
import { StockValueWidget } from './stock-value-widget';
import { TodayPurchasesWidget } from './today-purchases-widget';
import { TodaySalesWidget } from './today-sales-widget';

/** The only widget knowledge the frontend keeps: key to component. Labels, sizes and permissions come from the API catalogue. */
export const WIDGET_COMPONENTS: Readonly<Record<string, Type<unknown>>> = {
  'pending-actions': PendingActionsWidget,
  'today-sales': TodaySalesWidget,
  'today-purchases': TodayPurchasesWidget,
  'stock-value': StockValueWidget,
  'customer-due': CustomerDueWidget,
  'low-stock': LowStockWidget,
  'recent-sales': RecentSalesWidget,
  'recent-purchases': RecentPurchasesWidget,
  'above-mrp-sales': AboveMrpSalesWidget,
  'cost-variance': CostVarianceWidget,
};

export const isKnownWidget = (key: string): boolean => Object.hasOwn(WIDGET_COMPONENTS, key);
