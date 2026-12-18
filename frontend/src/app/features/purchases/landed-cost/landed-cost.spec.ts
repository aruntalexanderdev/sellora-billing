import { HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { AuthService } from '../../../core/auth/auth.service';
import { provideScopeStubs } from '../../../shared/scope/scope-testing';
import { CostAdjustmentsService } from '../cost-adjustments.service';
import { PurchaseChargeTypesService } from '../purchase-charge-types.service';
import { PurchasesService } from '../purchases.service';
import { CHARGE_TYPES, provideChargeStubs } from '../purchases-testing';
import { PurchaseDetail } from '../purchase-detail/purchase-detail';
import type { CostAdjustmentListItem, CostAdjustmentPreview, PurchaseCharge } from '../purchase-charges.models';
import type { PurchaseDetail as Detail } from '../purchases.models';
import { LandedCostDialog } from './landed-cost-dialog';

const line = { id: 'l1', productName: 'Pen', baseUnitLabel: 'pc', baseUnitDecimalPlaces: 0 };
const purchase = {
  id: 'p1', purchaseNo: 'PUR-1', purchaseDate: '2026-12-01', baseCurrencySymbol: '₹', baseCurrencyCode: 'INR', baseCurrencyDecimalPrecision: 2, lines: [line],
} as unknown as Detail;

const preview: CostAdjustmentPreview = {
  total: 100, capitalised: 60, variance: 40,
  lines: [{ purchaseOrderLineId: 'l1', productId: 'pr', productName: 'Pen', purchaseBatchId: 'b1', internalBatchNo: 'B-1', allocated: 100, purchasedBaseQty: 100, remainingBaseQty: 60, unitCostBefore: 1, increment: 1, capitalised: 60, variance: 40 }],
};

function dialog(o: { preview?: () => unknown; create?: () => unknown } = {}) {
  const previewFn = vi.fn((..._a: unknown[]) => (o.preview ? o.preview() : of(preview)));
  const create = vi.fn((..._a: unknown[]) => (o.create ? o.create() : of({ id: 'a1', adjustmentNo: 'LC-1' })));
  TestBed.configureTestingModule({
    providers: [
      { provide: CostAdjustmentsService, useValue: { preview: previewFn, create } },
      { provide: PurchaseChargeTypesService, useValue: { list: () => of(CHARGE_TYPES) } },
    ],
  });
  const fixture = TestBed.createComponent(LandedCostDialog);
  fixture.componentRef.setInput('purchase', purchase);
  fixture.detectChanges();
  const c = fixture.componentInstance;
  const el = fixture.nativeElement as HTMLElement;
  const q = (id: string) => el.querySelector(`[data-testid="${id}"]`) as HTMLElement | null;
  const click = (id: string) => {
    (q(id)?.querySelector('button') as HTMLButtonElement).click();
    fixture.detectChanges();
  };
  const fill = (amount = 100) => {
    c.form.patchValue({ adjustmentDate: '2026-12-10', reason: 'Late freight bill' });
    c.charges.at(0).patchValue({ amount });
    fixture.detectChanges();
  };
  const created = vi.fn();
  c.created.subscribe(created);
  return { fixture, c, el, q, click, fill, previewFn, create, created };
}

describe('LandedCostDialog', () => {
  it('warns not to book the same freight as an expense', () => {
    const { q } = dialog();
    expect(q('expense-warning')?.textContent).toContain("Don't also book this freight as an expense.");
  });

  it('starts with one charge row of the default type', () => {
    const { c } = dialog();
    expect(c.charges).toHaveLength(1);
    expect(c.charges.at(0).controls.chargeTypeId.value).toBe('ct-freight');
  });

  it('does not preview without a reason or an amount', () => {
    const { c, previewFn, fixture } = dialog();
    c.runPreview();
    fixture.detectChanges();
    expect(previewFn).not.toHaveBeenCalled();
    expect(c.form.controls.reason.errors?.['server']).toContain('required');
  });

  it('previews per line and batch, and confirms only after a current preview with an idempotency key', () => {
    const { c, q, el, click, fill, previewFn, create, created, fixture } = dialog();
    fill();
    expect((q('lc-confirm')?.querySelector('button') as HTMLButtonElement).disabled).toBe(true);
    click('lc-preview');
    expect(previewFn).toHaveBeenCalledWith('p1', { adjustmentDate: '2026-12-10', reason: 'Late freight bill', charges: [{ chargeTypeId: 'ct-freight', amount: 100, allocationBasis: 'Value' }] });
    const cells = Array.from(el.querySelectorAll('[data-testid="lc-line"] td')).map((t) => t.textContent!.trim());
    expect(cells).toEqual(expect.arrayContaining(['Pen', 'B-1', '₹100.00', '100 pc', '60 pc', '₹60.00', '₹40.00']));
    expect(q('lc-variance')?.textContent).toContain('₹40.00');
    expect((q('lc-confirm')?.querySelector('button') as HTMLButtonElement).disabled).toBe(false);

    click('lc-confirm');
    const body = create.mock.calls[0][1] as { idempotencyKey: string; charges: unknown[] };
    expect(create.mock.calls[0][0]).toBe('p1');
    expect(body.idempotencyKey).toBeTruthy();
    expect(body.charges).toHaveLength(1);
    expect(created).toHaveBeenCalledTimes(1);
    void c;
    void fixture;
  });

  it('makes a preview stale when the form changes', () => {
    const { c, q, click, fill, fixture } = dialog();
    fill();
    click('lc-preview');
    c.charges.at(0).patchValue({ amount: 150 });
    fixture.detectChanges();
    expect(q('lc-stale')).not.toBeNull();
    expect((q('lc-confirm')?.querySelector('button') as HTMLButtonElement).disabled).toBe(true);
  });

  it('reuses the key for an identical retry after a network failure', () => {
    let calls = 0;
    const { click, fill, create } = dialog({ create: () => (++calls === 1 ? throwError(() => new HttpErrorResponse({ status: 0 })) : of({ id: 'a1' })) });
    fill();
    click('lc-preview');
    click('lc-confirm');
    click('lc-confirm');
    expect(create).toHaveBeenCalledTimes(2);
    expect((create.mock.calls[0][1] as { idempotencyKey: string }).idempotencyKey).toBe((create.mock.calls[1][1] as { idempotencyKey: string }).idempotencyKey);
  });

  it('maps charge, reason and date errors from the server', () => {
    const problem = { status: 400, errors: { 'charges[0].amount': ['A charge must be above zero.'], reason: ['A reason is required.'] } };
    const { c, q, click, fill, fixture } = dialog({ preview: () => throwError(() => new HttpErrorResponse({ status: 400, error: problem })) });
    fill();
    click('lc-preview');
    fixture.detectChanges();
    expect(c.charges.at(0).controls.amount.errors?.['server']).toBe('A charge must be above zero.');
    expect(q('charge-amount-error')?.textContent).toContain('above zero');
    expect(c.error()).toBeNull();
  });

  it.each([403, 404])('shows a clear message when preview is refused with %i', (status) => {
    const { c, q, click, fill, fixture } = dialog({ preview: () => throwError(() => new HttpErrorResponse({ status, error: {} })) });
    fill();
    click('lc-preview');
    fixture.detectChanges();
    expect(c.error()).toBe("You can't add landed cost for this purchase's branch.");
    expect(q('dialog-error')?.textContent).toContain("can't add landed cost");
  });

  it('shows the same message when create is refused with 403', () => {
    const { c, click, fill } = dialog({ create: () => throwError(() => new HttpErrorResponse({ status: 403, error: { title: 'Forbidden' } })) });
    fill();
    click('lc-preview');
    click('lc-confirm');
    expect(c.error()).toBe("You can't add landed cost for this purchase's branch.");
  });

  it('shows a cancelled-purchase style banner error for non-field problems', () => {
    const problem = { status: 400, title: 'Landed cost cannot be added to a cancelled purchase.' };
    const { q, click, fill, fixture } = dialog({ preview: () => throwError(() => new HttpErrorResponse({ status: 400, error: problem })) });
    fill();
    click('lc-preview');
    fixture.detectChanges();
    expect(q('dialog-error')?.textContent).toContain('cancelled purchase');
  });
});

describe('PurchaseDetail landed cost and charges', () => {
  const charge = (over: Partial<PurchaseCharge>): PurchaseCharge => ({
    id: 'c1', chargeTypeId: 'ct-freight', chargeTypeName: 'Freight', amount: 100, originalAmount: 100, allocationBasis: 'Value', supplierBillRef: 'FB-9',
    costAdjustmentId: null, costAdjustmentNo: null, allocations: [{ purchaseOrderLineId: 'l1', amount: 100, originalAmount: 100 }], ...over,
  });
  const adj = (over: Partial<CostAdjustmentListItem> = {}): CostAdjustmentListItem => ({
    id: 'a1', adjustmentNo: 'LC-1', kind: 'Charge', purchaseOrderId: 'p1', purchaseNo: 'PUR-1', adjustmentDate: '2026-12-10', reason: 'late', totalAmount: 50, capitalisedAmount: 30,
    varianceAmount: 20, reversesAdjustmentId: null, reversedAt: null, branchId: 'b1', createdByName: 'admin', createdAt: '2026-12-10T00:00:00Z', ...over,
  });
  const full = {
    id: 'p1', purchaseNo: 'PUR-1', supplierName: 'Acme', purchaseDate: '2026-12-01', status: 'Completed', paymentStatus: 'Paid', baseCurrencySymbol: '₹', baseCurrencyCode: 'INR', currencySymbol: '₹', currencyCode: 'INR',
    currencyDecimalPrecision: 2, baseCurrencyDecimalPrecision: 2, originalDueAmount: 0, subtotal: 0, otherChargesTotal: 0, discountTotal: 0, grandTotal: 0, originalGrandTotal: 0, paidAmount: 0, dueAmount: 0, netTotal: 0,
    payments: [], returns: [], taxTotal: 0, returnedAmount: 0, originalReturnedAmount: 0, originalNetTotal: 0, originalRefundableAmount: 0, lines: [{ id: 'l1', productName: 'Pen', unitLabel: 'pc', unitCode: 'PC', conversionFactorToBase: 1, qty: 10, baseQty: 10, baseUnitLabel: 'pc', baseUnitDecimalPlaces: 0, unitDecimalPlaces: 0,
      rate: 1, taxableValue: 0, taxAmount: 0, lineTotal: 0, unitCost: 1, batchUnitCostNow: 1.5, returnedBaseQty: 0, returnableBaseQty: 10, returnUnits: [], taxRatePercent: 0, internalBatchNo: 'B-1', supplierBatchNumber: null }],
    charges: [charge({}), charge({ id: 'c2', amount: 50, costAdjustmentId: 'a1', costAdjustmentNo: 'LC-1', originalAmount: null, allocations: [{ purchaseOrderLineId: 'l1', amount: 50, originalAmount: null }] })],
  } as unknown as Detail;

  function detail(perms: string[], adjustments: CostAdjustmentListItem[] = [adj()], over: Partial<Detail> = {}) {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        ...provideScopeStubs(),
        ...provideChargeStubs(),
        { provide: CostAdjustmentsService, useValue: { listForPurchase: () => of(adjustments), preview: vi.fn(), create: vi.fn(), reverse: vi.fn(() => of({})) } },
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 'p1' }), queryParamMap: convertToParamMap({}) } } },
        { provide: PurchasesService, useValue: { get: () => of({ ...full, ...over }) } },
        { provide: AuthService, useValue: { hasPermission: (c: string) => perms.includes(c) } },
      ],
    });
    const fixture = TestBed.createComponent(PurchaseDetail);
    fixture.detectChanges();
    return { fixture, el: fixture.nativeElement as HTMLElement, c: fixture.componentInstance };
  }
  void signal;

  it('shows typed charges with per-line allocations, the adjustment number and the batch cost now', () => {
    const { el } = detail([]);
    const rows = Array.from(el.querySelectorAll('[data-testid="charge-row"]')).map((r) => r.textContent!.replace(/\s+/g, ' '));
    expect(rows).toHaveLength(2);
    expect(rows[0]).toContain('Freight');
    expect(rows[0]).toContain('FB-9');
    expect(rows[0]).toContain('Pen: ₹100.00');
    expect(rows[1]).toContain('LC-1');
    expect(el.querySelector('[data-testid="batch-cost-now"]')?.textContent).toContain('₹1.50');
    expect(el.querySelector('[data-testid="batch-cost-now"]')?.textContent).toContain('at receipt ₹1.00');
  });

  it('shows the legacy note and no error for a purchase without typed charges (AC-35)', () => {
    const { el } = detail([], [], { charges: [], billCharges: 15 });
    expect(el.querySelector('[data-testid="no-charges"]')?.textContent).toContain('single amount');
  });

  it('offers Add landed cost with Purchase.Edit on a completed purchase only', () => {
    expect(detail(['Purchase.Edit']).el.querySelector('[data-testid="add-landed-cost"]')).not.toBeNull();
    TestBed.resetTestingModule();
    expect(detail([]).el.querySelector('[data-testid="add-landed-cost"]')).toBeNull();
    TestBed.resetTestingModule();
    expect(detail(['Purchase.Edit'], [], { status: 'Cancelled' }).el.querySelector('[data-testid="add-landed-cost"]')).toBeNull();
  });

  it('lists adjustments and offers Reverse with Purchase.Cancel for an unreversed charge only', () => {
    const none = detail([]);
    expect(none.el.querySelectorAll('[data-testid="adjustment-row"]')).toHaveLength(1);
    expect(none.el.querySelector('[data-testid="reverse-adjustment"]')).toBeNull();
    TestBed.resetTestingModule();
    expect(detail(['Purchase.Cancel']).el.querySelector('[data-testid="reverse-adjustment"]')).not.toBeNull();
    TestBed.resetTestingModule();
    expect(detail(['Purchase.Cancel'], [adj({ reversedAt: '2026-12-11T00:00:00Z' })]).el.querySelector('[data-testid="reverse-adjustment"]')).toBeNull();
  });

  it('opens the landed-cost dialog', () => {
    const { fixture, el, c } = detail(['Purchase.Edit']);
    c.landedOpen.set(true);
    fixture.detectChanges();
    expect(el.querySelector('app-landed-cost-dialog')).not.toBeNull();
  });
});
