import type { Routes } from '@angular/router';
import type { GuardRequirement } from '../../core/context/context.models';
import { ACCOUNTS_ROUTES } from '../../features/accounts/accounts.routes';
import { ADMINISTRATION_ROUTES } from '../../features/administration/administration.routes';
import { COMPANY_ROUTES } from '../../features/company/company.routes';
import { INVENTORY_ROUTES } from '../../features/inventory/inventory.routes';
import { PURCHASES_ROUTES } from '../../features/purchases/purchases.routes';
import { SALES_ROUTES } from '../../features/sales/sales.routes';
import { QUICK_ACTIONS, searchActions, searchScreens } from './command-search';
import { NAV_DEF } from './nav-def';

const gates = (perms: string[] | 'all') => ({
  hasPermission: (c: string) => perms === 'all' || perms.includes(c),
  hasGovernance: () => false,
});
const screens = (q: string, perms: string[] | 'all' = 'all') => searchScreens(q, gates(perms), 5, NAV_DEF, false).map((h) => h.routerLink);
const actions = (q: string, perms: string[] | 'all' = 'all') => searchActions(q, gates(perms), 3).map((h) => h.label);

describe('Go to screen keywords', () => {
  it.each([
    ['gst', '/inventory/tax-setup'],
    ['gst', '/reports/tax/gst-summary'],
    ['day end', '/accounts/cash-bank'],
    ['stock count', '/inventory/stock-adjustments'],
    ['grn', '/purchases'],
    ['godown', '/company/warehouses'],
    ['printer', '/administration/print-settings'],
    ['uom', '/administration/units'],
    ['receivable', '/accounts/reports/customer-outstanding'],
    ['help', '/manuals'],
  ])('"%s" finds %s', (q, link) => {
    expect(screens(q)).toContain(link);
  });

  it('ranks a label match above a keyword match and shows the menu path', () => {
    const hits = searchScreens('sales', gates('all'), 5, NAV_DEF, false);
    expect(hits[0]).toEqual({ label: 'Sales', routerLink: '/sales', path: 'Sales & Billing' });
    expect(searchScreens('gst summary', gates('all'), 5, NAV_DEF, false)[0]).toMatchObject({ routerLink: '/reports/tax/gst-summary', path: 'Reports › Tax' });
  });

  it('matches a menu group name: "reports tax" lists the tax reports', () => {
    expect(screens('reports tax')).toEqual(['/reports/tax/gst-summary', '/reports/tax/hsn-summary', '/reports/tax/vat-summary']);
  });

  it('matches word starts only, so record searches do not pull in unrelated screens', () => {
    expect(screens('rice')).not.toContain('/inventory/pricing'); // "price"
    expect(screens('pos')).not.toContain('/accounts/cash-bank'); // "deposit"
    expect(screens('meta')).toEqual([]); // not "eta"
    expect(actions('pen')).toEqual([]); // not "spend"
  });

  it('every query word must match, in any order', () => {
    expect(screens('outstanding supplier')).toEqual(['/accounts/reports/supplier-outstanding']);
    expect(screens('zzz gst')).toEqual([]);
  });

  it('never lists a screen the user may not open', () => {
    expect(screens('gst', ['Tax.View'])).toEqual(['/inventory/tax-setup']);
    expect(screens('printer', [])).toEqual([]);
  });

  it('keywords stay short, lower-case and unique per entry', () => {
    const items = NAV_DEF.flatMap((g) => [...(g.items ?? []), ...(g.subgroups ?? []).flatMap((s) => s.items)]);
    for (const it of items) {
      const kw = it.keywords ?? [];
      expect(new Set(kw).size, it.routerLink).toBe(kw.length);
      for (const k of kw) expect(k, it.routerLink).toBe(k.toLowerCase().trim());
    }
  });
});

describe('Quick actions', () => {
  it('finds a create screen by its name, a keyword or a verb', () => {
    expect(actions('new sale')).toEqual(['New sale']);
    expect(actions('pos')).toEqual(['New sale']);
    expect(actions('grn')).toEqual(['New purchase']);
    expect(actions('add cust')).toEqual(['Add customer']);
    expect(actions('new')).toEqual(['New sale', 'New purchase', 'New stock transfer request']);
  });

  it('offers only actions the user may perform', () => {
    expect(actions('new', ['Expenses.Create', 'Inventory.Create'])).toEqual(['New expense', 'Add product']);
    expect(actions('new sale', ['Sales.View'])).toEqual([]);
    expect(actions('add user', ['Branch.Users.Create'])).toEqual(['Add user']);
  });

  // Same rule as the menu: an action never opens a screen that ends on "permission denied", and is never hidden from
  // someone who may open it.
  const FEATURE_ROUTES: [string, Routes][] = [
    ['/accounts', ACCOUNTS_ROUTES],
    ['/administration', ADMINISTRATION_ROUTES],
    ['/company', COMPANY_ROUTES],
    ['/inventory', INVENTORY_ROUTES],
    ['/purchases', PURCHASES_ROUTES],
    ['/sales', SALES_ROUTES],
  ];
  const guardOf = (url: string): GuardRequirement | null | undefined => {
    for (const [prefix, routes] of FEATURE_ROUTES)
      for (const r of routes)
        if (`${prefix}/${r.path}` === url) {
          const g = r.canActivate?.find((c) => {
            const req = c as unknown as GuardRequirement;
            return req.permissionCode !== undefined || req.permissionAnyOf !== undefined;
          });
          return g ? (g as unknown as GuardRequirement) : null;
        }
    return undefined;
  };
  const codes = (p: string | readonly string[] | undefined) => (p === undefined || p === '' ? [] : typeof p === 'string' ? [p] : [...p]).sort();

  it.each(QUICK_ACTIONS.map((a) => [a.routerLink, a] as const))('%s matches its route guard', (url, action) => {
    const req = guardOf(url);
    expect(req, `${url} is not a route`).not.toBeUndefined();
    expect(codes(action.permission)).toEqual(codes(req?.permissionCode ?? req?.permissionAnyOf));
  });
});
