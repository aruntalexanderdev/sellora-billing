import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { Sidebar } from './sidebar';
import type { SidebarNavGroup } from './sidebar.types';

@Component({ template: '' })
class Dummy {}

const GROUPS: SidebarNavGroup[] = [
  { key: 'dashboard', label: 'Dashboard', standalone: true, items: [{ label: 'Dashboard', routerLink: '/dashboard' }], subgroups: [] },
  {
    key: 'sales', label: 'Sales & Billing', section: 'Daily operations', standalone: false, subgroups: [],
    items: [{ label: 'New Sale', routerLink: '/sales/new' }, { label: 'Sales', routerLink: '/sales' }],
  },
  {
    key: 'inventory', label: 'Inventory', section: 'Daily operations', standalone: false, subgroups: [],
    items: [{ label: 'Products', routerLink: '/inventory/products' }],
  },
  {
    key: 'reports', label: 'Reports', section: 'Insight', standalone: false, items: [],
    subgroups: [
      { key: 'stock', label: 'Stock', items: [{ label: 'Current Stock', routerLink: '/reports/stock' }] },
      { key: 'tax', label: 'Tax', items: [{ label: 'GST Summary', routerLink: '/reports/tax/gst-summary' }] },
    ],
  },
];

async function mount(url = '/dashboard') {
  localStorage.clear();
  TestBed.configureTestingModule({
    imports: [Sidebar],
    providers: [provideRouter([{ path: '**', component: Dummy }])],
  });
  await TestBed.inject(Router).navigateByUrl(url);
  const fixture = TestBed.createComponent(Sidebar);
  fixture.componentRef.setInput('navGroups', GROUPS);
  fixture.componentRef.setInput('open', true);
  fixture.detectChanges();
  await fixture.whenStable();
  return { fixture, el: fixture.nativeElement as HTMLElement, cmp: fixture.componentInstance };
}

const toggle = (el: HTMLElement, label: string) =>
  Array.from(el.querySelectorAll<HTMLButtonElement>('.sb-group-toggle, .sb-sub-toggle')).find((b) => b.textContent?.includes(label))!;
const visibleLabels = (el: HTMLElement) =>
  Array.from(el.querySelectorAll<HTMLElement>('.sb-item'))
    .filter((a) => !a.closest('[hidden]'))
    .map((a) => a.querySelector('.sb-item-label')?.textContent?.trim());
const search = (fixture: ComponentFixture<Sidebar>, text: string) => {
  const input = fixture.nativeElement.querySelector('#sb-search-input') as HTMLInputElement;
  input.value = text;
  input.dispatchEvent(new Event('input'));
  fixture.detectChanges();
  return input;
};

describe('Sidebar', () => {
  it('renders section dividers once, above the first group of each section', async () => {
    const { el } = await mount();
    expect(Array.from(el.querySelectorAll('.sb-section')).map((s) => s.textContent?.trim())).toEqual(['Daily operations', 'Insight']);
  });

  it('starts with groups collapsed except the one holding the active page', async () => {
    const { el } = await mount('/reports/tax/gst-summary');
    expect(toggle(el, 'Sales & Billing').getAttribute('aria-expanded')).toBe('false');
    expect(toggle(el, 'Reports').getAttribute('aria-expanded')).toBe('true');
    expect(toggle(el, 'Tax').getAttribute('aria-expanded')).toBe('true');
    expect(toggle(el, 'Stock').getAttribute('aria-expanded')).toBe('false');
    expect(visibleLabels(el)).toEqual(['Dashboard', 'GST Summary']);
    expect(el.querySelector('.sb-item--active')?.getAttribute('aria-current')).toBe('page');
  });

  it('toggles a group and remembers the choice', async () => {
    const { fixture, el } = await mount();
    toggle(el, 'Sales & Billing').click();
    fixture.detectChanges();
    expect(visibleLabels(el)).toEqual(['Dashboard', 'New Sale', 'Sales']);
    expect(JSON.parse(localStorage.getItem('sellora.navGroupsOpen')!)).toEqual({ sales: true });

    toggle(el, 'Sales & Billing').click();
    fixture.detectChanges();
    expect(visibleLabels(el)).toEqual(['Dashboard']);
  });

  it('search filters every level, opens the matching groups and shows an empty state', async () => {
    const { fixture, el } = await mount();
    search(fixture, 'stock');
    expect(visibleLabels(el)).toEqual(['Current Stock']);
    expect(el.querySelectorAll('.sb-group-toggle').length).toBe(1);

    search(fixture, 'zzz');
    expect(el.querySelector('.sb-empty')?.textContent).toContain('zzz');
  });

  it('Enter in search opens the first match, clears the search and reports the navigation', async () => {
    const { fixture, cmp } = await mount();
    const router = TestBed.inject(Router);
    const navigated = vi.fn();
    cmp.navigated.subscribe(navigated);
    const input = search(fixture, 'sale');
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    await fixture.whenStable();
    expect(router.url).toBe('/sales/new');
    expect(cmp.query()).toBe('');
    expect(navigated).toHaveBeenCalledTimes(1);
  });

  it('navigating to a page re-opens its group even if the user had collapsed it', async () => {
    const { fixture, el } = await mount('/sales/new');
    toggle(el, 'Sales & Billing').click();
    fixture.detectChanges();
    expect(toggle(el, 'Sales & Billing').getAttribute('aria-expanded')).toBe('false');

    await TestBed.inject(Router).navigateByUrl('/sales');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(toggle(el, 'Sales & Billing').getAttribute('aria-expanded')).toBe('true');
    expect(JSON.parse(localStorage.getItem('sellora.navGroupsOpen')!)).toEqual({});
  });

  it('ignores a malformed stored open state', async () => {
    localStorage.setItem('sellora.navGroupsOpen', JSON.stringify({ sales: 'yes', inventory: true }));
    TestBed.configureTestingModule({ imports: [Sidebar], providers: [provideRouter([{ path: '**', component: Dummy }])] });
    await TestBed.inject(Router).navigateByUrl('/dashboard');
    const fixture = TestBed.createComponent(Sidebar);
    fixture.componentRef.setInput('navGroups', GROUPS);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    expect(toggle(el, 'Sales & Billing').getAttribute('aria-expanded')).toBe('false');
    expect(toggle(el, 'Inventory').getAttribute('aria-expanded')).toBe('true');
  });

  it('Ctrl+K is left alone while a dialog is open', async () => {
    const { cmp } = await mount();
    const opened = vi.fn();
    cmp.openRequested.subscribe(opened);
    const dialog = document.createElement('div');
    dialog.setAttribute('role', 'dialog');
    document.body.appendChild(dialog);
    try {
      const event = new KeyboardEvent('keydown', { key: 'k', ctrlKey: true, cancelable: true });
      document.dispatchEvent(event);
      expect(event.defaultPrevented).toBe(false);
    } finally {
      dialog.remove();
    }
  });

  it('Ctrl+K asks the shell to open a collapsed sidebar', async () => {
    const { fixture, cmp } = await mount();
    fixture.componentRef.setInput('open', false);
    fixture.detectChanges();
    const opened = vi.fn();
    cmp.openRequested.subscribe(opened);
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'k', ctrlKey: true }));
    expect(opened).toHaveBeenCalledTimes(1);
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'k' }));
    expect(opened).toHaveBeenCalledTimes(1);
  });
});
