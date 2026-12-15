import type { SearchItem } from './search.models';

export interface SearchTarget {
  /** Router commands, e.g. ['/sales', id]. */
  commands: string[];
  queryParams?: Record<string, string>;
}

/** Per type: detail route builder when a detail screen exists (OQ13 a), plus the module list used for "See all" / fallback. */
interface TypeRoute {
  detail?: (id: string) => string[];
  list: string;
}

const ROUTES: Record<string, TypeRoute> = {
  invoices: { detail: (id) => ['/sales', id], list: '/sales' },
  'sales-returns': { detail: (id) => ['/sales/returns', id], list: '/sales/returns' },
  purchases: { detail: (id) => ['/purchases', id], list: '/purchases' },
  'purchase-returns': { detail: (id) => ['/purchases/returns', id], list: '/purchases/returns' },
  transfers: { detail: (id) => ['/inventory/stock-transfers', id], list: '/inventory/stock-transfers' },
  shipments: { detail: (id) => ['/inventory/shipments', id], list: '/inventory/shipments' },
  consignments: { detail: (id) => ['/inventory/consignments', id], list: '/inventory/consignments' },
  expenses: { detail: (id) => ['/accounts/expenses', id], list: '/accounts/expenses' },
  // No read-only detail screen: customers and suppliers land on the list filtered by the name.
  customers: { list: '/sales/customers' },
  suppliers: { list: '/purchases/suppliers' },
  // The stock detail page is the product's read-only detail (Inventory.View); the edit form needs Inventory.Edit.
  products: { detail: (id) => ['/inventory/stock', id], list: '/inventory/products' },
  // Categories and subcategories open the product list filtered by them; "See all" opens the category master.
  categories: { list: '/inventory/categories' },
  // Client-side group (manual contents): "See all" opens the Manuals page filtered by the term (GS-D32).
  manuals: { list: '/manuals' },
};

/** Where a clicked result goes: the detail route, else the module list with `?search=` (OQ13). Null for an unknown type. */
export function resultTarget(type: string, item: Pick<SearchItem, 'id' | 'title' | 'parentId'>): SearchTarget | null {
  const route = ROUTES[type];
  if (!route) return null;
  if (type === 'categories') {
    // A subcategory row carries its category (parentId); a category row is filtered by itself.
    const queryParams: Record<string, string> = item.parentId
      ? { categoryId: item.parentId, subcategoryId: item.id }
      : { categoryId: item.id };
    return { commands: ['/inventory/products'], queryParams };
  }
  if (route.detail) return { commands: route.detail(item.id) };
  return { commands: [route.list], queryParams: { search: item.title } };
}

/** "See all" for a group: the module list with the typed term. Null for an unknown type. */
export function seeAllTarget(type: string, term: string): SearchTarget | null {
  const route = ROUTES[type];
  return route ? { commands: [route.list], queryParams: { search: term } } : null;
}

/** The product detail opened by an exact barcode match. */
export function productTarget(productId: string): SearchTarget {
  return { commands: ROUTES['products'].detail!(productId) };
}
