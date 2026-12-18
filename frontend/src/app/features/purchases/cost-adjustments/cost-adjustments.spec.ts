import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { AuthService } from '../../../core/auth/auth.service';
import { CostAdjustmentsService } from '../cost-adjustments.service';
import { ReverseAdjustmentDialog } from '../landed-cost/reverse-adjustment-dialog';
import type { CostAdjustmentDetail as Detail } from '../purchase-charges.models';
import { CostAdjustmentDetail } from './cost-adjustment-detail';
import { CostAdjustmentList } from './cost-adjustment-list';

const detail = (over: Partial<Detail> = {}): Detail => ({
  id: 'a1', adjustmentNo: 'LC-1', kind: 'Charge', purchaseOrderId: 'p1', purchaseNo: 'PUR-1', adjustmentDate: '2026-12-10', reason: 'late', totalAmount: 100, capitalisedAmount: 60, varianceAmount: 40,
  reversesAdjustmentId: null, reversedAt: null, branchId: 'b1', createdByName: 'admin', createdAt: '2026-12-10T00:00:00Z', charges: [], lines: [], ...over,
});

describe('CostAdjustmentList', () => {
  it('loads a page and reloads from page 1 on a filter change', () => {
    const list = vi.fn((..._a: unknown[]) => of({ items: [detail()], total: 1, page: 1, pageSize: 20 }));
    TestBed.configureTestingModule({ providers: [provideRouter([]), { provide: CostAdjustmentsService, useValue: { list } }] });
    const f = TestBed.createComponent(CostAdjustmentList);
    f.detectChanges();
    expect((f.nativeElement as HTMLElement).querySelectorAll('[data-testid="adjustment-row"]')).toHaveLength(1);
    f.componentInstance.setKind('Reversal');
    expect(list).toHaveBeenLastCalledWith({ kind: 'Reversal', dateFrom: undefined, dateTo: undefined, page: 1, pageSize: 20 });
  });
});

describe('CostAdjustmentDetail', () => {
  function open(perms: string[], d: Detail) {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: CostAdjustmentsService, useValue: { get: () => of(d) } },
        { provide: AuthService, useValue: { hasPermission: (c: string) => perms.includes(c) } },
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 'a1' }) } } },
      ],
    });
    const f = TestBed.createComponent(CostAdjustmentDetail);
    f.detectChanges();
    return f.nativeElement as HTMLElement;
  }

  it('offers Reverse with Purchase.Cancel for an unreversed charge', () => {
    expect(open(['Purchase.Cancel'], detail()).querySelector('[data-testid="reverse-btn"]')).not.toBeNull();
  });
  it('hides Reverse without the permission, for reversed charges and for reversals', () => {
    expect(open([], detail()).querySelector('[data-testid="reverse-btn"]')).toBeNull();
    TestBed.resetTestingModule();
    expect(open(['Purchase.Cancel'], detail({ reversedAt: '2026-12-11T00:00:00Z' })).querySelector('[data-testid="reverse-btn"]')).toBeNull();
    TestBed.resetTestingModule();
    expect(open(['Purchase.Cancel'], detail({ kind: 'Reversal' })).querySelector('[data-testid="reverse-btn"]')).toBeNull();
  });
});

describe('ReverseAdjustmentDialog', () => {
  function dialog(reverse: () => unknown) {
    const fn = vi.fn((..._a: unknown[]) => reverse());
    TestBed.configureTestingModule({ providers: [{ provide: CostAdjustmentsService, useValue: { reverse: fn } }] });
    const f = TestBed.createComponent(ReverseAdjustmentDialog);
    f.componentRef.setInput('adjustmentId', 'a1');
    f.detectChanges();
    return { c: f.componentInstance, fn, f };
  }

  it('requires a reason, then reverses with it', () => {
    const { c, fn } = dialog(() => of(detail()));
    c.submit();
    expect(fn).not.toHaveBeenCalled();
    c.form.controls.reason.setValue(' wrong bill ');
    c.submit();
    expect(fn).toHaveBeenCalledWith('a1', { reason: 'wrong bill' });
  });

  it('shows the server message when it is already reversed', () => {
    const problem = { status: 400, title: 'This adjustment was already reversed.' };
    const { c } = dialog(() => throwError(() => new HttpErrorResponse({ status: 400, error: problem })));
    c.form.controls.reason.setValue('again');
    c.submit();
    expect(c.error()).toContain('already reversed');
  });

  it.each([403, 404])('shows a clear message when the reversal is refused with %i', (status) => {
    const { c } = dialog(() => throwError(() => new HttpErrorResponse({ status, error: {} })));
    c.form.controls.reason.setValue('again');
    c.submit();
    expect(c.error()).toBe("You can't reverse landed cost for this purchase's branch.");
  });
});
