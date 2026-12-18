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
import type { PurchaseProduct } from '../purchases.models';

const unit = (id: string, factor: number, mrp: number | null) => ({
  id, unitCode: id, displayName: id, decimalPlaces: 0, conversionFactorToBase: factor, isBaseUnit: factor === 1, isPurchasable: true,
  isDefaultPurchaseUnit: false, sortOrder: factor, isActive: true, mrp,
});
const PRODUCT = { id: 'pen', units: [unit('pc', 1, 12), unit('box', 10, 120), unit('ctn', 100, null)] } as unknown as PurchaseProduct;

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
  const c = TestBed.createComponent(PurchaseForm).componentInstance;
  (c as unknown as { productCache: { set(v: Map<string, PurchaseProduct>): void } }).productCache.set(new Map([['pen', PRODUCT]]));
  return { c, create };
}

describe('PurchaseForm line MRP (R3a)', () => {
  it('defaults the line MRP from the selected unit master MRP and resets it when the unit changes (AC-3)', () => {
    const { c } = setup();
    c.addLine();
    const row = c.lines.at(0);
    row.patchValue({ productId: 'pen', productUnitId: 'box' });
    expect(row.controls.mrp.value).toBe(120);
    row.patchValue({ productUnitId: 'pc' });
    expect(row.controls.mrp.value).toBe(12);
    row.patchValue({ productUnitId: 'ctn' });
    expect(row.controls.mrp.value).toBeNull();
  });

  it('keeps an edited MRP and sends it per purchase unit; null when blank', () => {
    const { c, create } = setup();
    c.addLine();
    c.form.patchValue({ supplierId: 's1' });
    const row = c.lines.at(0);
    row.patchValue({ productId: 'pen', productUnitId: 'box', qty: 2, rate: 5 });
    row.controls.mrp.setValue(110);
    c.submit();
    expect((create.mock.calls[0][0] as { lines: { mrp: number | null }[] }).lines[0].mrp).toBe(110);
  });

  it('rejects a zero MRP or one with more than 4 decimals', () => {
    const { c } = setup();
    c.addLine();
    const mrp = c.lines.at(0).controls.mrp;
    mrp.setValue(0);
    expect(c.mrpError(mrp)).toBe('MRP must be greater than zero.');
    mrp.setValue(1.00001);
    expect(c.mrpError(mrp)).toBe('MRP can have at most 4 decimal places.');
    mrp.setValue(null);
    expect(c.mrpError(mrp)).toBeNull();
  });
});
