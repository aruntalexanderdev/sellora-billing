// R3c typed purchase charges and landed-cost adjustments: mirrors Api/Contracts/MarginToolsContracts.cs.

export type AllocationBasis = 'Value' | 'Quantity';
export type PurchaseCostAdjustmentKind = 'Charge' | 'Reversal';

export interface PurchaseChargeRequest {
  chargeTypeId: string;
  amount: number;
  allocationBasis: AllocationBasis;
  supplierBillRef?: string | null;
}

export interface PurchaseChargeAllocation {
  purchaseOrderLineId: string;
  amount: number;
  originalAmount: number | null;
}

/** `amount` is in the base currency (negative on a reversal document); `originalAmount` in the purchase currency (null on late charges). */
export interface PurchaseCharge {
  id: string;
  chargeTypeId: string;
  chargeTypeName: string;
  amount: number;
  originalAmount: number | null;
  allocationBasis: AllocationBasis;
  supplierBillRef: string | null;
  costAdjustmentId: string | null;
  costAdjustmentNo: string | null;
  allocations: PurchaseChargeAllocation[];
}

export interface PurchaseChargeType {
  id: string;
  code: string;
  name: string;
  isSystem: boolean;
  isActive: boolean;
  sortOrder: number;
}

export interface SavePurchaseChargeTypeRequest {
  code: string;
  name: string;
  isActive: boolean;
  sortOrder: number;
}

export interface CostAdjustmentRequest {
  adjustmentDate: string | null;
  reason: string | null;
  charges: PurchaseChargeRequest[];
  idempotencyKey?: string | null;
}

export interface ReverseCostAdjustmentRequest {
  reason: string | null;
}

export interface CostAdjustmentPreviewLine {
  purchaseOrderLineId: string;
  productId: string;
  productName: string;
  purchaseBatchId: string;
  internalBatchNo: string | null;
  allocated: number;
  purchasedBaseQty: number;
  remainingBaseQty: number;
  unitCostBefore: number;
  increment: number;
  capitalised: number;
  variance: number;
}

export interface CostAdjustmentPreview {
  total: number;
  capitalised: number;
  variance: number;
  lines: CostAdjustmentPreviewLine[];
}

export interface CostAdjustmentLine {
  id: string;
  purchaseOrderLineId: string;
  purchaseBatchId: string;
  internalBatchNo: string | null;
  productId: string;
  productName: string;
  stockLocationId: string | null;
  allocatedAmount: number | null;
  baseQty: number;
  unitCostBefore: number;
  unitCostAfter: number;
  valueChange: number;
}

export interface CostAdjustmentListItem {
  id: string;
  adjustmentNo: string;
  kind: PurchaseCostAdjustmentKind;
  purchaseOrderId: string;
  purchaseNo: string;
  adjustmentDate: string;
  reason: string;
  totalAmount: number;
  capitalisedAmount: number;
  varianceAmount: number;
  reversesAdjustmentId: string | null;
  reversedAt: string | null;
  branchId: string;
  createdByName: string;
  createdAt: string;
}

export interface CostAdjustmentDetail extends CostAdjustmentListItem {
  charges: PurchaseCharge[];
  lines: CostAdjustmentLine[];
}

export interface CostAdjustmentListQuery {
  purchaseId?: string | null;
  dateFrom?: string;
  dateTo?: string;
  kind?: PurchaseCostAdjustmentKind | null;
  branchId?: string | null;
  page?: number;
  pageSize?: number;
}
