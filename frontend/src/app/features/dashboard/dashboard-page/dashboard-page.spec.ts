import { TestBed } from '@angular/core/testing';
import { API, CATALOGUE, DEFAULT_KEYS, WIDGET_DATA, button, cellKeys, layoutOf, mount, placement, text } from '../dashboard-testing';
import type { DashboardLowStockItem } from '../dashboard.models';


function lowStock(items: DashboardLowStockItem[]) {
  const h = mount();
  h.loadLayout(layoutOf(['low-stock']));
  h.flushWidgets({ 'low-stock': items });
  return h.el;
}

describe('DashboardPage low stock widget', () => {
  it('formats available and minimum qty with the base decimal places', () => {
    const el = lowStock([
      { productId: 'r', name: 'Rice', baseUnitLabel: 'kg', baseDecimalPlaces: 3, quantityOnHand: 2, reorderLevel: 5, status: 'Low' },
      { productId: 'p', name: 'Pen', baseUnitLabel: 'pc', baseDecimalPlaces: 0, quantityOnHand: 3, reorderLevel: 10, status: 'Low' },
    ]);
    const rows = Array.from(el.querySelectorAll('tr.dash-row-link')).map((r) => text(r));
    expect(rows[0]).toContain('2.000 kg');
    expect(rows[0]).toContain('5.000 kg');
    expect(rows[1]).toContain('3 pc');
    expect(rows[1]).toContain('10 pc');
    expect(rows[1]).not.toContain('3.000');
  });

  it('does not hide stored precision when a 0 dp product carries a fraction', () => {
    const el = lowStock([{ productId: 'p', name: 'Pen', baseUnitLabel: 'pc', baseDecimalPlaces: 0, quantityOnHand: 2.5, reorderLevel: 10, status: 'Low' }]);
    expect(el.querySelector('tr.dash-row-link')?.textContent).toContain('2.5 pc');
  });

  it('Company view: one row per product per branch with a Branch column and no total row (R3b)', () => {
    const el = lowStock([
      { productId: 'p', name: 'Pen', baseUnitLabel: 'pc', baseDecimalPlaces: 0, quantityOnHand: 15, reorderLevel: 20, status: 'Low', branchId: 'b1', branchName: 'Main' },
      { productId: 'p', name: 'Pen', baseUnitLabel: 'pc', baseDecimalPlaces: 0, quantityOnHand: 4, reorderLevel: 10, status: 'Low', branchId: 'b2', branchName: 'North' },
    ]);
    expect(Array.from(el.querySelectorAll('th')).some((th) => th.textContent?.trim() === 'Branch')).toBe(true);
    const rows = Array.from(el.querySelectorAll('tr.dash-row-link')).map((r) => text(r));
    expect(rows.length).toBe(2);
    expect(el.querySelectorAll('tbody tr').length).toBe(2);
    expect(rows[0]).toContain('Main');
    expect(rows[0]).toContain('15 pc');
    expect(rows[1]).toContain('North');
    expect(rows[1]).toContain('10 pc');
  });

  it('single-branch view has no Branch column', () => {
    const el = lowStock([{ productId: 'p', name: 'Pen', baseUnitLabel: 'pc', baseDecimalPlaces: 0, quantityOnHand: 2, reorderLevel: 10, status: 'Low' }]);
    expect(Array.from(el.querySelectorAll('th')).some((th) => th.textContent?.trim() === 'Branch')).toBe(false);
  });
});

describe('DashboardPage layout rendering', () => {
  it('AC-1: the default layout renders the eight widgets in order with their figures', () => {
    const h = mount();
    h.loadLayout(layoutOf(DEFAULT_KEYS));
    h.flushWidgets();
    expect(cellKeys(h.el)).toEqual(DEFAULT_KEYS);
    expect(text(h.el.querySelector('[data-widget-key="today-sales"]'))).toContain('₹1,200');
    expect(text(h.el.querySelector('[data-widget-key="today-sales"]'))).toContain('3 transactions');
    expect(text(h.el.querySelector('[data-widget-key="customer-due"]'))).toContain('₹250');
    expect(text(h.el.querySelector('[data-widget-key="recent-sales"]'))).toContain('INV-1');
    expect(text(h.el.querySelector('[data-widget-key="pending-actions"]'))).toContain('No pending actions');
  });

  it('a saved layout renders its order and sizes', () => {
    const h = mount();
    h.loadLayout(layoutOf([], { isDefault: false, widgets: [{ key: 'recent-sales', size: 'L' }, { key: 'today-sales', size: 'M' }] }));
    h.flushWidgets();
    expect(cellKeys(h.el)).toEqual(['recent-sales', 'today-sales']);
    expect(h.el.querySelector('[data-widget-key="recent-sales"]')?.getAttribute('data-size')).toBe('L');
    expect(h.el.querySelector('[data-widget-key="today-sales"]')?.getAttribute('data-size')).toBe('M');
  });

  it('AC-24: an empty saved layout shows an empty area with a Customise prompt', () => {
    const h = mount();
    h.loadLayout(layoutOf([], { isDefault: false }));
    expect(text(h.el.querySelector('[data-testid="empty-layout"]'))).toContain('Choose Customise');
    expect(button(h.el, 'Customise')).toBeTruthy();
    expect(h.widgetRequests().length).toBe(0);
  });

  it('AC-23: an unknown widget key is ignored without error', () => {
    const h = mount();
    h.loadLayout(layoutOf([], { widgets: [placement('today-sales'), { key: 'gone-widget', size: 'M' }] }));
    h.flushWidgets();
    expect(cellKeys(h.el)).toEqual(['today-sales']);
  });

  it('EC-1: a user who can see no widget gets the role message and no Customise button', () => {
    const h = mount();
    h.loadLayout(layoutOf([], { catalogue: [] }));
    expect(text(h.el)).toContain('No summary data to show for your role');
    expect(button(h.el, 'Customise')).toBeUndefined();
  });

  it('shows the Customise button when at least one widget is available', () => {
    const h = mount();
    h.loadLayout(layoutOf(['today-sales']));
    h.flushWidgets();
    expect(button(h.el, 'Customise')).toBeTruthy();
  });

  it('above-MRP and cost-variance cards link to their reports', () => {
    const h = mount();
    h.loadLayout(layoutOf(['above-mrp-sales', 'cost-variance']));
    h.flushWidgets();
    const hrefs = Array.from(h.el.querySelectorAll('a.dash-card-link')).map((a) => a.getAttribute('href'));
    expect(hrefs).toEqual(['/reports/above-mrp-sales', '/reports/cost-variances']);
  });

  it('the fixed area shows quick actions by permission', () => {
    const h = mount({ permissions: ['Sales.Create'] });
    h.loadLayout(layoutOf(['today-sales']));
    expect(button(h.el, '+ New Sale')).toBeTruthy();
    expect(button(h.el, '+ New Purchase')).toBeUndefined();
    expect(button(h.el, 'Refresh')).toBeTruthy();
  });

  it('a layout load failure shows Retry', () => {
    const h = mount();
    h.http.expectOne(`${API}/layout`).flush({}, { status: 500, statusText: 'x' });
    h.detect();
    expect(text(h.el)).toContain('Could not load the dashboard');
    button(h.el, 'Retry')!.click();
    h.loadLayout(layoutOf(['today-sales']));
    expect(h.http.match(`${API}/widgets/today-sales`).length).toBe(1);
  });

  it('AC-19: only the placed widgets are queried', () => {
    const h = mount();
    h.loadLayout(layoutOf(['today-sales', 'low-stock', 'cost-variance']));
    const urls = h.widgetRequests().map((r) => r.request.url.slice(`${API}/widgets/`.length)).sort();
    expect(urls).toEqual(['cost-variance', 'low-stock', 'today-sales']);
    expect(h.pendingActions).not.toHaveBeenCalled();
  });

  it('AC-18 / EC-5: one failing widget shows an error with Retry; the others render', () => {
    const h = mount();
    h.loadLayout(layoutOf(['today-sales', 'stock-value']));
    h.flushWidgets({ 'stock-value': { fail: 500 } });
    expect(text(h.el.querySelector('[data-widget-key="today-sales"]'))).toContain('₹1,200');
    const failed = h.el.querySelector('[data-widget-key="stock-value"]')!;
    expect(text(failed)).toContain('Could not load this widget');
    button(failed, 'Retry')!.click();
    h.detect();
    const retried = h.widgetRequests();
    expect(retried.map((r) => r.request.url)).toEqual([`${API}/widgets/stock-value`]);
    retried[0].flush(WIDGET_DATA['stock-value'] as object);
    h.detect();
    expect(text(h.el.querySelector('[data-widget-key="stock-value"]'))).toContain('₹50,000');
  });

  it('a 403 on a widget hides it (permission changed mid-session)', () => {
    const h = mount();
    h.loadLayout(layoutOf(['today-sales', 'stock-value']));
    h.flushWidgets({ 'stock-value': { fail: 403 } });
    h.detect();
    expect(cellKeys(h.el)).toEqual(['today-sales']);
  });

  it('403 company_scope_denied shows the denial message, not data or Retry', () => {
    const h = mount();
    h.loadLayout(layoutOf(['today-sales']));
    h.flushWidgets({ 'today-sales': { fail: 403, code: 'company_scope_denied' } });
    const cell = h.el.querySelector('[data-widget-key="today-sales"]')!;
    expect(text(cell)).toContain('Company view is not available');
    expect(button(cell, 'Retry')).toBeUndefined();
  });

  it('every catalogue key has a component (no widget is dropped by the registry)', () => {
    const h = mount();
    h.loadLayout(layoutOf(CATALOGUE.map((c) => c.key)));
    expect(cellKeys(h.el).length).toBe(CATALOGUE.length);
    h.flushWidgets();
  });
});
