import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { AiAssistTracker } from '../../../../shared/ai/ai-assist-tracker';
import type { ConsignmentDetail, ConsignmentDetailLine, ConsignmentReceipt, SendBack } from '../../shipments/shipments.models';
import { ConsignmentsService } from '../consignments.service';
import { SendBackDialog } from './send-back-dialog';

const loc = (id: string) => ({ id, code: id.toUpperCase(), name: id, type: 'BranchStore' });
const line = (): ConsignmentDetailLine => ({
  id: 'cl1', transferNo: 'TRF-1', productId: 'pen', productSku: 'PEN', productName: 'Pen', baseUnitCode: 'pc', productUnitId: 'box', unitCode: 'box',
  enteredQty: 5, allocatedBaseQty: 50, loadedBaseQty: 50, loadedQty: 5, dispatchedBaseQty: 50, acceptedBaseQty: 40, damagedBaseQty: 10, rejectedBaseQty: 0,
  missingBaseQty: 0, postedBaseQty: 50, conversionFactorToBase: 10, dispositionedDamagedBaseQty: 0, dispositionedRejectedBaseQty: 0, dispositionedMissingBaseQty: 0, openDiscrepancyBaseQty: 0,
});
const consignment = (): ConsignmentDetail => ({
  id: 'c1', consignmentNo: 'CON-1', status: 'Received', direction: 'incoming', shipmentId: null, shipmentNo: 'SHP-1', shipmentStatus: 'Dispatched',
  transportMode: 'Road', transportVia: 'OwnFleet', providerName: null, transportReference: null, plannedDispatchDate: null,
  source: loc('store'), destination: loc('van'), destinationBranch: { id: 'b', code: 'B', name: 'B' }, leg: null, loadedAt: null,
  lines: [line()], dispatchedAt: '2026-11-16T10:00:00Z', receiptCount: 1, dispositionCount: 0, hasOpenDiscrepancy: true,
} as unknown as ConsignmentDetail);
const receipts = [{
  id: 'r1', status: 'Posted', sequence: 1,
  lines: [{ consignmentLineId: 'cl1', damagedBaseQty: 10, rejectedBaseQty: 0, missingBaseQty: 0 }],
}] as unknown as ConsignmentReceipt[];

function setup(createSendBack = vi.fn((..._a: unknown[]) => of({ id: 'sb1' } as SendBack))) {
  TestBed.configureTestingModule({
    imports: [SendBackDialog],
    providers: [provideHttpClient(), provideHttpClientTesting(), { provide: ConsignmentsService, useValue: { createSendBack } }],
  });
  const create = () => {
    const fixture = TestBed.createComponent(SendBackDialog);
    fixture.componentRef.setInput('consignment', consignment());
    fixture.componentRef.setInput('receipts', receipts);
    fixture.detectChanges();
    return fixture;
  };
  const fixture = create();
  return { fixture, component: fixture.componentInstance, createSendBack, create, tracker: fixture.debugElement.injector.get(AiAssistTracker) };
}

const bodyOf = (fn: ReturnType<typeof vi.fn>) => fn.mock.calls[0][1] as Record<string, unknown>;

describe('SendBackDialog AI assist payload', () => {
  it('submit_noAcceptedSuggestion_sendsNoAiAssistedFieldsKey', () => {
    const { component, createSendBack } = setup();
    component.notes.set('back on the van');
    component.submit();
    expect(bodyOf(createSendBack)).toEqual({ lines: [{ consignmentLineId: 'cl1', bucket: 'Damaged', quantity: 1 }], notes: 'back on the van' });
  });

  it('submit_notesMarked_sendsMarkerAndResetsTracker', () => {
    const { component, createSendBack, tracker } = setup();
    component.notes.set('Back on the van.');
    tracker.mark('notes', 'CorrectEnglish', 'en');
    component.submit();
    expect(bodyOf(createSendBack)['aiAssistedFields']).toEqual([{ field: 'notes', mode: 'CorrectEnglish', language: 'en' }]);
    expect(tracker.count()).toBe(0);
  });

  it('submit_serverError_keepsTheMarker', () => {
    const { component, tracker } = setup(vi.fn(() => throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { notes: ['No'] } } }))));
    tracker.mark('notes', 'Shorter');
    component.submit();
    expect(tracker.count()).toBe(1);
  });

  it('dialogInstances_haveIndependentTrackers', () => {
    const { create, tracker } = setup();
    const other = create().debugElement.injector.get(AiAssistTracker);
    expect(other).not.toBe(tracker);
    tracker.mark('notes', 'Shorter');
    expect(other.count()).toBe(0);
  });
});
