import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { provideChargeStubs } from '../purchases-testing';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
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
import { AiAssistTracker } from '../../../shared/ai/ai-assist-tracker';

function setup(fail = false) {
  const create = vi.fn<(...args: unknown[]) => unknown>(() => (fail ? throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { notes: ['No.'] } } })) : of({ id: 'po-1', purchaseNo: 'PO-1' })));
  TestBed.configureTestingModule({
    imports: [PurchaseForm],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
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
  c.form.patchValue({ supplierId: 's1' });
  c.lines.at(0).patchValue({ productId: 'pen', productUnitId: 'pu', qty: 2, rate: 5 });
  return { c, create, tracker: fixture.debugElement.injector.get(AiAssistTracker) };
}

describe('PurchaseForm AI assist payload', () => {
  const body = (fn: ReturnType<typeof vi.fn>) => fn.mock.calls[0][0] as Record<string, unknown>;

  it('submit_noAcceptedSuggestion_sendsNoAiAssistedFieldsKey', () => {
    const { c, create } = setup();
    c.form.patchValue({ notes: 'typed' });
    c.submit();
    expect(create).toHaveBeenCalledTimes(1);
    expect(body(create)).not.toHaveProperty('aiAssistedFields');
    expect(body(create)['notes']).toBe('typed');
  });

  it('submit_notesMarked_sendsMarkerAndResetsTracker', () => {
    const { c, create, tracker } = setup();
    c.form.patchValue({ notes: 'Urgent delivery.' });
    tracker.mark('notes', 'CorrectEnglish', 'en');
    c.submit();
    expect(body(create)['aiAssistedFields']).toEqual([{ field: 'notes', mode: 'CorrectEnglish', language: 'en' }]);
    expect(tracker.count()).toBe(0);
  });

  it('submit_markerButNotesBlank_omitsAiAssistedFields', () => {
    const { c, create, tracker } = setup();
    tracker.mark('notes', 'Shorter');
    c.submit();
    expect(body(create)).not.toHaveProperty('aiAssistedFields');
  });

  it('submit_serverError_keepsTheMarker', () => {
    const { c, create, tracker } = setup(true);
    c.form.patchValue({ notes: 'Urgent delivery.' });
    tracker.mark('notes', 'Shorter');
    c.submit();
    expect(create).toHaveBeenCalledTimes(1);
    expect(tracker.count()).toBe(1);
  });
});
