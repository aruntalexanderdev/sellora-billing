import type { Routes } from '@angular/router';
import type { GuardRequirement } from '../../core/context/context.models';
import { routes as APP_ROUTES } from '../../app.routes';
import { ACCOUNTS_ROUTES } from '../../features/accounts/accounts.routes';
import { ADMINISTRATION_ROUTES } from '../../features/administration/administration.routes';
import { COMPANY_ROUTES } from '../../features/company/company.routes';
import { INVENTORY_ROUTES } from '../../features/inventory/inventory.routes';
import { MANUALS_ROUTES } from '../../features/manuals/manuals.routes';
import { PURCHASES_ROUTES } from '../../features/purchases/purchases.routes';
import { REPORTS_ROUTES } from '../../features/reports/reports.routes';
import { SALES_ROUTES } from '../../features/sales/sales.routes';
import { NAV_DEF, type NavGroupDef, type NavItemDef, filterNav, navLeaves } from './nav-def';

const links = (groups: ReturnType<typeof filterNav>) => navLeaves(groups).map((i) => i.routerLink);
const gates = (perms: string[], gov: string[] = []) => ({
  hasPermission: (c: string) => perms.includes(c),
  hasGovernance: (c: string) => gov.includes(c),
});
const allDefItems = (def: NavGroupDef[]): NavItemDef[] => def.flatMap((g) => [...(g.items ?? []), ...(g.subgroups ?? []).flatMap((s) => s.items)]);

describe('shell navigation', () => {
  it('lists every Phase 11 entry up front', () => {
    const all = allDefItems(NAV_DEF).map((i) => i.routerLink);
    for (const link of [
      '/company/branches', '/company/warehouses', '/company/vehicles', '/company/stock-locations', '/company/governance',
      '/inventory/stock-transfers', '/sales/van', '/administration/roles', '/administration/users',
    ]) {
      expect(all).toContain(link);
    }
  });

  it('lists each screen exactly once, under unique group and subgroup keys', () => {
    const all = allDefItems(NAV_DEF).map((i) => i.routerLink);
    expect(new Set(all).size).toBe(all.length);
    const keys = NAV_DEF.flatMap((g) => [g.key, ...(g.subgroups ?? []).map((s) => `${g.key}/${s.key}`)]);
    expect(new Set(keys).size).toBe(keys.length);
  });

  it('orders groups daily operations → reports → setup → help', () => {
    expect(NAV_DEF.map((g) => g.label)).toEqual([
      'Dashboard', 'Sales & Billing', 'Purchases', 'Inventory', 'Transfers & Logistics', 'Accounts',
      'Reports', 'Masters', 'Company', 'Administration', 'Developer', 'Manuals',
    ]);
    const sections = NAV_DEF.map((g) => g.section).filter(Boolean);
    expect([...new Set(sections)]).toEqual(['Daily operations', 'Insight', 'Setup', 'Help']);
  });

  it('keeps Products and Categories under Inventory and gives Expense Categories a Masters entry', () => {
    const group = (label: string) => NAV_DEF.find((g) => g.label === label)!;
    expect(group('Inventory').items!.map((i) => i.label)).toEqual(expect.arrayContaining(['Products', 'Categories']));
    expect(group('Masters').items!.map((i) => i.routerLink)).toContain('/accounts/expenses/categories');
  });

  it('shows only the always-visible entries without permissions', () => {
    expect(links(filterNav(NAV_DEF, gates([]), true))).toEqual(['/dashboard', '/ui-showcase', '/manuals']);
  });

  it('hides developer-only entries outside dev builds', () => {
    expect(links(filterNav(NAV_DEF, gates([]), false))).toEqual(['/dashboard', '/manuals']);
  });

  it('gates each entry by its permission code', () => {
    const cases: [string, string][] = [
      ['Company.Branches.View', '/company/branches'],
      ['Company.Warehouses.View', '/company/warehouses'],
      ['Company.Vehicles.View', '/company/vehicles'],
      ['StockLocations.View', '/company/stock-locations'],
      ['StockTransfers.View', '/inventory/stock-transfers'],
      ['Shipments.View', '/inventory/shipments'],
      ['Shipments.View', '/inventory/stock-reservations'],
      ['StockTransfers.Receive', '/inventory/consignments'],
      ['StockTransfers.Receive', '/inventory/transit'],
      ['Shipments.View', '/inventory/vehicle-trips'],
      ['StockTransfers.Receive', '/inventory/send-backs'],
      ['Sales.Create', '/sales/van'],
      ['Expenses.Categories', '/accounts/expenses/categories'],
      ['Reports.Tax', '/reports/tax/gst-summary'],
    ];
    for (const [perm, link] of cases) {
      expect(links(filterNav(NAV_DEF, gates([perm])))).toContain(link);
      expect(links(filterNav(NAV_DEF, gates([])))).not.toContain(link);
    }
  });

  it('governance entry needs governance membership with the code, not a normal permission', () => {
    expect(links(filterNav(NAV_DEF, gates(['Company.Governance.View'])))).not.toContain('/company/governance');
    expect(links(filterNav(NAV_DEF, gates([], ['Company.Governance.View'])))).toContain('/company/governance');
  });

  it('drops groups that end up empty', () => {
    const groups = filterNav(NAV_DEF, gates(['Company.Branches.View']), true);
    expect(groups.map((g) => g.label)).toEqual(['Dashboard', 'Company', 'Developer', 'Manuals']);
  });

  it('keeps only the report subgroups the caller can see, and drops Reports when none remain', () => {
    const reports = filterNav(NAV_DEF, gates(['Reports.Tax', 'Reports.Accounts'])).find((g) => g.key === 'reports')!;
    expect(reports.items).toEqual([]);
    expect(reports.subgroups.map((s) => s.label)).toEqual(['Accounts', 'Tax']);
    expect(filterNav(NAV_DEF, gates(['Sales.View'])).some((g) => g.key === 'reports')).toBe(false);
  });

  it('supports any-of permission lists', () => {
    const def: NavGroupDef[] = [{ key: 'g', label: 'G', items: [{ label: 'X', routerLink: '/x', permission: ['A', 'B'] }] }];
    expect(links(filterNav(def, gates(['B'])))).toEqual(['/x']);
    expect(links(filterNav(def, gates(['C'])))).toEqual([]);
  });
});

describe('navigation ↔ route guard parity', () => {
  // Every menu entry must ask for exactly what its route guard checks, so the menu never shows a link that ends on
  // "permission denied" and never hides one the user may open.
  const FEATURE_ROUTES: [string, Routes][] = [
    ['/accounts', ACCOUNTS_ROUTES],
    ['/administration', ADMINISTRATION_ROUTES],
    ['/company', COMPANY_ROUTES],
    ['/inventory', INVENTORY_ROUTES],
    ['/manuals', MANUALS_ROUTES],
    ['/purchases', PURCHASES_ROUTES],
    ['/reports', REPORTS_ROUTES],
    ['/sales', SALES_ROUTES],
  ];

  const routeRequirements = (): Map<string, GuardRequirement | null> => {
    const map = new Map<string, GuardRequirement | null>();
    const add = (url: string, route: Routes[number]) => {
      const guard = route.canActivate?.find((g) => {
        const req = g as unknown as GuardRequirement;
        return req.permissionCode !== undefined || req.permissionAnyOf !== undefined || req.requiresGovernance;
      });
      map.set(url, guard ? (guard as unknown as GuardRequirement) : null);
    };
    for (const [prefix, routes] of FEATURE_ROUTES) {
      for (const r of routes) add(r.path ? `${prefix}/${r.path}` : prefix, r);
    }
    const shell = APP_ROUTES.find((r) => r.path === '' && r.children)!;
    for (const r of shell.children ?? []) if (r.path && !r.loadChildren) add(`/${r.path}`, r);
    return map;
  };

  const codesOf = (p: string | readonly string[] | undefined) => (p === undefined || p === '' ? [] : typeof p === 'string' ? [p] : [...p]).sort();

  it.each(allDefItems(NAV_DEF).map((i) => [i.routerLink, i] as const))('%s matches its route guard', (url, item) => {
    const reqs = routeRequirements();
    expect(reqs.has(url)).toBe(true);
    const req = reqs.get(url);
    if (item.governance) {
      expect(req?.requiresGovernance).toBe(true);
      expect(req?.governanceCode).toBe(item.governance);
      return;
    }
    expect(codesOf(item.permission)).toEqual(codesOf(req?.permissionCode ?? req?.permissionAnyOf));
  });
});
