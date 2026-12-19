import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting, type TestRequest } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { vi, type Mock } from 'vitest';
import { environment } from '../../../environments/environment';
import { AuthService } from '../../core/auth/auth.service';
import { ContextService } from '../../core/context/context.service';
import { ConfirmDialogService } from '../../shared/ui/confirm-dialog/confirm-dialog.service';
import { NotificationsService } from '../notifications/notifications.service';
import { DashboardPage } from './dashboard-page/dashboard-page';
import type { DashboardLayout, DashboardWidgetDefinition, DashboardWidgetPlacement, WidgetSize } from './dashboard.models';

export const API = `${environment.apiBaseUrl}/dashboard`;

const def = (key: string, label: string, allowedSizes: WidgetSize[], defaultSize: WidgetSize): DashboardWidgetDefinition => ({
  key, label, allowedSizes, defaultSize, supportsCompanyView: key !== 'pending-actions',
});

/** The server catalogue (docs/features/r4-dashboard.md, "Widget catalogue"). */
export const CATALOGUE: DashboardWidgetDefinition[] = [
  def('pending-actions', 'Pending actions', ['M', 'L'], 'L'),
  def('today-sales', "Today's sales", ['S', 'M'], 'S'),
  def('today-purchases', "Today's purchases", ['S', 'M'], 'S'),
  def('stock-value', 'Current stock value', ['S', 'M'], 'S'),
  def('customer-due', 'Outstanding customer due', ['S', 'M'], 'S'),
  def('low-stock', 'Low stock items', ['M', 'L'], 'L'),
  def('recent-sales', 'Recent sales', ['M', 'L'], 'M'),
  def('recent-purchases', 'Recent purchases', ['M', 'L'], 'M'),
  def('above-mrp-sales', 'Above-MRP sales (today)', ['S', 'M'], 'S'),
  def('cost-variance', 'Cost variance (this month)', ['S', 'M'], 'S'),
];

export const DEFAULT_KEYS = ['pending-actions', 'today-sales', 'today-purchases', 'stock-value', 'customer-due', 'low-stock', 'recent-sales', 'recent-purchases'];

export function placement(key: string): DashboardWidgetPlacement {
  const d = CATALOGUE.find((c) => c.key === key);
  return { key, size: d?.defaultSize ?? 'M', settings: null };
}

export function layoutOf(keys: string[], opts: Partial<DashboardLayout> = {}): DashboardLayout {
  return { isDefault: true, version: 1, widgets: keys.map(placement), catalogue: CATALOGUE, ...opts };
}

export const WIDGET_DATA: Record<string, unknown> = {
  'today-sales': { amount: 1200, transactionCount: 3 },
  'today-purchases': { amount: 800, transactionCount: 1 },
  'stock-value': { amount: 50000 },
  'customer-due': { amount: 250 },
  'low-stock': [{ productId: 'p', name: 'Pen', baseUnitLabel: 'pc', baseDecimalPlaces: 0, quantityOnHand: 2, reorderLevel: 10, status: 'Low' }],
  'recent-sales': [{ id: 's1', invoiceNo: 'INV-1', customerName: 'Walk-in', grandTotal: 100, status: 'Completed', createdAt: '2026-12-18T10:00:00Z' }],
  'recent-purchases': [{ id: 'u1', purchaseNo: 'PUR-1', supplierName: 'Acme', grandTotal: 400, status: 'Completed', createdAt: '2026-12-18T09:00:00Z' }],
  'above-mrp-sales': { lineCount: 2, invoiceCount: 1, excessAmount: 15 },
  'cost-variance': { amount: -40, count: 3, from: '2026-12-01', to: '2026-12-18' },
};

export interface Harness {
  fixture: ComponentFixture<DashboardPage>;
  el: HTMLElement;
  page: DashboardPage;
  http: HttpTestingController;
  confirm: { ask: Mock };
  companyView: ReturnType<typeof signal<boolean>>;
  pendingActions: Mock;
  /** Flushes the layout GET and renders. */
  loadLayout(layout: DashboardLayout): void;
  /** Open widget requests (not yet answered). */
  widgetRequests(): TestRequest[];
  /** Answers every open widget request with WIDGET_DATA (or the override for that key: a status object fails it). */
  flushWidgets(overrides?: Record<string, unknown | { fail: number; code?: string }>): void;
  detect(): void;
}

export function mount(opts: { permissions?: string[]; companyWide?: boolean; confirmAnswer?: boolean } = {}): Harness {
  const companyView = signal(false);
  const confirm = { ask: vi.fn(() => Promise.resolve(opts.confirmAnswer ?? true)) };
  const pendingActions = vi.fn(() => of({ total: 0, groups: [] }));
  const permissions = new Set(opts.permissions ?? []);
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: ConfirmDialogService, useValue: confirm },
      { provide: NotificationsService, useValue: { pendingActions } },
      { provide: AuthService, useValue: { hasPermission: (c: string) => permissions.has(c), isAuthenticated: () => true, currentUser: () => null } },
      {
        provide: ContextService,
        useValue: {
          companyPermissions: () => new Set(opts.companyWide === false ? [] : ['Reports.Sales']),
          accessScope: () => 'CompanyWide',
          companyView: companyView.asReadonly(),
          companyViewActive: () => companyView() && opts.companyWide !== false,
          setCompanyView: (v: boolean) => companyView.set(v),
          contextVersion: () => 0,
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(DashboardPage);
  const http = TestBed.inject(HttpTestingController);
  const detect = () => fixture.detectChanges();
  detect();
  const widgetRequests = () => http.match((r) => r.url.startsWith(`${API}/widgets/`));
  return {
    fixture,
    el: fixture.nativeElement as HTMLElement,
    page: fixture.componentInstance,
    http,
    confirm,
    companyView,
    pendingActions,
    detect,
    loadLayout(layout) {
      http.expectOne(`${API}/layout`).flush(layout);
      detect();
    },
    widgetRequests,
    flushWidgets(overrides = {}) {
      for (const req of widgetRequests()) {
        const key = req.request.url.slice(`${API}/widgets/`.length);
        const o = overrides[key] as { fail?: number; code?: string } | undefined;
        if (o && typeof o === 'object' && 'fail' in o && o.fail) {
          req.flush({ title: 'denied', code: o.code }, { status: o.fail, statusText: 'x' });
        } else {
          req.flush((key in overrides ? overrides[key] : WIDGET_DATA[key]) as object);
        }
      }
      detect();
    },
  };
}

export const text = (el: Element | null | undefined) => el?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
export const cellKeys = (el: HTMLElement) => Array.from(el.querySelectorAll('[data-widget-key]')).map((c) => c.getAttribute('data-widget-key'));
export const button = (el: ParentNode, label: string): HTMLButtonElement | undefined =>
  Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.trim() === label || b.getAttribute('aria-label') === label);
