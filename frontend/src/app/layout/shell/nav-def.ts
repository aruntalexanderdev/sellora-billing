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
  { key: 'dashboard', label: 'Dashboard', standalone: true, items: [{ label: 'Dashboard', routerLink: '/dashboard', permission: '' }] },
  {
    key: 'sales',
    label: 'Sales & Billing',
    section: 'Daily operations',
    items: [
      { label: 'New Sale', routerLink: '/sales/new', permission: 'Sales.Create' },
      { label: 'Van Workspace', routerLink: '/sales/van', permission: 'Sales.Create' },
      { label: 'Sales', routerLink: '/sales', permission: 'Sales.View' },
      { label: 'Sales Returns', routerLink: '/sales/returns', permission: 'Sales.View' },
      { label: 'Customers', routerLink: '/sales/customers', permission: 'Customers.View' },
    ],
  },
  {
    key: 'purchases',
    label: 'Purchases',
    section: 'Daily operations',
    items: [
      { label: 'Purchases', routerLink: '/purchases', permission: 'Purchase.View' },
      { label: 'Purchase Returns', routerLink: '/purchases/returns', permission: 'Purchase.View' },
      { label: 'Suppliers', routerLink: '/purchases/suppliers', permission: 'Suppliers.View' },
    ],
  },
  {
    key: 'inventory',
    label: 'Inventory',
    section: 'Daily operations',
    items: [
      { label: 'Products', routerLink: '/inventory/products', permission: 'Inventory.View' },
      { label: 'Categories', routerLink: '/inventory/categories', permission: ['Inventory.View', 'Inventory.Categories'] },
      { label: 'Stock Overview', routerLink: '/inventory/stock', permission: 'Inventory.View' },
      { label: 'Stock Adjustments', routerLink: '/inventory/stock-adjustments', permission: 'Inventory.View' },
      { label: 'Stock & Pricing', routerLink: '/inventory/pricing', permission: 'Inventory.Price' },
      { label: 'Reservations', routerLink: '/inventory/stock-reservations', permission: 'Shipments.View' },
    ],
  },
  {
    key: 'logistics',
    label: 'Transfers & Logistics',
    section: 'Daily operations',
    items: [
      { label: 'Stock Transfers', routerLink: '/inventory/stock-transfers', permission: 'StockTransfers.View' },
      { label: 'Shipments', routerLink: '/inventory/shipments', permission: 'Shipments.View' },
      { label: 'Vehicle trips', routerLink: '/inventory/vehicle-trips', permission: ['Shipments.View'] },
      { label: 'Transit', routerLink: '/inventory/transit', permission: TRANSFER_FLOW },
      { label: 'Consignments', routerLink: '/inventory/consignments', permission: TRANSFER_FLOW },
      { label: 'Send-backs', routerLink: '/inventory/send-backs', permission: TRANSFER_FLOW },
    ],
  },
  {
    key: 'accounts',
    label: 'Accounts',
    section: 'Daily operations',
    items: [
      { label: 'Cash & Bank', routerLink: '/accounts/cash-bank', permission: 'CashBank.View' },
      { label: 'Expenses', routerLink: '/accounts/expenses', permission: 'Expenses.View' },
      { label: 'Financial Transactions', routerLink: '/accounts/financial-transactions', permission: 'FinancialTransactions.View' },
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
          { label: 'Sales Report', routerLink: '/reports/sales', permission: 'Reports.Sales' },
          { label: 'Purchase Report', routerLink: '/reports/purchases', permission: 'Reports.Purchase' },
          { label: 'Profit / Margin', routerLink: '/reports/profit', permission: 'Reports.Profit' },
        ],
      },
      {
        key: 'stock',
        label: 'Stock',
        items: [
          { label: 'Current Stock', routerLink: '/reports/stock', permission: 'Reports.Stock' },
          { label: 'Stock Movement', routerLink: '/reports/stock-movement', permission: 'Reports.Movement' },
        ],
      },
      {
        key: 'accounts',
        label: 'Accounts',
        items: [
          { label: 'Purchase Payments', routerLink: '/accounts/reports/purchase-payments', permission: 'Reports.Accounts' },
          { label: 'Sales Payments', routerLink: '/accounts/reports/sales-payments', permission: 'Reports.Accounts' },
          { label: 'Supplier Outstanding', routerLink: '/accounts/reports/supplier-outstanding', permission: 'Reports.Accounts' },
          { label: 'Customer Outstanding', routerLink: '/accounts/reports/customer-outstanding', permission: 'Reports.Accounts' },
          { label: 'Expense Report', routerLink: '/accounts/reports/expenses', permission: 'Reports.Accounts' },
          { label: 'Cash Flow', routerLink: '/accounts/reports/cash-flow', permission: 'Reports.Accounts' },
          { label: 'Cash & Bank Report', routerLink: '/accounts/reports/cash-bank', permission: 'Reports.Accounts' },
          { label: 'Payment Methods', routerLink: '/accounts/reports/payment-methods', permission: 'Reports.Accounts' },
        ],
      },
      {
        key: 'tax',
        label: 'Tax',
        items: [
          { label: 'GST Summary', routerLink: '/reports/tax/gst-summary', permission: 'Reports.Tax' },
          { label: 'HSN Summary', routerLink: '/reports/tax/hsn-summary', permission: 'Reports.Tax' },
          { label: 'VAT Summary', routerLink: '/reports/tax/vat-summary', permission: 'Reports.Tax' },
        ],
      },
    ],
  },
  {
    key: 'masters',
    label: 'Masters',
    section: 'Setup',
    items: [
      { label: 'Units', routerLink: '/administration/units', permission: 'Masters.View' },
      { label: 'Tax setup', routerLink: '/inventory/tax-setup', permission: 'Tax.View' },
      { label: 'Expense Categories', routerLink: '/accounts/expenses/categories', permission: 'Expenses.Categories' },
      { label: 'Currencies', routerLink: '/administration/currencies', permission: 'Masters.View' },
      { label: 'Exchange Rates', routerLink: '/administration/exchange-rates', permission: 'Masters.View' },
      { label: 'Countries', routerLink: '/administration/countries', permission: 'Masters.View' },
      { label: 'States', routerLink: '/administration/states', permission: 'Masters.View' },
    ],
  },
  {
    key: 'company',
    label: 'Company',
    section: 'Setup',
    items: [
      { label: 'Branches', routerLink: '/company/branches', permission: 'Company.Branches.View' },
      { label: 'Warehouses', routerLink: '/company/warehouses', permission: 'Company.Warehouses.View' },
      { label: 'Vehicles', routerLink: '/company/vehicles', permission: 'Company.Vehicles.View' },
      { label: 'Stock Locations', routerLink: '/company/stock-locations', permission: 'StockLocations.View' },
      { label: 'Governance', routerLink: '/company/governance', permission: '', governance: 'Company.Governance.View' },
    ],
  },
  {
    key: 'administration',
    label: 'Administration',
    section: 'Setup',
    items: [
      // User access (branch allocations, roles) is a tab inside a user: /administration/users/:id/access.
      { label: 'Users', routerLink: '/administration/users', permission: ['Users.View', 'Branch.Users.View'] },
      { label: 'Roles & Permissions', routerLink: '/administration/roles', permission: ['Roles.View', 'Branch.Roles.View'] },
      { label: 'Permissions', routerLink: '/administration/permissions', permission: 'Permissions.View' },
      { label: 'Announcements', routerLink: '/administration/announcements', permission: 'Notifications.Announce' },
      { label: 'Business Settings', routerLink: '/administration/settings', permission: 'Masters.View' },
      { label: 'Print settings', routerLink: '/administration/print-settings', permission: 'PrintSettings.Manage' },
    ],
  },
  {
    key: 'developer',
    label: 'Developer',
    section: 'Setup',
    items: [{ label: 'UI Kit', routerLink: '/ui-showcase', permission: '', devOnly: true }],
  },
  // Every signed-in user; per-manual permissions are applied on the Manuals page (MR2).
  { key: 'manuals', label: 'Manuals', section: 'Help', standalone: true, items: [{ label: 'Manuals', routerLink: '/manuals', permission: '' }] },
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
  const allowed = (it: NavItemDef): boolean => {
    if (it.devOnly && !devMode) return false;
    if (it.governance) return gates.hasGovernance(it.governance);
    const codes = Array.isArray(it.permission) ? it.permission : it.permission ? [it.permission] : [];
    return codes.length === 0 || codes.some((c) => gates.hasPermission(c));
  };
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

/** Every visible leaf, in menu order (subgroup items after the group's own items). */
export function navLeaves(groups: SidebarNavGroup[]): SidebarNavItem[] {
  return groups.flatMap((g) => [...g.items, ...g.subgroups.flatMap((s) => s.items)]);
}
