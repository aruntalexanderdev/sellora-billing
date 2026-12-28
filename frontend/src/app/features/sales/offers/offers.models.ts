import type { PriceLevel } from '../../../shared/pricing/price-levels';

/** Mirror backend enums (`Offer.cs`, `OfferModels.cs`), serialised as strings. */
export type OfferKind = 'LinePercent' | 'LineAmount' | 'BillPercent' | 'BillAmount';
export type OfferStatus = 'Draft' | 'Pending' | 'Scheduled' | 'Active' | 'Expired' | 'Rejected' | 'Paused' | 'Ended';
export type OfferAction = 'Edit' | 'Submit' | 'Approve' | 'Reject' | 'Pause' | 'Resume' | 'End' | 'Delete';
export type OfferTargetType = 'Product' | 'Category' | 'Subcategory';

export interface OfferTarget {
  targetType: OfferTargetType;
  productId: string | null;
  productUnitId: string | null;
  categoryId: string | null;
  subcategoryId: string | null;
  name: string;
  unitName: string | null;
  /** Active products in a category or subcategory; null for a product. */
  productCount: number | null;
}

export interface OfferBranch {
  id: string;
  code: string;
  name: string;
}

/** Mirrors `OfferListItemDto`. Times are branch wall-clock times without a time zone. `actions` is what the caller may do now. */
export interface OfferItem {
  id: string;
  name: string;
  kind: OfferKind;
  value: number;
  maxDiscount: number | null;
  minBillAmount: number | null;
  status: OfferStatus;
  /** The owner branch; null = a company offer. */
  branch: OfferBranch | null;
  allBranches: boolean;
  branches: OfferBranch[];
  targets: OfferTarget[];
  startsAt: string;
  endsAt: string;
  /** Bit mask: 1 = Monday ... 64 = Sunday. */
  weekdays: number;
  windowStart: string | null;
  windowEnd: string | null;
  priceLevels: PriceLevel[];
  actions: OfferAction[];
  version: number;
}

export interface OfferHistoryEntry {
  at: string;
  action: string;
  userName: string;
  reason: string | null;
}

export interface OfferDetail {
  offer: OfferItem;
  description: string | null;
  allowBelowCost: boolean;
  pausedByCompany: boolean;
  rejectionReason: string | null;
  history: OfferHistoryEntry[];
}

export interface OfferList {
  items: OfferItem[];
  total: number;
  page: number;
  pageSize: number;
  /** Offers per status, whatever status is filtered. */
  counts: Partial<Record<OfferStatus, number>>;
}

export interface OfferListQuery {
  status?: OfferStatus | null;
  search?: string;
  page?: number;
  pageSize?: number;
}

/** Mirrors `SaveOfferRequest`; `version` is required on an edit. */
export interface SaveOfferRequest {
  name: string;
  description: string | null;
  kind: OfferKind;
  value: number;
  maxDiscount: number | null;
  minBillAmount: number | null;
  startsAt: string;
  endsAt: string;
  weekdays: number;
  windowStart: string | null;
  windowEnd: string | null;
  priceLevels: PriceLevel[];
  targets: Omit<OfferTarget, 'name' | 'unitName' | 'productCount'>[];
  allBranches: boolean;
  branchIds: string[];
  allowBelowCost: boolean;
  version?: number;
}

export interface OfferPickerCategory {
  targetType: 'Category' | 'Subcategory';
  id: string;
  name: string;
  productCount: number;
}

export interface OfferPickerProduct {
  productId: string;
  productUnitId: string | null;
  name: string;
  unitName: string | null;
  sku: string;
  categoryName: string | null;
  barcode: string | null;
}

/** Mirrors `OfferPickerDto`. `exact`: the search was a barcode. */
export interface OfferPickerResult {
  categories: OfferPickerCategory[];
  products: OfferPickerProduct[];
  hasMore: boolean;
  exact: boolean;
}

export interface OfferPickerQuery {
  search?: string;
  categoryId?: string | null;
  byUnit: boolean;
  page?: number;
}
