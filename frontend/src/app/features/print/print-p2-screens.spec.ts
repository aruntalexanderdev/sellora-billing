import type { Type } from '@angular/core';
import { provideChargeStubs } from '../purchases/purchases-testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { provideScopeStubs } from '../../shared/scope/scope-testing';
import { PurchasesService } from '../purchases/purchases.service';
import { PurchaseDetail } from '../purchases/purchase-detail/purchase-detail';
import { PurchaseReturnDetail } from '../purchases/purchase-returns/purchase-return-detail/purchase-return-detail';
import { SalesService } from '../sales/sales.service';
import { SalesReturnDetail } from '../sales/sales-returns/sales-return-detail/sales-return-detail';
import { PrintService } from './print.service';
import { PrintLauncher } from './print-launcher';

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
      { provide: PrintService, useValue: { options, pdf: vi.fn() } },
      { provide: PrintLauncher, useValue: { open: vi.fn() } },
      ...providers,
    ] as never[],
  });
  const f = TestBed.createComponent(cmp);
  f.detectChanges();
  const el = f.nativeElement as HTMLElement;
  const btn = el.querySelector('[data-testid="print-btn"]') as HTMLElement;
  expect(btn).not.toBeNull();
  (btn.querySelector('button') ?? btn).dispatchEvent(new Event('click'));
  f.detectChanges();
  f.detectChanges();
  return { el, options, printSpy };
}

const zeros = { taxableTotal: 0, taxTotal: 0, total: 0, originalTotal: 0, refundedAmount: 0, subtotal: 0, otherChargesTotal: 0, discountTotal: 0, grandTotal: 0, paidAmount: 0, dueAmount: 0,
  originalGrandTotal: 0, originalPaidAmount: 0, originalDueAmount: 0, returnedAmount: 0, originalReturnedAmount: 0, netTotal: 0, originalNetTotal: 0, originalRefundableAmount: 0 };
const header = { branchId: 'b', branchCode: 'B', branchName: 'Main', stockLocationId: 'l', stockLocationCode: 'L', stockLocationName: 'Loc' };

describe('P2 print dialogs (AC34)', () => {
  it('purchase detail opens the dialog for docType purchase and never calls window.print', () => {
    const purchase = {
      id: 'p1', purchaseNo: 'PUR-1', supplierName: 'Acme', purchaseDate: '2026-11-06', status: 'Completed', paymentStatus: 'Paid', currencyCode: 'INR', currencySymbol: '₹',
      baseCurrencyCode: 'INR', baseCurrencySymbol: '₹', currencyDecimalPrecision: 2, baseCurrencyDecimalPrecision: 2, exchangeRateToBase: 1, lines: [], payments: [], returns: [], ...zeros, ...header,
    };
    const { el, options, printSpy } = mount(PurchaseDetail, [...provideChargeStubs(), { provide: PurchasesService, useValue: { get: () => of(purchase) } }], 'p1');
    expect(options).toHaveBeenCalledWith('purchase', 'p1');
    expect(Array.from(el.querySelectorAll<HTMLOptionElement>('[data-testid="print-format"] option')).map((o) => o.value)).toEqual(['A4', 'A5']);
    expect(printSpy).not.toHaveBeenCalled();
    expect(Object.getOwnPropertyNames(PurchaseDetail.prototype)).not.toContain('print');
  });

  it('sales return detail opens the dialog for docType sales-return', () => {
    const ret = { id: 'r1', returnNo: 'SR-1', returnDate: '2026-11-06', salesInvoiceId: 's1', invoiceNo: 'INV-1', customerName: 'W', lines: [], refunds: [], ...zeros, ...header };
    const { options } = mount(SalesReturnDetail, [{ provide: SalesService, useValue: { getReturn: () => of(ret) } }], 'r1');
    expect(options).toHaveBeenCalledWith('sales-return', 'r1');
  });

  it('purchase return detail opens the dialog for docType purchase-return', () => {
    const ret = {
      id: 'r2', returnNo: 'PR-1', returnDate: '2026-11-06', purchaseOrderId: 'p1', purchaseNo: 'PUR-1', supplierName: 'A', currencyCode: 'INR', baseCurrencyCode: 'INR',
      currencySymbol: '₹', baseCurrencySymbol: '₹', currencyDecimalPrecision: 2, baseCurrencyDecimalPrecision: 2, lines: [], refunds: [], ...zeros, ...header,
    };
    const { options } = mount(PurchaseReturnDetail, [{ provide: PurchasesService, useValue: { getReturn: () => of(ret) } }], 'r2');
    expect(options).toHaveBeenCalledWith('purchase-return', 'r2');
  });
});
