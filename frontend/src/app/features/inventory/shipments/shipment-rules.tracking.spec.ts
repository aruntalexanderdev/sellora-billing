import {
  arrivalBadge, canChangeExpectedArrival, canEditLeg, canMarkArrived, fromLocalInput, shortDateTime, toLocalInput, vehicleTripStateTone,
} from './shipment-rules';

describe('FI-D53 canMarkArrived', () => {
  const yes = () => true;
  const no = () => false;

  it('needs an in-transit consignment that has not arrived', () => {
    expect(canMarkArrived({ status: 'InTransit', direction: 'incoming', arrivedAt: null }, yes, no)).toBe(true);
    expect(canMarkArrived({ status: 'InTransit', direction: 'incoming', arrivedAt: '2026-11-30T08:00:00Z' }, yes, no)).toBe(false);
    for (const status of ['Planned', 'Loaded', 'PartiallyReceived', 'Received', 'Reconciled', 'Cancelled'] as const) {
      expect(canMarkArrived({ status, direction: 'incoming', arrivedAt: null }, yes, yes)).toBe(false);
    }
  });

  it('incoming readers need Receive; outgoing readers only when Receive is company-level', () => {
    expect(canMarkArrived({ status: 'InTransit', direction: 'incoming', arrivedAt: null }, no, yes)).toBe(false);
    expect(canMarkArrived({ status: 'InTransit', direction: 'outgoing', arrivedAt: null }, yes, no)).toBe(false); // branch Receive at the source
    const companyLevel = vi.fn((code: string) => code === 'StockTransfers.Receive');
    expect(canMarkArrived({ status: 'InTransit', direction: 'outgoing', arrivedAt: null }, no, companyLevel)).toBe(true);
  });
});

describe('FI-D54 expected arrival and legs', () => {
  it('expected arrival changes until arrival', () => {
    expect(canChangeExpectedArrival({ status: 'Planned' })).toBe(true);
    expect(canChangeExpectedArrival({ status: 'Loaded' })).toBe(true);
    expect(canChangeExpectedArrival({ status: 'InTransit' })).toBe(true);
    expect(canChangeExpectedArrival({ status: 'InTransit', arrived: { userId: 'u', userName: 'x', at: 'z' } })).toBe(false);
    expect(canChangeExpectedArrival({ status: 'PartiallyReceived' })).toBe(false);
  });

  it('leg driver / seal are editable until dispatch', () => {
    expect(['Draft', 'Loading', 'ReadyToDispatch'].every((s) => canEditLeg(s as never))).toBe(true);
    expect(['Dispatched', 'PartiallyDelivered', 'Delivered', 'Completed', 'Cancelled'].some((s) => canEditLeg(s as never))).toBe(false);
  });

  it('arrival badge: Arrived wins over Late; nothing otherwise', () => {
    expect(arrivalBadge({ arrivedAt: 'x', late: true })).toEqual({ text: 'Arrived', tone: 'good' });
    expect(arrivalBadge({ arrivedAt: null, late: true })).toEqual({ text: 'Late', tone: 'bad' });
    expect(arrivalBadge({})).toBeNull();
  });

  it('local datetime input round-trips through ISO', () => {
    const iso = '2026-11-30T08:15:00.000Z';
    expect(fromLocalInput(toLocalInput(iso))).toBe(iso);
    expect(toLocalInput(null)).toBe('');
    expect(fromLocalInput('')).toBeNull();
    expect(shortDateTime('2026-11-30T08:15:42Z')).toBe('2026-11-30 08:15');
    expect(shortDateTime(undefined)).toBe('—');
  });

  it('trip state tones', () => {
    expect(vehicleTripStateTone('OnTrip')).toBe('info');
    expect(vehicleTripStateTone('Loading')).toBe('warn');
    expect(vehicleTripStateTone('Completed')).toBe('good');
    expect(vehicleTripStateTone('Idle')).toBe('mute');
  });
});
