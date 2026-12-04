import type { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { ContextService } from '../../core/context/context.service';
import { provideScopeStubs } from '../../shared/scope/scope-testing';
import { ConfirmDialogService } from '../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ToastService } from '../../shared/ui/toast/toast.service';
import { ExpensesService } from '../accounts/expenses/expenses.service';
import { ExpenseDetail } from '../accounts/expenses/expense-detail/expense-detail';
import { ConsignmentDetailPage } from '../inventory/consignments/consignment-detail/consignment-detail';
import { ConsignmentsService } from '../inventory/consignments/consignments.service';
import { SendBacksPage } from '../inventory/send-backs/send-backs-page/send-backs-page';
import { SendBacksService } from '../inventory/send-backs/send-backs.service';
import { shipment } from '../inventory/shipments/shipment-fixtures';
import { ShipmentDetail } from '../inventory/shipments/shipment-detail/shipment-detail';
import { ShipmentsService } from '../inventory/shipments/shipments.service';
import { StockAdjustmentDetail } from '../inventory/stock-adjustments/stock-adjustment-detail/stock-adjustment-detail';
import { StockAdjustmentsService } from '../inventory/stock-adjustments/stock-adjustments.service';
import { ProductUnitsLookup } from '../inventory/stock-transfers/product-units-lookup';
import { StockTransferDetail } from '../inventory/stock-transfers/stock-transfer-detail/stock-transfer-detail';
import { StockTransfersService } from '../inventory/stock-transfers/stock-transfers.service';
import { transfer } from '../inventory/stock-transfers/test-fixtures';
import { PrintLauncher } from './print-launcher';
import { PrintService } from './print.service';

const OPTIONS = { allowedFormats: ['A4', 'A5'], defaultFormat: 'A4', copies: 1, nextCopyNo: 1 };

function mount<T>(cmp: Type<T>, providers: unknown[], id: string) {
  const options = vi.fn(() => of(OPTIONS));
  const printSpy = vi.spyOn(window, 'print').mockImplementation(() => undefined);
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      ...provideScopeStubs(),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id }), queryParamMap: convertToParamMap({}) } } },
      { provide: AuthService, useValue: { hasPermission: () => false } },
      { provide: ConfirmDialogService, useValue: { ask: vi.fn() } },
      { provide: ToastService, useValue: { show: vi.fn() } },
      { provide: ProductUnitsLookup, useValue: { units: () => of([]) } },
      { provide: PrintService, useValue: { options, pdf: vi.fn() } },
      { provide: PrintLauncher, useValue: { open: vi.fn() } },
      ...providers,
    ] as never[],
  });
  const f = TestBed.createComponent(cmp);
  f.detectChanges();
  const el = f.nativeElement as HTMLElement;
  const click = (testid: string) => {
    const btn = el.querySelector(`[data-testid="${testid}"]`) as HTMLElement | null;
    expect(btn).not.toBeNull();
    (btn!.querySelector('button') ?? btn!).dispatchEvent(new Event('click'));
    f.detectChanges();
    f.detectChanges();
  };
  return { f, el, options, printSpy, click };
}

const ctxStub = { provide: ContextService, useValue: { canCompanyView: () => false, hasPermission: () => false, companyViewActive: () => false, contextVersion: () => 0, accessScope: () => 'AssignedBranches', allowedBranches: () => [], workingBranch: () => null, companyPermissions: () => new Set<string>(), setCompanyView: () => undefined } };
const formats = (el: HTMLElement) => Array.from(el.querySelectorAll<HTMLOptionElement>('[data-testid="print-format"] option')).map((o) => o.value);
const loc = (id: string, name: string) => ({ id, code: id.toUpperCase(), name, type: 'BranchStore' });
const consignmentDetail = (status: string) => ({
  id: 'c1', consignmentNo: 'CON-0001', status, direction: 'outgoing', shipmentId: 's1', shipmentNo: 'SHP-0001', shipmentStatus: 'Dispatched',
  transportMode: 'Road', transportVia: 'OwnFleet', providerName: null, transportReference: null, plannedDispatchDate: null,
  source: loc('store', 'Main Store'), destination: loc('van', 'Van 1'), destinationBranch: { id: 'b2', code: 'B2', name: 'Branch 2' },
  leg: null, loadedAt: null, dispatchedAt: '2026-11-16T10:00:00Z', receiptCount: 0, lines: [], dispositionCount: 0, hasOpenDiscrepancy: false,
});
const sendBack = {
  id: 'sb1', consignmentId: 'c1', consignmentNo: 'CON-1', sequence: 1, status: 'InTransit', direction: 'returning', returnShipmentId: 'r1', returnShipmentNo: 'SHP-9',
  vehicleLabel: 'VAN-1', warehouse: loc('main', 'main'), branch: loc('blr', 'blr'), notes: null, created: { userId: 'u', userName: 'x', at: '2026-12-01T09:00:00Z' },
  dispatchedAt: null, received: null, cancelled: null, lines: [],
};

describe('P3 print dialogs (AC40 frontend)', () => {
  it('stock transfer detail opens the dialog for docType stock-transfer', () => {
    const t = transfer('Dispatched');
    const { options, printSpy, click, el } = mount(StockTransferDetail, [{ provide: StockTransfersService, useValue: { get: () => of(t), history: () => of([]) } }], t.id);
    click('print-btn');
    expect(options).toHaveBeenCalledWith('stock-transfer', t.id);
    expect(formats(el)).toEqual(['A4', 'A5']);
    expect(printSpy).not.toHaveBeenCalled();
  });

  it('shipment detail opens the dialog for docType shipment', () => {
    const s = shipment('Dispatched');
    const { options, click } = mount(ShipmentDetail, [{ provide: ShipmentsService, useValue: { get: () => of(s), eligibleVehicles: () => of([]) } }], s.id);
    click('print-btn');
    expect(options).toHaveBeenCalledWith('shipment', s.id);
  });

  it('consignment detail prints the consignment and each send-back row', () => {
    const svc = { get: () => of(consignmentDetail('InTransit')), receipts: () => of([]), sendBacks: () => of([sendBack]) };
    const { options, click } = mount(ConsignmentDetailPage, [{ provide: ConsignmentsService, useValue: svc }, { provide: ShipmentsService, useValue: {} }, ctxStub], 'c1');
    click('print-btn');
    expect(options).toHaveBeenCalledWith('consignment', 'c1');
  });

  it('consignment detail send-back row prints docType send-back', () => {
    const svc = { get: () => of(consignmentDetail('InTransit')), receipts: () => of([]), sendBacks: () => of([sendBack]) };
    const { options, click } = mount(ConsignmentDetailPage, [{ provide: ConsignmentsService, useValue: svc }, { provide: ShipmentsService, useValue: {} }, ctxStub], 'c1');
    click('print-send-back-1');
    expect(options).toHaveBeenCalledWith('send-back', 'sb1');
  });

  it('a cancelled consignment has no Print button', () => {
    const svc = { get: () => of(consignmentDetail('Cancelled')), receipts: () => of([]), sendBacks: () => of([]) };
    const { el } = mount(ConsignmentDetailPage, [{ provide: ConsignmentsService, useValue: svc }, { provide: ShipmentsService, useValue: {} }, ctxStub], 'c1');
    expect(el.querySelector('[data-testid="print-btn"]')).toBeNull();
  });

  it('send-backs page row action opens the dialog for docType send-back', () => {
    const { options, click, el } = mount(SendBacksPage, [{ provide: SendBacksService, useValue: { list: () => of([sendBack]) } }, ctxStub], 'x');
    click('print-btn');
    expect(options).toHaveBeenCalledWith('send-back', 'sb1');
    expect(el.querySelector('app-print-dialog')).not.toBeNull();
  });

  it('stock adjustment detail opens the dialog for docType stock-adjustment', () => {
    const a = { id: 'adj-1', adjustmentNo: 'ADJ-1', createdAt: '2026-11-06T10:00:00Z', productId: 'p', productName: 'Pen', sku: 'P', type: 'Damage', direction: 'Decrease', enteredQuantity: 1,
      productUnitId: 'u', unitCode: 'pc', unitDisplayName: 'Piece', conversionFactorToBase: 1, enteredDecimalPlaces: 0, quantityBaseUnits: 1, baseUnitCode: 'pc', baseDecimalPlaces: 0,
      enteredUnitCost: null, unitCost: null, reason: null, beforeQty: 2, afterQty: 1, userName: 'r', batches: [], branchId: 'b', branchCode: 'B', branchName: 'Main',
      stockLocationId: 'l', stockLocationCode: 'L', stockLocationName: 'Loc' };
    const { options, click } = mount(StockAdjustmentDetail, [{ provide: StockAdjustmentsService, useValue: { get: () => of(a) } }], 'adj-1');
    click('print-btn');
    expect(options).toHaveBeenCalledWith('stock-adjustment', 'adj-1');
  });

  it('expense detail opens the dialog for docType expense', () => {
    const e = { id: 'e1', expenseNo: 'EXP-1', expenseDate: '2026-11-01', categoryId: 'c', categoryName: 'Rent', currencyId: 'inr', currencyCode: 'INR', currencySymbol: '₹',
      currencyDecimalPrecision: 2, amount: 100, exchangeRateToBase: 1, baseAmount: 100, baseCurrencyCode: 'INR', baseCurrencySymbol: '₹', baseCurrencyDecimalPrecision: 2,
      paymentMethod: 'Cash', reference: null, notes: null, status: 'Active', createdByName: 'R', createdAt: '2026-11-01T10:00:00Z', updatedAt: null, cancelledAt: null,
      cancelledByName: null, cancellationReason: null, branchId: 'b', branchCode: 'B', branchName: 'Main' };
    const { options, click } = mount(ExpenseDetail, [{ provide: ExpensesService, useValue: { get: () => of(e), categories: () => of([]) } }], 'e1');
    click('print-btn');
    expect(options).toHaveBeenCalledWith('expense', 'e1');
  });
});
