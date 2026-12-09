import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { ExpenseForm } from './expense-form';
import { ExpensesService } from '../expenses.service';
import { CashBankService } from '../../cash-bank/cash-bank.service';
import { CurrenciesService } from '../../../administration/currencies/currencies.service';
import { ExchangeRatesService } from '../../../administration/exchange-rates/exchange-rates.service';
import { AiAssistTracker } from '../../../../shared/ai/ai-assist-tracker';

function setup(create = vi.fn((..._a: unknown[]) => of({ id: 'e1', expenseNo: 'EXP-0001' }))) {
  TestBed.configureTestingModule({
    imports: [ExpenseForm],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: ExpensesService, useValue: { create, categories: () => of([{ id: 'c1', name: 'Rent', isActive: true }]) } },
      { provide: CashBankService, useValue: { options: () => of([]) } },
      { provide: CurrenciesService, useValue: { list: () => of([{ id: 'inr', code: 'INR', isActive: true, isBase: true, decimalPrecision: 2 }]) } },
      { provide: ExchangeRatesService, useValue: { resolve: () => of({ rateToBase: 1, baseCurrencyDecimalPrecision: 2 }) } },
    ],
  });
  vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const fixture = TestBed.createComponent(ExpenseForm);
  fixture.detectChanges();
  const cmp = fixture.componentInstance;
  cmp.form.patchValue({ categoryId: 'c1', amount: 100, notes: 'Shop rent.' });
  return { cmp, create, tracker: fixture.debugElement.injector.get(AiAssistTracker) };
}

const bodyOf = (create: ReturnType<typeof vi.fn>) => create.mock.calls[0][0] as Record<string, unknown>;

describe('ExpenseForm AI assist payload', () => {
  it('submit_noAcceptedSuggestion_sendsNoAiAssistedFieldsKey', () => {
    const { cmp, create } = setup();
    cmp.submit();
    expect(create).toHaveBeenCalledTimes(1);
    expect(bodyOf(create)).not.toHaveProperty('aiAssistedFields');
    expect(bodyOf(create)).toMatchObject({ categoryId: 'c1', amount: 100, paymentMethod: 'Cash', reference: null, notes: 'Shop rent.' });
  });

  it('submit_notesMarked_sendsMarkerAndResetsTracker', () => {
    const { cmp, create, tracker } = setup();
    tracker.mark('notes', 'CorrectEnglish', 'en');
    cmp.submit();
    expect(bodyOf(create)['aiAssistedFields']).toEqual([{ field: 'notes', mode: 'CorrectEnglish', language: 'en' }]);
    expect(tracker.count()).toBe(0);
  });

  it('submit_serverError_keepsTheMarker', () => {
    const { cmp, tracker } = setup(vi.fn(() => throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { amount: ['No'] } } }))));
    tracker.mark('notes', 'Shorter');
    cmp.submit();
    expect(tracker.has('notes')).toBe(true);
    expect(tracker.count()).toBe(1);
  });
});
