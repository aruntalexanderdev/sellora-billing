import { signal } from '@angular/core';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { environment } from '../../../../environments/environment';
import { AiAssistTracker } from '../../../shared/ai/ai-assist-tracker';
import { ContextService } from '../../../core/context/context.service';
import { NAV_DEF, filterNav } from '../../../layout/shell/nav-def';
import { ADMINISTRATION_ROUTES } from '../administration.routes';
import { RolesService } from '../roles/roles.service';
import { AnnouncementForm, PREVIEW_DEBOUNCE_MS } from './announcement-form/announcement-form';
import { AnnouncementList } from './announcement-list/announcement-list';
import { containsHtml, canRecall, reachText } from './announcements.logic';
import type { AnnouncementDto } from './announcements.models';
import { AnnouncementsService } from './announcements.service';

const BASE = `${environment.apiBaseUrl}/announcements`;
const BRANCHES = [
  { id: 'b1', code: 'B1', name: 'Branch One', isPrimary: true, isDefault: true },
  { id: 'b2', code: 'B2', name: 'Branch Two', isPrimary: false, isDefault: false },
];

const future = (minutes: number) => {
  const d = new Date(Date.now() + minutes * 60_000);
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}`;
};

function dto(over: Partial<AnnouncementDto> = {}): AnnouncementDto {
  return {
    id: 'a1', title: 'T', message: 'M', priority: 'Info', senderName: 'Sam', branchIds: ['b1'], roleIds: [],
    createdAt: '2026-12-01T10:00:00Z', status: 'Active', recipientCountAtSend: 3, ...over,
  };
}

describe('announcement logic', () => {
  it('detects HTML but allows a bare less-than', () => {
    expect(containsHtml('<b>x</b>')).toBe(true);
    expect(containsHtml('hello </p>')).toBe(true);
    expect(containsHtml('<!-- c -->')).toBe(true);
    expect(containsHtml('5 < 6 and 7 > 3')).toBe(false);
  });

  it('only scheduled/active announcements can be recalled', () => {
    expect(canRecall('Scheduled')).toBe(true);
    expect(canRecall('Active')).toBe(true);
    expect(canRecall('Expired')).toBe(false);
    expect(canRecall('Recalled')).toBe(false);
  });

  it('reach text (AC37a)', () => {
    expect(reachText(12)).toBe('Will reach 12 users');
    expect(reachText(1)).toBe('Will reach 1 user');
    expect(reachText(0)).toContain('Will reach 0 users');
  });
});

describe('AnnouncementsService contract', () => {
  it('create sends the Idempotency-Key header; recall posts the reason', () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    const svc = TestBed.inject(AnnouncementsService);
    const http = TestBed.inject(HttpTestingController);
    svc.create({ title: 't', message: 'm', priority: 'Info', branchIds: ['b1'], roleIds: [] }, 'key-1').subscribe();
    const c = http.expectOne(BASE);
    expect(c.request.method).toBe('POST');
    expect(c.request.headers.get('Idempotency-Key')).toBe('key-1');
    c.flush(dto());
    svc.recall('a1', { reason: 'oops' }).subscribe();
    const r = http.expectOne(`${BASE}/a1/recall`);
    expect(r.request.body).toEqual({ reason: 'oops' });
    r.flush(dto({ status: 'Recalled' }));
    svc.preview({ branchIds: [], roleIds: ['r1'] }).subscribe();
    http.expectOne(`${BASE}/preview`).flush({ recipientCount: 2 });
    http.verify();
  });
});

describe('AnnouncementForm', () => {
  let svc: { preview: ReturnType<typeof vi.fn>; create: ReturnType<typeof vi.fn> };

  function setup() {
    svc = { preview: vi.fn(() => of({ recipientCount: 5 })), create: vi.fn(() => of(dto())) };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: AnnouncementsService, useValue: svc },
        { provide: RolesService, useValue: { list: () => of([{ id: 'r1', name: 'Cashier', isActive: true }]) } },
        { provide: ContextService, useValue: { allowedBranches: () => BRANCHES, contextVersion: signal(0).asReadonly() } },
      ],
    });
    const f = TestBed.createComponent(AnnouncementForm);
    f.detectChanges();
    return { f, c: f.componentInstance };
  }
  const fill = (c: AnnouncementForm) => c.form.patchValue({ title: 'Closed', message: 'Line 1\nLine 2' });

  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('validates title/message length and HTML', () => {
    const { c } = setup();
    c.form.patchValue({ title: 'x'.repeat(121), message: 'y'.repeat(1001) });
    expect(c.form.controls.title.errors?.['maxlength']).toBeTruthy();
    expect(c.form.controls.message.errors?.['maxlength']).toBeTruthy();
    c.form.patchValue({ title: 'x'.repeat(120), message: 'y'.repeat(1000) });
    expect(c.form.controls.title.valid && c.form.controls.message.valid).toBe(true);
    c.form.patchValue({ title: '<b>hi</b>', message: '<script>x</script>' });
    expect(c.form.controls.title.errors?.['html']).toBe(true);
    expect(c.form.controls.message.errors?.['html']).toBe(true);
    c.form.patchValue({ title: '   ' });
    expect(c.form.controls.title.errors?.['required']).toBe(true);
  });

  it('requires schedule in the future and expiry after schedule (or after now)', () => {
    const { c } = setup();
    c.form.patchValue({ scheduledAt: future(-30) });
    expect(c.form.controls.scheduledAt.errors?.['past']).toBe(true);
    c.form.patchValue({ scheduledAt: future(60), expiresAt: future(30) });
    expect(c.form.controls.expiresAt.errors?.['beforeSchedule']).toBe(true);
    c.form.patchValue({ expiresAt: future(120) });
    expect(c.form.controls.expiresAt.valid).toBe(true);
    c.form.patchValue({ scheduledAt: '', expiresAt: future(-10) });
    expect(c.form.controls.expiresAt.errors?.['beforeSchedule']).toBe(true);
  });

  it('lists only the user\'s accessible branches', () => {
    const { f } = setup();
    expect(f.nativeElement.textContent).toContain('Branch One');
    expect(f.nativeElement.textContent).toContain('Branch Two');
    expect(f.nativeElement.textContent).toContain('Cashier');
  });

  it('debounces the preview, shows "Will reach N" and enables Send', () => {
    const { f, c } = setup();
    fill(c);
    expect(c.canSend).toBe(false);
    expect(c.sendBlockedReason()).toMatch(/at least one branch or role/);
    c.toggleBranch('b1', true);
    c.toggleRole('r1', true);
    expect(svc.preview).not.toHaveBeenCalled();
    vi.advanceTimersByTime(PREVIEW_DEBOUNCE_MS + 1);
    expect(svc.preview).toHaveBeenCalledTimes(1);
    expect(svc.preview).toHaveBeenCalledWith({ branchIds: ['b1'], roleIds: ['r1'] });
    f.detectChanges();
    expect(f.nativeElement.querySelector('[data-testid="reach"]').textContent).toContain('Will reach 5 users');
    expect(c.canSend).toBe(true);
  });

  it('disables Send and says why when the preview returns 0 (AC37a)', () => {
    const { f, c } = setup();
    svc.preview.mockReturnValue(of({ recipientCount: 0 }));
    fill(c);
    c.toggleBranch('b2', true);
    vi.advanceTimersByTime(PREVIEW_DEBOUNCE_MS + 1);
    f.detectChanges();
    expect(c.canSend).toBe(false);
    expect(f.nativeElement.querySelector('[data-testid="reach"]').textContent).toContain('Will reach 0 users');
    expect(f.nativeElement.querySelector('[data-testid="blocked-reason"]').textContent).toContain('No users match');
    c.submit();
    expect(svc.create).not.toHaveBeenCalled();
  });

  it('create sends the idempotency key, reuses it for an identical retry, and maps 400 field errors', () => {
    const { c } = setup();
    fill(c);
    c.toggleBranch('b1', true);
    vi.advanceTimersByTime(PREVIEW_DEBOUNCE_MS + 1);
    svc.create.mockReturnValueOnce(throwError(() => Object.assign(new Error('x'), { status: 0 })));
    c.submit();
    const key1 = svc.create.mock.calls[0][1] as string;
    expect(key1).toBeTruthy();
    expect(svc.create.mock.calls[0][0]).toMatchObject({ title: 'Closed', priority: 'Info', branchIds: ['b1'], roleIds: [], scheduledAt: null, expiresAt: null });

    svc.create.mockReturnValueOnce(
      throwError(() => ({ status: 400, errors: { Title: ['Title is invalid.'], recipients: ['No recipients.'] } })),
    );
    c.submit();
    expect(svc.create.mock.calls[1][1]).toBe(key1);
    expect(c.form.controls.title.errors?.['server']).toBe('Title is invalid.');
    expect(c.serverError()).toContain('No recipients.');
  });
});

describe('AnnouncementList recall', () => {
  function setup(items: AnnouncementDto[]) {
    const svc = {
      list: vi.fn(() => of({ items, total: items.length, page: 1, pageSize: 25 })),
      recall: vi.fn((id: string) => of(dto({ id, status: 'Recalled' }))),
    };
    TestBed.configureTestingModule({ providers: [provideRouter([]), { provide: AnnouncementsService, useValue: svc }] });
    const f = TestBed.createComponent(AnnouncementList);
    f.detectChanges();
    return { f, c: f.componentInstance, svc };
  }

  it('shows status chips and recall only for scheduled/active rows', () => {
    const { c } = setup([dto({ id: '1', status: 'Scheduled' }), dto({ id: '2', status: 'Expired' }), dto({ id: '3', status: 'Recalled' })]);
    const badges = c.rows().map((r) => r.cells.find((x) => x.kind === 'badge' && ['Scheduled', 'Active', 'Expired', 'Recalled'].includes(x.text)));
    expect(badges.map((b) => (b as { text: string }).text)).toEqual(['Scheduled', 'Expired', 'Recalled']);
    const actions = c.rows().map((r) => (r.cells.at(-1) as { actions: unknown[] }).actions.length);
    expect(actions).toEqual([1, 0, 0]);
  });

  it('requires a reason before recalling, then recalls and updates the row', () => {
    const { c, svc } = setup([dto({ id: '1' })]);
    c.openRecall(c.items()[0]);
    c.confirmRecall();
    expect(svc.recall).not.toHaveBeenCalled();
    expect(c.reason.touched).toBe(true);
    c.reason.setValue('   ');
    c.confirmRecall();
    expect(svc.recall).not.toHaveBeenCalled();
    c.reason.setValue('Wrong branch');
    c.confirmRecall();
    expect(svc.recall).toHaveBeenCalledWith('1', { reason: 'Wrong branch' });
    expect(c.items()[0].status).toBe('Recalled');
    expect(c.recallTarget()).toBeNull();
  });

  it('shows the server message on a 403 recall', () => {
    const { c, svc } = setup([dto({ id: '1' })]);
    svc.recall.mockReturnValueOnce(throwError(() => ({ status: 403, title: 'Only the sender or an Administrator can recall.' })));
    c.openRecall(c.items()[0]);
    c.reason.setValue('x');
    c.confirmRecall();
    expect(c.recallError()).toContain('Only the sender');
    expect(c.recallTarget()).not.toBeNull();
  });
});

describe('announcement routes and menu (AC34)', () => {
  it.each(['announcements', 'announcements/new'])('%s is guarded by Notifications.Announce', (path) => {
    const route = ADMINISTRATION_ROUTES.find((r) => r.path === path)!;
    expect(route.canActivate).toHaveLength(1);
    expect((route.canActivate![0] as unknown as { permissionCode?: string }).permissionCode).toBe('Notifications.Announce');
  });

  it('sidebar entry is hidden without the permission', () => {
    const links = (perms: string[]) =>
      filterNav(NAV_DEF, { hasPermission: (c) => perms.includes(c), hasGovernance: () => false }).flatMap((g) => g.items.map((i) => i.routerLink));
    expect(links([])).not.toContain('/administration/announcements');
    expect(links(['Notifications.Announce'])).toContain('/administration/announcements');
  });
});

describe('Announcement AI assist payloads', () => {
  it('form: sends aiAssistedFields after an accepted suggestion and omits it when none', () => {
    vi.useFakeTimers();
    try {
      const create = vi.fn((..._a: unknown[]) => of(dto()));
      TestBed.configureTestingModule({
        providers: [
          provideRouter([]),
          { provide: AnnouncementsService, useValue: { preview: () => of({ recipientCount: 5 }), create } },
          { provide: RolesService, useValue: { list: () => of([]) } },
          { provide: ContextService, useValue: { allowedBranches: () => BRANCHES, contextVersion: signal(0).asReadonly() } },
        ],
      });
      vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
      const f = TestBed.createComponent(AnnouncementForm);
      f.detectChanges();
      const c = f.componentInstance;
      const tracker = f.debugElement.injector.get(AiAssistTracker);
      c.form.patchValue({ title: 'Closed', message: 'We are closed.' });
      c.toggleBranch('b1', true);
      vi.advanceTimersByTime(PREVIEW_DEBOUNCE_MS + 1);
      c.submit();
      expect(create.mock.calls[0][0]).not.toHaveProperty('aiAssistedFields');

      tracker.mark('message', 'CorrectEnglish', 'en');
      c.submit();
      expect((create.mock.calls[1][0] as Record<string, unknown>)['aiAssistedFields']).toEqual([{ field: 'message', mode: 'CorrectEnglish', language: 'en' }]);
      expect(tracker.count()).toBe(0);

      // D17: the title has its own assist; both markers are sent together.
      tracker.mark('title', 'Shorter', 'en');
      tracker.mark('message', 'TranslateToEnglish', 'ml-Latn');
      c.submit();
      expect((create.mock.calls[2][0] as Record<string, unknown>)['aiAssistedFields']).toEqual([
        { field: 'title', mode: 'Shorter', language: 'en' },
        { field: 'message', mode: 'TranslateToEnglish', language: 'ml-Latn' },
      ]);
    } finally {
      vi.useRealTimers();
    }
  });

  it('recall: sends aiAssistedFields after an accepted suggestion, omits it when none, and a reopened modal starts clean', () => {
    const recall = vi.fn((id: string, _r: unknown) => of(dto({ id, status: 'Recalled' })));
    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: AnnouncementsService, useValue: { list: () => of({ items: [dto({ id: '1' })], total: 1, page: 1, pageSize: 25 }), recall } }],
    });
    const f = TestBed.createComponent(AnnouncementList);
    f.detectChanges();
    const c = f.componentInstance;
    const tracker = f.debugElement.injector.get(AiAssistTracker);
    c.openRecall(c.items()[0]);
    c.reason.setValue('Wrong branch');
    c.confirmRecall();
    expect(recall.mock.calls[0][1]).toEqual({ reason: 'Wrong branch' });

    c.openRecall(c.items()[0]);
    c.reason.setValue('Wrong branch');
    tracker.mark('reason', 'Shorter');
    c.confirmRecall();
    expect(recall.mock.calls[1][1]).toEqual({ reason: 'Wrong branch', aiAssistedFields: [{ field: 'reason', mode: 'Shorter' }] });

    tracker.mark('reason', 'Shorter');
    c.openRecall(c.items()[0]);
    expect(tracker.count()).toBe(0);
  });
});
