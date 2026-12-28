import { isDevMode } from '@angular/core';
import type { SidebarNavGroup, SidebarNavItem } from '../sidebar/sidebar.types';

export interface NavItemDef {
  label: string;
  routerLink: string;
  /** Permission code (or any-of list) at the working branch; '' = always visible. */
  permission: string | string[];
  /** Governance-gated entry: visible only to an active governance member holding this governance permission code. */
  governance?: string;
  /** Developer screen: listed only in dev builds. */
  devOnly?: boolean;
  /** Extra words global search "Go to screen" matches (synonyms, task words); never shown. */
  keywords?: string[];
}

export interface NavSubgroupDef {
  key: string;
  label: string;
  items: NavItemDef[];
}

export interface NavGroupDef {
  /** Stable id: persists the open/closed state, so never reuse one for a different group. */
  key: string;
  label: string;
  /** Divider heading shown above the first visible group of each section. */
  section?: NavSection;
  /** A one-entry group rendered as a plain link, without a collapsible header. */
  standalone?: boolean;
  items?: NavItemDef[];
  /** Third menu level; only Reports uses it. */
  subgroups?: NavSubgroupDef[];
}

export type NavSection = 'Daily operations' | 'Insight' | 'Setup' | 'Help';

const TRANSFER_FLOW = ['Shipments.View', 'StockTransfers.Receive', 'StockTransfers.View'];

/**
 * The whole sidebar, ordered by how often a screen is used: daily operations → reports → setup, then help (MN-D4).
 * Only the menu tree lives here; URLs are owned by features/<area>/<area>.routes.ts and do not change when an entry
 * moves between groups. Each entry's permission must match its route guard (nav-def.spec.ts checks the parity).
 */
export const NAV_DEF: NavGroupDef[] = [
  { key: 'dashboard', label: 'Dashboard', standalone: true, items: [{ label: 'Dashboard', routerLink: '/dashboard', permission: '', keywords: ['home', 'overview', 'today', 'summary'] }] },
  {
    key: 'sales',
    label: 'Sales & Billing',
    section: 'Daily operations',
    items: [
      { label: 'New Sale', routerLink: '/sales/new', permission: 'Sales.Create', keywords: ['pos', 'billing', 'bill', 'counter', 'cashier', 'invoice', 'sell', 'checkout'] },
      { label: 'Van Workspace', routerLink: '/sales/van', permission: 'Sales.Create', keywords: ['van sales', 'vehicle', 'route sales', 'mobile sales'] },
      { label: 'Sales', routerLink: '/sales', permission: 'Sales.View', keywords: ['invoices', 'bills', 'sales list', 'reprint'] },
      { label: 'Sales Returns', routerLink: '/sales/returns', permission: 'Sales.View', keywords: ['return', 'refund', 'credit note', 'exchange'] },
      { label: 'Offers', routerLink: '/sales/offers', permission: 'Offers.View', keywords: ['offer', 'discount', 'promotion', 'scheme', 'sale offer', 'clearance', 'happy hour'] },
      { label: 'Customers', routerLink: '/sales/customers', permission: 'Customers.View', keywords: ['customer', 'buyer', 'party', 'credit customer'] },
    ],
  },
  {
    key: 'purchases',
    label: 'Purchases',
    section: 'Daily operations',
    items: [
      { label: 'Purchases', routerLink: '/purchases', permission: 'Purchase.View', keywords: ['purchase', 'grn', 'receive stock', 'supplier invoice', 'buy', 'inward'] },
      { label: 'Purchase Returns', routerLink: '/purchases/returns', permission: 'Purchase.View', keywords: ['return to supplier', 'debit note', 'supplier return'] },
      { label: 'Landed Cost', routerLink: '/purchases/cost-adjustments', permission: 'Purchase.View', keywords: ['landed cost', 'freight', 'late charge', 'cost adjustment'] },
      { label: 'Suppliers', routerLink: '/purchases/suppliers', permission: 'Suppliers.View', keywords: ['supplier', 'vendor', 'party'] },
    ],
  },
  {
    key: 'inventory',
    label: 'Inventory',
    section: 'Daily operations',
    items: [
      { label: 'Products', routerLink: '/inventory/products', permission: 'Inventory.View', keywords: ['product', 'item', 'sku', 'barcode', 'units', 'packs'] },
      { label: 'Categories', routerLink: '/inventory/categories', permission: ['Inventory.View', 'Inventory.Categories'], keywords: ['category', 'subcategory', 'group', 'department'] },
      { label: 'Stock Overview', routerLink: '/inventory/stock', permission: 'Inventory.View', keywords: ['stock', 'on hand', 'quantity', 'availability', 'batch'] },
      { label: 'Stock Adjustments', routerLink: '/inventory/stock-adjustments', permission: 'Inventory.View', keywords: ['adjustment', 'opening stock', 'damage', 'loss', 'expiry', 'stock count', 'physical count', 'shrinkage', 'correction'] },
      { label: 'Stock & Pricing', routerLink: '/inventory/pricing', permission: 'Inventory.Price', keywords: ['price', 'selling price', 'mrp', 'margin', 'price list', 'rate'] },
      { label: 'Markup Rules', routerLink: '/inventory/markup-rules', permission: 'Inventory.Price', keywords: ['markup', 'margin', 'rule', 'pricing rule', 'rounding'] },
      { label: 'Bulk Price Update', routerLink: '/inventory/pricing/bulk', permission: 'Inventory.Price', keywords: ['bulk price', 'price update', 'mass price', 'reprice', 'percent over cost', 'below mrp'] },
      { label: 'Reservations', routerLink: '/inventory/stock-reservations', permission: 'Shipments.View', keywords: ['reserve', 'reserved stock', 'allocation', 'hold'] },
    ],
  },
  {
    key: 'logistics',
    label: 'Transfers & Logistics',
    section: 'Daily operations',
    items: [
      { label: 'Stock Transfers', routerLink: '/inventory/stock-transfers', permission: 'StockTransfers.View', keywords: ['transfer', 'transfer request', 'move stock', 'branch transfer', 'inter-branch'] },
      { label: 'Shipments', routerLink: '/inventory/shipments', permission: 'Shipments.View', keywords: ['shipment', 'dispatch', 'plan shipment', 'loading'] },
      { label: 'Vehicle trips', routerLink: '/inventory/vehicle-trips', permission: ['Shipments.View'], keywords: ['trip', 'van trip', 'driver', 'seal'] },
      { label: 'Transit', routerLink: '/inventory/transit', permission: TRANSFER_FLOW, keywords: ['in transit', 'on the road', 'arrival', 'expected arrival'] },
      { label: 'Consignments', routerLink: '/inventory/consignments', permission: TRANSFER_FLOW, keywords: ['consignment', 'receive', 'receiving', 'delivery', 'goods receipt'] },
      { label: 'Send-backs', routerLink: '/inventory/send-backs', permission: TRANSFER_FLOW, keywords: ['send back', 'return to source', 'damaged goods'] },
    ],
  },
  {
    key: 'accounts',
    label: 'Accounts',
    section: 'Daily operations',
    items: [
      { label: 'Cash & Bank', routerLink: '/accounts/cash-bank', permission: 'CashBank.View', keywords: ['cash', 'bank', 'drawer', 'day end', 'closing', 'reconcile', 'reconciliation', 'account balance', 'deposit', 'withdrawal'] },
      { label: 'Expenses', routerLink: '/accounts/expenses', permission: 'Expenses.View', keywords: ['expense', 'spend', 'petty cash', 'bill payment'] },
      { label: 'Financial Transactions', routerLink: '/accounts/financial-transactions', permission: 'FinancialTransactions.View', keywords: ['transaction', 'ledger', 'journal', 'payments', 'receipts'] },
    ],
  },
  {
    key: 'reports',
    label: 'Reports',
    section: 'Insight',
    subgroups: [
      {
        key: 'sales-purchase',
        label: 'Sales & Purchase',
        items: [
          { label: 'Sales Report', routerLink: '/reports/sales', permission: 'Reports.Sales', keywords: ['sales report', 'daily sales', 'turnover', 'revenue'] },
          { label: 'Above-MRP Sales', routerLink: '/reports/above-mrp-sales', permission: 'Reports.Sales', keywords: ['above mrp', 'mrp', 'overcharge', 'price override'] },
          { label: 'Purchase Report', routerLink: '/reports/purchases', permission: 'Reports.Purchase', keywords: ['purchase report', 'buying'] },
          { label: 'Profit / Margin', routerLink: '/reports/profit', permission: 'Reports.Profit', keywords: ['profit', 'margin', 'gross profit', 'p&l'] },
          { label: 'Cost Variances', routerLink: '/reports/cost-variances', permission: 'Reports.Profit', keywords: ['cost variance', 'landed cost', 'write-off', 'cogs gap'] },
        ],
      },
      {
        key: 'stock',
        label: 'Stock',
        items: [
          { label: 'Current Stock', routerLink: '/reports/stock', permission: 'Reports.Stock', keywords: ['stock report', 'inventory valuation', 'stock value', 'closing stock'] },
          { label: 'Price Changes', routerLink: '/reports/price-changes', permission: 'Inventory.Price', keywords: ['price history', 'price change', 'selling price', 'bulk price', 'markup'] },
          { label: 'Stock Movement', routerLink: '/reports/stock-movement', permission: 'Reports.Movement', keywords: ['movement', 'stock ledger', 'stock history', 'in out'] },
        ],
      },
      {
        key: 'accounts',
        label: 'Accounts',
        items: [
          { label: 'Purchase Payments', routerLink: '/accounts/reports/purchase-payments', permission: 'Reports.Accounts', keywords: ['supplier payments', 'paid to suppliers'] },
          { label: 'Sales Payments', routerLink: '/accounts/reports/sales-payments', permission: 'Reports.Accounts', keywords: ['customer payments', 'collections', 'receipts'] },
          { label: 'Supplier Outstanding', routerLink: '/accounts/reports/supplier-outstanding', permission: 'Reports.Accounts', keywords: ['payable', 'supplier due', 'creditors', 'outstanding'] },
          { label: 'Customer Outstanding', routerLink: '/accounts/reports/customer-outstanding', permission: 'Reports.Accounts', keywords: ['receivable', 'customer due', 'debtors', 'credit sales', 'outstanding'] },
          { label: 'Expense Report', routerLink: '/accounts/reports/expenses', permission: 'Reports.Accounts', keywords: ['expense report', 'spending'] },
          { label: 'Cash Flow', routerLink: '/accounts/reports/cash-flow', permission: 'Reports.Accounts', keywords: ['cash flow', 'inflow', 'outflow'] },
          { label: 'Cash & Bank Report', routerLink: '/accounts/reports/cash-bank', permission: 'Reports.Accounts', keywords: ['bank report', 'cash report', 'balances'] },
          { label: 'Payment Methods', routerLink: '/accounts/reports/payment-methods', permission: 'Reports.Accounts', keywords: ['upi', 'card', 'cash', 'bank transfer', 'payment mode', 'collections by method'] },
        ],
      },
      {
        key: 'tax',
        label: 'Tax',
        items: [
          { label: 'GST Summary', routerLink: '/reports/tax/gst-summary', permission: 'Reports.Tax', keywords: ['gst', 'gstr', 'cgst', 'sgst', 'igst', 'tax report'] },
          { label: 'HSN Summary', routerLink: '/reports/tax/hsn-summary', permission: 'Reports.Tax', keywords: ['hsn', 'hsn code', 'tax report'] },
          { label: 'VAT Summary', routerLink: '/reports/tax/vat-summary', permission: 'Reports.Tax', keywords: ['vat', 'tax report'] },
        ],
      },
    ],
  },
  {
    key: 'masters',
    label: 'Masters',
    section: 'Setup',
    items: [
      { label: 'Units', routerLink: '/administration/units', permission: 'Masters.View', keywords: ['unit', 'uom', 'unit of measure', 'piece', 'box', 'kg', 'litre'] },
      { label: 'Charge Types', routerLink: '/purchases/charge-types', permission: 'Purchase.View', keywords: ['freight', 'loading', 'packing', 'purchase charge', 'bill charge'] },
      { label: 'Tax setup', routerLink: '/inventory/tax-setup', permission: 'Tax.View', keywords: ['tax', 'gst', 'vat', 'hsn', 'tax profile', 'tax rate', 'cess'] },
      { label: 'Expense Categories', routerLink: '/accounts/expenses/categories', permission: 'Expenses.Categories', keywords: ['expense type', 'expense head'] },
      { label: 'Currencies', routerLink: '/administration/currencies', permission: 'Masters.View', keywords: ['currency', 'inr', 'aed', 'money'] },
      { label: 'Exchange Rates', routerLink: '/administration/exchange-rates', permission: 'Masters.View', keywords: ['exchange rate', 'forex', 'conversion rate'] },
      { label: 'Countries', routerLink: '/administration/countries', permission: 'Masters.View', keywords: ['country'] },
      { label: 'States', routerLink: '/administration/states', permission: 'Masters.View', keywords: ['state', 'province', 'place of supply'] },
    ],
  },
  {
    key: 'company',
    label: 'Company',
    section: 'Setup',
    items: [
      { label: 'Branches', routerLink: '/company/branches', permission: 'Company.Branches.View', keywords: ['branch', 'store', 'shop', 'outlet'] },
      { label: 'Warehouses', routerLink: '/company/warehouses', permission: 'Company.Warehouses.View', keywords: ['warehouse', 'godown', 'depot', 'storage'] },
      { label: 'Vehicles', routerLink: '/company/vehicles', permission: 'Company.Vehicles.View', keywords: ['vehicle', 'van', 'truck', 'fleet'] },
      { label: 'Stock Locations', routerLink: '/company/stock-locations', permission: 'StockLocations.View', keywords: ['location', 'bin', 'rack', 'shelf', 'store location'] },
      { label: 'Governance', routerLink: '/company/governance', permission: '', governance: 'Company.Governance.View', keywords: ['governance', 'owners', 'directors', 'approvals'] },
    ],
  },
  {
    key: 'administration',
    label: 'Administration',
    section: 'Setup',
    items: [
      // User access (branch allocations, roles) is a tab inside a user: /administration/users/:id/access.
      { label: 'Users', routerLink: '/administration/users', permission: ['Users.View', 'Branch.Users.View'], keywords: ['user', 'staff', 'employee', 'login', 'invite', 'suspend', 'access'] },
      { label: 'Roles & Permissions', routerLink: '/administration/roles', permission: ['Roles.View', 'Branch.Roles.View'], keywords: ['role', 'rights'] },
      { label: 'Permissions', routerLink: '/administration/permissions', permission: 'Permissions.View', keywords: ['permission list', 'rbac'] },
      { label: 'Announcements', routerLink: '/administration/announcements', permission: 'Notifications.Announce', keywords: ['announcement', 'notice', 'message', 'broadcast'] },
      { label: 'Business Settings', routerLink: '/administration/settings', permission: 'Masters.View', keywords: ['settings', 'business settings', 'company settings', 'preferences', 'configuration', 'invoice number', 'financial year'] },
      { label: 'Print settings', routerLink: '/administration/print-settings', permission: 'PrintSettings.Manage', keywords: ['print', 'printer', 'receipt', 'thermal', 'invoice format', 'logo', 'header', 'footer'] },
    ],
  },
  {
    key: 'developer',
    label: 'Developer',
    section: 'Setup',
    items: [{ label: 'UI Kit', routerLink: '/ui-showcase', permission: '', devOnly: true }],
  },
  // Every signed-in user; per-manual permissions are applied on the Manuals page (MR2).
  { key: 'manuals', label: 'Manuals', section: 'Help', standalone: true, items: [{ label: 'Manuals', routerLink: '/manuals', permission: '', keywords: ['help', 'guide', 'how to', 'documentation', 'user manual'] }] },
];

export interface NavGates {
  hasPermission(code: string): boolean;
  hasGovernance(code: string): boolean;
}

/**
 * Pure filter: drops items the caller may not see, then empty subgroups and groups. A group stays only while at
 * least one of its items is visible. Hiding an entry is UX only; the route guard and the API still authorize.
 */
export function filterNav(def: NavGroupDef[], gates: NavGates, devMode: boolean = isDevMode()): SidebarNavGroup[] {
  const allowed = (it: NavItemDef): boolean => navItemAllowed(it, gates, devMode);
  const project = (items: NavItemDef[] | undefined): SidebarNavItem[] =>
    (items ?? []).filter(allowed).map(({ label, routerLink }) => ({ label, routerLink }));

  return def
    .map((g) => ({
      key: g.key,
      label: g.label,
      section: g.section,
      standalone: g.standalone ?? false,
      items: project(g.items),
      subgroups: (g.subgroups ?? [])
        .map((s) => ({ key: s.key, label: s.label, items: project(s.items) }))
        .filter((s) => s.items.length > 0),
    }))
    .filter((g) => g.items.length > 0 || g.subgroups.length > 0);
}

/** Whether the caller may see a menu entry (UX only; the route guard and the API still authorize). */
export function navItemAllowed(
  it: Pick<NavItemDef, 'permission' | 'governance' | 'devOnly'>,
  gates: NavGates,
  devMode: boolean = isDevMode(),
): boolean {
  if (it.devOnly && !devMode) return false;
  if (it.governance) return gates.hasGovernance(it.governance);
  const codes = Array.isArray(it.permission) ? it.permission : it.permission ? [it.permission] : [];
  return codes.length === 0 || codes.some((c) => gates.hasPermission(c));
}

/** Every visible leaf, in menu order (subgroup items after the group's own items). */
export function navLeaves(groups: SidebarNavGroup[]): SidebarNavItem[] {
  return groups.flatMap((g) => [...g.items, ...g.subgroups.flatMap((s) => s.items)]);
}
