import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { Router } from '@angular/router';
import { of, throwError } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { ContextService } from '../../core/context/context.service';
import { ToastService } from '../../shared/ui/toast/toast.service';
import { notif } from './notification-fixtures';
import { HUB_FACTORY, type RealtimeHub } from './notifications-realtime.service';
import type { NotificationCountDto, NotificationDto, NotificationTargetDto } from './notifications.models';
import { NotificationsService } from './notifications.service';
import { NotificationsStore, POLL_INTERVAL_MS, formatBadge, groupNotifications } from './notifications.store';

/** No real SignalR connection: its retries would log after the test environment is torn down. */
const inertHub: RealtimeHub = { on: () => {}, onreconnected: () => {}, onclose: () => {}, start: () => Promise.resolve(), stop: () => Promise.resolve() };

const flush = () => new Promise<void>((r) => setTimeout(r, 0));
const page = (items: NotificationDto[]) => of({ items, total: items.length, page: 1, pageSize: 50 });

function setup(opts: { count?: { unread: number; unreadActions: number; latest?: string | null }; list?: NotificationDto[]; target?: NotificationTargetDto } = {}) {
  const api = {
    unreadCount: vi.fn(() => of(opts.count ?? { unread: 0, unreadActions: 0, latest: null })),
    list: vi.fn(() => page(opts.list ?? [])),
    markRead: vi.fn(() => of(void 0)),
    markManyRead: vi.fn(() => of(void 0)),
    readAll: vi.fn(() => of(void 0)),
    target: vi.fn(() => of(opts.target ?? { status: 'Ok', documentType: 'StockTransfer', documentId: 'd1' })),
  };
  const router = { navigateByUrl: vi.fn(() => Promise.resolve(true)) };
  const context = { hasPermission: () => false, workingBranchId: () => 'b-a', switchBranch: vi.fn(() => Promise.resolve(true)) };
  TestBed.configureTestingModule({
    providers: [
      { provide: NotificationsService, useValue: api },
      { provide: HUB_FACTORY, useValue: () => inertHub },
      { provide: Router, useValue: router },
      { provide: ContextService, useValue: context },
      { provide: AuthService, useValue: { isAuthenticated: () => true, currentUser: () => ({ id: 'u1' }) } },
    ],
  });
  const store = TestBed.inject(NotificationsStore);
  const toast = vi.spyOn(TestBed.inject(ToastService), 'show');
  return { store, api, router, context, toast, title: TestBed.inject(Title) };
}

describe('NotificationsStore', () => {
  beforeEach(() => {
    localStorage.clear();
    document.title = 'Sellora Billing';
  });
  afterEach(() => {
    TestBed.inject(NotificationsStore).stop();
    vi.useRealTimers();
  });

  it('caps the badge at 99+ (AC21)', () => {
    expect(formatBadge(5)).toBe('5');
    expect(formatBadge(99)).toBe('99');
    expect(formatBadge(100)).toBe('99+');
  });

  it('exposes unread counts and sets/restores the tab title', async () => {
    const { store, title } = setup({ count: { unread: 3, unreadActions: 0 } });
    await store.refresh();
    expect(store.unread()).toBe(3);
    expect(title.getTitle()).toBe('(3) Sellora Billing');
    TestBed.inject(NotificationsService).unreadCount = () => of({ unread: 0, unreadActions: 0 });
    await store.refresh();
    expect(title.getTitle()).toBe('Sellora Billing');
  });

  it('shows 99+ in the title for 100', async () => {
    const { store, title } = setup({ count: { unread: 100, unreadActions: 0 } });
    await store.refresh();
    expect(title.getTitle()).toBe('(99+) Sellora Billing');
  });

  it('refetches on window focus and when the tab becomes visible (AC25)', async () => {
    const { store, api } = setup();
    store.start();
    await flush();
    const before = api.unreadCount.mock.calls.length;
    window.dispatchEvent(new Event('focus'));
    await flush();
    expect(api.unreadCount.mock.calls.length).toBe(before + 1);
    document.dispatchEvent(new Event('visibilitychange'));
    await flush();
    expect(api.unreadCount.mock.calls.length).toBe(before + 2);
  });

  it('polls every 45 s', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
    const { store, api } = setup();
    store.start();
    await flush();
    const before = api.unreadCount.mock.calls.length;
    vi.advanceTimersByTime(POLL_INTERVAL_MS);
    await flush();
    expect(api.unreadCount.mock.calls.length).toBe(before + 1);
  });

  it('toasts only for newly arrived Action items, not for the first load or FYI (AC22)', async () => {
    const a1 = notif({ id: 'a1' });
    const { store, api, toast } = setup({ count: { unread: 1, unreadActions: 1, latest: 't1' }, list: [a1] });
    await store.refresh();
    expect(toast).not.toHaveBeenCalled(); // initial seed

    // FYI arrives: unread grows, actions do not
    api.unreadCount.mockReturnValue(of({ unread: 2, unreadActions: 1, latest: 't2' }));
    await store.refresh();
    expect(toast).not.toHaveBeenCalled();

    // new Action item arrives
    const a2 = notif({ id: 'a2', documentNo: 'TR-0043' });
    api.unreadCount.mockReturnValue(of({ unread: 3, unreadActions: 2, latest: 't3' }));
    api.list.mockReturnValue(page([a2, a1]));
    await store.refresh();
    expect(toast).toHaveBeenCalledTimes(1);
    expect(toast.mock.calls[0][0]).toContain('TR-0043');

    // same state again: no repeat
    await store.refresh();
    expect(toast).toHaveBeenCalledTimes(1);
  });

  it('removes read items and only that user marks (AC13/AC14)', async () => {
    const a = notif({ id: 'a' });
    const b = notif({ id: 'b', kind: 'Info', priority: 'Info', groupKey: 'g2', isOpen: false });
    const { store, api } = setup({ count: { unread: 2, unreadActions: 1 }, list: [a, b] });
    await store.refresh();
    store.setPanelOpen(true);
    await flush();
    expect(store.items().length).toBe(2);
    api.list.mockReturnValue(page([b]));
    api.unreadCount.mockReturnValue(of({ unread: 1, unreadActions: 0 }));
    await store.markRead(['a']);
    expect(api.markRead).toHaveBeenCalledWith('a');
    expect(store.items().map((n) => n.id)).toEqual(['b']);
    expect(store.unread()).toBe(1);
  });

  it('uses the batch endpoint for a group tick', async () => {
    const { store, api } = setup({ list: [notif({ id: 'a' }), notif({ id: 'b' })] });
    store.setPanelOpen(true);
    await flush();
    await store.markRead(['a', 'b']);
    expect(api.markManyRead).toHaveBeenCalledWith(['a', 'b']);
  });

  it('read-all sends UpTo = newest PublishedAt seen and empties the list', async () => {
    const { store, api } = setup({
      count: { unread: 2, unreadActions: 0 },
      list: [notif({ id: 'a', publishedAt: '2026-12-01T09:00:00Z' }), notif({ id: 'b', publishedAt: '2026-12-01T11:00:00Z', groupKey: 'x' })],
    });
    store.setPanelOpen(true);
    await flush();
    api.list.mockReturnValue(page([]));
    await store.readAll();
    expect(api.readAll).toHaveBeenCalledWith('2026-12-01T11:00:00Z');
    expect(store.items()).toEqual([]);
  });

  it('shows a friendly message and does not navigate when the target is gone (AC24)', async () => {
    const { store, router, toast } = setup({ target: { status: 'NotFound' } });
    expect(await store.open({ id: 'x' })).toBe('not-found');
    expect(toast).toHaveBeenCalledWith('This item no longer exists.', expect.objectContaining({ kind: 'warning' }));
    expect(router.navigateByUrl).not.toHaveBeenCalled();
  });

  it('shows a friendly message on NoAccess and when the notification itself is invisible', async () => {
    const { store, api, toast, router } = setup({ target: { status: 'NoAccess' } });
    expect(await store.open({ id: 'x' })).toBe('no-access');
    api.target.mockReturnValue(throwError(() => ({ status: 404 })));
    expect(await store.open({ id: 'x' })).toBe('unavailable');
    expect(toast).toHaveBeenCalledTimes(2);
    expect(router.navigateByUrl).not.toHaveBeenCalled();
  });

  it('switches branch first when the target is in another branch, then navigates (AC5)', async () => {
    const { store, context, router } = setup({ target: { status: 'Ok', documentType: 'StockTransfer', documentId: 'd9', switchToBranchId: 'b-b' } });
    expect(await store.open({ id: 'x' })).toBe('opened');
    expect(context.switchBranch).toHaveBeenCalledWith('b-b', { reroute: false });
    expect(router.navigateByUrl).toHaveBeenCalledWith('/inventory/stock-transfers/d9');
  });

  it('keeps the chime off by default and persists the toggle per user', () => {
    const { store } = setup();
    expect(store.chimeEnabled()).toBe(false);
    store.setChime(true);
    expect(localStorage.getItem('sellora.notifications.chime.u1')).toBe('1');
  });
});

describe('groupNotifications', () => {
  it('groups by document and pins open actions first (AC16/AC17)', () => {
    const groups = groupNotifications([
      notif({ id: 'i1', kind: 'Info', priority: 'Info', isOpen: false, groupKey: 'T', publishedAt: '2026-12-01T12:00:00Z' }),
      notif({ id: 'i2', kind: 'Info', priority: 'Info', isOpen: false, groupKey: 'T', publishedAt: '2026-12-01T11:00:00Z' }),
      notif({ id: 'i3', kind: 'Info', priority: 'Info', isOpen: false, groupKey: 'T', publishedAt: '2026-12-01T10:00:00Z' }),
      notif({ id: 'a1', groupKey: 'U', publishedAt: '2026-12-01T08:00:00Z' }),
    ]);
    expect(groups.map((g) => g.key)).toEqual(['U', 'T']);
    expect(groups[1].items.length).toBe(3);
    expect(groups[0].isAction).toBe(true);
  });
});

describe('NotificationsStore identity change (sign-out / other user / company switch)', () => {
  afterEach(() => TestBed.inject(NotificationsStore).stop());

  it('clears the previous user\'s items and counts when the user or company changes', async () => {
    const user = signal<{ id: string; companyId: string } | null>({ id: 'u1', companyId: 'c1' });
    const api = {
      unreadCount: vi.fn(() => of<NotificationCountDto>({ unread: 4, unreadActions: 1, latest: 't1' })),
      list: vi.fn(() => page([notif({ id: 'n1' })])),
    };
    TestBed.configureTestingModule({
      providers: [
        { provide: NotificationsService, useValue: api },
        { provide: HUB_FACTORY, useValue: () => inertHub },
        { provide: Router, useValue: { navigateByUrl: vi.fn() } },
        { provide: ContextService, useValue: { hasPermission: () => false, workingBranchId: () => 'b-a' } },
        { provide: AuthService, useValue: { isAuthenticated: () => user() !== null, currentUser: user } },
      ],
    });
    const store = TestBed.inject(NotificationsStore);
    TestBed.tick();
    await store.refresh();
    expect(store.unread()).toBe(4);

    api.unreadCount.mockReturnValue(of({ unread: 0, unreadActions: 0, latest: null }));
    user.set({ id: 'u1', companyId: 'c2' }); // company switch
    TestBed.tick();
    expect(store.unread()).toBe(0);
    expect(store.items()).toEqual([]);

    await store.refresh();
    user.set(null); // sign-out
    TestBed.tick();
    expect(store.unread()).toBe(0);
    expect(store.items()).toEqual([]);
  });
});
