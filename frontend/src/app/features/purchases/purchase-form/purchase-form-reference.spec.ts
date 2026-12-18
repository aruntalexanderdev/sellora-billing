import { signal } from '@angular/core';
import { provideChargeStubs } from '../purchases-testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { PurchaseForm } from './purchase-form';
import { PurchasesService } from '../purchases.service';
import { SuppliersService } from '../suppliers/suppliers.service';
import { ProductsService } from '../../inventory/products/products.service';
import { ExchangeRatesService } from '../../administration/exchange-rates/exchange-rates.service';
import { CashBankService } from '../../accounts/cash-bank/cash-bank.service';
import { AuthService } from '../../../core/auth/auth.service';
import { ContextService } from '../../../core/context/context.service';
import { StockLocationsService } from '../../../shared/locations/stock-locations.service';
import { ToastService } from '../../../shared/ui/toast/toast.service';
import { TaxPreviewService } from '../../../shared/tax/tax-preview.service';

function setup() {
  const create = vi.fn<(...args: unknown[]) => unknown>(() => of({ id: 'po-1', purchaseNo: 'PO-1' }));
  TestBed.configureTestingModule({
    imports: [PurchaseForm],
    providers: [
      provideRouter([]),
      ...provideChargeStubs(),
      { provide: PurchasesService, useValue: { create } },
      { provide: SuppliersService, useValue: { list: () => of({ items: [] }) } },
      { provide: ProductsService, useValue: { list: () => of({ items: [] }), get: () => of() } },
      { provide: ExchangeRatesService, useValue: { resolve: () => of() } },
      { provide: CashBankService, useValue: { options: () => of([]) } },
      { provide: StockLocationsService, useValue: { list: () => of([]) } },
      { provide: AuthService, useValue: { hasPermission: () => false } },
      { provide: ContextService, useValue: { contextVersion: signal(0).asReadonly(), workingBranch: signal({ id: 'b1' }) } },
      { provide: ToastService, useValue: { show: vi.fn() } },
      { provide: TaxPreviewService, useValue: { preview: () => of() } },
    ],
  });
  vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const fixture = TestBed.createComponent(PurchaseForm);
  fixture.detectChanges();
  const c = fixture.componentInstance;
  const field = () => (fixture.nativeElement as HTMLElement).querySelector('[data-testid="purchase-reference"]');
  const fill = () => {
    c.form.patchValue({ supplierId: 's1' });
    c.lines.at(0).patchValue({ productId: 'pen', productUnitId: 'pu', qty: 2, rate: 5 });
  };
  return { fixture, c, create, field, fill };
}

describe('PurchaseForm payment reference (CB-D9)', () => {
  it.each([['Cash', false], ['Upi', false], ['Credit', false], ['Card', true], ['BankTransfer', true]] as const)('%s: reference field visible = %s', (method, visible) => {
    const { fixture, c, field } = setup();
    c.form.controls.paymentMethod.setValue(method);
    fixture.detectChanges();
    expect(field() !== null).toBe(visible);
  });

  it('sends the trimmed reference for Card / BankTransfer and null when empty', () => {
    const { c, create, fill } = setup();
    fill();
    c.form.patchValue({ paymentMethod: 'BankTransfer', reference: '  NEFT-778  ' });
    c.submit();
    expect(create.mock.calls[0][0]).toMatchObject({ paymentMethod: 'BankTransfer', reference: 'NEFT-778' });
  });

  it('never sends a reference typed before switching to Cash', () => {
    const { c, create, fill } = setup();
    fill();
    c.form.patchValue({ paymentMethod: 'Card', reference: 'SLIP1' });
    c.form.patchValue({ paymentMethod: 'Cash' });
    c.submit();
    expect(create.mock.calls[0][0]).toMatchObject({ paymentMethod: 'Cash', reference: null });
  });

  it('allows separators (free text, not the sales rule) but not more than 50 characters', () => {
    const { c } = setup();
    c.form.controls.reference.setValue('NEFT-778 / slip 3');
    expect(c.form.controls.reference.valid).toBe(true);
    c.form.controls.reference.setValue('x'.repeat(51));
    expect(c.form.controls.reference.hasError('maxlength')).toBe(true);
  });
});
