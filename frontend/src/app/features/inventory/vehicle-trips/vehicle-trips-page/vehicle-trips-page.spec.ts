import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { provideScopeStubs } from '../../../../shared/scope/scope-testing';
import type { VehicleTripBoardItem, VehicleTrip } from '../../shipments/shipments.models';
import { VehicleTripsService, vehicleTripParams } from '../vehicle-trips.service';
import { VehicleTripsPage } from './vehicle-trips-page';

const loc = (id: string) => ({ id, code: id.toUpperCase(), name: id, type: 'BranchStore' });
const trip = (over: Partial<VehicleTrip> = {}): VehicleTrip => ({
  shipmentVehicleId: 'sv1', shipmentId: 's1', shipmentNo: 'SHP-1', shipmentStatus: 'Dispatched', state: 'OnTrip', source: loc('main'),
  driverName: 'Ravi', driverPhone: '999', sealNumber: 'SEAL-7', plannedDispatchDate: null, dispatchedAt: '2026-11-30T06:00:00Z',
  stops: [{
    consignmentId: 'c1', consignmentNo: 'CON-1', status: 'InTransit', destination: loc('blr'), destinationBranch: { id: 'b', code: 'B', name: 'B' },
    expectedArrivalAt: '2026-11-30T09:00:00Z', arrivedAt: null, late: true, lineCount: 2, productCount: 2,
  }],
  ...over,
});
const vehicle = (over: Partial<VehicleTripBoardItem> = {}): VehicleTripBoardItem => ({
  key: 'v1', vehicleId: 'v1', vehicleNumber: 'VAN-1', vehicleName: 'Van one', vehicleType: 'Van', external: false, assignedBranch: null,
  state: 'OnTrip', active: [trip()], recent: [trip({ shipmentVehicleId: 'sv0', shipmentNo: 'SHP-0', state: 'Completed' })],
  ...over,
});

function setup(items: VehicleTripBoardItem[] = [vehicle(), vehicle({ key: 'v2', vehicleId: 'v2', vehicleNumber: 'VAN-2', state: 'Idle', active: [], recent: [] })]) {
  const list = vi.fn((_q: unknown) => of(items));
  TestBed.configureTestingModule({
    imports: [VehicleTripsPage],
    providers: [provideRouter([]), ...provideScopeStubs(), { provide: VehicleTripsService, useValue: { list } }],
  });
  const fixture = TestBed.createComponent(VehicleTripsPage);
  fixture.detectChanges();
  return { fixture, el: fixture.nativeElement as HTMLElement, list, component: fixture.componentInstance };
}

describe('VehicleTripsPage', () => {
  it('shows one card per vehicle with its state, trip, driver, seal and stops', () => {
    const { el } = setup();
    const cards = el.querySelectorAll('[data-testid="vehicle-card"]');
    expect(cards).toHaveLength(2);
    expect(cards[0].querySelector('[data-testid="vehicle-state"]')?.textContent).toContain('On the road');
    expect(cards[0].textContent).toContain('SHP-1');
    expect(cards[0].textContent).toContain('Ravi');
    expect(cards[0].textContent).toContain('Seal SEAL-7');
    expect(cards[0].querySelector('[data-testid="stop-arrival"]')?.textContent).toContain('Late');
    expect(cards[1].querySelector('[data-testid="no-active"]')).not.toBeNull();
    expect(el.querySelector('[data-testid="summary"]')?.textContent).toContain('1 on the road');
  });

  it('filters by state and search', () => {
    const { el, list, fixture } = setup();
    (el.querySelector('[data-testid="filter-onTrip"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(list.mock.calls.at(-1)![0]).toEqual({ state: 'onTrip', search: undefined });
    const input = el.querySelector('[data-testid="search"]') as HTMLInputElement;
    input.value = ' Ravi ';
    input.dispatchEvent(new Event('change'));
    expect(list.mock.calls.at(-1)![0]).toEqual({ state: 'onTrip', search: 'Ravi' });
  });

  it('expands recent trips on demand', () => {
    const { el, fixture } = setup();
    expect(el.querySelector('[data-testid="recent-trips"]')).toBeNull();
    (el.querySelector('[data-testid="toggle-recent"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="recent-trips"]')?.textContent).toContain('SHP-0');
  });

  it('params: state, search and company scope only when set', () => {
    expect(vehicleTripParams({}, false)).toEqual({});
    expect(vehicleTripParams({ state: 'idle', search: 'x' }, true)).toEqual({ state: 'idle', search: 'x', scope: 'company' });
  });
});

describe('VehicleTripsPage away on return (FI-D57)', () => {
  it('shows only an "away" note for another branch\'s return', () => {
    const { el } = setup([vehicle({ active: [], recent: [], awayOnReturn: true })]);
    expect(el.querySelector('[data-testid="away-on-return"]')).not.toBeNull();
    expect(el.querySelector('[data-testid="no-active"]')).toBeNull();
  });
});
