import { isDevMode } from '@angular/core';
import { NAV_DEF, type NavGates, type NavGroupDef, type NavItemDef, navItemAllowed } from './nav-def';

/**
 * Global search commands (GS-D3 "Go to screen", GS-D33 keywords and quick actions): pure matching over the menu
 * definition and the quick-action list, filtered by the same permission gates as the sidebar. UX only; the route
 * guards and the API still authorize.
 */

export interface QuickActionDef {
  label: string;
  routerLink: string;
  /** Must equal the create route's guard (command-search.spec.ts checks the parity). */
  permission: string | string[];
  keywords: string[];
}

/** "Create" screens, most used first. Every entry also matches the verbs new / add / create. */
export const QUICK_ACTIONS: QuickActionDef[] = [
  { label: 'New sale', routerLink: '/sales/new', permission: 'Sales.Create', keywords: ['bill', 'billing', 'pos', 'counter', 'invoice', 'sell', 'checkout'] },
  { label: 'New purchase', routerLink: '/purchases/new', permission: 'Purchase.Create', keywords: ['grn', 'receive stock', 'supplier invoice', 'buy', 'inward'] },
  { label: 'New stock transfer request', routerLink: '/inventory/stock-transfers/new', permission: 'StockTransfers.Create', keywords: ['transfer', 'request', 'move stock', 'branch transfer'] },
  { label: 'New stock adjustment', routerLink: '/inventory/stock-adjustments/new', permission: 'Inventory.Adjust', keywords: ['adjust', 'opening stock', 'damage', 'loss', 'expiry', 'stock count', 'correction'] },
  { label: 'New expense', routerLink: '/accounts/expenses/new', permission: 'Expenses.Create', keywords: ['spend', 'petty cash', 'record expense'] },
  { label: 'New shipment', routerLink: '/inventory/shipments/new', permission: 'Shipments.Plan', keywords: ['plan shipment', 'dispatch', 'load'] },
  { label: 'Add product', routerLink: '/inventory/products/new', permission: 'Inventory.Create', keywords: ['item', 'sku', 'barcode'] },
  { label: 'Add customer', routerLink: '/sales/customers/new', permission: 'Customers.Create', keywords: ['buyer', 'party', 'client'] },
  { label: 'Add supplier', routerLink: '/purchases/suppliers/new', permission: 'Suppliers.Create', keywords: ['vendor', 'party'] },
  { label: 'Add cash or bank account', routerLink: '/accounts/cash-bank/new', permission: 'CashBank.Manage', keywords: ['cash account', 'bank account', 'upi', 'drawer'] },
  { label: 'Add user', routerLink: '/administration/users/new', permission: ['Users.Create', 'Branch.Users.Create'], keywords: ['staff', 'employee', 'invite', 'login'] },
  { label: 'Add role', routerLink: '/administration/roles/new', permission: ['Roles.Create', 'Branch.Roles.Manage'], keywords: ['permission', 'rights'] },
  { label: 'Add branch', routerLink: '/company/branches/new', permission: 'Company.Branches.Create', keywords: ['store', 'shop', 'outlet'] },
  { label: 'Add warehouse', routerLink: '/company/warehouses/new', permission: 'Company.Warehouses.Create', keywords: ['godown', 'depot'] },
  { label: 'Add vehicle', routerLink: '/company/vehicles/new', permission: 'Company.Vehicles.Create', keywords: ['van', 'truck', 'fleet'] },
  { label: 'Add exchange rate', routerLink: '/administration/exchange-rates/new', permission: 'Masters.Edit', keywords: ['forex', 'currency rate'] },
  { label: 'New announcement', routerLink: '/administration/announcements/new', permission: 'Notifications.Announce', keywords: ['notice', 'broadcast', 'message'] },
];

const ACTION_VERBS = ['new', 'add', 'create'];

export interface CommandHit {
  label: string;
  routerLink: string;
  /** Where the screen sits in the menu, e.g. "Reports › Tax"; null for quick actions. */
  path: string | null;
}

interface Candidate extends CommandHit {
  keywords: string[];
  order: number;
}

const normalise = (s: string) => s.toLowerCase().replace(/\s+/g, ' ').trim();
const tokens = (s: string) => s.split(/[^a-z0-9&]+/).filter(Boolean);

/**
 * Every query word must start a word of the label, the menu path or a keyword (word starts, not substrings: "pos"
 * must not hit "deposit", "rice" not "price"), so ordinary record searches rarely pull in commands. Ranking: label starts with the query →
 * label contains it → a keyword contains it → the label holds every word → keyword/path matches; ties in menu order.
 */
function rank(candidates: Candidate[], query: string, limit: number): CommandHit[] {
  const phrase = normalise(query);
  const words = phrase.split(' ').filter(Boolean);
  if (!words.length) return [];
  const scored: { hit: Candidate; score: number }[] = [];
  for (const c of candidates) {
    const label = normalise(c.label);
    const keywords = c.keywords.map(normalise);
    const haystack = tokens([label, normalise(c.path ?? ''), ...keywords].join(' '));
    if (!words.every((w) => haystack.some((t) => t.startsWith(w)))) continue;
    const score = label.startsWith(phrase)
      ? 100
      : label.includes(phrase)
        ? 80
        : keywords.some((k) => k.includes(phrase))
          ? 60
          : words.every((w) => tokens(label).some((t) => t.startsWith(w)))
            ? 50
            : 20;
    scored.push({ hit: c, score });
  }
  return scored
    .sort((a, b) => b.score - a.score || a.hit.order - b.hit.order)
    .slice(0, limit)
    .map(({ hit: { label, routerLink, path } }) => ({ label, routerLink, path }));
}

/** "Go to screen": visible menu entries matching the query on label, keywords or their group/subgroup name. */
export function searchScreens(query: string, gates: NavGates, limit: number, def: NavGroupDef[] = NAV_DEF, devMode: boolean = isDevMode()): CommandHit[] {
  const candidates: Candidate[] = [];
  const add = (items: NavItemDef[] | undefined, path: string | null) => {
    for (const it of items ?? []) {
      if (!navItemAllowed(it, gates, devMode)) continue;
      // A one-entry group (Dashboard, Manuals) has the screen's own name as its label: no path to show.
      candidates.push({ label: it.label, routerLink: it.routerLink, path, keywords: it.keywords ?? [], order: candidates.length });
    }
  };
  for (const g of def) {
    add(g.items, g.standalone ? null : g.label);
    for (const s of g.subgroups ?? []) add(s.items, `${g.label} › ${s.label}`);
  }
  return rank(candidates, query, limit);
}

/** Quick actions the caller may run, matching the query (the verbs new / add / create match every action). */
export function searchActions(query: string, gates: NavGates, limit: number, actions: QuickActionDef[] = QUICK_ACTIONS): CommandHit[] {
  const candidates: Candidate[] = actions
    .filter((a) => navItemAllowed({ permission: a.permission }, gates))
    .map((a, order) => ({ label: a.label, routerLink: a.routerLink, path: null, keywords: [...a.keywords, ...ACTION_VERBS], order }));
  return rank(candidates, query, limit);
}
