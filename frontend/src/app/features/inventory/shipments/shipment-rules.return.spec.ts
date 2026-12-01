import { canLoadReturn, cratesSummary, parseCrates } from './shipment-rules';

describe('FI-D57 return leg and crates rules', () => {
  const yes = () => true;
  const actor = { userId: 'u', userName: 'x', at: '2026-12-01T08:00:00Z' };
  const leg = { vehicleNumber: 'KA-01', vehicleName: null, driverName: null, driverPhone: null };

  it('offers "Load return" only for an arrived consignment with a vehicle to a planner', () => {
    expect(canLoadReturn({ arrived: actor, leg, status: 'InTransit' }, yes)).toBe(true);
    expect(canLoadReturn({ arrived: null, leg, status: 'InTransit' }, yes)).toBe(false);
    expect(canLoadReturn({ arrived: actor, leg: null, status: 'InTransit' }, yes)).toBe(false);
    expect(canLoadReturn({ arrived: actor, leg, status: 'InTransit' }, () => false)).toBe(false);
  });

  it('summarises crates out / back with the shortfall', () => {
    expect(cratesSummary({})).toBeNull();
    expect(cratesSummary({ cratesOut: 10 })).toBe('out 10 · back —');
    expect(cratesSummary({ cratesOut: 10, cratesBack: 8 })).toBe('out 10 · back 8 · short 2');
    expect(cratesSummary({ cratesOut: 5, cratesBack: 6 })).toBe('out 5 · back 6 · extra 1');
    expect(cratesSummary({ cratesOut: 4, cratesBack: 4 })).toBe('out 4 · back 4');
  });

  it('parses crate counts: blank clears, whole numbers >= 0 only', () => {
    expect(parseCrates('')).toEqual({ value: null, error: null });
    expect(parseCrates(' 12 ')).toEqual({ value: 12, error: null });
    expect(parseCrates('-1').error).not.toBeNull();
    expect(parseCrates('2.5').error).not.toBeNull();
  });
});
