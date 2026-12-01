import { consignment } from './shipment-fixtures';
import { consignmentsByLeg, defaultAllocationLeg, legClash, validateMove } from './shipment-rules';

const leg = (id: string, sequence: number) => ({ id, sequence });

describe('FI-D56 split across vehicles', () => {
  it('defaults allocations to the only vehicle, else none', () => {
    expect(defaultAllocationLeg([])).toBeNull();
    expect(defaultAllocationLeg([leg('v1', 1)])).toBe('v1');
    expect(defaultAllocationLeg([leg('v1', 1), leg('v2', 2)])).toBeNull();
  });

  it('groups consignments by vehicle in leg order with the unassigned group last', () => {
    const a = consignment({ id: 'a', shipmentVehicleId: 'v2' });
    const b = consignment({ id: 'b', shipmentVehicleId: 'v1' });
    const c = consignment({ id: 'c', shipmentVehicleId: null });
    const groups = consignmentsByLeg([a, b, c], [leg('v2', 2), leg('v1', 1)]);
    expect(groups.map((g) => [g.leg?.id ?? null, g.consignments.map((x) => x.id)])).toEqual([['v1', ['b']], ['v2', ['a']], [null, ['c']]]);
    expect(consignmentsByLeg([a], [leg('v2', 2)])).toHaveLength(1); // no empty unassigned group
  });

  it('names the consignment that already rides a vehicle for the same destination', () => {
    const onV1 = consignment({ id: 'a', consignmentNo: 'CON-1', shipmentVehicleId: 'v1' });
    const unassigned = consignment({ id: 'b', consignmentNo: 'CON-2', shipmentVehicleId: null });
    const otherDest = consignment({ id: 'c', consignmentNo: 'CON-3', shipmentVehicleId: 'v2', destination: { id: 'blr', code: 'BLR', name: 'BLR', type: 'BranchStore' } });
    const all = [onV1, unassigned, otherDest];
    expect(legClash(unassigned, 'v1', all)).toContain('CON-1');
    expect(legClash(onV1, null, all)).toContain('CON-2');
    expect(legClash(unassigned, 'v2', all)).toBeNull();          // v2 carries another destination
    expect(legClash(onV1, 'v1', all)).toBeNull();                // its own vehicle
    expect(legClash(unassigned, 'v1', [{ ...onV1, status: 'Cancelled' }, unassigned])).toBeNull();
  });

  it('validates a move against the unloaded part of the line', () => {
    const line = { allocatedBaseQty: 100, loadedBaseQty: 70, conversionFactorToBase: 10 }; // 10 box, 7 loaded
    expect(validateMove(3, line, 0)).toBeNull();
    expect(validateMove(4, line, 0)).toContain('Only 3 is not loaded yet');
    expect(validateMove(0, line, 0)).toContain('greater than zero');
    expect(validateMove(null, line, 0)).toContain('greater than zero');
    expect(validateMove(1.5, line, 0)).toContain('whole number');
    expect(validateMove(11, { ...line, loadedBaseQty: 0 }, 0)).toContain('Only 10 is allocated');
  });
});
