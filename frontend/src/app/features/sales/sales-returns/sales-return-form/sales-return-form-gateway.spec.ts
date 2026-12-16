import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import type { GatewayPayment, GatewayRefund } from '../../../../shared/payments/gateway.models';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { CashBankService } from '../../../accounts/cash-bank/cash-bank.service';
import { GatewaySalesService } from '../../gateway-sales.service';
import { SalesService } from '../../sales.service';
import type { SalesInvoiceDetail, SalesInvoiceLine } from '../../sales.models';
import { SalesReturnForm } from './sales-return-form';

const LINE = {
  id: 'l1', productId: 'pen', productName: 'Pen', productUnitId: 'pu', unitLabel: 'Piece', unitCode: 'pc', conversionFactorToBase: 1, unitDecimalPlaces: 0, qty: 3, baseQty: 3,
  baseUnitLabel: 'pc', baseUnitDecimalPlaces: 0, unitPrice: 100, listUnitPrice: 100, priceOverridden: false, taxRatePercent: 0, discount: 0, taxableValue: 300, taxAmount: 0, lineTotal: 300,
  costOfGoodsSold: 0, returnedBaseQty: 0, returnableBaseQty: 3, batchConsumptions: [],
  returnUnits: [{ productUnitId: 'pu', unitCode: 'pc', displayName: 'pc', decimalPlaces: 0, conversionFactorToBase: 1, isLineUnit: true, maxQty: 3 }],
} as unknown as SalesInvoiceLine;
const gp = (over: Partial<GatewayPayment> = {}): GatewayPayment => ({
  id: 'g1', providerPaymentId: 'pay_ABC', method: 'Upi', amount: 300, applied: 300, excess: 0, refunded: 0, refundable: 300, utr: null, reviewStatus: 'None', matched: false, paidAt: '2026-12-15T10:00:00Z', ...over,
});

function setup(payments: GatewayPayment[], createResult: unknown = { id: 'r1', returnNo: 'SR-1' }) {
  const createReturn = vi.fn<(...a: unknown[]) => unknown>(() => of(createResult));
  const invoice = { id: 'inv', invoiceNo: 'INV-1', customerName: 'Asha', invoiceDate: '2026-12-01', paymentMethod: 'Upi', paidAmount: 300, netTotal: 300, lines: [LINE] } as unknown as SalesInvoiceDetail;
  const toast = { show: vi.fn(), error: vi.fn() };
  TestBed.configureTestingModule({
    imports: [SalesReturnForm],
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 'inv' }) } } },
      { provide: SalesService, useValue: { get: () => of(invoice), createReturn } },
      { provide: GatewaySalesService, useValue: { gatewayPayments: () => of(payments) } },
      { provide: CashBankService, useValue: { options: () => of([{ id: 'bank1', name: 'HDFC', kind: 'Bank', branchId: null }]) } },
      { provide: ToastService, useValue: toast },
    ],
  });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const f = TestBed.createComponent(SalesReturnForm);
  f.detectChanges();
  const c = f.componentInstance;
  c.setQty('l1', '3');
  c.toggleRefund(true);
  f.detectChanges();
  return { f, c, createReturn, navigate, toast, el: f.nativeElement as HTMLElement };
}

describe('SalesReturnForm refund through the gateway (PG-D26)', () => {
  it('defaults the refund to the original gateway payment and hides method / account / reference', () => {
    const { c, el } = setup([gp()]);
    expect(c.refundVia()).toBe('g1');
    expect(el.querySelector('[data-testid="return-refund-via-select"]')).not.toBeNull();
    expect(el.querySelector('[data-testid="return-refund-via-hint"]')).not.toBeNull();
    expect(el.querySelector('[data-testid="return-refund-account"]')).toBeNull();
    expect(el.querySelector('[data-testid="return-refund-reference"]')).toBeNull();
  });

  it('sends the gateway payment id with the refund and no account', () => {
    const { c, createReturn } = setup([gp()]);
    c.submit();
    const body = createReturn.mock.calls[0][0] as { refund: Record<string, unknown> };
    expect(body.refund).toEqual({ amount: 300, paymentMethod: 'Upi', gatewayPaymentId: 'g1' });
  });

  it('caps the refund at what is left on the gateway payment', () => {
    const { c, createReturn } = setup([gp({ refundable: 120 })]);
    expect(c.refundForm.controls.amount.value).toBe(120);
    c.refundForm.patchValue({ amount: 300 });
    c.submit();
    expect(createReturn).not.toHaveBeenCalled();
    expect(c.error()).toContain('no more than');
  });

  it('lets the user choose another method, which sends the usual refund', () => {
    const { c, createReturn } = setup([gp()]);
    c.setRefundVia('');
    c.refundForm.patchValue({ paymentMethod: 'Cash', accountId: '' });
    c.submit();
    expect((createReturn.mock.calls[0][0] as { refund: Record<string, unknown> }).refund).toMatchObject({ paymentMethod: 'Cash', accountId: null });
    expect((createReturn.mock.calls[0][0] as { refund: Record<string, unknown> }).refund).not.toHaveProperty('gatewayPaymentId');
  });

  it('keeps the usual form when the sale has no gateway payment', () => {
    const { c, el } = setup([]);
    expect(c.refundVia()).toBe('');
    expect(el.querySelector('[data-testid="return-refund-via-select"]')).toBeNull();
    expect(el.querySelector('[data-testid="return-refund-account"]')).not.toBeNull();
  });

  it('shows the gateway refund error and passes it to the return detail through the router state', () => {
    const created = { id: 'r1', returnNo: 'SR-1', gatewayRefundError: 'The gateway is not reachable.', gatewayRefund: null };
    const { c, navigate, toast } = setup([gp()], created);
    c.submit();
    expect(toast.error).toHaveBeenCalledWith(expect.stringContaining('The gateway is not reachable.'));
    expect(navigate).toHaveBeenCalledWith(['/sales/returns', 'r1'], { state: { gatewayRefund: null, gatewayRefundError: 'The gateway is not reachable.' } });
  });

  it('flags a Failed gateway refund so the user can retry it from the sale', () => {
    const failed = { id: 'g-r1', status: 'Failed', failureMessage: 'Rejected by the gateway.' } as GatewayRefund;
    const { c, toast, navigate } = setup([gp()], { id: 'r1', returnNo: 'SR-1', gatewayRefund: failed });
    c.submit();
    expect(toast.error).toHaveBeenCalledWith('Rejected by the gateway.');
    expect(navigate).toHaveBeenCalledWith(['/sales/returns', 'r1'], { state: { gatewayRefund: failed, gatewayRefundError: null } });
  });
});
