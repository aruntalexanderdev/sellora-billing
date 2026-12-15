import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { TransferForm } from './transfer-form';
import { CashBankService } from '../cash-bank.service';
import { AiAssistTracker } from '../../../../shared/ai/ai-assist-tracker';
import { availableBalance } from '../cash-bank.models';

const acct = (id: string, balance: number | null, overdraftLimit = 0) => ({ id, name: id, kind: 'Bank', reference: null, isActive: true, balance, reconciledBalance: balance, unreconciledCount: 0, overdraftLimit });

function setup(transfer = vi.fn(() => of(undefined)), destinations: { id: string; name: string; kind: string }[] = []) {
  TestBed.configureTestingModule({
    imports: [TransferForm],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([{ path: '**', children: [] }]),
      { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap({}) } } },
      { provide: CashBankService, useValue: { list: () => of({ items: [acct('a', 100, 50), acct('b', 0), acct('hidden', null)], baseCurrencySymbol: '₹' }), transferDestinations: () => of(destinations), transfer } },
    ],
  });
  const fixture = TestBed.createComponent(TransferForm);
  fixture.detectChanges();
  const tracker = fixture.debugElement.injector.get(AiAssistTracker);
  return { fixture, cmp: fixture.componentInstance, el: fixture.nativeElement as HTMLElement, transfer, tracker };
}

describe('TransferForm', () => {
  it('offers head-office accounts as a destination only, never as a source (R1, D5)', () => {
    const { cmp } = setup(undefined, [{ id: 'hq', name: 'HQ bank', kind: 'Bank' }, { id: 'a', name: 'a', kind: 'Bank' }]);
    expect(cmp.toChoices().map((a) => a.id)).toContain('hq');
    expect(cmp.toChoices().filter((a) => a.id === 'a')).toHaveLength(1); // already in the list: not duplicated
    expect(cmp.fromChoices().map((a) => a.id)).not.toContain('hq');
    cmp.form.patchValue({ toAccountId: 'hq' });
    expect(cmp.to()?.balance).toBeNull();
  });

  it('computes available balance as balance + overdraft, nothing for hidden balances', () => {
    expect(availableBalance({ balance: 100, overdraftLimit: 50 })).toBe(150);
    expect(availableBalance({ balance: null, overdraftLimit: 50 })).toBeNull();
  });

  it('shows available balance and warns only beyond it', () => {
    const { cmp, fixture, el } = setup();
    cmp.form.patchValue({ fromAccountId: 'a', amount: 120 });
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="available"]')?.textContent).toContain('150.00');
    expect(el.querySelector('[data-testid="overdraw"]')).toBeNull();
    cmp.form.patchValue({ amount: 151 });
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="overdraw"]')).not.toBeNull();
    cmp.form.patchValue({ fromAccountId: 'hidden' });
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="available"]')).toBeNull();
  });

  it('sends an Idempotency-Key and reuses it for an identical retry after a network failure', () => {
    const transfer = vi.fn().mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 0 }))).mockReturnValue(of(undefined));
    const { cmp } = setup(transfer);
    cmp.form.patchValue({ fromAccountId: 'a', toAccountId: 'b', amount: 10 });
    cmp.submit();
    cmp.submit();
    expect(transfer.mock.calls[0][1]).toBeTruthy();
    expect(transfer.mock.calls[1][1]).toBe(transfer.mock.calls[0][1]);
  });

  it('maps overdraft and source-account 400s onto amount and fromAccountId', () => {
    const transfer = vi.fn(() => throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { amount: ['Overdraft limit exceeded'], fromAccountId: ['Not an account of the active branch'] } } })));
    const { cmp, fixture, el } = setup(transfer);
    cmp.form.patchValue({ fromAccountId: 'a', toAccountId: 'b', amount: 10 });
    cmp.submit();
    fixture.detectChanges();
    expect(cmp.form.controls.amount.errors?.['server']).toBe('Overdraft limit exceeded');
    expect(el.textContent).toContain('Not an account of the active branch');
    expect(el.textContent).not.toContain('Enter an amount greater than zero');
  });
});

describe('TransferForm AI assist payload', () => {
  const body = (t: ReturnType<typeof vi.fn>) => (t.mock.calls[0] as unknown as [Record<string, unknown>])[0];
  const fill = (cmp: ReturnType<typeof setup>['cmp']) => cmp.form.patchValue({ fromAccountId: 'a', toAccountId: 'b', amount: 10, notes: 'Moved cash' });

  it('submit_noAcceptedSuggestion_sendsNoAiAssistedFieldsKey', () => {
    const { cmp, transfer } = setup();
    fill(cmp);
    cmp.submit();
    expect(body(transfer)).not.toHaveProperty('aiAssistedFields');
    expect(body(transfer)).toMatchObject({ fromAccountId: 'a', toAccountId: 'b', amount: 10, notes: 'Moved cash' });
  });

  it('submit_notesMarked_sendsMarkerAndResetsTracker', () => {
    const { cmp, transfer, tracker } = setup();
    fill(cmp);
    tracker.mark('notes', 'CorrectEnglish', 'en');
    cmp.submit();
    expect(body(transfer)['aiAssistedFields']).toEqual([{ field: 'notes', mode: 'CorrectEnglish', language: 'en' }]);
    expect(tracker.count()).toBe(0);
  });

  it('submit_serverError_keepsTheMarker', () => {
    const transfer = vi.fn(() => throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { amount: ['No'] } } })));
    const { cmp, tracker } = setup(transfer);
    fill(cmp);
    tracker.mark('notes', 'Shorter');
    cmp.submit();
    expect(tracker.count()).toBe(1);
  });
});
