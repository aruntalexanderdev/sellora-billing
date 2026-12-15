import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { RolesService } from '../roles.service';
import type { RoleHistoryEvent } from '../roles.models';
import { RoleHistory } from './role-history';

const event = (o: Partial<RoleHistoryEvent>): RoleHistoryEvent => ({
  id: crypto.randomUUID(), occurredAt: '2026-12-15T08:00:00Z', actorUserId: 'u1', actorName: 'Ravi Krishnan', action: 'role.created', before: null, after: null, ...o,
});

describe('RoleHistory', () => {
  function mount(items: RoleHistoryEvent[], total = items.length) {
    const history = vi.fn(() => of({ items, total, page: 1, pageSize: 20 }));
    TestBed.configureTestingModule({ providers: [{ provide: RolesService, useValue: { history } }] });
    const fixture = TestBed.createComponent(RoleHistory);
    fixture.componentRef.setInput('roleId', 'r1');
    fixture.detectChanges();
    return { el: fixture.nativeElement as HTMLElement, history };
  }

  it('lists who did what, with the permissions added and removed on an edit', () => {
    const { el, history } = mount([
      event({ action: 'role.updated', before: { name: 'Auditor', permissions: ['Reports.Profit'] }, after: { name: 'Auditors', permissions: ['Reports.Profit', 'Sales.View'] } }),
      event({ action: 'role.created', after: { name: 'Auditor', permissions: ['Reports.Profit'] } }),
    ]);
    expect(history).toHaveBeenCalledWith('r1', 1, 20);
    const text = el.textContent ?? '';
    expect(text).toContain('Edited');
    expect(text).toContain('Name: Auditor → Auditors');
    expect(text).toContain('Added: Sales.View');
    expect(text).toContain('Created');
    expect(text).toContain('Ravi Krishnan');
    expect(text).not.toContain('Show older changes');
  });

  it('says when nothing is recorded yet and offers older pages when there are more', () => {
    expect(mount([]).el.textContent).toContain('No changes recorded yet');
    TestBed.resetTestingModule();
    expect(mount([event({})], 45).el.textContent).toContain('Show older changes');
  });

  it('keeps the shown changes when an older page fails, and says so', () => {
    const first = [event({ action: 'role.created' })];
    const history = vi.fn((_id: string, page: number) => (page === 1 ? of({ items: first, total: 30, page: 1, pageSize: 20 }) : throwError(() => new Error('x'))));
    TestBed.configureTestingModule({ providers: [{ provide: RolesService, useValue: { history } }] });
    const fixture = TestBed.createComponent(RoleHistory);
    fixture.componentRef.setInput('roleId', 'r1');
    fixture.detectChanges();

    (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('button.link-button')!.click();
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(history).toHaveBeenLastCalledWith('r1', 2, 20);
    expect(text).toContain('Created');
    expect(text).toContain('Older changes could not be loaded');
  });
});

