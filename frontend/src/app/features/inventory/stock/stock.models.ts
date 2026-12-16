import type { BranchScopedRow } from '../../../shared/scope/branch-scope';
export type StockStatus = 'Normal' | 'Low' | 'OutOfStock';
/** R3b: mirrors the backend `ReorderLevelSource` enum. */
export type ReorderLevelSource = 'Company' | 'Branch';
import type { BreakdownUnit } from '../../../shared/units/unit.models';
import type { StockLocationType } from '../../../shared/locations/locations.models';
import type { StockMovementType, StockReasonCode } from '../../../shared/units/stock-movement';

export type { StockMovementType, StockReasonCode };

/** Mirrors StockLocationBalanceDto: one product's stock at one location (base units). */
export interface StockLocationBalance {
  locationId: string;
  code: string;
  name: string;
  type: StockLocationType;
  qty: number;
  avgCost: number;
  value: number;
  /** FI-D30: base quantity reserved for shipments at this location (0 when none). */
  reservedQuantity?: number;
  /** On hand minus reserved: what can still be sold, adjusted out or allocated. */
  availableQuantity?: number;
}

/** Mirrors StockBatchLocationDto: remaining quantity of one batch at one location. */
export interface StockBatchLocation {
  locationId: string;
  code: string;
  name: string;
  qty: number;
}

export interface StockOverviewItem extends BranchScopedRow {
  productId: string;
  sku: string;
  name: string;
  category: string | null;
  categoryId?: string | null;
  subcategoryName?: string | null;
  baseUnitLabel: string;
  baseDecimalPlaces: number;
  breakdownUnits?: BreakdownUnit[];
  quantityOnHand: number;
  averageCost: number;
  stockValue: number;
  status: StockStatus;
  locations?: StockLocationBalance[] | null;
}

export interface StockMovement {
  id: string;
  occurredAt: string;
  type: StockMovementType;
  quantityBaseUnits: number;
  referenceType: string;
  referenceNo: string;
  userName: string;
  notes: string | null;
  purchaseBatchId: string | null;
  internalBatchNo: string | null;
  reasonCode: StockReasonCode | null;
  enteredQuantity: number | null;
  enteredProductUnitId: string | null;
  enteredUnitCode: string | null;
  conversionFactorSnapshot: number | null;
  enteredDecimalPlaces: number | null;
  /** Base unit decimal places; optional until the backend sends it on stock detail. */
  baseDecimalPlaces?: number;
  stockLocationId?: string | null;
  stockLocationCode?: string | null;
  stockLocationName?: string | null;
  /** Id of the referenced document (e.g. the StockTransfer for TransferOut/TransferIn). */
  referenceId?: string | null;
}

export interface StockBatch {
  id: string;
  createdAt: string;
  sourceType: 'Purchase' | 'Adjustment';
  sourceRefNo: string;
  purchasedBaseQty: number;
  remainingBaseQty: number;
  unitCost: number;
  internalBatchNo: string;
  supplierBatchNumber: string | null;
  receivedDate: string;
  purchaseOrderId: string | null;
  purchaseOrderLineId: string | null;
  /** Set when the batch was created by a stock adjustment (optional field added in Phase 3). */
  stockAdjustmentId?: string | null;
  locations?: StockBatchLocation[] | null;
  /** R3a: batch MRP as entered and the factor of the unit it was entered in (per-base MRP = mrp / mrpUnitFactor). */
  mrp?: number | null;
  mrpUnitFactor?: number | null;
}

/** Mirrors `CorrectBatchMrpRequest` (PUT stock/batches/{id}/mrp). `mrp` null removes the batch MRP. */
export interface CorrectBatchMrpRequest {
  productUnitId: string;
  mrp: number | null;
  reason: string;
}

export interface BatchConsumption {
  salesInvoiceId: string;
  invoiceNo: string;
  invoiceDate: string;
  saleStatus: 'Completed' | 'Cancelled';
  productName: string;
  qtyBaseUnits: number;
  returnedQtyBaseUnits: number;
  unitCost: number;
}

export type BatchStatus = 'Available' | 'Partly used' | 'Depleted';

export interface StockDetail {
  productId: string;
  sku: string;
  name: string;
  category: string | null;
  baseUnitLabel: string;
  baseDecimalPlaces: number;
  breakdownUnits?: BreakdownUnit[];
  taxLabel: string;
  quantityOnHand: number;
  averageCost: number;
  stockValue: number;
  reorderLevel: number;
  /** R3b: where `reorderLevel` and `status` come from: this branch's own setting, or the product (company) level. Absent on older servers = Company. */
  reorderLevelSource?: ReorderLevelSource;
  status: StockStatus;
  movements: StockMovement[];
  batches: StockBatch[];
  locations?: StockLocationBalance[] | null;
}
