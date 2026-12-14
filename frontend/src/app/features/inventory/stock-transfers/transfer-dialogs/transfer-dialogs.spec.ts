import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { AiAssistTracker } from '../../../../shared/ai/ai-assist-tracker';
import { IdempotentSubmission } from '../../../../core/idempotency';
import { ProductUnitsLookup } from '../product-units-lookup';
import { StockTransfersService } from '../stock-transfers.service';
import { TransferApproveDialog } from './transfer-approve-dialog';
import { TransferReceiveDialog } from './transfer-receive-dialog';
import { TransferResolveDialog } from './transfer-resolve-dialog';
import { dispatchedLine, line, transfer } from '../test-fixtures';

const unit = (id: string, unitCode: string, factor: number, dp: number, isBaseUnit = false) => ({
  id, unitCode, displayName: unitCode, decimalPlaces: dp, conversionFactorToBase: factor, isBaseUnit, isActive: true,
});
const PEN_UNITS = [unit('pc', 'pc', 1, 0, true), unit('box', 'box', 10, 0)];

function setup<T>(component: new () => T, t = transfer('Approved', [line(), line({ id: 'l2', lineNo: 2, productId: 'rice', productName: 'Rice' })]), service: Record<string, unknown> = {}, submission?: IdempotentSubmission) {
  TestBed.configureTestingModule({
    imports: [component],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: StockTransfersService, useValue: service },
      { provide: ProductUnitsLookup, useValue: { units: () => of(PEN_UNITS) } },
    ],
  });
  const fixture = TestBed.createComponent(component);
  fixture.componentRef.setInput('transfer', t);
  if (submission) fixture.componentRef.setInput('submission', submission);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const input = (id: string, value: string) => {
    const e = el.querySelector(`[data-testid="${id}"]`) as HTMLInputElement | HTMLSelectElement;
    e.value = value;
    e.dispatchEvent(new Event(e instanceof HTMLSelectElement ? 'change' : 'input'));
    fixture.detectChanges();
  };
  const submit = () => {
    const buttons = Array.from(el.querySelectorAll('.actions ui-button button')) as HTMLButtonElement[];
    buttons.find((b) => /Dispatch|Receive|Resolve/.test(b.textContent ?? '') && !/All:/.test(b.textContent ?? ''))!.click();
    fixture.detectChanges();
  };
  return { fixture, component: fixture.componentInstance, el, input, submit };
}

const http = (status: number, errors?: Record<string, string[]>) => new HttpErrorResponse({ status, error: errors ? { errors } : undefined });

describe('TransferReceiveDialog', () => {
  const dispatched = transfer('Dispatched', [dispatchedLine(), dispatchedLine({ id: 'l2', lineNo: 2, productId: 'rice', productName: 'Rice' }), dispatchedLine({ id: 'l3', lineNo: 3, outstandingBaseQty: 0, receivedBaseQty: 50 })]);

  it('shows only outstanding lines, defaulting accepted to the outstanding quantity', () => {
    const receive = vi.fn(() => of({ receiptId: 'r', transfer: transfer('Completed') }));
    const { component, submit } = setup(TransferReceiveDialog, dispatched, { receive });
    expect(component.rows().map((r) => r.lineId)).toEqual(['l1', 'l2']);
    submit();
    expect(receive).toHaveBeenCalledWith('t1', {
      notes: null,
      lines: [{ lineId: 'l1', productUnitId: 'box', acceptedQuantity: 5, damagedQuantity: 0 }, { lineId: 'l2', productUnitId: 'box', acceptedQuantity: 5, damagedQuantity: 0 }],
    }, expect.any(String));
  });

  it('allows a partial receipt with damaged goods and refuses excess', () => {
    const receive = vi.fn(() => of({ receiptId: 'r', transfer: transfer('PartiallyReceived') }));
    const { el, input, submit } = setup(TransferReceiveDialog, dispatched, { receive });
    input('receive-accepted-0', '3');
    input('receive-damaged-0', '1');
    input('receive-accepted-1', '0');
    submit();
    expect((receive.mock.calls[0] as unknown as [string, { lines: unknown[] }])[1].lines).toEqual([
      { lineId: 'l1', productUnitId: 'box', acceptedQuantity: 3, damagedQuantity: 1 },
      { lineId: 'l2', productUnitId: 'box', acceptedQuantity: 0, damagedQuantity: 0 },
    ]);

    input('receive-accepted-0', '5');
    input('receive-damaged-0', '1');
    submit();
    expect(el.querySelector('[data-testid="receive-row-error-0"]')!.textContent).toMatch(/exceeds the outstanding/i);
    expect(receive).toHaveBeenCalledTimes(1);
  });

  it('reuses the key on retry after a timeout and uses a new one for the next receipt', () => {
    const keys: string[] = [];
    let n = 0;
    const receive = vi.fn((_id: string, _b: unknown, key: string) => {
      keys.push(key);
      return ++n === 1 ? throwError(() => http(504)) : of({ receiptId: 'r', transfer: transfer('PartiallyReceived') });
    });
    const { submit } = setup(TransferReceiveDialog, dispatched, { receive });
    submit();
    submit();
    expect(keys[1]).toBe(keys[0]);
    submit();
    expect(keys[2]).not.toBe(keys[1]);
  });
});

describe('TransferResolveDialog', () => {
  const dispatched = transfer('PartiallyReceived', [dispatchedLine(), dispatchedLine({ id: 'l2', lineNo: 2, outstandingBaseQty: 0, receivedBaseQty: 50 }), dispatchedLine({ id: 'l3', lineNo: 3, outstandingBaseQty: 7 })]);

  it('lists outstanding lines and requires an action per line and a reason', () => {
    const resolve = vi.fn(() => of({ receiptId: 'r', transfer: transfer('Completed') }));
    const { component, el, input, submit } = setup(TransferResolveDialog, dispatched, { resolve });
    expect(component.rows().map((r) => r.lineId)).toEqual(['l1', 'l3']);
    submit();
    expect(el.querySelector('[data-testid="resolve-row-error-0"]')).not.toBeNull();
    expect(el.querySelector('[data-testid="resolve-error"]')!.textContent).toMatch(/reason is required/i);
    expect(resolve).not.toHaveBeenCalled();

    input('resolve-action-0', 'WriteOff');
    input('resolve-action-1', 'ReturnToSource');
    input('resolve-reason', ' Lost in transit ');
    submit();
    expect(resolve).toHaveBeenCalledWith('t1', { reason: 'Lost in transit', lines: [{ lineId: 'l1', action: 'WriteOff' }, { lineId: 'l3', action: 'ReturnToSource' }] }, expect.any(String));
  });

  it('shows a server refusal (company-level only) in the banner and keeps the dialog open', () => {
    const resolve = vi.fn(() => throwError(() => http(400, { sourceLocationId: ['Resolve is company-level only.'] })));
    const { component, el, input, submit } = setup(TransferResolveDialog, dispatched, { resolve });
    const done = vi.fn();
    component.done.subscribe(done);
    input('resolve-action-0', 'WriteOff');
    input('resolve-action-1', 'WriteOff');
    input('resolve-reason', 'x');
    submit();
    expect(el.querySelector('[data-testid="resolve-error"]')!.textContent).toContain('company-level only');
    expect(done).not.toHaveBeenCalled();
  });
});

describe('TransferReceiveDialog AI assist payload', () => {
  const dispatched = transfer('Dispatched', [dispatchedLine()]);
  const sent = (receive: ReturnType<typeof vi.fn>) => receive.mock.calls[0][1] as Record<string, unknown>;
  const trackerOf = (h: ReturnType<typeof setup>) => h.fixture.debugElement.injector.get(AiAssistTracker);

  it('submit_noAcceptedSuggestion_sendsNoAiAssistedFieldsKey', () => {
    const receive = vi.fn((..._a: unknown[]) => of({ receiptId: 'r', transfer: transfer('Completed') }));
    const h = setup(TransferReceiveDialog, dispatched, { receive });
    (h.component as TransferReceiveDialog).notes.set('all there');
    h.submit();
    expect(sent(receive)).not.toHaveProperty('aiAssistedFields');
    expect(sent(receive)['notes']).toBe('all there');
  });

  it('submit_notesMarked_sendsMarkerAndResetsTracker', () => {
    const receive = vi.fn((..._a: unknown[]) => of({ receiptId: 'r', transfer: transfer('Completed') }));
    const h = setup(TransferReceiveDialog, dispatched, { receive });
    (h.component as TransferReceiveDialog).notes.set('All there.');
    trackerOf(h).mark('notes', 'CorrectEnglish', 'en');
    h.submit();
    expect(sent(receive)['aiAssistedFields']).toEqual([{ field: 'notes', mode: 'CorrectEnglish', language: 'en' }]);
    expect(trackerOf(h).count()).toBe(0);
  });

  it('submit_serverError_keepsTheMarker', () => {
    const receive = vi.fn((..._a: unknown[]) => throwError(() => http(400, { status: ['Not dispatched.'] })));
    const h = setup(TransferReceiveDialog, dispatched, { receive });
    (h.component as TransferReceiveDialog).notes.set('All there.');
    trackerOf(h).mark('notes', 'Shorter');
    h.submit();
    expect(receive).toHaveBeenCalledTimes(1);
    expect(trackerOf(h).count()).toBe(1);
  });

  it('dialogInstances_haveIndependentTrackers', () => {
    const h = setup(TransferReceiveDialog, dispatched, { receive: vi.fn() });
    const second = TestBed.createComponent(TransferReceiveDialog);
    second.componentRef.setInput('transfer', dispatched);
    second.detectChanges();
    const other = second.debugElement.injector.get(AiAssistTracker);
    expect(other).not.toBe(trackerOf(h));
    trackerOf(h).mark('notes', 'Shorter');
    expect(other.count()).toBe(0);
  });
});

describe('TransferResolveDialog AI assist payload', () => {
  const dispatched = transfer('PartiallyReceived', [dispatchedLine()]);
  const trackerOf = (h: ReturnType<typeof setup>) => h.fixture.debugElement.injector.get(AiAssistTracker);
  const fill = (h: ReturnType<typeof setup>) => {
    h.input('resolve-action-0', 'WriteOff');
    h.input('resolve-reason', 'Lost in transit');
  };

  it('submit_acceptedSuggestion_sendsAiAssistedFieldsAndResetsTracker', () => {
    const resolve = vi.fn((..._a: unknown[]) => of({ receiptId: 'r', transfer: transfer('Completed') }));
    const h = setup(TransferResolveDialog, dispatched, { resolve });
    fill(h);
    trackerOf(h).mark('reason', 'CorrectEnglish', 'en');
    h.submit();
    expect((resolve.mock.calls[0][1] as Record<string, unknown>)['aiAssistedFields']).toEqual([{ field: 'reason', mode: 'CorrectEnglish', language: 'en' }]);
    expect(trackerOf(h).count()).toBe(0);
  });

  it('submit_noSuggestion_omitsAiAssistedFields', () => {
    const resolve = vi.fn((..._a: unknown[]) => of({ receiptId: 'r', transfer: transfer('Completed') }));
    const h = setup(TransferResolveDialog, dispatched, { resolve });
    fill(h);
    h.submit();
    expect(resolve.mock.calls[0][1]).not.toHaveProperty('aiAssistedFields');
  });
});

describe('TransferApproveDialog AI assist payload', () => {
  const requested = transfer('Requested', [line()]);
  const trackerOf = (h: ReturnType<typeof setup>) => h.fixture.debugElement.injector.get(AiAssistTracker);
  const confirm = (h: ReturnType<typeof setup>) => {
    (h.el.querySelector('[data-testid="approve-confirm"] button') as HTMLButtonElement).click();
    h.fixture.detectChanges();
  };

  it('submit_reducedWithAcceptedSuggestion_sendsAiAssistedFields', () => {
    const approve = vi.fn((..._a: unknown[]) => of(transfer('Approved')));
    const h = setup(TransferApproveDialog, requested, { approve });
    h.input('approve-qty-0', '3');
    h.input('approve-reason', 'Short stock');
    trackerOf(h).mark('reason', 'Shorter');
    confirm(h);
    const body = approve.mock.calls[0][2] as Record<string, unknown>;
    expect(body['aiAssistedFields']).toEqual([{ field: 'reason', mode: 'Shorter' }]);
    expect(trackerOf(h).count()).toBe(0);
  });

  it('submit_noSuggestion_omitsAiAssistedFields', () => {
    const approve = vi.fn((..._a: unknown[]) => of(transfer('Approved')));
    const h = setup(TransferApproveDialog, requested, { approve });
    h.input('approve-qty-0', '3');
    h.input('approve-reason', 'Short stock');
    confirm(h);
    expect(approve.mock.calls[0][2]).not.toHaveProperty('aiAssistedFields');
  });

  it('submit_markerButNotReduced_omitsAiAssistedFields', () => {
    const approve = vi.fn((..._a: unknown[]) => of(transfer('Approved')));
    const h = setup(TransferApproveDialog, requested, { approve });
    trackerOf(h).mark('reason', 'Shorter');
    confirm(h);
    expect(approve.mock.calls[0][2]).not.toHaveProperty('aiAssistedFields');
  });
});
