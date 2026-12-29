import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { Subject, map, of, throwError, type Observable } from 'rxjs';
import { Pos } from './pos';
import { SalesService } from '../sales.service';
import { CustomersService } from '../customers/customers.service';
import { PriceLevelsService } from '../../../shared/pricing/price-levels';
import { CashBankService } from '../../accounts/cash-bank/cash-bank.service';
import { AuthService } from '../../../core/auth/auth.service';
import { ContextService } from '../../../core/context/context.service';
import { ConfirmDialogService } from '../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { StockLocationsService } from '../../../shared/locations/stock-locations.service';
import type { StockLocation } from '../../../shared/locations/locations.models';
import type { AccountOption } from '../../accounts/cash-bank/cash-bank.models';
import { Component, input, output, signal } from '@angular/core';
import { UpiQrDialog } from '../upi-qr-dialog/upi-qr-dialog';
import { GatewayAvailabilityService } from '../../../shared/payments/gateway-availability.service';
import { GATEWAY_UNAVAILABLE, type GatewayAvailability } from '../../../shared/payments/gateway.models';
import type { SalesInvoiceDetail } from '../sales.models';
import { ToastService } from '../../../shared/ui/toast/toast.service';
import { PrintLauncher } from '../../print/print-launcher';
import type { SaleCatalogProduct, SaleCatalogUnit, SalePreview, SalePreviewRequest } from '../sales.models';
import { PREVIEW_DEBOUNCE_MS } from '../../../shared/tax/tax-preview.service';
import type { TaxDocumentPreview, TaxPreviewLine, TaxRowView } from '../../../shared/tax/tax-preview.models';

const unit = (over: Partial<SaleCatalogUnit>): SaleCatalogUnit => ({
  productUnitId: 'pu-pc', unitId: 'pc', unitCode: 'pc', displayName: 'Piece', conversionFactorToBase: 1, decimalPlaces: 0,
  isBaseUnit: true, isDefault: false, currentPrice: 10, barcode: null, ...over,
});

const PEN: SaleCatalogProduct = {
  productId: 'pen', sku: 'PEN-1', name: 'Pen', category: null, baseUnitLabel: 'pc', quantityOnHand: 500, taxRatePercent: 0,
  units: [
    unit({ barcode: '111' }),
    unit({ productUnitId: 'pu-box', unitId: 'box', unitCode: 'box', displayName: 'Box', conversionFactorToBase: 10, isBaseUnit: false, isDefault: true, currentPrice: 90, barcode: '222' }),
    unit({ productUnitId: 'pu-ctn', unitId: 'ctn', unitCode: 'ctn', displayName: 'Carton', conversionFactorToBase: 100, isBaseUnit: false, currentPrice: null, barcode: '333' }),
  ],
};
const RICE: SaleCatalogProduct = {
  productId: 'rice', sku: 'RICE', name: 'Rice', category: null, baseUnitLabel: 'kg', quantityOnHand: 50, taxRatePercent: 0,
  units: [unit({ productUnitId: 'pu-kg', unitId: 'kg', unitCode: 'kg', displayName: 'Kg', decimalPlaces: 3, isDefault: true, currentPrice: 60 })],
};

const loc = (id: string, type: StockLocation['locationType'], name: string): StockLocation => ({
  id, code: id.toUpperCase(), name, locationType: type, branchId: 'b1', branchCode: 'MAIN', branchName: 'Main', isActive: true,
  canSell: true, canReceivePurchase: true, isSystemManaged: false,
});
const STORE = loc('store', 'BranchStore', 'Main Store');
const VAN = loc('van', 'Vehicle', 'Van 1');

/** A server preview for a request: no tax (or `rate` percent as one GST-like row), exclusive prices, 2 decimals. */
export function previewFor(r: SalePreviewRequest, opts: { rate?: number; inclusive?: boolean; billDiscount?: number; sameRow?: boolean; place?: 'IntraState' | 'InterState' } = {}): TaxDocumentPreview {
  const rate = opts.rate ?? 0;
  const lines = r.lines.map((l, index) => {
    const gross = Math.round((l.qty * l.unitPrice) * 100) / 100;
    const taxable = Math.round((gross - l.discount) * 100) / 100;
    const tax = opts.inclusive ? Math.round((taxable - taxable / (1 + rate / 100)) * 100) / 100 : Math.round(taxable * rate) / 100;
    const base = opts.inclusive ? taxable - tax : taxable;
    const rows: TaxRowView[] = rate > 0
      ? [{ code: 'CGST', kind: 'Cgst', method: 'Percent', ratePercent: rate / 2, amountPerBaseUnit: null, baseAmount: base, taxAmount: tax / 2 },
         { code: 'SGST', kind: 'Sgst', method: 'Percent', ratePercent: rate / 2, amountPerBaseUnit: null, baseAmount: base, taxAmount: tax / 2 }]
      : [];
    return {
      index: opts.sameRow ? 0 : index, productId: l.productId, productName: 'x', productUnitId: l.productUnitId, unitCode: 'pc', baseQty: l.qty, profileName: `GST ${rate}%`, hsnCode: '4820',
      priceIncludesTax: !!opts.inclusive, gross, lineDiscount: l.discount, taxable: base, taxRatePercent: rate, taxTotal: tax, lineTotal: opts.inclusive ? taxable : base + tax, rows,
    } as unknown as TaxPreviewLine;
  });
  const sum = (f: (l: TaxPreviewLine) => number) => Math.round(lines.reduce((s, l) => s + f(l), 0) * 100) / 100;
  return {
    direction: 'Sale', placeOfSupply: opts.place ?? 'IntraState', regime: 'Gst', precision: 2, subtotal: sum((l) => l.gross), discountTotal: sum((l) => l.lineDiscount) + (opts.billDiscount ?? 0),
    chargesTotal: r.billCharges ?? 0, taxableTotal: sum((l) => l.taxable), taxTotal: sum((l) => l.taxTotal), grandTotal: sum((l) => l.lineTotal) + (r.billCharges ?? 0),
    billDiscountAmount: opts.billDiscount ?? 0, effectiveBillDiscountPercent: 0, lines, warnings: [],
  } as unknown as TaxDocumentPreview;
}

/** Stand-in for the QR dialog (its own spec covers it): same selector, inputs and outputs, so the POS wiring is real. */
@Component({ selector: 'app-upi-qr-dialog', standalone: true, template: '' })
class StubQrDialog {
  readonly invoiceId = input.required<string>();
  readonly accountId = input.required<string>();
  readonly amount = input.required<number>();
  readonly expectedDue = input<number | null>(null);
  readonly useGateway = input(false);
  readonly confirmed = output<SalesInvoiceDetail>();
  readonly closed = output<boolean>();
}

/** Availability stand-in: `current` is what the POS reads; `load` is what ngOnInit calls. */
function gatewayAvailability(patch?: Partial<GatewayAvailability>) {
  const current = signal<GatewayAvailability>({ ...GATEWAY_UNAVAILABLE, ...(patch ?? {}) });
  return { current, load: () => of(current()) };
}

let settle: () => void = () => undefined;
beforeEach(() => vi.useFakeTimers());
afterEach(() => vi.useRealTimers());

function setup(opts: {
  permissions?: string[]; lookup?: (code: string) => unknown; create?: () => unknown;
  locations?: StockLocation[]; accounts?: AccountOption[]; confirm?: boolean; query?: Record<string, string>;
  preview?: (r: SalePreviewRequest) => unknown; sale?: (tax: TaxDocumentPreview) => Partial<SalePreview>; rate?: number; printOpen?: () => boolean;
  gateway?: Partial<GatewayAvailability>; customers?: unknown[]; products?: SaleCatalogProduct[];
} = {}) {
  const permissions = opts.permissions ?? [];
  const toast = { show: vi.fn(), error: vi.fn(), warning: vi.fn(), info: vi.fn() };
  const lookupBarcode = vi.fn(opts.lookup ?? (() => throwError(() => new HttpErrorResponse({ status: 404 }))));
  const create = vi.fn<(...args: unknown[]) => unknown>(opts.create ?? (() => of({ id: 'inv-1', invoiceNo: 'INV-1' })));
  const catalog = vi.fn((..._args: unknown[]) => of(opts.products ?? [PEN, RICE]));
  const ask = vi.fn(() => Promise.resolve(opts.confirm ?? true));
  const printOpen = vi.fn(opts.printOpen ?? (() => true));
  const reservedTab = { closed: false } as unknown as Window;
  const printReserve = vi.fn(() => reservedTab);
  const printRelease = vi.fn();
  const preview = vi.fn<(r: SalePreviewRequest) => unknown>(opts.preview ?? ((r) => of(previewFor(r, { rate: opts.rate }))));
  TestBed.configureTestingModule({
    imports: [Pos],
    providers: [
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap(opts.query ?? {}) } } },
      { provide: SalesService, useValue: { catalog, lookupBarcode, create, preview: (r: SalePreviewRequest) => (preview(r) as Observable<TaxDocumentPreview>).pipe(map((tax) => ({ tax, lines: [], ...opts.sale?.(tax) }))) } },
      { provide: StockLocationsService, useValue: { list: () => of(opts.locations ?? []) } },
      { provide: ContextService, useValue: { contextVersion: signal(0).asReadonly(), workingBranch: signal({ id: 'b1' }) } },
      { provide: ConfirmDialogService, useValue: { ask } },
      { provide: CustomersService, useValue: { list: () => of({ items: opts.customers ?? [{ id: 'c1', name: 'Walk-in', isActive: true, isWalkIn: true }] }) } },
      { provide: PriceLevelsService, useValue: { list: () => of([{ code: 'Retail', name: 'Retail', sortOrder: 0 }, { code: 'Wholesale', name: 'Wholesale', sortOrder: 1 }, { code: 'Special', name: 'Special', sortOrder: 2 }]) } },
      { provide: CashBankService, useValue: { options: () => of(opts.accounts ?? []) } },
      { provide: AuthService, useValue: { hasPermission: (c: string) => permissions.includes(c) } },
      { provide: ToastService, useValue: toast },
      { provide: PrintLauncher, useValue: { open: printOpen, reserve: printReserve, release: printRelease } },
      { provide: GatewayAvailabilityService, useValue: gatewayAvailability(opts.gateway) },
    ],
  });
  TestBed.overrideComponent(Pos, { remove: { imports: [UpiQrDialog] }, add: { imports: [StubQrDialog] } });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const fixture = TestBed.createComponent(Pos);
  fixture.detectChanges();
  const component = fixture.componentInstance;
  const el: HTMLElement = fixture.nativeElement;
  const scan = (code: string) => {
    component.productQuery.set(code);
    component.scan();
    fixture.detectChanges();
  };
  settle = () => {
    fixture.detectChanges();
    vi.advanceTimersByTime(PREVIEW_DEBOUNCE_MS);
    fixture.detectChanges();
  };
  return { fixture, component, el, toast, lookupBarcode, create, scan, catalog, ask, preview, settle, navigate, printOpen, printReserve, printRelease, reservedTab };
}

const sentLine = (create: { mock: { calls: unknown[][] } }) =>
  (create.mock.calls[0][0] as { lines: Record<string, unknown>[] }).lines[0];

const hit = (product: SaleCatalogProduct, productUnitId: string) => () => of({ product, productUnitId });

describe('POS barcode scanning', () => {
  it('adds a line in the scanned unit with its list price', () => {
    const { component, scan } = setup({ lookup: hit(PEN, 'pu-box') });
    scan('222');
    expect(component.lines.length).toBe(1);
    const row = component.lines.at(0).getRawValue();
    expect(row).toMatchObject({ productId: 'pen', productUnitId: 'pu-box', qty: 1, unitPrice: 90 });
    expect(component.productQuery()).toBe('');
  });

  it('increments the quantity on a repeat scan of the same unit and adds a line for another unit', () => {
    let target = 'pu-box';
    const { component, scan } = setup({ lookup: () => of({ product: PEN, productUnitId: target }) });
    scan('222');
    scan('222');
    expect(component.lines.length).toBe(1);
    expect(component.lines.at(0).controls.qty.value).toBe(2);
    target = 'pu-pc';
    scan('111');
    expect(component.lines.length).toBe(2);
  });

  it('refuses an unpriced unit with a toast and adds nothing', () => {
    const { component, toast, scan } = setup({ lookup: hit(PEN, 'pu-ctn') });
    scan('333');
    expect(component.lines.length).toBe(0);
    expect(toast.show).toHaveBeenCalledWith('Pen Carton has no price — set it in Pricing.');
  });

  it('toasts "not found" on a 404', () => {
    const { component, toast, scan } = setup();
    scan('2012345678905');
    expect(component.lines.length).toBe(0);
    expect(toast.error).toHaveBeenCalledWith('No sellable item found for barcode 2012345678905.');
  });
});

describe('POS pricing and units', () => {
  it('makes price and discount read-only without Sales.PriceOverride and sends overridePrice false', () => {
    const { component, fixture, el, create } = setup({ lookup: hit(PEN, 'pu-box') });
    component.addToCart(PEN);
    fixture.detectChanges();
    expect(el.querySelector<HTMLInputElement>('[data-testid="line-price"]')!.readOnly).toBe(true);
    expect(el.querySelector<HTMLInputElement>('[data-testid="line-discount"]')!.readOnly).toBe(true);
    settle(); component.submit();
    expect(sentLine(create)).toMatchObject({ productUnitId: 'pu-box', unitPrice: 90, discount: 0, overridePrice: false });
  });

  it('blocks completion when a price or discount was changed without the permission', () => {
    const { component } = setup();
    component.addToCart(PEN);
    component.lines.at(0).controls.discount.setValue(5);
    expect(component.completeSaleDisabledReason()).toContain('Fix the highlighted items');
  });

  it('sends overridePrice true with the permission when the price differs, and shows the list price', () => {
    const { component, fixture, el, create } = setup({ permissions: ['Sales.PriceOverride'] });
    component.addToCart(PEN);
    component.lines.at(0).controls.unitPrice.setValue(80);
    fixture.detectChanges();
    expect(el.querySelector<HTMLInputElement>('[data-testid="line-price"]')!.readOnly).toBe(false);
    expect(el.querySelector('[data-testid="line-list-price"]')?.textContent).toContain('90.00');
    settle(); component.submit();
    expect(sentLine(create)).toMatchObject({ unitPrice: 80, overridePrice: true });
  });

  it('resets the price and the override when the unit changes', () => {
    const { component } = setup({ permissions: ['Sales.PriceOverride'] });
    component.addToCart(PEN);
    const row = component.lines.at(0);
    row.controls.unitPrice.setValue(80);
    row.controls.productUnitId.setValue('pu-pc');
    component.onUnitChange(row);
    expect(row.controls.unitPrice.value).toBe(10);
    expect(component.isOverride(row)).toBe(false);
  });

  it('marks a manually selected unpriced unit as a blocking line error', () => {
    const { component } = setup();
    component.addToCart(PEN);
    const row = component.lines.at(0);
    row.controls.productUnitId.setValue('pu-ctn');
    component.onUnitChange(row);
    expect(component.lineErrors()[0]).toContain('has no price');
    expect(component.completeSaleDisabledReason()).toBeTruthy();
  });

  it('derives the quantity step and validators from the selected unit', () => {
    const { component } = setup();
    component.addToCart(RICE);
    component.addToCart(PEN);
    const [kg, pen] = [component.lines.at(0), component.lines.at(1)];
    expect(component.stepFor(kg)).toBe('0.001');
    expect(component.stepFor(pen)).toBe('1');
    kg.controls.qty.setValue(1.25);
    expect(kg.controls.qty.valid).toBe(true);
    pen.controls.qty.setValue(1.5);
    expect(pen.controls.qty.errors).toHaveProperty('maxDecimalPlaces');
    // Switching the Pen line to a unit with decimals is validated per unit too.
    kg.controls.productUnitId.setValue('pu-kg');
    kg.controls.qty.setValue(0.0005);
    expect(kg.controls.qty.invalid).toBe(true);
  });
});

describe('POS location', () => {
  const view = ['StockLocations.View'];

  it('shows the picker only with StockLocations.View and more than one eligible location (O5)', () => {
    const withView = setup({ permissions: view, locations: [STORE, VAN] });
    expect(withView.el.querySelector('[data-testid="pos-location"] select')).not.toBeNull();
    TestBed.resetTestingModule();
    const single = setup({ permissions: view, locations: [STORE] });
    expect(single.el.querySelector('[data-testid="pos-location"] select')).toBeNull();
    TestBed.resetTestingModule();
    const noView = setup({ locations: [STORE, VAN] });
    expect(noView.el.querySelector('[data-testid="pos-location"] select')).toBeNull();
  });

  it('without a picker the catalog, barcode and sale omit stockLocationId (server default)', () => {
    const { component, catalog, lookupBarcode, create, scan } = setup({ lookup: hit(PEN, 'pu-box') });
    expect(catalog).toHaveBeenLastCalledWith(undefined, null);
    scan('222');
    expect(lookupBarcode).toHaveBeenCalledWith('222', null);
    settle(); component.submit();
    expect((create.mock.calls[0][0] as { stockLocationId: unknown }).stockLocationId).toBeNull();
  });

  it('defaults to the store, lists vehicles, and passes the location to catalog, barcode and the sale POST', async () => {
    const { component, catalog, lookupBarcode, create, scan, el } = setup({ permissions: view, locations: [STORE, VAN], lookup: hit(PEN, 'pu-box') });
    await Promise.resolve();
    expect(Array.from(el.querySelectorAll('[data-testid="pos-location"] option')).map((o) => o.textContent?.trim())).toEqual(['Main Store (STORE)', 'Van 1 (VAN)']);
    expect(component.locationId()).toBe('store');
    expect(catalog).toHaveBeenLastCalledWith(undefined, 'store');
    await component.onLocationChange('van');
    expect(catalog).toHaveBeenLastCalledWith(undefined, 'van');
    scan('222');
    expect(lookupBarcode).toHaveBeenLastCalledWith('222', 'van');
    settle(); component.submit();
    expect((create.mock.calls[0][0] as { stockLocationId: string }).stockLocationId).toBe('van');
  });

  it('preselects ?locationId when it is an eligible sale location and loads the catalog there', async () => {
    const { component, catalog, el } = setup({ permissions: view, locations: [STORE, VAN], query: { locationId: 'van' } });
    await Promise.resolve();
    expect(component.locationId()).toBe('van');
    expect(catalog).toHaveBeenCalledTimes(1);
    expect(catalog).toHaveBeenLastCalledWith(undefined, 'van');
    expect((el.querySelector('[data-testid="pos-location"] select') as HTMLSelectElement).value).toBe('van');
  });

  it('silently ignores ?locationId that is unknown, inactive, non-selling, or when the user cannot list locations', async () => {
    // [locations, permissions, requested id, catalog location]; with a single eligible location the picker (and default) is absent.
    const cases: [StockLocation[], string[], string, string | null][] = [
      [[STORE, VAN], view, 'missing', 'store'],
      [[STORE, { ...VAN, isActive: false }], view, 'van', null],
      [[STORE, { ...VAN, canSell: false }], view, 'van', null],
      [[STORE, VAN], [], 'van', null],
    ];
    for (const [locations, permissions, locationId, expected] of cases) {
      TestBed.resetTestingModule();
      const { component, catalog } = setup({ permissions, locations, query: { locationId } });
      await Promise.resolve();
      expect(component.locationId()).not.toBe('van');
      expect(catalog).toHaveBeenLastCalledWith(undefined, expected);
    }
  });

  it('asks before changing location with items in the cart, then clears the cart', async () => {
    const { component, ask, catalog } = setup({ permissions: view, locations: [STORE, VAN] });
    component.addToCart(PEN);
    await component.onLocationChange('van');
    expect(ask).toHaveBeenCalledOnce();
    expect(component.lines.length).toBe(0);
    expect(component.locationId()).toBe('van');
    expect(catalog).toHaveBeenLastCalledWith(undefined, 'van');
  });

  it('clears the catalog while the new location catalog loads, so nothing is added from the stale list', async () => {
    const { component, catalog } = setup({ permissions: view, locations: [STORE, VAN] });
    expect(component.catalog().length).toBeGreaterThan(0);
    const pending = new Subject<unknown[]>();
    catalog.mockReturnValueOnce(pending as never);
    await component.onLocationChange('van');
    expect(component.catalog()).toEqual([]);
    pending.next([RICE]);
    expect(component.catalog()).toEqual([RICE]);
  });

  it('keeps the cart and the old location when the change is declined', async () => {
    const { component, catalog } = setup({ permissions: view, locations: [STORE, VAN], confirm: false });
    component.addToCart(PEN);
    const calls = catalog.mock.calls.length;
    await component.onLocationChange('van');
    expect(component.lines.length).toBe(1);
    expect(component.locationId()).toBe('store');
    expect(catalog.mock.calls.length).toBe(calls);
  });

  it('does not ask when the cart is empty', async () => {
    const { component, ask } = setup({ permissions: view, locations: [STORE, VAN] });
    await component.onLocationChange('van');
    expect(ask).not.toHaveBeenCalled();
  });

  it('maps a stockLocationId field error next to the picker', () => {
    const problem = new HttpErrorResponse({ status: 400, error: { title: 'Validation', errors: { StockLocationId: ['This location cannot sell.'] } } });
    const { component, fixture, el } = setup({ permissions: view, locations: [STORE, VAN], create: () => throwError(() => problem) });
    component.addToCart(PEN);
    settle(); component.submit();
    fixture.detectChanges();
    expect(component.locationError()).toBe('This location cannot sell.');
    expect(el.querySelector('[data-testid="pos-location"] .field-error')?.textContent).toContain('This location cannot sell.');
    expect(component.serverError()).toBe('This location cannot sell.');
  });

  it('offers company-level accounts and the working branch accounts only', () => {
    const accounts: AccountOption[] = [
      { id: 'a-co', name: 'Company cash', kind: 'Cash', branchId: null },
      { id: 'a-b1', name: 'Main till', kind: 'Cash', branchId: 'b1' },
      { id: 'a-b2', name: 'North till', kind: 'Cash', branchId: 'b2' },
    ];
    const { component } = setup({ accounts });
    expect(component.accountOptions().map((a) => a.id)).toEqual(['a-co', 'a-b1']);
  });
});

describe('POS money rules (FI-D24)', () => {
  const OVERRIDE = { permissions: ['Sales.PriceOverride'] };

  it('blocks completion and shows an inline error when discount exceeds qty x price', () => {
    const { component, fixture, el, create } = setup(OVERRIDE);
    component.addToCart(PEN); // default unit Box at 90
    const row = component.lines.at(0);
    row.controls.discount.setValue(90.01); // gross is 90 (1 x 90)
    fixture.detectChanges();
    expect(row.errors?.['discountExceedsGross']).toBe(true);
    expect(component.lineErrors()[0]).toMatch(/Discount cannot be more/);
    expect(component.completeSaleDisabledReason()).toBeTruthy();
    expect(el.textContent).toContain('Discount cannot be more than quantity');
    settle(); component.submit();
    expect(create).not.toHaveBeenCalled();
    row.controls.discount.setValue(90);
    expect(component.lineErrors()[0]).toBeNull();
  });

  it('converts a % entry to a rounded amount, capped at the gross, and sends the amount only', () => {
    const { component, create } = setup(OVERRIDE);
    component.addToCart(RICE); // 60 / kg
    const row = component.lines.at(0);
    row.controls.qty.setValue(1.5); // gross 90
    row.controls.discountPercent.setValue(12.345);
    component.onPercentInput(row);
    expect(row.controls.discount.value).toBe(11.11); // 11.1105
    row.controls.discountPercent.setValue(100);
    component.onPercentInput(row);
    expect(row.controls.discount.value).toBe(90);
    // qty change keeps the amount in step with the %
    row.controls.qty.setValue(2);
    component.onGrossInput(row);
    expect(row.controls.discount.value).toBe(120);
    settle(); component.submit();
    const sent = sentLine(create);
    expect(sent['discount']).toBe(120);
    expect(sent).not.toHaveProperty('discountPercent');
  });

  it('rejects a % below 0 or above 100 with an error and blocks submit', () => {
    const { component, create } = setup(OVERRIDE);
    component.addToCart(PEN);
    const row = component.lines.at(0);
    for (const pct of [-5, 101]) {
      row.controls.discountPercent.setValue(pct);
      component.onPercentInput(row);
      expect(row.controls.discountPercent.errors).toBeTruthy();
      expect(component.lineErrors()[0]).toMatch(/between 0 and 100/);
      expect(row.controls.discount.value).toBe(0);
    }
    settle(); component.submit();
    expect(create).not.toHaveBeenCalled();
  });

  it('typing an amount clears the % entry', () => {
    const { component } = setup(OVERRIDE);
    component.addToCart(PEN);
    const row = component.lines.at(0);
    row.controls.discountPercent.setValue(10);
    component.onDiscountAmountInput(row);
    expect(row.controls.discountPercent.value).toBeNull();
  });

  it('shows a Free badge on a price-0 line only', () => {
    const { component, fixture, el } = setup(OVERRIDE);
    component.addToCart(PEN);
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="free-badge"]')).toBeNull();
    component.lines.at(0).controls.unitPrice.setValue(0);
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="free-badge"]')?.textContent).toContain('Free');
  });
});

describe('POS tax preview (TP-4)', () => {
  const problem = (errors: Record<string, string[]>, status = 400) => new HttpErrorResponse({ status, error: { title: 'Validation', errors } });

  it('requests one debounced Sale preview with the cart, the customer and the bill charges (no other charges)', () => {
    const { component, fixture, preview } = setup();
    component.addToCart(PEN);
    component.lines.at(0).controls.qty.setValue(3);
    component.form.controls.billCharges.setValue(7);
    fixture.detectChanges();
    expect(preview).not.toHaveBeenCalled();
    settle();
    expect(preview).toHaveBeenCalledTimes(1);
    expect(preview.mock.calls[0][0]).toEqual({
      customerId: 'c1', invoiceDate: component.form.controls.invoiceDate.value, stockLocationId: null, priceLevel: 'Retail', billDiscountPercent: null, billDiscountAmount: null, billCharges: 7,
      lines: [{ productId: 'pen', productUnitId: 'pu-box', qty: 3, unitPrice: 90, discount: 0 }],
    });
  });

  it('does not preview an empty cart', () => {
    const { preview } = setup();
    settle();
    expect(preview).not.toHaveBeenCalled();
  });

  it('ignores a stale response: only the newest request lands', () => {
    const first = new Subject<TaxDocumentPreview>();
    const { component, fixture } = setup({ preview: (r) => (r.lines[0].qty === 1 ? first : of(previewFor(r))) });
    component.addToCart(PEN);
    settle();
    component.lines.at(0).controls.qty.setValue(4);
    settle();
    first.next(previewFor({ customerId: 'c1', invoiceDate: 'x', stockLocationId: null, priceLevel: null, billCharges: 0, lines: [{ productId: 'pen', productUnitId: 'pu-box', qty: 99, unitPrice: 90, discount: 0 }] }));
    fixture.detectChanges();
    expect(component.totals().grandTotal).toBe(360);
  });

  it('shows a tax-less estimate per line while a newer preview is pending, then the server figures', () => {
    const { component, fixture } = setup({ rate: 18 });
    component.addToCart(PEN);
    settle();
    expect(component.lineViews()[0]).toMatchObject({ estimated: false, tax: 16.2, lineTotal: 106.2 });
    component.lines.at(0).controls.qty.setValue(2);
    fixture.detectChanges();
    expect(component.previewPending()).toBe(true);
    expect(component.lineViews()[0]).toMatchObject({ estimated: true, tax: 0, lineTotal: 180 });
    settle();
    expect(component.lineViews()[0]).toMatchObject({ estimated: false, tax: 32.4, lineTotal: 212.4 });
  });

  it('shows the tax figures, components and place of supply from the preview', () => {
    const { component, fixture, el } = setup({ rate: 18 });
    component.addToCart(PEN);
    settle();
    expect(component.totals()).toMatchObject({ taxable: 90, tax: 16.2, grandTotal: 106.2, estimated: false });
    expect(Array.from(el.querySelectorAll('[data-testid="tax-component"]')).map((e) => e.textContent!.replace(/\s+/g, ' ').trim())).toEqual(['CGST₹8.10', 'SGST₹8.10']);
    expect(el.querySelector('[data-testid="place-of-supply"]')?.textContent).toContain('Same state');
    (el.querySelector('[data-testid="tax-toggle"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(el.querySelectorAll('[data-testid="line-tax-detail"] tbody tr')).toHaveLength(2);
  });

  it('blocks completion while the preview is pending and sends nothing', () => {
    const { component, fixture, create } = setup();
    component.addToCart(PEN);
    fixture.detectChanges();
    expect(component.completeSaleDisabledReason()).toBe('Calculating tax…');
    component.submit();
    expect(create).not.toHaveBeenCalled();
    expect(component.serverError()).toBe('Calculating tax…');
    settle();
    expect(component.completeSaleDisabledReason()).toBeNull();
  });

  it('blocks completion while the preview errors and shows why (stock shortage)', () => {
    const { component, fixture, el, create } = setup({ preview: () => throwError(() => problem({ lines: ['Only 3 pc of Pen in stock.'] })) });
    component.addToCart(PEN);
    settle();
    expect(component.previewError()).toBe('Only 3 pc of Pen in stock.');
    expect(component.completeSaleDisabledReason()).toContain('Only 3 pc of Pen in stock.');
    expect(el.querySelector('[data-testid="preview-error"]')?.textContent).toContain('Only 3 pc');
    expect(component.totals().estimated).toBe(true);
    component.submit();
    expect(create).not.toHaveBeenCalled();
    fixture.detectChanges();
  });

  it('sends expectedGrandTotal = the preview grand total, and the bill charges', () => {
    const { component, create } = setup({ rate: 18 });
    component.addToCart(PEN);
    component.form.controls.billCharges.setValue(10);
    settle();
    component.submit();
    expect(create.mock.calls[0][0]).toMatchObject({ expectedGrandTotal: 116.2, billCharges: 10, billDiscountPercent: null, billDiscountAmount: null });
  });

  it('on a 400 expectedGrandTotal it re-previews, tells the cashier the new total and does not resend', () => {
    let calls = 0;
    const { component, create, preview } = setup({
      create: () => (calls++ === 0 ? throwError(() => problem({ expectedGrandTotal: ['The total is now 110.00.'] })) : of({ id: 'inv-1', invoiceNo: 'INV-1' })),
      rate: 18,
    });
    component.addToCart(PEN);
    settle();
    component.submit();
    expect(create).toHaveBeenCalledTimes(1);
    expect(component.serverError()).toContain('The total is now 110.00.');
    expect(component.saving()).toBe(false);
    expect(component.completeSaleDisabledReason()).toBe('Calculating tax…');
    settle();
    expect(preview).toHaveBeenCalledTimes(2);
    expect(component.completeSaleDisabledReason()).toBeNull();
    expect(create).toHaveBeenCalledTimes(1);
  });

  it('computes change and due from the preview total', () => {
    const { component, fixture, el } = setup({ rate: 18 });
    component.addToCart(PEN);
    settle();
    component.form.controls.paidAmount.setValue(200);
    fixture.detectChanges();
    expect(component.changeAmount()).toBe(93.8);
    expect(el.querySelector('[data-testid="change"]')?.textContent).toContain('₹93.80');
    component.form.controls.paidAmount.setValue(100);
    fixture.detectChanges();
    expect(component.dueAmount()).toBe(6.2);
    expect(el.querySelector('[data-testid="due"]')?.textContent).toContain('₹6.20');
  });

  it('badges inclusive prices per line, from the catalog and from the server', () => {
    const inclusive: SaleCatalogProduct = { ...PEN, priceIncludesTax: true };
    const { component, fixture, el } = setup({ rate: 18 });
    component.catalog.set([inclusive]);
    component.addToCart(inclusive);
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="incl-tax"]')?.textContent).toContain('incl. tax');
    expect(el.textContent).toContain('Subtotal (incl. tax)');
  });

  it('shows no inclusive badge on an exclusive line', () => {
    const { component, fixture, el } = setup();
    component.addToCart(PEN);
    settle();
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="incl-tax"]')).toBeNull();
  });
});

describe('POS bill discount (TP-4)', () => {
  const BILL = { permissions: ['Sales.BillDiscount'] };
  const problem = (errors: Record<string, string[]>, status = 400) => new HttpErrorResponse({ status, error: { title: 'Validation', errors } });

  it('hides the bill discount without Sales.BillDiscount, never sends it, but still shows bill charges', () => {
    const { component, fixture, el, preview, create } = setup();
    component.addToCart(PEN);
    component.form.patchValue({ billDiscountPercent: 10 });
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="bill-discount"]')).toBeNull();
    expect(el.querySelector('[data-testid="bill-charges"]')).not.toBeNull();
    settle();
    expect(preview.mock.calls[0][0]).toMatchObject({ billDiscountPercent: null, billDiscountAmount: null });
    component.submit();
    expect(create.mock.calls[0][0]).toMatchObject({ billDiscountPercent: null, billDiscountAmount: null });
  });

  it('with the permission sends the percent in the preview and the save', () => {
    const { component, fixture, el, preview, create } = setup(BILL);
    component.addToCart(PEN);
    component.form.patchValue({ billDiscountPercent: 10 });
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="bill-discount-percent"]')).not.toBeNull();
    settle();
    expect(preview.mock.calls[0][0]).toMatchObject({ billDiscountPercent: 10, billDiscountAmount: null });
    component.submit();
    expect(create.mock.calls[0][0]).toMatchObject({ billDiscountPercent: 10, billDiscountAmount: null });
  });

  it('percent and amount are exclusive: switching the mode clears the other and only one is sent', () => {
    const { component, fixture, el, create } = setup(BILL);
    component.addToCart(PEN);
    component.form.patchValue({ billDiscountPercent: 10 });
    component.setBillDiscountMode('amount');
    fixture.detectChanges();
    expect(component.form.controls.billDiscountPercent.value).toBeNull();
    expect(el.querySelector('[data-testid="bill-discount-percent"]')).toBeNull();
    expect(el.querySelector('[data-testid="bill-discount-amount"]')).not.toBeNull();
    component.form.patchValue({ billDiscountAmount: 5 });
    settle();
    component.submit();
    expect(create.mock.calls[0][0]).toMatchObject({ billDiscountPercent: null, billDiscountAmount: 5 });
  });

  it('shows the preview cap error on the bill discount and blocks completion', () => {
    const { component, fixture, el } = setup({ ...BILL, preview: () => throwError(() => problem({ billDiscountPercent: ['Bill discount cannot exceed 5%.'] })) });
    component.addToCart(PEN);
    component.form.patchValue({ billDiscountPercent: 20 });
    settle();
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="bill-discount-error"]')?.textContent).toContain('cannot exceed 5%');
    expect(component.completeSaleDisabledReason()).toContain('cannot exceed 5%');
  });

  it('puts a save-time cap error on the bill discount control', () => {
    const { component, fixture, el } = setup({ ...BILL, create: () => throwError(() => problem({ billDiscountPercent: ['Bill discount cannot exceed 5%.'] })) });
    component.addToCart(PEN);
    component.form.patchValue({ billDiscountPercent: 3 });
    settle();
    component.submit();
    fixture.detectChanges();
    expect(component.form.controls.billDiscountPercent.errors?.['server']).toBe('Bill discount cannot exceed 5%.');
    expect(el.querySelector('[data-testid="bill-discount-error"]')?.textContent).toContain('cannot exceed 5%');
  });

  it('shows a 403 on the bill discount (permission lost) without a generic banner', () => {
    const { component, fixture, el } = setup({ ...BILL, create: () => throwError(() => new HttpErrorResponse({ status: 403, error: { status: 403, title: 'You are not allowed to give a bill discount.' } })) });
    component.addToCart(PEN);
    component.form.patchValue({ billDiscountPercent: 3 });
    settle();
    component.submit();
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="bill-discount-error"]')?.textContent).toContain('not allowed');
    expect(component.serverError()).toBeNull();
  });
});

describe('POS save errors (TP-4)', () => {
  const problem = (errors: Record<string, string[]>) => new HttpErrorResponse({ status: 400, error: { title: 'Validation', errors } });

  it('maps every lines[i].* error onto its cart row and shows it under the row', () => {
    const { component, fixture, el } = setup({
      create: () => throwError(() => problem({ 'lines[0].qty': ['Qty must be whole.'], 'lines[1].discount': ['Discount cannot be more than the line amount.'], customerId: ['Customer is inactive.'] })),
    });
    component.addToCart(PEN);
    component.addToCart(RICE);
    settle();
    component.submit();
    fixture.detectChanges();
    expect(component.lines.at(0).controls.qty.errors?.['server']).toBe('Qty must be whole.');
    expect(component.lines.at(1).controls.discount.errors?.['server']).toContain('Discount cannot');
    expect(component.form.controls.customerId.errors?.['server']).toBe('Customer is inactive.');
    const shown = Array.from(el.querySelectorAll('[data-testid="line-server-error"]')).map((e) => e.textContent!.trim());
    expect(shown).toEqual(['Qty must be whole.', 'Discount cannot be more than the line amount.']);
    expect(component.serverError()).toBe('Fix the highlighted fields and try again.');
  });

  it('reloads the carted products after a "price is now" error', () => {
    const { component, catalog } = setup({ create: () => throwError(() => problem({ 'lines[0].unitPrice': ['The price of Pen (Box) is now 95.00.'] })) });
    component.addToCart(PEN);
    settle();
    const calls = catalog.mock.calls.length;
    component.submit();
    expect(catalog.mock.calls.length).toBeGreaterThan(calls);
    expect(component.serverError()).toContain('is now 95.00');
  });

  it('shows a lines error (stock shortage, rate changed) as the banner and returns every field error at once', () => {
    const { component } = setup({ create: () => throwError(() => problem({ lines: ['Only 3 pc of Pen in stock.'], billCharges: ['Bill charges cannot have more than 2 decimals.'] })) });
    component.addToCart(PEN);
    settle();
    component.submit();
    expect(component.serverError()).toBe('Only 3 pc of Pen in stock.');
    expect(component.form.controls.billCharges.errors?.['server']).toContain('2 decimals');
  });

  it('on success carries the create warnings to the detail screen and clears nothing else', () => {
    const { component } = setup({
      create: () => of({ id: 'inv-1', invoiceNo: 'INV-1', warnings: [{ field: 'lines[0].hsnCode', message: 'Add an HSN code.' }] }),
    });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate');
    component.addToCart(PEN);
    settle();
    component.submit();
    expect(navigate).toHaveBeenCalledWith(['/sales', 'inv-1'], { state: { warnings: ['Item 1: Add an HSN code.'] } });
  });

  it('opens the print route (branch default format, autoprint) in a new tab after a successful save (AC19)', () => {
    const { component, printOpen, printReserve, reservedTab, navigate } = setup();
    component.addToCart(PEN);
    settle();
    component.submit();
    // The tab is reserved inside the click (popup blockers allow it) and then pointed at the bill (review Major 2).
    expect(printReserve).toHaveBeenCalledTimes(1);
    expect(printOpen).toHaveBeenCalledWith('sales-invoice', 'inv-1', { autoprint: true }, reservedTab);
    expect(navigate).toHaveBeenCalledWith(['/sales', 'inv-1'], undefined);
  });

  it('a blocked print window only warns and flags the sale detail; the saved sale is untouched (AC19)', () => {
    const { component, toast, navigate } = setup({ printOpen: () => false });
    component.addToCart(PEN);
    settle();
    component.submit();
    expect(toast.warning).toHaveBeenCalled();
    expect(navigate).toHaveBeenCalledWith(['/sales', 'inv-1'], { state: { printBlocked: true } });
    expect(component.serverError()).toBeNull();
  });

  it('closes the reserved print tab when the save fails (review Major 2)', () => {
    const { component, printRelease, reservedTab } = setup({ create: () => throwError(() => new HttpErrorResponse({ status: 500 })) });
    component.addToCart(PEN);
    settle();
    component.submit();
    expect(printRelease).toHaveBeenCalledWith(reservedTab);
  });

  it('a print launcher that throws never breaks the saved sale (AC19)', () => {
    const { component, navigate } = setup({ printOpen: () => { throw new Error('boom'); } });
    component.addToCart(PEN);
    settle();
    component.submit();
    expect(navigate).toHaveBeenCalledWith(['/sales', 'inv-1'], { state: { printBlocked: true } });
  });
});

describe('POS UPI flow (UPI-D4, D14, D16, D25)', () => {
  const BANK_QR: AccountOption = { id: 'bank-qr', name: 'HDFC', kind: 'Bank', branchId: null, hasUpiVpa: true };
  const BANK_PLAIN: AccountOption = { id: 'bank-plain', name: 'SBI', kind: 'Bank', branchId: null, hasUpiVpa: false };
  const CASH: AccountOption = { id: 'cash', name: 'Till', kind: 'Cash', branchId: null };
  const receive = ['Sales.Receive'];

  const startUpi = (opts: Parameters<typeof setup>[0] = {}) => {
    const t = setup({ accounts: [CASH, BANK_PLAIN, BANK_QR], permissions: receive, ...opts });
    t.component.addToCart(PEN);
    t.component.form.controls.paymentMethod.setValue('Upi');
    t.fixture.detectChanges();
    return t;
  };
  const testId = (el: HTMLElement, id: string) => el.querySelector(`[data-testid="${id}"]`);

  it('defaults to the QR mode with a Bank account that has a VPA and offers Bank accounts only', () => {
    const { component, el } = startUpi();
    expect(component.form.controls.accountId.value).toBe('bank-qr');
    expect(component.payAccountOptions().map((a) => a.id)).toEqual(['bank-plain', 'bank-qr']);
    expect(component.upiMode()).toBe('qr');
    expect(component.isUpiQr()).toBe(true);
    expect(testId(el, 'upi-mode-qr')).not.toBeNull();
    expect(testId(el, 'upi-qr-note')).not.toBeNull();
    expect(testId(el, 'pos-utr')).toBeNull();
  });

  it('saves the bill as due (paidAmount 0, no UTR) and opens the QR dialog in QR mode', () => {
    const { component, fixture, create, toast } = startUpi();
    settle(); component.submit();
    fixture.detectChanges();
    expect(create.mock.calls[0][0]).toMatchObject({ paymentMethod: 'Upi', accountId: 'bank-qr', paidAmount: 0, utr: null });
    expect(component.qrSale()?.invoice.invoiceNo).toBe('INV-1');
    expect(toast.show).toHaveBeenCalledWith('INV-1 saved · waiting for the UPI payment.');
    expect(fixture.nativeElement.querySelector('app-upi-qr-dialog')).not.toBeNull();
  });

  it('manual mode shows the UTR field, hides the QR note and sends the UTR with the paid amount', () => {
    const { component, fixture, el, create } = startUpi();
    component.setUpiMode('manual');
    fixture.detectChanges();
    expect(testId(el, 'pos-utr')).not.toBeNull();
    expect(testId(el, 'upi-qr-note')).toBeNull();
    component.form.patchValue({ paidAmount: 10, utr: '123456789012' });
    settle(); component.submit();
    expect(create.mock.calls[0][0]).toMatchObject({ paymentMethod: 'Upi', paidAmount: 10, utr: '123456789012' });
    expect(component.qrSale()).toBeNull();
  });

  it('hides the QR choice without Sales.Receive and records the UPI payment with its UTR', () => {
    const { component, el } = startUpi({ permissions: [] });
    expect(component.canUseQr()).toBe(false);
    expect(component.isUpiQr()).toBe(false);
    expect(testId(el, 'upi-mode-qr')).toBeNull();
    expect(testId(el, 'pos-utr')).not.toBeNull();
  });

  it('hides the QR choice when the account has no VPA and shows the hint', () => {
    const { component, fixture, el } = startUpi({ accounts: [CASH, BANK_PLAIN] });
    expect(component.form.controls.accountId.value).toBe('bank-plain');
    expect(component.canUseQr()).toBe(false);
    expect(testId(el, 'upi-mode-qr')).toBeNull();
    expect(testId(el, 'no-vpa-hint')).not.toBeNull();
    expect(testId(el, 'pos-utr')).not.toBeNull();
  });

  const openQr = () => {
    const t = startUpi();
    settle(); t.component.submit();
    t.fixture.detectChanges();
    const stub = t.fixture.debugElement.query((d) => d.name === 'app-upi-qr-dialog').componentInstance as StubQrDialog;
    return { ...t, stub };
  };

  it('a confirmed payment opens the sale and opens the print route (UPI-D25)', () => {
    const { component, stub, navigate, toast, printOpen } = openQr();
    stub.confirmed.emit({ id: 'inv-1', invoiceNo: 'INV-1', dueAmount: 0 } as SalesInvoiceDetail);
    expect(component.qrSale()).toBeNull();
    expect(printOpen).toHaveBeenCalledWith('sales-invoice', 'inv-1', { autoprint: true }, null);
    expect(navigate).toHaveBeenCalledWith(['/sales', 'inv-1'], undefined);
    expect(toast.show).toHaveBeenLastCalledWith('INV-1 paid by UPI · stock updated.');
  });

  it('closing the dialog without a payment keeps the sale due and does not print', () => {
    const { component, stub, navigate, toast, printOpen } = openQr();
    stub.closed.emit(false);
    expect(printOpen).not.toHaveBeenCalled();
    expect(component.qrSale()).toBeNull();
    expect(toast.show).toHaveBeenLastCalledWith('INV-1 saved as due. Receive the UPI payment from the sale when the customer pays.');
    expect(navigate).toHaveBeenCalledWith(['/sales', 'inv-1'], undefined);
  });

  it('a stale close (another cashier confirmed) follows the confirmed path, not the due message', () => {
    const { stub, navigate, toast, printOpen } = openQr();
    stub.closed.emit(true);
    expect(printOpen).toHaveBeenCalledWith('sales-invoice', 'inv-1', { autoprint: true }, null);
    expect(navigate).toHaveBeenCalledWith(['/sales', 'inv-1'], undefined);
    expect(toast.show).toHaveBeenLastCalledWith('INV-1 was already paid by UPI (confirmed on another device).');
    expect(toast.show).not.toHaveBeenCalledWith(expect.stringContaining('saved as due'));
  });
});

describe('POS card and bank transfer payments (CB-D1..D11)', () => {
  const BANK: AccountOption = { id: 'bank', name: 'SBI', kind: 'Bank', branchId: null, hasUpiVpa: false };
  const BANK2: AccountOption = { id: 'bank2', name: 'HDFC', kind: 'Bank', branchId: null, hasUpiVpa: true };
  const CASH: AccountOption = { id: 'cash', name: 'Till', kind: 'Cash', branchId: null };
  const testId = (el: HTMLElement, id: string) => el.querySelector<HTMLElement>(`[data-testid="${id}"]`);
  const textOf = (el: HTMLElement, id: string) => (testId(el, id)?.textContent ?? '').replace(/\s+/g, ' ').trim();

  const start = (method: 'Card' | 'BankTransfer' | 'Upi', opts: Parameters<typeof setup>[0] = {}) => {
    const t = setup({ accounts: [CASH, BANK, BANK2], ...opts });
    t.component.addToCart(PEN);
    t.component.form.controls.paymentMethod.setValue(method);
    t.fixture.detectChanges();
    return t;
  };
  const submit = (t: ReturnType<typeof start>) => {
    settle();
    t.component.submit();
    t.fixture.detectChanges();
  };
  const sent = (create: { mock: { calls: unknown[][] } }) => create.mock.calls[0][0] as Record<string, unknown>;
  /** Types into an input the way a user does, which also marks the OnPush view for checking. */
  const type = (t: ReturnType<typeof start>, id: string, value: string) => {
    const input = testId(t.el, id) as HTMLInputElement;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    t.fixture.detectChanges();
  };

  it('Card: offers Bank accounts only, preselects one and shows approval code, last 4 and network (no UTR field)', () => {
    const { component, el } = start('Card');
    expect(component.payAccountOptions().map((a) => a.id)).toEqual(['bank', 'bank2']);
    expect(component.form.controls.accountId.value).toBe('bank');
    expect(Array.from(el.querySelectorAll<HTMLSelectElement>('[data-testid="pos-account"] option')).map((o) => o.value)).toEqual(['bank', 'bank2']);
    expect(testId(el, 'pos-card-reference')).not.toBeNull();
    expect(testId(el, 'pos-card-last4')).not.toBeNull();
    expect(Array.from(el.querySelectorAll<HTMLOptionElement>('[data-testid="pos-card-network"] option')).map((o) => o.textContent?.trim()))
      .toEqual(['Not recorded', 'Visa', 'Mastercard', 'RuPay', 'Amex', 'Diners', 'Other']);
    expect(testId(el, 'pos-bank-utr')).toBeNull();
    expect(testId(el, 'pos-utr')).toBeNull();
    expect(testId(el, 'pos-received-on')).toBeNull();
  });

  it('Card: blocks the sale without an approval code once money is taken, and allows it with nothing paid', () => {
    const t = start('Card');
    t.component.form.patchValue({ paidAmount: 10 });
    submit(t);
    expect(t.create).not.toHaveBeenCalled();
    expect(textOf(t.el, 'pos-card-reference-error')).toContain('approval code');

    t.component.form.patchValue({ paidAmount: 0 });
    submit(t);
    expect(sent(t.create)).toMatchObject({ paymentMethod: 'Card', paidAmount: 0 });
    expect(sent(t.create)['reference']).toBeUndefined();
  });

  it.each([['A1 B2C3'], ['A1-B2C3']])('Card: rejects %s with the separator message and does not strip it', (ref) => {
    const t = start('Card');
    t.component.form.patchValue({ paidAmount: 10, reference: ref });
    t.component.form.controls.reference.markAsTouched();
    submit(t);
    expect(t.create).not.toHaveBeenCalled();
    expect(textOf(t.el, 'pos-card-reference-error')).toContain('no spaces, hyphens');
    expect(t.component.form.controls.reference.value).toBe(ref);
  });

  it('Card: rejects a code that is too short and a last 4 that is not 4 digits', () => {
    const t = start('Card');
    t.component.form.patchValue({ paidAmount: 10, reference: 'A1B', cardLast4: '12345' });
    t.component.form.markAllAsTouched();
    submit(t);
    expect(t.create).not.toHaveBeenCalled();
    expect(textOf(t.el, 'pos-card-reference-error')).toContain('4 to 12');
    expect(textOf(t.el, 'pos-card-last4-error')).toContain('last 4 digits');
  });

  it('Card: upper-cases on blur and sends reference, last 4, network and the Bank account (no utr)', () => {
    const t = start('Card');
    t.component.form.patchValue({ paidAmount: 10, reference: 'a1b2c3', cardLast4: '4242', cardNetwork: 'Visa' });
    const input = testId(t.el, 'pos-card-reference') as HTMLInputElement;
    input.dispatchEvent(new Event('blur'));
    expect(t.component.form.controls.reference.value).toBe('A1B2C3');
    submit(t);
    expect(sent(t.create)).toMatchObject({ paymentMethod: 'Card', paidAmount: 10, accountId: 'bank', utr: null, reference: 'A1B2C3', cardLast4: '4242', cardNetwork: 'Visa' });
    expect(sent(t.create)['receivedOn']).toBeUndefined();
  });

  it('Card: last 4 and network are optional (sent as null)', () => {
    const t = start('Card');
    t.component.form.patchValue({ paidAmount: 10, reference: 'AB12' });
    submit(t);
    expect(sent(t.create)).toMatchObject({ reference: 'AB12', cardLast4: null, cardNetwork: null });
  });

  it('BankTransfer: offers Bank accounts only and shows the UTR and received-on fields (no card fields)', () => {
    const { component, el } = start('BankTransfer');
    expect(component.payAccountOptions().map((a) => a.id)).toEqual(['bank', 'bank2']);
    expect(testId(el, 'pos-bank-utr')).not.toBeNull();
    expect(testId(el, 'pos-received-on')).not.toBeNull();
    expect(testId(el, 'pos-card-reference')).toBeNull();
    expect(testId(el, 'pos-utr')).toBeNull();
  });

  it('BankTransfer: requires the UTR once money is taken, rejects separators and short values', () => {
    const t = start('BankTransfer');
    t.component.form.patchValue({ paidAmount: 10 });
    t.component.form.markAllAsTouched();
    submit(t);
    expect(t.create).not.toHaveBeenCalled();
    expect(textOf(t.el, 'pos-bank-utr-error')).toContain('Enter the UTR');

    type(t, 'pos-bank-utr', 'NEFT-778899');
    expect(textOf(t.el, 'pos-bank-utr-error')).toContain('no spaces, hyphens');

    type(t, 'pos-bank-utr', '12345');
    expect(textOf(t.el, 'pos-bank-utr-error')).toContain('6 to 22');
  });

  it('BankTransfer: sends the upper-cased UTR in `utr` and the received-on date; no reference', () => {
    const t = start('BankTransfer');
    const invoiceDate = t.component.form.controls.invoiceDate.value;
    t.component.form.patchValue({ paidAmount: 10, utr: 'sbin123456789012', receivedOn: invoiceDate });
    submit(t);
    expect(sent(t.create)).toMatchObject({ paymentMethod: 'BankTransfer', paidAmount: 10, accountId: 'bank', utr: 'SBIN123456789012', receivedOn: invoiceDate });
    expect(sent(t.create)['reference']).toBeUndefined();
  });

  it('BankTransfer: a received-on date in the future or before the invoice date blocks the sale', () => {
    const t = start('BankTransfer');
    t.component.form.patchValue({ paidAmount: 10, utr: 'SBIN123456' });
    type(t, 'pos-received-on', '2999-01-01');
    submit(t);
    expect(t.create).not.toHaveBeenCalled();
    expect(textOf(t.el, 'pos-received-on-error')).toContain('future');

    type(t, 'pos-received-on', '2000-01-01');
    submit(t);
    expect(t.create).not.toHaveBeenCalled();
    expect(textOf(t.el, 'pos-received-on-error')).toContain('before the invoice date');
  });

  it('BankTransfer: moving the invoice date after the received-on date re-checks received-on', () => {
    const t = start('BankTransfer');
    t.component.form.patchValue({ invoiceDate: '2026-01-10', receivedOn: '2026-01-10' });
    expect(t.component.form.controls.receivedOn.valid).toBe(true);
    t.component.form.controls.invoiceDate.setValue('2026-01-11');
    expect(t.component.form.controls.receivedOn.valid).toBe(false);
  });

  it('Upi: with no Bank account it explains that UPI money goes into a bank account', () => {
    const t = start('Upi', { accounts: [CASH] });
    expect(testId(t.el, 'pos-no-bank')?.textContent).toContain('UPI payments are received into a bank account');
    expect(testId(t.el, 'pos-account')).toBeNull();
  });

  it.each(['Card', 'BankTransfer'] as const)('%s: with no Bank account it explains instead of showing an empty picker, and money cannot be taken', (method) => {
    const t = start(method, { accounts: [CASH] });
    expect(testId(t.el, 'pos-no-bank')?.textContent).toContain('bank account');
    expect(testId(t.el, 'pos-account')).toBeNull();
    t.component.form.patchValue({ paidAmount: 10, reference: 'AB12', utr: 'SBIN123456' });
    submit(t);
    expect(t.create).not.toHaveBeenCalled();
  });

  it('Cash sends none of the card / bank transfer fields and shows none of them', () => {
    const t = setup({ accounts: [CASH, BANK], permissions: ['Sales.Receive'] });
    t.component.addToCart(PEN);
    t.component.form.patchValue({ paidAmount: 10, reference: 'AB12', cardLast4: '4242' });
    t.fixture.detectChanges();
    expect(testId(t.el, 'pos-card-reference')).toBeNull();
    expect(testId(t.el, 'pos-bank-utr')).toBeNull();
    submit(t as never);
    const body = sent(t.create);
    expect(body).toMatchObject({ paymentMethod: 'Cash', utr: null });
    expect(body['reference']).toBeUndefined();
    expect(body['receivedOn']).toBeUndefined();
  });

  it('switching the method clears the other method fields', () => {
    const t = start('Card');
    t.component.form.patchValue({ reference: 'AB12', cardLast4: '4242', cardNetwork: 'Visa' });
    t.component.form.controls.paymentMethod.setValue('BankTransfer');
    expect(t.component.form.getRawValue()).toMatchObject({ reference: '', cardLast4: '', cardNetwork: '', utr: '' });
  });

  it('maps 400 field errors onto the Reference, Utr, CardLast4, CardNetwork, ReceivedOn, AccountId and PaidAmount controls', () => {
    const problem = (errors: Record<string, string[]>) => () =>
      throwError(() => new HttpErrorResponse({ status: 400, error: { status: 400, title: 'Validation', errors } }));
    const t = start('Card', {
      create: problem({
        Reference: ['Approval code is wrong.'], Utr: ['This UTR is already used.'], CardLast4: ['Last 4 is wrong.'], '$.cardNetwork': ['Unknown network.'],
        ReceivedOn: ['Date is wrong.'], AccountId: ['Use a bank account.'], PaidAmount: ['Too much.'],
      }),
    });
    t.component.form.patchValue({ paidAmount: 10, reference: 'AB12' });
    submit(t);
    const f = t.component.form.controls;
    expect(f.reference.errors?.['server']).toBe('Approval code is wrong.');
    expect(f.utr.errors?.['server']).toBe('This UTR is already used.');
    expect(f.cardLast4.errors?.['server']).toBe('Last 4 is wrong.');
    expect(f.cardNetwork.errors?.['server']).toBe('Unknown network.');
    expect(f.receivedOn.errors?.['server']).toBe('Date is wrong.');
    expect(f.accountId.errors?.['server']).toBe('Use a bank account.');
    expect(f.paidAmount.errors?.['server']).toBe('Too much.');
    expect(t.component.serverError()).toBe('Fix the highlighted fields and try again.');
    expect(textOf(t.el, 'pos-card-reference-error')).toBe('Approval code is wrong.');
  });

  it('shows a duplicate UTR on the bank transfer UTR field', () => {
    const t = start('BankTransfer', {
      create: () => throwError(() => new HttpErrorResponse({ status: 400, error: { status: 400, title: 'Validation', errors: { Utr: ['This bank transfer UTR is already used by another payment.'] } } })),
    });
    t.component.form.patchValue({ paidAmount: 10, utr: 'SBIN123456' });
    submit(t);
    expect(textOf(t.el, 'pos-bank-utr-error')).toContain('already used');
  });
});

// ---- R3a: MRP at the till ----
const MRP_UNIT = (over: Partial<SaleCatalogUnit> = {}) => unit({ productUnitId: 'pu-m', unitId: 'm', unitCode: 'pc', displayName: 'Piece', isDefault: true, currentPrice: null, ...over });
const MRP_PRODUCT = (u: SaleCatalogUnit, over: Partial<SaleCatalogProduct> = {}): SaleCatalogProduct => ({
  productId: 'soap', sku: 'SOAP', name: 'Soap', category: null, baseUnitLabel: 'pc', quantityOnHand: 100, taxRatePercent: 0, units: [u], ...over,
});
const OVERRIDE_PERM = ['Sales.PriceOverride'];

function withProduct(p: SaleCatalogProduct, opts: Parameters<typeof setup>[0] = {}) {
  const s = setup(opts);
  s.component.catalog.set([p]);
  return s;
}

describe('POS MRP (R3a)', () => {
  it('pre-fills the MRP-suggested price when there is no list price and sells it at MRP with no override', () => {
    const p = MRP_PRODUCT(MRP_UNIT({ mrp: 100, suggestedPrice: 100 }));
    const { component, create } = withProduct(p);
    component.addToCart(p);
    expect(component.lines.at(0).controls.unitPrice.value).toBe(100);
    expect(component.lineErrors()[0]).toBeNull();
    settle(); component.submit();
    expect(sentLine(create)).toMatchObject({ unitPrice: 100, overridePrice: false });
  });

  it('needs Sales.PriceOverride to lower an MRP-suggested price (DQ3)', () => {
    const p = MRP_PRODUCT(MRP_UNIT({ mrp: 100, suggestedPrice: 100 }));
    const { component } = withProduct(p);
    component.addToCart(p);
    component.lines.at(0).controls.unitPrice.setValue(90);
    expect(component.lineErrors()[0]).toContain('not allowed to change the price');
  });

  it('refuses a unit with neither price nor MRP for a cashier, but lets a PriceOverride holder type a manual price (OQ4)', () => {
    const p = MRP_PRODUCT(MRP_UNIT());
    const cashier = withProduct(p);
    cashier.component.addToCart(p);
    expect(cashier.component.lines.length).toBe(0);
    expect(cashier.toast.show).toHaveBeenCalled();
    TestBed.resetTestingModule();
    const owner = withProduct(p, { permissions: OVERRIDE_PERM });
    owner.component.addToCart(p);
    expect(owner.component.lines.length).toBe(1);
    owner.component.lines.at(0).controls.unitPrice.setValue(25);
    settle(); owner.component.submit();
    expect(sentLine(owner.create)).toMatchObject({ unitPrice: 25, overridePrice: true });
  });

  it('shows the MRP on the line and no warning at the MRP (AC-9)', () => {
    const p = MRP_PRODUCT(MRP_UNIT({ currentPrice: 100, mrp: 100, suggestedPrice: 100 }));
    const { component, fixture, el } = withProduct(p);
    component.addToCart(p);
    settle();
    expect(el.querySelector('[data-testid="line-mrp"]')?.textContent).toContain('₹100.00');
    expect(el.querySelector('[data-testid="above-mrp-badge"]')).toBeNull();
    expect(component.mrpReasonMissing()).toBe(false);
    fixture.detectChanges();
  });

  it('warns above MRP and blocks a cashier without Sales.PriceOverride (AC-10, AC-11)', () => {
    const p = MRP_PRODUCT(MRP_UNIT({ currentPrice: 105, mrp: 100, suggestedPrice: 105 }));
    const { component, el, fixture } = withProduct(p);
    component.addToCart(p);
    settle();
    expect(el.querySelector('[data-testid="above-mrp-badge"]')).not.toBeNull();
    expect(component.lineErrors()[0]).toBe('You are not allowed to sell above the MRP.');
    expect(component.completeSaleDisabledReason()).toContain('Fix the highlighted items');
    fixture.detectChanges();
  });

  it('asks a PriceOverride holder for a reason and sends it (AC-12, AC-13)', () => {
    const p = MRP_PRODUCT(MRP_UNIT({ currentPrice: 105, mrp: 100, suggestedPrice: 105 }));
    const { component, create } = withProduct(p, { permissions: OVERRIDE_PERM });
    component.addToCart(p);
    settle();
    expect(component.lineErrors()[0]).toBeNull();
    expect(component.completeSaleDisabledReason()).toBe('Give a reason for each item sold above its MRP.');
    component.lines.at(0).controls.aboveMrpReason.setValue('  old stock, loose sale ');
    settle();
    expect(component.completeSaleDisabledReason()).toBeNull();
    component.submit();
    expect(sentLine(create)).toMatchObject({ unitPrice: 105, aboveMrpReason: 'old stock, loose sale' });
  });

  it('blocks even a PriceOverride holder when the company setting is on (AC-14)', () => {
    const p = MRP_PRODUCT(MRP_UNIT({ currentPrice: 105, mrp: 100, suggestedPrice: 105 }), { blockSalesAboveMrp: true });
    const { component } = withProduct(p, { permissions: OVERRIDE_PERM });
    component.addToCart(p);
    settle();
    expect(component.lineErrors()[0]).toContain('blocked by the company setting');
  });

  it('does not send a reason for a line that is not above its MRP', () => {
    const p = MRP_PRODUCT(MRP_UNIT({ currentPrice: 90, mrp: 100, suggestedPrice: 90 }));
    const { component, create } = withProduct(p, { permissions: OVERRIDE_PERM });
    component.addToCart(p);
    component.lines.at(0).controls.aboveMrpReason.setValue('stale text');
    settle(); component.submit();
    expect(sentLine(create)).not.toHaveProperty('aboveMrpReason');
  });

  it('splits a line drawing two MRP layers but sends one request line; the parts from the server add up to one cart row (OQ3)', () => {
    const p = MRP_PRODUCT(MRP_UNIT({ currentPrice: 100, mrp: 100, suggestedPrice: 100, mrpLayers: [{ baseQty: 3, mrp: 100 }, { baseQty: 4, mrp: 110 }] }));
    const { component, preview } = withProduct(p, { preview: (r) => of(previewFor({ ...r, lines: r.lines.flatMap((l) => (l.qty === 5 ? [{ ...l, qty: 3 }, { ...l, qty: 2 }] : [l])) }, { sameRow: true })) });
    component.addToCart(p);
    component.lines.at(0).controls.qty.setValue(5);
    settle();
    const last = preview.mock.calls.at(-1)![0];
    expect(last.lines.map((l) => l.qty)).toEqual([5]);
    expect(component.mrpLabel(0)).toBe('MRP ₹100.00 / ₹110.00');
    expect(component.splitLabel(0)).toBe('3 × ₹100.00 · 2 × ₹110.00');
    // The cart still shows one row whose total is the sum of the parts.
    expect(component.lineViews()[0].lineTotal).toBe(500);
  });

  it('suggests each later line of the same product the MRP of its own cumulative FIFO layer', () => {
    const layers = [{ baseQty: 3, mrp: 100 }, { baseQty: 5, mrp: 110 }];
    const u1 = MRP_UNIT({ mrp: 100, suggestedPrice: 100, mrpLayers: layers });
    const u2 = MRP_UNIT({ productUnitId: 'pu-m2', displayName: 'Piece B', isDefault: false, mrp: 100, suggestedPrice: 100, mrpLayers: layers });
    const p = MRP_PRODUCT(u1, { units: [u1, u2] });
    const { component } = withProduct(p);
    component.addLine(p, u1);
    component.lines.at(0).controls.qty.setValue(3);
    component.addLine(p, u2);
    settle();
    expect(component.lines.at(1).controls.unitPrice.value).toBe(110);
    expect(component.lineReferences()).toEqual([100, 110]);
    expect(component.lineErrors()[1]).toBeNull();
    // Lowering to the first layer's MRP is a price change for the second line.
    component.lines.at(1).controls.unitPrice.setValue(100);
    expect(component.lineErrors()[1]).toContain('not allowed to change the price');
    // Earlier line shrinks: the second line's untouched price follows its new reference.
    component.lines.at(1).controls.unitPrice.setValue(110);
    component.lines.at(0).controls.qty.setValue(1);
    settle();
    expect(component.lineReferences()).toEqual([100, 100]);
    expect(component.lines.at(1).controls.unitPrice.value).toBe(100);
  });

  it('checks above-MRP before the bill discount for a tax-exclusive line', () => {
    const p = MRP_PRODUCT(MRP_UNIT({ currentPrice: 100, mrp: 110, suggestedPrice: 100 }));
    // 100 + 18% tax = 118 > 110, but after a 20 bill discount the previewed line total is 94.40.
    const preview = (r: SalePreviewRequest) => {
      const base = previewFor(r, { rate: 18 });
      const l = base.lines[0] as unknown as Record<string, number>;
      Object.assign(l, { taxable: 80, taxTotal: 14.4, lineTotal: 94.4 });
      return of(base);
    };
    const { component, el } = withProduct(p, { permissions: OVERRIDE_PERM, preview });
    component.addToCart(p);
    settle();
    expect(el.querySelector('[data-testid="above-mrp-badge"]')).not.toBeNull();
    expect(component.completeSaleDisabledReason()).toBe('Give a reason for each item sold above its MRP.');
  });

  it('copies the reason to every above-MRP row ("apply to all")', () => {
    const a = MRP_PRODUCT(MRP_UNIT({ currentPrice: 105, mrp: 100, suggestedPrice: 105 }));
    const b = MRP_PRODUCT(MRP_UNIT({ productUnitId: 'pu-n', currentPrice: 55, mrp: 50, suggestedPrice: 55 }), { productId: 'tea', sku: 'TEA', name: 'Tea' });
    const s = setup({ permissions: OVERRIDE_PERM });
    s.component.catalog.set([a, b]);
    s.component.addToCart(a);
    s.component.addToCart(b);
    settle();
    expect(s.component.multipleAbove()).toBe(true);
    s.component.lines.at(0).controls.aboveMrpReason.setValue('festival stock');
    s.component.applyReasonToAll(s.component.lines.at(0));
    expect(s.component.lines.at(1).controls.aboveMrpReason.value).toBe('festival stock');
  });

  it('maps lines[i].unitPrice and lines[i].aboveMrpReason server errors onto the row', () => {
    const p = MRP_PRODUCT(MRP_UNIT({ currentPrice: 105, mrp: 100, suggestedPrice: 105 }));
    const err = new HttpErrorResponse({ status: 400, error: { errors: { 'lines[0].aboveMrpReason': ['Give a reason for selling above the MRP.'], 'lines[0].unitPrice': ['Selling Soap above its MRP (100) is blocked.'] } } });
    const { component } = withProduct(p, { permissions: OVERRIDE_PERM, create: () => throwError(() => err) });
    component.addToCart(p);
    component.lines.at(0).controls.aboveMrpReason.setValue('x');
    settle(); component.submit();
    expect(component.lines.at(0).controls.aboveMrpReason.errors?.['server']).toContain('Give a reason');
    expect(component.rowServerError(component.lines.at(0))).toContain('is blocked');
  });
});

describe('POS gateway UPI QR (payment gateway)', () => {
  const BANK_QR: AccountOption = { id: 'bank-qr', name: 'HDFC', kind: 'Bank', branchId: null, hasUpiVpa: true };
  const BANK_PLAIN: AccountOption = { id: 'bank-plain', name: 'SBI', kind: 'Bank', branchId: null, hasUpiVpa: false };
  const on: Partial<GatewayAvailability> = { available: true, provider: 'Razorpay', upiAtPos: true, minAmount: 1, maxAmount: 100000 };
  const start = (gateway: Partial<GatewayAvailability> | undefined, accounts: AccountOption[], permissions = ['Sales.Receive']) => {
    const t = setup({ accounts, permissions, gateway });
    t.component.addToCart(PEN);
    t.component.form.controls.paymentMethod.setValue('Upi');
    t.fixture.detectChanges();
    return t;
  };
  const testId = (el: HTMLElement, id: string) => el.querySelector(`[data-testid="${id}"]`);

  it('offers the QR without a VPA when the gateway is used for UPI at POS, and passes useGateway to the dialog', () => {
    const { component, fixture, el } = start(on, [BANK_PLAIN]);
    expect(component.gatewayUpi()).toBe(true);
    expect(component.canUseQr()).toBe(true);
    expect(testId(el, 'no-vpa-hint')).toBeNull();
    expect(testId(el, 'upi-qr-note')!.textContent).toContain('confirmed automatically');
    settle(); component.submit();
    fixture.detectChanges();
    expect(component.qrSale()?.useGateway).toBe(true);
    expect(fixture.nativeElement.querySelector('app-upi-qr-dialog')).not.toBeNull();
  });

  it('keeps the shop QR flow when the switch is off or the gateway is not available (fails closed)', () => {
    for (const g of [{ ...on, upiAtPos: false }, { ...on, available: false }, undefined]) {
      TestBed.resetTestingModule();
      const { component } = start(g, [BANK_PLAIN]);
      expect(component.gatewayUpi()).toBe(false);
      expect(component.canUseQr()).toBe(false);
    }
  });

  it('does not offer the gateway QR to a user without Sales.Receive', () => {
    const { component } = start(on, [BANK_PLAIN], []);
    expect(component.gatewayUpi()).toBe(false);
    expect(component.canUseQr()).toBe(false);
  });

  it('gives the dialog a VPA account for the manual fallback', () => {
    const { component } = start(on, [BANK_PLAIN, BANK_QR]);
    component.form.patchValue({ accountId: 'bank-plain' });
    expect(component.shopQrAccountId()).toBe('bank-qr');
  });
});

describe('POS price levels (R3b)', () => {
  const lvl = (level: 'Retail' | 'Wholesale' | 'Special', price: number | null, levelUsed: 'Retail' | 'Wholesale' | 'Special' | null = level, scope: 'Company' | 'Branch' | null = 'Company') => ({ level, price, levelUsed, scope });
  const LEVELLED: SaleCatalogProduct = {
    productId: 'ink', sku: 'INK', name: 'Ink', category: null, baseUnitLabel: 'pc', quantityOnHand: 100, taxRatePercent: 0,
    units: [unit({
      productUnitId: 'pu-ink', unitId: 'pc', unitCode: 'pc', displayName: 'Piece', isDefault: true, currentPrice: 100, priceLevelUsed: 'Retail', priceScope: 'Company',
      levelPrices: [lvl('Retail', 100), lvl('Wholesale', 90, 'Wholesale', 'Branch'), lvl('Special', 100, 'Retail')],
    })],
  };
  const WALKIN = { id: 'c1', name: 'Walk-in', isActive: true, isWalkIn: true, defaultPriceLevel: 'Retail' };
  const TRADER = { id: 'c2', name: 'Trader', isActive: true, isWalkIn: false, defaultPriceLevel: 'Wholesale' };
  const levelSelect = (el: HTMLElement) => el.querySelector('[data-testid="bill-level-select"]') as HTMLSelectElement;
  const body = (create: { mock: { calls: unknown[][] } }) => create.mock.calls[0][0] as { priceLevel: string; lines: { unitPrice: number; overridePrice: boolean }[] };

  function pick(s: ReturnType<typeof setup>, id: string) {
    s.component.form.controls.customerId.setValue(id);
    s.fixture.detectChanges();
  }

  it('starts at Retail for the walk-in customer and sends the level', () => {
    const s = setup({ customers: [WALKIN, TRADER], products: [LEVELLED] });
    expect(s.component.billLevel()).toBe('Retail');
    s.component.addToCart(LEVELLED);
    s.settle();
    expect(s.component.lines.controls[0].controls.unitPrice.value).toBe(100);
    s.component.submit();
    expect(body(s.create).priceLevel).toBe('Retail');
    expect(body(s.create).lines[0].overridePrice).toBe(false);
  });

  it('defaults the bill level from the customer and prices lines from the catalog level prices without reloading', () => {
    const s = setup({ customers: [WALKIN, TRADER], products: [LEVELLED] });
    s.component.addToCart(LEVELLED);
    s.fixture.detectChanges();
    expect(s.component.lines.controls[0].controls.unitPrice.value).toBe(100);
    pick(s, 'c2');
    expect(s.component.billLevel()).toBe('Wholesale');
    expect(levelSelect(s.el).value).toBe('Wholesale');
    expect(s.component.lines.controls[0].controls.unitPrice.value).toBe(90);
    expect(s.catalog).toHaveBeenCalledTimes(1);
  });

  it('marks the level and the branch price on a line, and the fallback level the server used', () => {
    const s = setup({ customers: [WALKIN, TRADER], products: [LEVELLED] });
    s.component.addToCart(LEVELLED);
    pick(s, 'c2');
    expect(s.el.querySelector('[data-testid="line-level"]')!.textContent).toContain('Wholesale · branch price');
    s.component.billLevel.set('Special');
    s.fixture.detectChanges();
    expect(s.el.querySelector('[data-testid="line-level"]')!.textContent!.trim()).toBe('Retail');
  });

  it('a cashier without price override cannot bill cheaper than the customer default (DQ2): blocked before save', () => {
    const s = setup({ customers: [WALKIN, { ...TRADER, defaultPriceLevel: 'Retail' }], products: [LEVELLED] });
    s.component.addToCart(LEVELLED);
    pick(s, 'c2');
    s.component.billLevel.set('Wholesale');
    s.settle();
    expect(s.component.levelBlock()).toContain('not allowed to bill Trader at Wholesale prices');
    expect(s.el.querySelector('[data-testid="level-blocked"]')).not.toBeNull();
    expect(s.component.completeSaleDisabledReason()).toContain('not allowed to bill Trader');
    s.component.submit();
    expect(s.create).not.toHaveBeenCalled();
  });

  it('allows the cheaper level with Sales.PriceOverride', () => {
    const s = setup({ permissions: ['Sales.PriceOverride'], customers: [WALKIN, { ...TRADER, defaultPriceLevel: 'Retail' }], products: [LEVELLED] });
    s.component.addToCart(LEVELLED);
    pick(s, 'c2');
    s.component.billLevel.set('Wholesale');
    s.settle();
    expect(s.component.levelBlock()).toBeNull();
    s.component.submit();
    expect(body(s.create).priceLevel).toBe('Wholesale');
  });

  it('does not block a level that is not cheaper on any line', () => {
    const s = setup({ customers: [WALKIN, { ...TRADER, defaultPriceLevel: 'Retail' }], products: [LEVELLED] });
    s.component.addToCart(LEVELLED);
    pick(s, 'c2');
    s.component.billLevel.set('Special');
    s.settle();
    expect(s.component.levelBlock()).toBeNull();
  });

  it('shows the server error on priceLevel next to the selector', () => {
    const s = setup({
      permissions: ['Sales.PriceOverride'], customers: [WALKIN], products: [LEVELLED],
      create: () => throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { priceLevel: ['You are not allowed to bill Walk-in at Wholesale prices.'] } } })),
    });
    s.component.addToCart(LEVELLED);
    s.component.billLevel.set('Wholesale');
    s.settle();
    s.component.submit();
    s.fixture.detectChanges();
    expect(s.el.querySelector('[data-testid="level-server-error"]')!.textContent).toContain('not allowed to bill Walk-in');
  });

  it('keeps an MRP-suggested unit working at any level (R3a)', () => {
    const MRP_ONLY: SaleCatalogProduct = {
      ...LEVELLED, productId: 'mrp', units: [unit({ productUnitId: 'pu-mrp', isDefault: true, currentPrice: null, mrp: 50, suggestedPrice: 50, levelPrices: [lvl('Retail', null, null, null), lvl('Wholesale', null, null, null)] })],
    };
    const s = setup({ customers: [WALKIN, TRADER], products: [MRP_ONLY] });
    s.component.addToCart(MRP_ONLY);
    pick(s, 'c2');
    expect(s.component.lines.controls[0].controls.unitPrice.value).toBe(50);
    expect(s.el.querySelector('[data-testid="line-level"]')).toBeNull();
  });
});

describe('POS offers (R5a)', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  const offer = (name: string, amount: number, kind: 'LinePercent' | 'BillAmount' = 'LinePercent') => ({ id: name, name, kind, value: 10, amount });
  /** The server's answer with a 10% line offer on every line and optionally a bill offer: the tax figures already contain them. */
  const withOffers = (bill = 0) => (r: SalePreviewRequest) => {
    const p = previewFor({ ...r, lines: r.lines.map((l) => ({ ...l, discount: l.discount + l.qty * l.unitPrice * 0.1 })) });
    return of({ ...p, discountTotal: p.discountTotal + bill, grandTotal: p.grandTotal - bill } as TaxDocumentPreview);
  };
  const lines = (tax: TaxDocumentPreview, mrp: number | null = null) =>
    tax.lines.map((l) => ({ qty: 1, unitPrice: 90, mrp, aboveMrp: false, stockShort: false, offer: offer('Snack Week', l.gross * 0.1) }));

  it('lists the offers, keeps the manual discount apart, tags the row and pays the offer total', () => {
    const { component, el, create } = setup({ preview: withOffers(30), sale: (tax) => ({ lines: lines(tax), billOffer: offer('New Year Saver', 30, 'BillAmount') }) });
    component.addToCart(PEN);
    component.lines.at(0).controls.qty.setValue(10);
    settle();
    const texts = [...el.querySelectorAll('[data-testid="applied-offer"]')].map((x) => x.textContent!.replace(/\s+/g, ' ').trim());
    expect(texts[0]).toContain('Snack Week');
    expect(texts[0]).toContain('90.00');
    expect(texts[1]).toContain('Whole bill');
    expect(el.querySelector('[data-testid="offers-total"]')!.textContent).toContain('120.00');
    expect(el.querySelector('[data-testid="total-discount"]')!.textContent).toContain('0.00');
    expect(el.querySelector('[data-testid="line-offer"]')!.textContent).toContain('Snack Week');
    expect(el.querySelector('[data-testid="total-saved"]')!.textContent).toContain('120.00');
    component.submit();
    expect(create.mock.calls[0][0]).toMatchObject({ expectedGrandTotal: 780 });
    expect(JSON.stringify(create.mock.calls[0][0])).not.toContain('Snack Week'); // the client never sends an offer (BR13)
  });

  it('says how much more the next bill offer needs', () => {
    const { component, el } = setup({ sale: () => ({ nextBillOffer: { name: 'New Year Saver', missingAmount: 43.85 } }) });
    component.addToCart(PEN);
    settle();
    expect(el.querySelector('[data-testid="next-offer"]')!.textContent).toContain('Add ₹43.85 more for New Year Saver.');
  });

  it('counts an offer against the MRP: no reason is asked when the offer brings the price under it', () => {
    const above: SaleCatalogProduct = { ...PEN, productId: 'mrp', units: [unit({ productUnitId: 'pu-m', isDefault: true, currentPrice: 100, mrp: 95, suggestedPrice: 100, mrpLayers: [{ baseQty: 50, mrp: 95 }] })] } as SaleCatalogProduct;
    const { component, el } = setup({ products: [above], preview: withOffers(), sale: (tax) => ({ lines: lines(tax, 95) }) });
    component.addToCart(above);
    settle();
    expect(el.querySelector('[data-testid="above-mrp-badge"]')).toBeNull();
    expect(component.completeSaleDisabledReason()).toBeNull();
    expect(component.totalSaved()).toBe(5); // 95 - 90, the offer is not counted twice
  });

  // ---- "or %" is a percentage of the price after the offer (BR14) ----
  /** A server with an offer of `offerPct` on every line; it refuses a manual discount larger than what the offer leaves. */
  const server = (offerPct: number) => ({
    permissions: OVERRIDE_PERM,
    preview: (r: SalePreviewRequest) => {
      const over = r.lines.findIndex((l) => l.discount > l.qty * l.unitPrice * (1 - offerPct / 100));
      if (over >= 0) return throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { [`lines[${over}].discount`]: ['More than its price after the offer.'] } } }));
      return of(previewFor({ ...r, lines: r.lines.map((l) => ({ ...l, discount: l.discount + (l.qty * l.unitPrice * offerPct) / 100 })) }) as TaxDocumentPreview);
    },
    sale: (tax: TaxDocumentPreview) => ({ lines: offerPct === 0 ? [] : tax.lines.map((l) => ({ qty: 1, unitPrice: 1, mrp: null, aboveMrp: false, stockShort: false, offer: offer('Deal', (l.gross * offerPct) / 100) })) }),
  });
  /** One RICE row (60 per kg) with a % typed. */
  const withPercent = (offerPct: number, qty: number, pct: number) => {
    const t = setup(server(offerPct));
    t.component.addToCart(RICE);
    const row = t.component.lines.at(0);
    row.controls.qty.setValue(qty);
    row.controls.discountPercent.setValue(pct);
    t.component.onPercentInput(row);
    return { ...t, row, discount: () => row.controls.discount.value };
  };

  it('takes the % from the price after the offer, and blocks the sale until that amount has its own answer', () => {
    const { component, create, discount } = withPercent(10, 10, 10); // 600, offer 60
    expect(discount()).toBe(60); // the offer is not known yet
    settle();
    expect(discount()).toBe(54);
    expect(component.completeSaleDisabledReason()).toBe('Calculating tax…');
    component.submit();
    expect(create).not.toHaveBeenCalled();
    settle();
    expect(component.completeSaleDisabledReason()).toBeNull();
    component.submit();
    expect(create.mock.calls[0][0]).toMatchObject({ expectedGrandTotal: 486, lines: [{ discount: 54 }] });
  });

  it('still finds the offer when the server refuses the first amount (50% offer, 60% typed)', () => {
    const { component, discount } = withPercent(50, 10, 60);
    settle(); // 360 is more than the 300 left: refused, so the offer is asked for without it
    expect(component.previewError()).toBeNull();
    settle();
    expect(discount()).toBe(180);
    settle();
    expect(component.completeSaleDisabledReason()).toBeNull();
  });

  it('asks a fixed number of times when the server keeps refusing', () => {
    const refuse = () => throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { lines: ['No.'] } } }));
    const { component, preview } = setup({ permissions: OVERRIDE_PERM, preview: refuse });
    component.addToCart(RICE);
    component.lines.at(0).controls.discountPercent.setValue(10);
    component.onPercentInput(component.lines.at(0));
    for (let i = 0; i < 6; i++) settle();
    expect(preview).toHaveBeenCalledTimes(2);
    expect(component.previewError()).toContain('No.');
  });

  it('follows the quantity, needs no second request without an offer, and never moves a typed amount', () => {
    const a = withPercent(10, 10, 10);
    settle(); settle();
    a.row.controls.qty.setValue(20);
    a.component.onGrossInput(a.row);
    settle();
    expect(a.discount()).toBe(108); // (1200 - 120) x 10%
    a.row.controls.discount.setValue(50);
    a.component.onDiscountAmountInput(a.row);
    settle(); settle();
    expect(a.discount()).toBe(50);
  });

  it('without an offer the % is of the full price and is asked once', () => {
    const { component, preview, discount } = withPercent(0, 10, 10);
    settle(); settle();
    expect(discount()).toBe(60);
    expect(preview).toHaveBeenCalledTimes(1);
    expect(component.completeSaleDisabledReason()).toBeNull();
  });
});
