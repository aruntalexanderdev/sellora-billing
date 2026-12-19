import type { StockStatus } from '../reports/reports.models';

export interface DashboardSalesSummary {
  amount: number;
  transactionCount: number;
}

export interface DashboardPurchaseSummary {
  amount: number;
  transactionCount: number;
}

export interface DashboardLowStockItem {
  productId: string;
  name: string;
  baseUnitLabel: string;
  baseDecimalPlaces: number;
  quantityOnHand: number;
  reorderLevel: number;
  status: StockStatus;
  /** R3b: set in the Company view, where there is one row per product per branch and `reorderLevel` is that branch's effective level. */
  branchId?: string | null;
  branchName?: string | null;
}

/** Row identity for the low-stock list: one product can appear once per branch. */
export function lowStockKey(item: Pick<DashboardLowStockItem, 'productId' | 'branchId'>): string {
  return `${item.productId}:${item.branchId ?? ''}`;
}

/** True when any row is per branch (the list then shows a Branch column). */
export function lowStockIsBranchWise(items: readonly Pick<DashboardLowStockItem, 'branchId'>[]): boolean {
  return items.some((i) => !!i.branchId);
}

export interface DashboardRecentSale {
  id: string;
  invoiceNo: string;
  customerName: string;
  grandTotal: number;
  status: 'Completed' | 'Cancelled';
  createdAt: string;
}

export interface DashboardRecentPurchase {
  id: string;
  purchaseNo: string;
  supplierName: string;
  grandTotal: number;
  status: 'Completed' | 'Cancelled';
  createdAt: string;
}

/** `{ amount }` widgets: stock value and customer due. */
export interface DashboardAmount {
  amount: number;
}

export interface DashboardAboveMrpSummary {
  lineCount: number;
  invoiceCount: number;
  excessAmount: number;
}

export interface DashboardCostVarianceSummary {
  amount: number;
  count: number;
  /** ISO dates (yyyy-MM-dd). */
  from: string;
  to: string;
}

// ---- R4: customisable dashboard (mirrors DashboardContracts.cs) ----------------------------------------------------

export type WidgetSize = 'S' | 'M' | 'L';

export const WIDGET_SIZE_LABEL: Record<WidgetSize, string> = { S: 'Small', M: 'Medium', L: 'Large' };

/** `settings` is reserved (R4-OQ6): null or `{}`. */
export interface DashboardWidgetPlacement {
  key: string;
  size: WidgetSize;
  settings?: Record<string, unknown> | null;
}

export interface DashboardWidgetDefinition {
  key: string;
  label: string;
  allowedSizes: WidgetSize[];
  defaultSize: WidgetSize;
  supportsCompanyView: boolean;
}

export interface DashboardLayout {
  isDefault: boolean;
  version: number;
  widgets: DashboardWidgetPlacement[];
  /** Only the widgets the caller may use (the server filters by permission). */
  catalogue: DashboardWidgetDefinition[];
}

export interface SaveDashboardLayoutRequest {
  version: number;
  widgets: DashboardWidgetPlacement[];
}
