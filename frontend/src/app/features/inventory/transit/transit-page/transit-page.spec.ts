import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { provideScopeStubs } from '../../../../shared/scope/scope-testing';
import type { TransitItem } from '../../shipments/shipments.models';
import { ContextService } from '../../../../core/context/context.service';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { ConsignmentsService } from '../../consignments/consignments.service';
import { TransitService } from '../transit.service';
import { TransitPage } from './transit-page';

const loc = (id: string) => ({ id, code: id.toUpperCase(), name: id, type: 'BranchStore' });
const item = (over: Partial<TransitItem> = {}): TransitItem => ({
  consignmentId: 'c1', consignmentNo: 'CON-1', status: 'PartiallyReceived', direction: 'outgoing', shipmentId: 's1', shipmentNo: 'SHP-1', shipmentStatus: 'PartiallyDelivered',
  transportMode: 'Road', transportReference: 'TR-9', source: loc('store'), destination: loc('van'), destinationBranch: { id: 'b', code: 'B', name: 'B' },
  dispatchedAt: '2026-11-16T10:00:00Z', receiptCount: 2, unpostedReceiptCount: 1, hasDiscrepancy: true,
  lines: [{
    consignmentLineId: 'cl1', productId: 'p', productSku: 'PEN', productName: 'Pen', baseUnitCode: 'pc', unitCode: 'box', dispatchedBaseQty: 50, acceptedBaseQty: 30,
    damagedBaseQty: 5, rejectedBaseQty: 0, missingBaseQty: 5, postedBaseQty: 20, outstandingBaseQty: 10, inTransitBaseQty: 30, dispositionedDamagedBaseQty: 0, dispositionedRejectedBaseQty: 0, dispositionedMissingBaseQty: 0, openDiscrepancyBaseQty: 0,
  }],
  ...over,
});

function setup(items: TransitItem[] = [item(), item({ consignmentId: 'c2', consignmentNo: 'CON-2', hasDiscrepancy: false, unpostedReceiptCount: 0 })]) {
  const list = vi.fn((_q: unknown) => of({ items, total: items.length, page: 1, pageSize: 20 }));
  TestBed.configureTestingModule({
    imports: [TransitPage],
    providers: [provideRouter([]), ...provideScopeStubs(), { provide: TransitService, useValue: { list } }],
  });
  const fixture = TestBed.createComponent(TransitPage);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const lastQuery = () => list.mock.calls.at(-1)![0] as { view: string; search?: string; page: number };
  return { fixture, component: fixture.componentInstance, el, list, lastQuery };
}

describe('TransitPage', () => {
  it('has the five view tabs and starts on Current', () => {
    const { el, lastQuery } = setup();
    const tabs = Array.from(el.querySelectorAll('[role="tab"]')).map((t) => t.textContent?.trim());
    expect(tabs).toEqual(['Current', 'Incoming', 'Outgoing', 'Completed', 'Discrepancies']);
    expect(lastQuery().view).toBe('current');
  });

  it('each tab reloads with its view from page 1', () => {
    const { fixture, el, component, lastQuery } = setup();
    component.page.set(3);
    for (const v of ['incoming', 'outgoing', 'completed', 'discrepancies']) {
      (el.querySelector(`[data-testid="tab-${v}"]`) as HTMLButtonElement).click();
      fixture.detectChanges();
      expect(lastQuery()).toMatchObject({ view: v, page: 1 });
    }
  });

  it('search reloads with the term and paging advances', () => {
    const { fixture, component, el, lastQuery } = setup();
    const input = el.querySelector('[data-testid="search"]') as HTMLInputElement;
    input.value = 'CON-2';
    input.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(lastQuery()).toMatchObject({ view: 'current', search: 'CON-2', page: 1 });
    component.total.set(45);
    component.next();
    expect(lastQuery().page).toBe(2);
  });

  it('badges only discrepancy rows, links to the consignment and expands to the lines', () => {
    const { fixture, el } = setup();
    expect(el.querySelectorAll('[data-testid="transit-row"]')).toHaveLength(2);
    expect(el.querySelectorAll('[data-testid="discrepancy-badge"]')).toHaveLength(1);
    expect(el.querySelector('[data-testid="consignment-link"]')?.getAttribute('href')).toBe('/inventory/consignments/c1');
    expect(el.querySelector('[data-testid="unposted"]')?.textContent).toContain('1 not posted');
    expect(el.querySelector('[data-testid="transit-lines"]')).toBeNull();
    (el.querySelector('[data-testid="expand"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    const rows = el.querySelectorAll('[data-testid="transit-line"]');
    expect(rows).toHaveLength(1);
    expect(rows[0].textContent).toContain('Pen');
    expect(rows[0].textContent).toContain('30');
  });

  it('shows an empty state per view', () => {
    const { el } = setup([]);
    expect(el.querySelector('[data-testid="empty"]')?.textContent).toContain('current');
  });
});

describe('TransitPage vehicle tracking (FI-D55)', () => {
  function withContext(items: TransitItem[], permissions: string[] = [], companyLevel: string[] = []) {
    const list = vi.fn((_q: unknown) => of({ items, total: items.length, page: 1, pageSize: 20 }));
    const arrive = vi.fn(() => of({ arrived: { userId: 'u', userName: 'x', at: '2026-11-30T09:00:00Z' } }));
    TestBed.configureTestingModule({
      imports: [TransitPage],
      providers: [
        provideRouter([]), ...provideScopeStubs(), { provide: TransitService, useValue: { list } },
        { provide: ConsignmentsService, useValue: { arrive } },
        { provide: ToastService, useValue: { show: vi.fn() } },
      ],
    });
    const ctx = TestBed.inject(ContextService) as unknown as Record<string, unknown>;
    ctx['hasPermission'] = (c: string) => permissions.includes(c);
    ctx['canCompanyView'] = (c: string) => companyLevel.includes(c);
    const fixture = TestBed.createComponent(TransitPage);
    fixture.detectChanges();
    return { fixture, el: fixture.nativeElement as HTMLElement, list, arrive };
  }
  const leg = { vehicleNumber: 'VAN-1', vehicleName: 'Van', driverName: 'Ravi', driverPhone: '999', sealNumber: 'S-1' };

  it('shows the vehicle, driver and seal, and clicking the vehicle filters by it', () => {
    const { el, list, fixture } = withContext([item({ leg })]);
    const cell = el.querySelector('[data-testid="vehicle"]')!;
    expect(cell.textContent).toContain('VAN-1');
    expect(cell.textContent).toContain('Ravi');
    expect(cell.querySelector('[data-testid="seal"]')?.textContent).toContain('S-1');
    (el.querySelector('[data-testid="vehicle-link"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect((list.mock.calls.at(-1)![0] as { vehicle?: string }).vehicle).toBe('VAN-1');
  });

  it('shows Late / Arrived and lets the destination mark an in-transit row arrived', () => {
    const { el, arrive, fixture } = withContext(
      [item({ status: 'InTransit', direction: 'incoming', late: true, leg })], ['StockTransfers.Receive']);
    expect(el.querySelector('[data-testid="arrival-badge"]')?.textContent).toContain('Late');
    (el.querySelector('[data-testid="mark-arrived"] button') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(arrive).toHaveBeenCalledWith('c1');
    expect(el.querySelector('[data-testid="arrival-badge"]')?.textContent).toContain('Arrived');
    expect(el.querySelector('[data-testid="mark-arrived"]')).toBeNull();
  });

  it('no Mark arrived without Receive, or for an outgoing row without company-level Receive', () => {
    expect(withContext([item({ status: 'InTransit', direction: 'incoming' })]).el.querySelector('[data-testid="mark-arrived"]')).toBeNull();
    TestBed.resetTestingModule();
    expect(withContext([item({ status: 'InTransit', direction: 'outgoing' })], ['StockTransfers.Receive']).el.querySelector('[data-testid="mark-arrived"]')).toBeNull();
  });
});
