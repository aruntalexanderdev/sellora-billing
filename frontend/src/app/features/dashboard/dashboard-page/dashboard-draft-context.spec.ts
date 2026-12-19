import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { vi } from 'vitest';
import { AuthService } from '../../../core/auth/auth.service';
import { ContextService } from '../../../core/context/context.service';
import { ConfirmDialogService } from '../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { NotificationsService } from '../../notifications/notifications.service';
import { API, WIDGET_DATA, button, cellKeys, layoutOf } from '../dashboard-testing';
import { DashboardPage } from './dashboard-page';

const KEYS = ['today-sales', 'stock-value', 'low-stock'];

/** EC-8 / BR-8: the unsaved draft belongs to one user in one company. */
describe('DashboardPage draft and user/company context', () => {
  const user = signal<{ id: string; companyId: string }>({ id: 'u1', companyId: 'c1' });
  const version = signal(0);

  beforeEach(() => {
    user.set({ id: 'u1', companyId: 'c1' });
    version.set(0);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: ConfirmDialogService, useValue: { ask: vi.fn(() => Promise.resolve(true)) } },
        { provide: NotificationsService, useValue: { pendingActions: vi.fn(() => of({ total: 0, groups: [] })) } },
        { provide: AuthService, useValue: { hasPermission: () => false, isAuthenticated: () => true, currentUser: user } },
        {
          provide: ContextService,
          useValue: {
            companyPermissions: () => new Set<string>(),
            accessScope: () => 'CompanyWide',
            companyView: signal(false).asReadonly(),
            companyViewActive: () => false,
            setCompanyView: () => undefined,
            contextVersion: version,
          },
        },
      ],
    });
  });

  /** Creates a page, loads the layout and flushes the widget requests. */
  function open() {
    const fixture = TestBed.createComponent(DashboardPage);
    const http = TestBed.inject(HttpTestingController);
    fixture.detectChanges();
    http.expectOne(`${API}/layout`).flush(layoutOf(KEYS));
    fixture.detectChanges();
    http.match((r) => r.url.startsWith(`${API}/widgets/`)).forEach((r) => r.flush(WIDGET_DATA[r.request.url.slice(`${API}/widgets/`.length)] as object));
    fixture.detectChanges();
    return { fixture, el: fixture.nativeElement as HTMLElement, page: fixture.componentInstance };
  }

  /** Customise, remove one widget, then re-create the page the way the shell does after a context change. */
  function editThenRecreate(change: () => void) {
    const first = open();
    button(first.el, 'Customise')!.click();
    first.fixture.detectChanges();
    button(first.el, 'Remove Current stock value')!.click();
    first.fixture.detectChanges();
    expect(cellKeys(first.el)).toEqual(['today-sales', 'low-stock']);
    change();
    first.fixture.destroy();
    return open();
  }

  it('keeps the draft across a branch switch in the same company', () => {
    const second = editThenRecreate(() => version.update((v) => v + 1));
    expect(second.page.editing()).toBe(true);
    expect(cellKeys(second.el)).toEqual(['today-sales', 'low-stock']);
  });

  it('discards the draft after a company change', () => {
    const second = editThenRecreate(() => {
      version.update((v) => v + 1);
      user.set({ id: 'u1', companyId: 'c2' });
    });
    expect(second.page.editing()).toBe(false);
    expect(cellKeys(second.el)).toEqual(KEYS);
  });

  it('discards the draft for a different user', () => {
    const second = editThenRecreate(() => {
      version.update((v) => v + 1);
      user.set({ id: 'u2', companyId: 'c1' });
    });
    expect(second.page.editing()).toBe(false);
    expect(cellKeys(second.el)).toEqual(KEYS);
  });
});
