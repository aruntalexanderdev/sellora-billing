import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { Header } from '../../../layout/header/header';
import { notif } from '../notification-fixtures';
import { NotificationsService } from '../notifications.service';
import { NotificationsStore } from '../notifications.store';
import { WebPushService } from '../push/web-push.service';
import { NotificationBell } from './notification-bell';

const pushStub = { init: () => Promise.resolve(), state: signal('hidden'), busy: signal(false), error: signal(null), enable: vi.fn(), disable: vi.fn() };

function storeStub(unread: number, items = [notif()]) {
  const _unread = signal(unread);
  return {
    unread: _unread, unreadActions: signal(1), badge: signal(unread > 99 ? '99+' : String(unread)), items: signal(items),
    groups: signal([{ key: 'k', items, head: items[0], isAction: true }]), tab: signal('all'), loading: signal(false), chimeEnabled: signal(false),
    start: vi.fn(), setPanelOpen: vi.fn(), loadTab: vi.fn(), markRead: vi.fn(), readAll: vi.fn(), open: vi.fn(() => Promise.resolve('opened')), setChime: vi.fn(),
  };
}

describe('Notification bell', () => {
  it('is rendered in the header with an accessible label and starts polling', () => {
    const stub = storeStub(3);
    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: NotificationsStore, useValue: stub }, { provide: WebPushService, useValue: pushStub }, { provide: NotificationsService, useValue: {} }],
    });
    const f = TestBed.createComponent(Header);
    f.detectChanges();
    const btn = (f.nativeElement as HTMLElement).querySelector('app-notification-bell button.nb-btn');
    expect(btn).not.toBeNull();
    expect(btn!.getAttribute('aria-label')).toBe('Notifications, 3 unread');
    expect(stub.start).toHaveBeenCalled();
  });

  it('shows the 99+ badge and opens a panel with tabs, pinned action and read controls', () => {
    const stub = storeStub(150);
    TestBed.configureTestingModule({ providers: [{ provide: NotificationsStore, useValue: stub }, { provide: WebPushService, useValue: pushStub }] });
    const f = TestBed.createComponent(NotificationBell);
    f.detectChanges();
    const el = f.nativeElement as HTMLElement;
    expect(el.querySelector('[data-testid="bell-badge"]')!.textContent!.trim()).toBe('99+');
    el.querySelector<HTMLButtonElement>('.nb-btn')!.click();
    f.detectChanges();
    const tabs = Array.from(el.querySelectorAll('.nb-tab')).map((t) => t.textContent!.trim());
    expect(tabs).toEqual(['All', 'Action needed', 'Stock', 'Purchase', 'Masters', 'Announcements']);
    expect(el.querySelector('.nb-item.nb-red .nb-text')!.textContent).toContain('Transfer TR-0042 requested by usr_2 (Branch A)');
    expect(el.textContent).toContain('Read all');
    el.querySelector<HTMLButtonElement>('.nb-tick')!.click();
    expect(stub.markRead).toHaveBeenCalledWith(['n1']);
  });
});
