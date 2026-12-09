import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { environment } from '../../../../environments/environment';
import type { AuditEvent } from '../users/user-access/user-access.models';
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
