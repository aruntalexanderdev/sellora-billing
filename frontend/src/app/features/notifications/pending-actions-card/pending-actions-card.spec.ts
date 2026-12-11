import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import type { PendingActionGroupDto, PendingActionsDto } from '../notifications.models';
import { NotificationsService } from '../notifications.service';
import { NotificationsStore } from '../notifications.store';
import { PendingActionsCard } from './pending-actions-card';

function item(i: number, over: Partial<PendingActionGroupDto['items'][number]> = {}): PendingActionGroupDto['items'][number] {
  return {
    notificationId: `n${i}`, documentType: 'StockTransfer', documentId: `d${i}`, documentNo: `TR-00${i}`, branchId: 'b-a', branchName: 'Branch A',
    publishedAt: new Date().toISOString(), ...over,
  };
}

function setup(result: PendingActionsDto | 'error') {
  const open = vi.fn(() => Promise.resolve('opened'));
  const pendingActions = vi.fn(() => (result === 'error' ? throwError(() => new Error('boom')) : of(result)));
  TestBed.configureTestingModule({
    providers: [{ provide: NotificationsService, useValue: { pendingActions } }, { provide: NotificationsStore, useValue: { open } }],
  });
  const f = TestBed.createComponent(PendingActionsCard);
  f.detectChanges();
  return { f, el: f.nativeElement as HTMLElement, open, pendingActions };
}

describe('PendingActionsCard (AC23)', () => {
  it('shows the total and one labelled group per action type with its count', () => {
    const { el } = setup({
      total: 4,
      groups: [
        { actionType: 'transfer.approve', count: 3, items: [item(1), item(2), item(3)] },
        { actionType: 'transfer.dispatch', count: 1, items: [item(4)] },
      ],
    });

    expect(el.querySelector('.pa-total')!.textContent!.trim()).toBe('4');
    const labels = Array.from(el.querySelectorAll('.pa-label')).map((l) => l.textContent!.trim());
    expect(labels).toEqual(['3 transfers waiting for your approval', '1 transfer ready to dispatch']);
  });

  it('renders one link per item (at most five per group as the API sends) with document number and branch', () => {
    const items = [1, 2, 3, 4, 5].map((i) => item(i));
    const { el } = setup({ total: 7, groups: [{ actionType: 'transfer.approve', count: 7, items }] });

    const links = el.querySelectorAll('.pa-link');
    expect(links.length).toBe(5);
    expect(links[0].textContent).toContain('TR-001');
    expect(links[0].textContent).toContain('Branch A');
    expect(el.querySelector('.pa-label')!.textContent).toContain('7 transfers'); // the label shows the true count, not the number of links
  });

  it('falls back to "Open" for an item without a document number and hides the branch when absent', () => {
    const { el } = setup({ total: 1, groups: [{ actionType: 'transfer.approve', count: 1, items: [item(1, { documentNo: null, branchName: null })] }] });

    const link = el.querySelector('.pa-link')!;
    expect(link.textContent).toContain('Open');
    expect(link.querySelectorAll('.pa-meta').length).toBe(1); // only the relative time
  });

  it('opens the notification through the store when an item is clicked', () => {
    const { el, open } = setup({ total: 1, groups: [{ actionType: 'transfer.approve', count: 1, items: [item(9)] }] });

    el.querySelector<HTMLButtonElement>('.pa-link')!.click();

    expect(open).toHaveBeenCalledWith({ id: 'n9', documentNo: 'TR-009' }); // documentNo feeds deep links such as the users list (forgot-password AC8)
  });

  it('uses a generic label for an action type the client does not know', () => {
    const { el } = setup({ total: 2, groups: [{ actionType: 'future.thing', count: 2, items: [item(1), item(2)] }] });

    expect(el.querySelector('.pa-label')!.textContent!.trim()).toBe('2 pending actions');
  });

  it('renders nothing when there is no open work (empty state) or the request fails', () => {
    const empty = setup({ total: 0, groups: [] });
    expect(empty.el.querySelector('.pa-card')).toBeNull();
    expect(empty.pendingActions).toHaveBeenCalledTimes(1);
    TestBed.resetTestingModule();

    const failed = setup('error');
    expect(failed.el.querySelector('.pa-card')).toBeNull();
    expect(failed.el.textContent!.trim()).toBe('');
  });
});
