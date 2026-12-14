import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { environment } from '../../../../environments/environment';
import type { AuditEvent } from '../users/user-access/user-access.models';
import { AiAssistTracker } from '../../../shared/ai/ai-assist-tracker';
import { ContextService } from '../../../core/context/context.service';
import { RolesService } from '../roles/roles.service';
import { UsersService } from '../users/users.service';
import { GOV, type GovernanceMember } from './governance.models';
import { GovernancePage } from './governance-page';
import { GovernanceService } from './governance.service';

const members: GovernanceMember[] = [
  { id: 'm1', userId: 'u1', displayName: 'Dana Director', title: 'Director', status: 'Active', startAt: '2026-01-01T00:00:00Z', endAt: null, endReason: null, permissions: [] },
];

function setup(held: string[]) {
  TestBed.configureTestingModule({
    imports: [GovernancePage],
    providers: [
      provideRouter([]),
      { provide: ContextService, useValue: { hasGovernance: (c?: string | null) => !c || held.includes(c) } },
      {
        provide: GovernanceService,
        useValue: {
          members: () => of(members), permissions: () => of([]), events: () => of({ items: [], total: 0, page: 1, pageSize: 20 }),
        },
      },
      { provide: UsersService, useValue: { list: () => of({ items: [], total: 0, page: 1, pageSize: 10 }) } },
      { provide: RolesService, useValue: { list: () => of([]) } },
    ],
  });
  const fixture = TestBed.createComponent(GovernancePage);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const text = () => el.textContent ?? '';
  return { fixture, el, text };
}

describe('GovernancePage action visibility', () => {
  it('without governance permissions shows the members read-only', () => {
    const { text, el } = setup([GOV.view]);
    expect(text()).toContain('Dana Director');
    expect(text()).not.toContain('+ Add member');
    expect(text()).not.toContain('Change title');
    expect(text()).not.toContain('Administrators');
    expect(Array.from(el.querySelectorAll('button')).map((b) => b.textContent?.trim())).not.toContain('End');
  });

  it('ManageMembers reveals add / change title / end', () => {
    const { text } = setup([GOV.view, GOV.manageMembers]);
    expect(text()).toContain('+ Add member');
    expect(text()).toContain('Change title');
    expect(text()).toContain('End');
  });

  it('the Administrators tab appears only with ManageAdministrators', () => {
    expect(setup([GOV.view, GOV.manageAdministrators]).text()).toContain('Administrators');
  });
});

const auditEvent = (over: Partial<AuditEvent> = {}): AuditEvent => ({
  id: 'e1', occurredAt: '2026-12-01T10:00:00Z', actorUserId: 'u1', actorName: 'Dana', action: 'governance.member_added', targetType: 'Member', targetId: 'm1',
  reason: null, before: null, after: null, correlationId: null, ...over,
});

function mountEvents(items: AuditEvent[] = []) {
  const events = vi.fn(() => of({ items, total: items.length, page: 1, pageSize: 20 }));
  TestBed.configureTestingModule({
    imports: [GovernancePage],
    providers: [
      provideRouter([]),
      { provide: ContextService, useValue: { hasGovernance: () => true } },
      { provide: GovernanceService, useValue: { members: () => of(members), permissions: () => of([]), events } },
      { provide: UsersService, useValue: { list: () => of({ items: [], total: 0, page: 1, pageSize: 10 }) } },
      { provide: RolesService, useValue: { list: () => of([]) } },
    ],
  });
  const fixture = TestBed.createComponent(GovernancePage);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const tab = Array.from(el.querySelectorAll('button[role="tab"]')).find((b) => b.textContent?.trim() === 'Events') as HTMLButtonElement;
  tab.click();
  fixture.detectChanges();
  const select = () => el.querySelector('[data-testid="event-filter"]') as HTMLSelectElement;
  const choose = (value: string) => {
    select().value = value;
    select().dispatchEvent(new Event('change'));
    fixture.detectChanges();
  };
  return { fixture, el, events, select, choose };
}

describe('GovernancePage AI events', () => {
  it('eventsTab_default_loadsGovernanceFilterAndOffersAllThreeFilters', () => {
    const { events, select } = mountEvents();
    expect(events).toHaveBeenCalledWith(1, 20, 'governance');
    expect(Array.from(select().options).map((o) => o.value)).toEqual(['governance', 'ai.assist_accepted', 'ai.settings_changed']);
    expect(select().value).toBe('governance');
  });

  it('filterSelect_aiAssistAccepted_reloadsFromPageOneWithThatAction', () => {
    const { events, choose, el } = mountEvents();
    choose('ai.assist_accepted');
    expect(events).toHaveBeenLastCalledWith(1, 20, 'ai.assist_accepted');
    expect(el.textContent).toContain('AI events');
  });

  it('filterSelect_backToGovernance_reloadsWithDefaultFilter', () => {
    const { events, choose } = mountEvents();
    choose('ai.settings_changed');
    choose('governance');
    expect(events).toHaveBeenLastCalledWith(1, 20, 'governance');
  });

  it('filterSelect_unknownValue_fallsBackToGovernance', () => {
    const { events, choose, fixture } = mountEvents();
    choose('ai.assist_accepted');
    fixture.componentInstance.setEventFilter('evil');
    expect(events).toHaveBeenLastCalledWith(1, 20, 'governance');
  });

  it('aiAssistRow_rendersFieldAndModeSummary', () => {
    const { el } = mountEvents([
      auditEvent({ action: 'ai.assist_accepted', after: { field: 'reason', mode: 'CorrectEnglish', language: 'en' } }),
      auditEvent({ id: 'e2', action: 'ai.assist_accepted', after: { field: 'notes', mode: 'TranslateToEnglish' } }),
    ]);
    const summaries = Array.from(el.querySelectorAll('[data-testid="ai-event-summary"]')).map((e) => e.textContent?.trim());
    expect(summaries).toEqual(['Reason · Correct English', 'Notes · Translate to English']);
    expect(el.textContent).toContain('AI-assisted entry');
    expect(el.querySelector('details')).toBeNull();
  });

  it('aiRow_neverRendersTextBody', () => {
    const { el } = mountEvents([auditEvent({ action: 'ai.assist_accepted', after: { field: 'reason', mode: 'Shorter' } })]);
    expect(el.textContent).not.toContain('{');
  });

  it('governanceRow_keepsBeforeAfterDetailsAndNoAiSummary', () => {
    const { el } = mountEvents([auditEvent({ before: { a: 1 }, after: { a: 2 } })]);
    expect(el.querySelector('[data-testid="ai-event-summary"]')).toBeNull();
    expect(el.querySelector('details')).not.toBeNull();
  });
});

describe('GovernanceService events query', () => {
  const URL = `${environment.apiBaseUrl}/governance/events`;
  function svc() {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    return { s: TestBed.inject(GovernanceService), http: TestBed.inject(HttpTestingController) };
  }

  it('events_defaultFilter_sendsNoActionParam', () => {
    const { s, http } = svc();
    s.events(2, 20).subscribe();
    const req = http.expectOne((r) => r.url === URL);
    expect(req.request.params.has('action')).toBe(false);
    expect(req.request.params.get('page')).toBe('2');
    expect(req.request.params.get('pageSize')).toBe('20');
    req.flush({ items: [], total: 0, page: 2, pageSize: 20 });
    http.verify();
  });

  it('events_aiFilter_sendsActionParam', () => {
    const { s, http } = svc();
    s.events(1, 20, 'ai.settings_changed').subscribe();
    const req = http.expectOne((r) => r.url === URL);
    expect(req.request.params.get('action')).toBe('ai.settings_changed');
    req.flush({ items: [], total: 0, page: 1, pageSize: 20 });
    http.verify();
  });
});

describe('GovernancePage AI assist payloads', () => {
  function mount() {
    const write = () => vi.fn((..._a: unknown[]) => of(undefined));
    const svc = {
      members: () => of(members), permissions: () => of([]), events: () => of({ items: [], total: 0, page: 1, pageSize: 20 }),
      addMember: write(), changeTitle: write(), setPermissions: write(), endMember: write(), grantAdministrator: write(), removeAdministrator: write(),
    };
    TestBed.configureTestingModule({
      imports: [GovernancePage],
      providers: [
        provideRouter([]),
        { provide: ContextService, useValue: { hasGovernance: () => true } },
        { provide: GovernanceService, useValue: svc },
        { provide: UsersService, useValue: { list: () => of({ items: [], total: 0, page: 1, pageSize: 10 }) } },
        { provide: RolesService, useValue: { list: () => of([]) } },
      ],
    });
    const fixture = TestBed.createComponent(GovernancePage);
    fixture.detectChanges();
    const page = fixture.componentInstance;
    const tracker = fixture.debugElement.injector.get(AiAssistTracker);
    return { page, tracker, svc };
  }
  const m = members[0];
  const cases: { name: string; open: () => Parameters<GovernancePage['open']>[0]; method: 'addMember' | 'changeTitle' | 'setPermissions' | 'endMember' | 'grantAdministrator' | 'removeAdministrator'; arg: number; patch: Record<string, string> }[] = [
    { name: 'add', open: () => ({ kind: 'add' }), method: 'addMember', arg: 0, patch: { userId: 'u9' } },
    { name: 'title', open: () => ({ kind: 'title', m }), method: 'changeTitle', arg: 1, patch: {} },
    { name: 'permissions', open: () => ({ kind: 'permissions', m }), method: 'setPermissions', arg: 1, patch: {} },
    { name: 'end', open: () => ({ kind: 'end', m }), method: 'endMember', arg: 1, patch: {} },
    { name: 'grant', open: () => ({ kind: 'grant' }), method: 'grantAdministrator', arg: 0, patch: { userId: 'u9' } },
    { name: 'remove', open: () => ({ kind: 'remove' }), method: 'removeAdministrator', arg: 1, patch: { userId: 'u9', replacementRoleId: 'r1' } },
  ];

  it.each(cases)('$name: sends aiAssistedFields after an accepted suggestion and omits it when none', (c) => {
    const { page, tracker, svc } = mount();
    page.open(c.open());
    page.form.patchValue({ reason: 'Left the company', ...c.patch });
    page.submit();
    expect(svc[c.method].mock.calls[0][c.arg]).not.toHaveProperty('aiAssistedFields');

    page.open(c.open());
    page.form.patchValue({ reason: 'Left the company', ...c.patch });
    tracker.mark('reason', 'CorrectEnglish', 'en');
    page.submit();
    expect((svc[c.method].mock.calls[1][c.arg] as Record<string, unknown>)['aiAssistedFields']).toEqual([{ field: 'reason', mode: 'CorrectEnglish', language: 'en' }]);
    expect(tracker.count()).toBe(0);
  });

  it('opening or closing a panel clears a stale marker', () => {
    const { page, tracker } = mount();
    page.open({ kind: 'end', m });
    tracker.mark('reason', 'Shorter');
    page.closePanel();
    expect(tracker.count()).toBe(0);
    tracker.mark('reason', 'Shorter');
    page.open({ kind: 'add' });
    expect(tracker.count()).toBe(0);
  });
});
