import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { Router } from '@angular/router';
import { of } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { ContextService } from '../../core/context/context.service';
import { ToastService } from '../../shared/ui/toast/toast.service';
import { HUB_FACTORY, NotificationsRealtimeService, REFRESH_DEBOUNCE_MS, RESTART_DELAYS_MS, hubUrl, reconnectPolicy, type RealtimeHub } from './notifications-realtime.service';
import { NotificationsService } from './notifications.service';
import { NotificationsStore, POLL_INTERVAL_MS } from './notifications.store';

class FakeHub implements RealtimeHub {
  handlers: Record<string, () => void> = {};
  reconnected: () => void = () => undefined;
  start = vi.fn(() => Promise.resolve());
  stop = vi.fn(() => Promise.resolve());
  on(m: string, h: () => void) { this.handlers[m] = h; }
  onreconnected(h: () => void) { this.reconnected = h; }
  closed: (e?: Error) => void = () => undefined;
  onclose(h: (e?: Error) => void) { this.closed = h; }
}

function setup(startFails = false) {
  const hubs: FakeHub[] = [];
  const tokenFactories: Array<() => string> = [];
  const user = signal<{ id: string; companyId: string } | null>({ id: 'u1', companyId: 'c1' });
  const api = { unreadCount: vi.fn(() => of({ unread: 0, unreadActions: 0, latest: null })), list: vi.fn() };
  TestBed.configureTestingModule({
    providers: [
      { provide: NotificationsService, useValue: api },
      { provide: Router, useValue: {} },
      { provide: ContextService, useValue: { hasPermission: () => false, workingBranchId: () => 'b' } },
      { provide: AuthService, useValue: { isAuthenticated: () => user() !== null, currentUser: user, accessToken: () => 'tok' } },
      {
        provide: HUB_FACTORY,
        useValue: (_url: string, tf: () => string) => {
          const h = new FakeHub();
          if (startFails) h.start = vi.fn(() => Promise.reject(new Error('negotiate 401')));
          hubs.push(h);
          tokenFactories.push(tf);
          return h;
        },
      },
    ],
  });
  const store = TestBed.inject(NotificationsStore);
  const toast = vi.spyOn(TestBed.inject(ToastService), 'show');
  return { store, api, hubs, tokenFactories, user, toast, title: TestBed.inject(Title) };
}

describe('Notifications real-time (N2)', () => {
  beforeEach(() => {
    localStorage.clear();
    vi.useFakeTimers();
  });
  afterEach(() => {
    TestBed.inject(NotificationsStore).stop();
    vi.useRealTimers();
  });

  it('derives the hub URL from the API origin', () => {
    expect(hubUrl('https://api.example.com/api/v1')).toBe('https://api.example.com/hubs/notifications');
    expect(hubUrl('http://localhost:5019/api/v1')).toBe('http://localhost:5019/hubs/notifications');
  });

  it('starts when the store starts and passes the current access token', () => {
    const { store, hubs, tokenFactories } = setup();
    store.start();
    expect(hubs.length).toBe(1);
    expect(hubs[0].start).toHaveBeenCalled();
    expect(tokenFactories[0]()).toBe('tok');
  });

  it('debounces a burst of refresh signals into one fetch', async () => {
    const { store, hubs, api } = setup();
    store.start();
    await vi.advanceTimersByTimeAsync(0);
    api.unreadCount.mockClear();
    for (let i = 0; i < 5; i++) hubs[0].handlers['refresh']();
    await vi.advanceTimersByTimeAsync(REFRESH_DEBOUNCE_MS - 1);
    expect(api.unreadCount).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(2);
    expect(api.unreadCount).toHaveBeenCalledTimes(1);
  });

  it('refetches after a reconnect (AC32)', async () => {
    const { store, hubs, api } = setup();
    store.start();
    await vi.advanceTimersByTimeAsync(0);
    api.unreadCount.mockClear();
    hubs[0].reconnected();
    await vi.advanceTimersByTimeAsync(REFRESH_DEBOUNCE_MS + 1);
    expect(api.unreadCount).toHaveBeenCalledTimes(1);
  });

  it('stops on sign-out and restarts on company change', async () => {
    const { store, hubs, user } = setup();
    store.start();
    TestBed.tick();
    user.set({ id: 'u1', companyId: 'c2' });
    TestBed.tick();
    expect(hubs[0].stop).toHaveBeenCalled();
    expect(hubs.length).toBe(2);
    user.set(null);
    TestBed.tick();
    expect(hubs[1].stop).toHaveBeenCalled();
    expect(hubs.length).toBe(2);
    expect(TestBed.inject(NotificationsRealtimeService).connected).toBe(false);
  });

  it('start failure shows no toast and polling still works', async () => {
    const { store, api, toast } = setup(true);
    const debug = vi.spyOn(console, 'debug').mockImplementation(() => undefined);
    store.start();
    await vi.advanceTimersByTimeAsync(0);
    api.unreadCount.mockClear();
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS + 1);
    expect(api.unreadCount).toHaveBeenCalled();
    expect(toast).not.toHaveBeenCalled();
    expect(debug).toHaveBeenCalledTimes(1);
    debug.mockRestore();
  });

  it('review M1: retries a failed first connection with backoff, never giving up', async () => {
    const { store, hubs, toast } = setup(true);
    store.start();
    await vi.advanceTimersByTimeAsync(0);
    expect(hubs).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(RESTART_DELAYS_MS[0]);
    expect(hubs).toHaveLength(2);
    await vi.advanceTimersByTimeAsync(RESTART_DELAYS_MS[1]);
    expect(hubs).toHaveLength(3);
    expect(TestBed.inject(NotificationsRealtimeService).connected).toBe(false);
    expect(toast).not.toHaveBeenCalled();
  });

  it('review M1: restarts after the connection closes (automatic reconnect gave up) and refetches once connected', async () => {
    const { store, hubs, api } = setup();
    store.start();
    await vi.advanceTimersByTimeAsync(REFRESH_DEBOUNCE_MS);
    const realtime = TestBed.inject(NotificationsRealtimeService);
    expect(realtime.connected).toBe(true);

    hubs[0].closed(new Error('server gone'));
    expect(realtime.connected).toBe(false);
    const before = api.unreadCount.mock.calls.length;
    await vi.advanceTimersByTimeAsync(RESTART_DELAYS_MS[0]);
    expect(hubs).toHaveLength(2);
    await vi.advanceTimersByTimeAsync(REFRESH_DEBOUNCE_MS);
    expect(realtime.connected).toBe(true);
    expect(api.unreadCount.mock.calls.length).toBeGreaterThan(before); // catch-up fetch after reconnecting
  });

  it('review M1: window focus reconnects at once while disconnected, and does nothing while connected', async () => {
    const { store, hubs } = setup();
    store.start();
    await vi.advanceTimersByTimeAsync(0);
    window.dispatchEvent(new Event('focus'));
    expect(hubs).toHaveLength(1); // connected: no new connection

    hubs[0].closed();
    window.dispatchEvent(new Event('focus'));
    expect(hubs).toHaveLength(2); // reconnected immediately, not after the backoff
  });

  it('review M1: a stopped service does not reconnect after its connection closes', async () => {
    const { store, hubs } = setup();
    store.start();
    await vi.advanceTimersByTimeAsync(0);
    store.stop();
    hubs[0].closed();
    await vi.advanceTimersByTimeAsync(RESTART_DELAYS_MS[RESTART_DELAYS_MS.length - 1] * 2);
    expect(hubs).toHaveLength(1);
  });

  it('review M1: SignalR automatic reconnect never stops retrying', () => {
    for (const n of [0, 1, 4, 50]) expect(reconnectPolicy.nextRetryDelayInMilliseconds({ previousRetryCount: n })).toBeGreaterThanOrEqual(0);
    expect(reconnectPolicy.nextRetryDelayInMilliseconds({ previousRetryCount: 50 })).toBe(60_000);
  });
});
