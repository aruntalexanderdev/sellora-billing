import { consignmentLine } from './shipment-fixtures';
import { canSendBack, dispositionableBase, inTransitBase, sendBackPendingBase, sendBackStatusTone, validateSendBackQty } from './shipment-rules';
import type { ConsignmentReceipt } from './shipments.models';

const posted = (damaged: number, rejected: number): ConsignmentReceipt => ({
  id: 'r', consignmentId: 'c', consignmentNo: 'C', consignmentStatus: 'Received', shipmentStatus: 'Delivered', sequence: 1, status: 'Posted',
  verified: { userId: 'u', userName: 'x', at: 'z' }, posted: { userId: 'u', userName: 'x', at: 'z' }, notes: null,
  lines: [{ consignmentLineId: 'cl1', productId: 'pen', productSku: null, productName: null, baseUnitCode: 'pc', productUnitId: 'box', unitCode: 'box', conversionFactorToBase: 10,
    acceptedQty: 0, acceptedBaseQty: 0, damagedQty: damaged / 10, damagedBaseQty: damaged, rejectedQty: rejected / 10, rejectedBaseQty: rejected, missingQty: 0, missingBaseQty: 0 }],
} as unknown as ConsignmentReceipt);

describe('FI-D58 send-back rules', () => {
  it('earmarked quantity is no longer open to Resolve or another send-back', () => {
    const line = { ...consignmentLine(), id: 'cl1', damagedBaseQty: 30, rejectedBaseQty: 10, sendBackPendingDamagedBaseQty: 20 };
    expect(sendBackPendingBase(line, 'Damaged')).toBe(20);
    expect(sendBackPendingBase(line, 'Missing')).toBe(0);
    expect(dispositionableBase(line as never, [posted(30, 10)], 'Damaged')).toBe(10);
    expect(dispositionableBase(line as never, [posted(30, 10)], 'Rejected')).toBe(10);
  });

  it('offers "Send back" to the destination receiver of a dispatched consignment with a van and open goods', () => {
    const yes = () => true;
    const c = { direction: 'incoming' as const, leg: { vehicleNumber: 'V' }, status: 'Received' as const };
    expect(canSendBack(c, 10, yes)).toBe(true);
    expect(canSendBack(c, 0, yes)).toBe(false);
    expect(canSendBack({ ...c, leg: null }, 10, yes)).toBe(false);
    expect(canSendBack({ ...c, direction: 'outgoing' }, 10, yes)).toBe(false);
    expect(canSendBack({ ...c, status: 'Planned' }, 10, yes)).toBe(false);
    expect(canSendBack(c, 10, () => false)).toBe(false);
  });

  it('validates quantities: positive (or zero when counting), decimals, maximum', () => {
    expect(validateSendBackQty(2, 3, 0)).toBeNull();
    expect(validateSendBackQty(0, 3, 0)).not.toBeNull();
    expect(validateSendBackQty(0, 3, 0, true)).toBeNull();
    expect(validateSendBackQty(4, 3, 0)).toContain('At most 3');
    expect(validateSendBackQty(1.5, 3, 0)).toContain('whole number');
  });

  it('status tones', () => {
    expect(sendBackStatusTone('Planned')).toBe('warn');
    expect(sendBackStatusTone('InTransit')).toBe('info');
    expect(sendBackStatusTone('Received')).toBe('good');
    expect(sendBackStatusTone('Cancelled')).toBe('mute');
  });
});

describe('inTransitBase', () => {
  it('excludes quantity already dispositioned (a counted send-back is no longer in transit)', () => {
    const line = { dispatchedBaseQty: 4, postedBaseQty: 3, dispositionedDamagedBaseQty: 0, dispositionedRejectedBaseQty: 0, dispositionedMissingBaseQty: 0 };
    expect(inTransitBase(line)).toBe(1);
    expect(inTransitBase({ ...line, dispositionedRejectedBaseQty: 1 })).toBe(0);
  });
});
