/** Mirrors Api/Search contracts (GS global search). Dates are ISO `YYYY-MM-DD` (DateOnly). */
export type SearchType =
  | 'invoices'
  | 'sales-returns'
  | 'purchases'
  | 'purchase-returns'
  | 'transfers'
  | 'shipments'
  | 'consignments'
  | 'expenses'
  | 'customers'
  | 'suppliers'
  | 'products'
  | 'categories';

/** Mirrors SearchItemDto. */
export interface SearchItem {
  id: string;
  title: string;
  subtitle: string | null;
  badge: string | null;
  date: string | null;
  amount: number | null;
  /** ISO 4217 code of `amount`; null/absent = the company base currency. */
  currencyCode?: string | null;
  /** Only on subcategory rows of the categories group: the owning category id. */
  parentId?: string | null;
}

/** Mirrors SearchGroupDto; `type` is one of {@link SearchType} (kept a string so a newer server never breaks the palette). */
export interface SearchGroup {
  type: string;
  items: SearchItem[];
  hasMore: boolean;
  failed: boolean;
}

/** Mirrors SearchResponse. */
export interface SearchResponse {
  groups: SearchGroup[];
  partial: boolean;
  barcodeProductId: string | null;
}

export const SEARCH_FEATURE_CODE = 'GlobalSearch';
export const SEARCH_MIN_LENGTH = 2;
export const SEARCH_MAX_LENGTH = 100;
export const SEARCH_DEBOUNCE_MS = 250;

/** Group heading per type, in display order. */
export const SEARCH_GROUP_LABELS: Record<SearchType, string> = {
  invoices: 'Sales invoices',
  'sales-returns': 'Sales returns',
  purchases: 'Purchases',
  'purchase-returns': 'Purchase returns',
  transfers: 'Stock transfers',
  shipments: 'Shipments',
  consignments: 'Consignments',
  expenses: 'Expenses',
  customers: 'Customers',
  suppliers: 'Suppliers',
  products: 'Products',
  categories: 'Categories',
};
