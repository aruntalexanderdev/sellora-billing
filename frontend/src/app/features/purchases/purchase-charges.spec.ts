import { describe, expect, it } from 'vitest';
import {
  allocationFor,
  billCharges,
  chargeRequests,
  chargesTotal,
  costAdjustmentRequest,
  defaultChargeTypeId,
  hasEqualSplitCharge,
  lateCharges,
  selectableChargeTypes,
  validateCostAdjustment,
} from './purchase-charges';
import type { PurchaseCharge, PurchaseChargeType } from './purchase-charges.models';

const row = (over = {}) => ({ chargeTypeId: 'ft', amount: 100 as number | null, allocationBasis: 'Value' as const, supplierBillRef: '', ...over });

describe('chargeRequests / chargesTotal', () => {
  it('keeps complete rows only and trims the bill reference', () => {
    const out = chargeRequests([row({ supplierBillRef: ' INV-1 ' }), row({ amount: null }), row({ chargeTypeId: '' }), row({ amount: 0 }), row({ amount: '30', allocationBasis: 'Quantity' })]);
    expect(out).toEqual([
      { chargeTypeId: 'ft', amount: 100, allocationBasis: 'Value', supplierBillRef: 'INV-1' },
      { chargeTypeId: 'ft', amount: 30, allocationBasis: 'Quantity' },
    ]);
  });

  it('sums the complete rows to the currency precision (no float drift)', () => {
    expect(chargesTotal([row({ amount: 0.1 }), row({ amount: 0.2 }), row({ amount: null })])).toBe(0.3);
    expect(chargesTotal([])).toBe(0);
  });
});

describe('charge types', () => {
  const types: PurchaseChargeType[] = [
    { id: 'b', code: 'B', name: 'B', isSystem: false, isActive: true, sortOrder: 2 },
    { id: 'a', code: 'A', name: 'A', isSystem: false, isActive: false, sortOrder: 0 },
    { id: 'c', code: 'C', name: 'C', isSystem: false, isActive: true, sortOrder: 1 },
  ];
  it('defaults to the first active type by order', () => expect(defaultChargeTypeId(types)).toBe('c'));
  it('lists active types plus the inactive one a row points at', () => {
    expect(selectableChargeTypes(types).map((t) => t.id)).toEqual(['b', 'c']);
    expect(selectableChargeTypes(types, 'a').map((t) => t.id)).toEqual(['b', 'a', 'c']);
  });
});

describe('stored charges', () => {
  const charge = (id: string, adj: string | null): PurchaseCharge => ({
    id, chargeTypeId: 't', chargeTypeName: 'Freight', amount: 50, originalAmount: null, allocationBasis: 'Value', supplierBillRef: null,
    costAdjustmentId: adj, costAdjustmentNo: adj ? 'LC-1' : null, allocations: [{ purchaseOrderLineId: 'l1', amount: 30, originalAmount: null }],
  });
  it('splits bill charges from late ones and reads the allocation of a line', () => {
    const all = [charge('1', null), charge('2', 'a1')];
    expect(billCharges(all).map((c) => c.id)).toEqual(['1']);
    expect(lateCharges(all).map((c) => c.id)).toEqual(['2']);
    expect(allocationFor(all[0], 'l1')).toBe(30);
    expect(allocationFor(all[0], 'l9')).toBe(0);
    expect(billCharges(null)).toEqual([]);
  });
  it('flags a by-value charge on free goods', () => {
    expect(hasEqualSplitCharge([row()], [0, 0])).toBe(true);
    expect(hasEqualSplitCharge([row({ allocationBasis: 'Quantity' })], [0, 0])).toBe(false);
    expect(hasEqualSplitCharge([row()], [0, 5])).toBe(false);
  });
});

describe('landed cost request', () => {
  const v = { adjustmentDate: '2026-12-10', reason: ' freight late ', charges: [row()] };
  it('builds the request with the trimmed reason', () => {
    expect(costAdjustmentRequest(v)).toEqual({ adjustmentDate: '2026-12-10', reason: 'freight late', charges: [{ chargeTypeId: 'ft', amount: 100, allocationBasis: 'Value' }] });
  });
  it('validates reason, date window and charges', () => {
    expect(validateCostAdjustment(v, '2026-12-01', '2026-12-17')).toEqual({});
    expect(validateCostAdjustment({ ...v, reason: '' }, '2026-12-01', '2026-12-17')['reason']).toBeDefined();
    expect(validateCostAdjustment({ ...v, adjustmentDate: '2026-11-30' }, '2026-12-01', '2026-12-17')['adjustmentDate']).toContain('before');
    expect(validateCostAdjustment({ ...v, adjustmentDate: '2026-12-18' }, '2026-12-01', '2026-12-17')['adjustmentDate']).toContain('future');
    expect(validateCostAdjustment({ ...v, charges: [row({ amount: 0 })] }, '2026-12-01', '2026-12-17')['charges']).toBeDefined();
  });
});
