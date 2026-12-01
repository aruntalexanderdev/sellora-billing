import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { ContextService } from '../../../../core/context/context.service';
import { provideScopeStubs } from '../../../../shared/scope/scope-testing';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import type { SendBack } from '../../shipments/shipments.models';
import { SendBacksService, sendBackParams } from '../send-backs.service';
import { SendBacksPage } from './send-backs-page';

const loc = (id: string) => ({ id, code: id.toUpperCase(), name: id, type: 'BranchStore' });
const sendBack = (over: Partial<SendBack> = {}): SendBack => ({
  id: 'sb1', consignmentId: 'c1', consignmentNo: 'CON-1', sequence: 1, status: 'InTransit', direction: 'returning', returnShipmentId: 'r1', returnShipmentNo: 'SHP-9',
  vehicleLabel: 'VAN-1', warehouse: loc('main'), branch: loc('blr'), notes: null, created: { userId: 'u', userName: 'x', at: '2026-12-01T09:00:00Z' },
  dispatchedAt: '2026-12-01T10:00:00Z', received: null, cancelled: null,
  lines: [{ id: 'l1', consignmentLineId: 'cl1', productId: 'p', productSku: 'PEN', productName: 'Pen', baseUnitCode: 'pc', unitCode: 'box', conversionFactorToBase: 10,
    bucket: 'Damaged', enteredQty: 2, baseQty: 20, receivedBaseQty: null }],
  ...over,
});

function setup(items: SendBack[], permissions: string[] = ['StockTransfers.Receive']) {
  const list = vi.fn((_q: unknown) => of(items));
  const receive = vi.fn((_id: string, _body: unknown, _key: string) => of(sendBack({ status: 'Received', lines: [{ ...items[0].lines[0], receivedBaseQty: 10 }] })));
  TestBed.configureTestingModule({
    imports: [SendBacksPage],
    providers: [provideRouter([]), ...provideScopeStubs(), { provide: SendBacksService, useValue: { list, receive } }, { provide: ToastService, useValue: { show: vi.fn() } }],
  });
  const ctx = TestBed.inject(ContextService) as unknown as Record<string, unknown>;
  ctx['hasPermission'] = (c: string) => permissions.includes(c);
  const fixture = TestBed.createComponent(SendBacksPage);
  fixture.detectChanges();
  return { fixture, el: fixture.nativeElement as HTMLElement, list, receive };
}

describe('SendBacksPage (FI-D58)', () => {
  it('lists what is coming back and lets the warehouse count it', () => {
    const { el, fixture, receive, list } = setup([sendBack()]);
    expect(list.mock.calls[0][0]).toEqual({ view: 'returning' });
    (el.querySelector('[data-testid="count-start"] button') as HTMLButtonElement).click();
    fixture.detectChanges();
    const input = el.querySelector('[data-testid="count-l1"]') as HTMLInputElement;
    expect(input.value).toBe('2');                                     // defaults to what was sent
    input.value = '1';
    input.dispatchEvent(new Event('input'));
    (el.querySelector('[data-testid="count-save"] button') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(receive).toHaveBeenCalledWith('sb1', { lines: [{ sendBackLineId: 'l1', receivedQuantity: 1 }] }, expect.any(String));
    expect(el.querySelector('[data-testid="sb-status"]')?.textContent).toContain('Counted');
  });

  it('no count before the van leaves, for the sending branch, or without Receive', () => {
    expect(setup([sendBack({ status: 'Planned' })]).el.querySelector('[data-testid="count-start"]')).toBeNull();
    TestBed.resetTestingModule();
    expect(setup([sendBack({ direction: 'sending' })]).el.querySelector('[data-testid="count-start"]')).toBeNull();
    TestBed.resetTestingModule();
    expect(setup([sendBack()], []).el.querySelector('[data-testid="count-start"]')).toBeNull();
  });

  it('refuses a count above what was sent', () => {
    const { el, fixture, receive } = setup([sendBack()]);
    (el.querySelector('[data-testid="count-start"] button') as HTMLButtonElement).click();
    fixture.detectChanges();
    const input = el.querySelector('[data-testid="count-l1"]') as HTMLInputElement;
    input.value = '3';
    input.dispatchEvent(new Event('input'));
    (el.querySelector('[data-testid="count-save"] button') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(receive).not.toHaveBeenCalled();
    expect(el.textContent).toContain('At most 2');
  });

  it('params', () => {
    expect(sendBackParams({ view: 'returning', returnShipmentId: 'r1' }, true)).toEqual({ view: 'returning', returnShipmentId: 'r1', scope: 'company' });
  });
});
