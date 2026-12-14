import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { AiAssistTracker } from '../../../../shared/ai/ai-assist-tracker';
import type { ConsignmentReceipt } from '../../shipments/shipments.models';
import { ConsignmentsService } from '../consignments.service';
import { ReceiptRejectDialog } from './receipt-reject-dialog';

function setup() {
  const reject = vi.fn((..._a: unknown[]) => of({ id: 'r1' } as unknown as ConsignmentReceipt));
  TestBed.configureTestingModule({ imports: [ReceiptRejectDialog], providers: [{ provide: ConsignmentsService, useValue: { rejectReceipt: reject } }] });
  const fixture = TestBed.createComponent(ReceiptRejectDialog);
  fixture.componentRef.setInput('receipt', { id: 'r1', consignmentId: 'c1', sequence: 1 } as unknown as ConsignmentReceipt);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const submit = (reason: string) => {
    const t = el.querySelector('[data-testid="reject-reason"]') as HTMLTextAreaElement;
    t.value = reason;
    t.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    (el.querySelector('[data-testid="reject-submit"] button') as HTMLButtonElement).click();
    fixture.detectChanges();
  };
  return { fixture, reject, submit, tracker: fixture.debugElement.injector.get(AiAssistTracker) };
}

describe('ReceiptRejectDialog AI assist payload', () => {
  it('submit_acceptedSuggestion_sendsAiAssistedFieldsAndResetsTracker', () => {
    const { reject, submit, tracker } = setup();
    tracker.mark('reason', 'CorrectEnglish', 'en');
    submit('Wrong count');
    expect(reject.mock.calls[0].slice(0, 3)).toEqual(['c1', 'r1', 'Wrong count']);
    expect(reject.mock.calls[0][4]).toEqual([{ field: 'reason', mode: 'CorrectEnglish', language: 'en' }]);
    expect(tracker.count()).toBe(0);
  });

  it('submit_noSuggestion_omitsAiAssistedFields', () => {
    const { reject, submit } = setup();
    submit('Wrong count');
    expect(reject.mock.calls[0][4]).toBeUndefined();
  });
});
