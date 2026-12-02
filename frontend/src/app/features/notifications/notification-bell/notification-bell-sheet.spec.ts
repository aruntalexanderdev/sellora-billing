import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { notif } from '../notification-fixtures';
import { NotificationsStore } from '../notifications.store';
import { WebPushService } from '../push/web-push.service';
import { NotificationBell } from './notification-bell';

const pushStub = { init: () => Promise.resolve(), state: signal('hidden'), busy: signal(false), error: signal(null), enable: vi.fn(), disable: vi.fn() };

function stub(items = [notif()]) {
  return {
    unread: signal(items.length), unreadActions: signal(items.length), badge: signal(String(items.length)), items: signal(items),
    groups: signal(items.map((n) => ({ key: n.groupKey + n.id, items: [n], head: n, isAction: true }))), tab: signal('all'), loading: signal(false), chimeEnabled: signal(false),
    start: vi.fn(), setPanelOpen: vi.fn(), loadTab: vi.fn(), markRead: vi.fn(), readAll: vi.fn(), open: vi.fn(() => Promise.resolve('opened')), setChime: vi.fn(),
  };
}

function open(s: ReturnType<typeof stub>) {
  TestBed.configureTestingModule({ providers: [{ provide: NotificationsStore, useValue: s }, { provide: WebPushService, useValue: pushStub }] });
  const f = TestBed.createComponent(NotificationBell);
  f.detectChanges();
  const el = f.nativeElement as HTMLElement;
  el.querySelector<HTMLButtonElement>('.nb-btn')!.click();
  f.detectChanges();
  return { f, el };
}

// jsdom does not evaluate the component's `@media (max-width: 640px)` full-screen rule, so what is checked here is the structure the phone sheet
// relies on (AC26): one dialog with the six filter tabs, "Read all", a close control and a per-item read tick - nothing hover-only.
describe('Notification bell panel (phone sheet structure, AC26)', () => {
  it('is a labelled dialog with a close button, the six tabs, Read all and a read tick per item', () => {
    const { el } = open(stub([notif(), notif({ id: 'n2', documentNo: 'TR-0043' })]));

    const panel = el.querySelector('.nb-panel')!;
    expect(panel.getAttribute('role')).toBe('dialog');
    expect(panel.getAttribute('aria-label')).toBe('Notifications');
    expect(el.querySelector('.nb-close')!.getAttribute('aria-label')).toBe('Close notifications');
    expect(el.querySelectorAll('.nb-tab').length).toBe(6);
    expect(Array.from(el.querySelectorAll('.nb-link')).some((b) => b.textContent!.trim() === 'Read all')).toBe(true);
    expect(el.querySelectorAll('.nb-tick').length).toBe(2);
  });

  it('closes from the close button and reports the panel state to the store', () => {
    const s = stub();
    const { f, el } = open(s);
    expect(s.setPanelOpen).toHaveBeenLastCalledWith(true);

    el.querySelector<HTMLButtonElement>('.nb-close')!.click();
    f.detectChanges();

    expect(el.querySelector('.nb-panel')).toBeNull();
    expect(s.setPanelOpen).toHaveBeenLastCalledWith(false);
  });

  it('shows the caught-up message and disables Read all when the bell is empty', () => {
    const { el } = open(stub([]));

    expect(el.querySelector('.nb-empty')!.textContent).toContain("You're all caught up.");
    expect(el.querySelector<HTMLButtonElement>('.nb-link')!.disabled).toBe(true);
  });

  it('selects a tab through the store', () => {
    const s = stub();
    const { el } = open(s);

    el.querySelectorAll<HTMLButtonElement>('.nb-tab')[2].click();

    expect(s.loadTab).toHaveBeenCalledWith('stock');
  });
});
