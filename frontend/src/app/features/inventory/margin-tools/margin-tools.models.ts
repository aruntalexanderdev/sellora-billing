import type { PagedResult } from '../../../core/api.models';
import type { PriceLevel } from '../../../shared/pricing/price-levels';

// R3c margin tools: mirrors Api/Contracts/MarginToolsContracts.cs (camelCase, string enums).

export type MarkupRoundingMode = 'None' | 'Nearest005' | 'Nearest1' | 'EndIn9';
export type RoundingDirection = 'Nearest' | 'Up';
export type MarkupCostBasis = 'LatestLandedCost';
export type PriceChangeMethod = 'OverCost' | 'BelowMrp' | 'AdjustPercent' | 'MarkupRule';
export type PriceChangeBatchStatus = 'Previewed' | 'Applying' | 'Applied' | 'Expired';
export type PriceChangeLineStatus = 'Pending' | 'Unchanged' | 'Skipped' | 'Applied' | 'Stale' | 'Failed';
/** `Bulk` is only ever written by the bulk tool; a single change may be labelled Manual or Rule (R3c-DQ8). */
export type PriceChangeSource = 'Manual' | 'Bulk' | 'Rule';

// ---- markup rules

export interface MarkupRule {
  id: string;
  categoryId: string;
  categoryName: string;
  subcategoryId: string | null;
  subcategoryName: string | null;
  priceLevel: PriceLevel | null;
  markupPercent: number;
  costBasis: MarkupCostBasis;
  roundingMode: MarkupRoundingMode;
  roundingDirection: RoundingDirection;
  isActive: boolean;
  updatedAt: string;
}

export interface SaveMarkupRuleRequest {
  categoryId: string;
  subcategoryId: string | null;
  priceLevel: PriceLevel | null;
  markupPercent: number;
  roundingMode: MarkupRoundingMode;
  roundingDirection: RoundingDirection;
}

// ---- bulk price runs

export interface BulkFilters {
  categoryId?: string | null;
  subcategoryId?: string | null;
  uncategorised?: boolean;
  supplierId?: string | null;
  search?: string | null;
  productIds?: string[] | null;
}

export interface BulkPreviewRequest {
  level: PriceLevel;
  /** null = company price. */
  branchId: string | null;
  method: PriceChangeMethod;
  percent: number | null;
  roundingMode: MarkupRoundingMode | null;
  roundingDirection: RoundingDirection | null;
  filters: BulkFilters;
  reason: string | null;
}

export interface BulkApplyRequest {
  acknowledgeBelowCost: boolean;
}

export interface BulkCounts {
  total: number;
  changed: number;
  unchanged: number;
  skipped: number;
  applied: number;
  stale: number;
  failed: number;
}

export interface BulkFlags {
  cappedAtMrp: number;
  belowCost: number;
}

export interface BulkLine {
  id: string;
  productId: string;
  productSku: string;
  productName: string;
  productUnitId: string;
  unitLabel: string;
  oldPrice: number | null;
  newPrice: number | null;
  costPerUnit: number | null;
  mrp: number | null;
  marginPercent: number | null;
  cappedAtMrp: boolean;
  belowCost: boolean;
  status: PriceChangeLineStatus;
  reason: string | null;
}

export interface BulkBatch {
  batchId: string;
  status: PriceChangeBatchStatus;
  method: PriceChangeMethod;
  percent: number | null;
  roundingMode: MarkupRoundingMode | null;
  roundingDirection: RoundingDirection | null;
  level: PriceLevel;
  branchId: string | null;
  reason: string;
  createdAt: string;
  expiresAt: string;
  appliedAt: string | null;
  acknowledgedBelowCost: boolean;
  createdByName: string;
  counts: BulkCounts;
  flags: BulkFlags;
}

export interface BulkPreview {
  batchId: string;
  expiresAt: string;
  counts: BulkCounts;
  flags: BulkFlags;
  page: PagedResult<BulkLine>;
}

export interface BulkFailure {
  productUnitId: string;
  reason: string;
}

export interface BulkApplyResult {
  applied: number;
  stale: number;
  unchanged: number;
  skipped: number;
  failed: BulkFailure[];
}

export type BulkLineFlag = 'capped' | 'belowCost';

export interface BulkLinesQuery {
  status?: PriceChangeLineStatus | null;
  flag?: BulkLineFlag | null;
  page?: number;
  pageSize?: number;
}

// ---- price-change history report

export interface PriceChangeRow {
  changedAt: string;
  userId: string | null;
  userName: string;
  productId: string;
  productSku: string;
  productName: string;
  productUnitId: string;
  unitLabel: string;
  level: PriceLevel;
  /** 'Company' or 'Branch'. */
  scope: string;
  branchId: string | null;
  branchName: string | null;
  oldPrice: number | null;
  newPrice: number | null;
  changePercent: number | null;
  cleared: boolean;
  /** Manual, Bulk, Rule or ManualEarlier (before R3c). */
  source: string;
  batchId: string | null;
  reason: string | null;
}

export interface PriceChangesQuery {
  dateFrom: string;
  dateTo: string;
  productId?: string | null;
  categoryId?: string | null;
  subcategoryId?: string | null;
  level?: PriceLevel | null;
  branchId?: string | null;
  /** Row scope, `company` or `branch` (sent as `priceScope`; `scope` is the app-wide read-scope parameter). */
  priceScope?: 'company' | 'branch' | null;
  userId?: string | null;
  source?: PriceChangeSource | null;
  batchId?: string | null;
  page?: number;
  pageSize?: number;
}

// ---- cost-variance report

export type CostVarianceSourceType = 'LandedCost' | 'LandedCostReversal' | 'PurchaseReturn' | 'SalesReturn' | 'SaleCancellation';

export interface CostVarianceRow {
  id: string;
  occurredAt: string;
  sourceType: CostVarianceSourceType;
  sourceId: string;
  sourceNo: string;
  productId: string;
  productName: string;
  purchaseBatchId: string;
  baseQty: number;
  amount: number;
  branchId: string;
  branchCode: string | null;
  branchName: string | null;
  userName: string;
}

export interface CostVarianceReport {
  page: PagedResult<CostVarianceRow>;
  totalAmount: number;
}

export interface CostVarianceQuery {
  dateFrom?: string;
  dateTo?: string;
  branchId?: string | null;
  productId?: string | null;
  sourceType?: CostVarianceSourceType | null;
  page?: number;
  pageSize?: number;
}
