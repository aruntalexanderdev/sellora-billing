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

export interface Dashboard {
  todaysSales: DashboardSalesSummary | null;
  todaysPurchases: DashboardPurchaseSummary | null;
  currentStockValue: number | null;
  outstandingCustomerDue: number | null;
  lowStockItems: DashboardLowStockItem[] | null;
  recentSales: DashboardRecentSale[] | null;
  recentPurchases: DashboardRecentPurchase[] | null;
}
