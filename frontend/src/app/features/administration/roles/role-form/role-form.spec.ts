import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { AiAssistTracker } from '../../../../shared/ai/ai-assist-tracker';
import { PermissionsService } from '../../permissions/permissions.service';
import { UserAccessService } from '../../users/user-access/user-access.service';
import { RolesService } from '../roles.service';
import type { RoleDetail } from '../roles.models';
import { RoleForm } from './role-form';

const catalog = [
  { code: 'Sales.View', module: 'Sales', action: 'View', description: '' },
  { code: 'Inventory.Edit', module: 'Inventory', action: 'Edit', description: '' },
];

function setup(id: string | null, role?: Partial<RoleDetail>) {
  const update = vi.fn(() => of({}));
  const create = vi.fn(() => of({}));
  TestBed.configureTestingModule({
    imports: [RoleForm],
    providers: [
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap(id ? { id } : {}) } } },
      { provide: PermissionsService, useValue: { list: () => of(catalog) } },
      { provide: UserAccessService, useValue: { branches: () => of([{ id: 'b1', code: 'N', name: 'North', isDefault: false }]) } },
      {
        provide: RolesService,
        useValue: {
          create, update, history: () => of({ items: [], total: 0, page: 1, pageSize: 20 }),
          get: () => of({ id: 'r1', name: 'Cashier', description: null, isSystem: false, isActive: true, permissionCodes: ['Sales.View'],
            scopeType: 'Branch', branchId: 'b1', branchName: 'North', ...role }),
        },
      },
    ],
  });
  vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
  const fixture = TestBed.createComponent(RoleForm);
  fixture.detectChanges();
  return { fixture, component: fixture.componentInstance, el: fixture.nativeElement as HTMLElement, update, create };
}

describe('RoleForm scope', () => {
  it('edit: scope and branch are read-only and never sent', () => {
    const { component, update, el } = setup('r1');
    expect(component.form.controls.scopeType.disabled).toBe(true);
    expect(component.form.controls.branchId.disabled).toBe(true);
    expect(component.form.getRawValue().scopeType).toBe('Branch');
    expect(el.textContent).toContain('cannot be changed');

    component.submit();
    const sent = (update.mock.calls.at(-1) as unknown as [string, Record<string, unknown>])[1];
    expect(sent).not.toHaveProperty('scopeType');
    expect(sent).not.toHaveProperty('branchId');
  });

  it('edit of a branch role lists only branch-eligible permissions', () => {
    const { component } = setup('r1');
    expect(component.visibleCatalog().map((e) => e.code)).toEqual(['Sales.View']);
  });

  it('create: choosing Branch requires a branch, restricts the catalogue and sends scope + branch', () => {
    const { component, create } = setup(null);
    component.form.patchValue({ name: 'Cashier' });
    component.form.controls.scopeType.setValue('Branch');
    expect(component.visibleCatalog().map((e) => e.code)).toEqual(['Sales.View']);

    component.submit();
    expect(create).not.toHaveBeenCalled(); // branch missing

    component.form.controls.branchId.setValue('b1');
    component.toggle('Sales.View');
    component.submit();
    expect(create).toHaveBeenCalledWith(expect.objectContaining({ scopeType: 'Branch', branchId: 'b1', permissionCodes: ['Sales.View'] }));
  });
});

describe('RoleForm AI assist payload', () => {
  const sentOf = (m: ReturnType<typeof vi.fn>, arg: number) => (m.mock.calls.at(-1) as unknown as unknown[])[arg] as Record<string, unknown>;

  it('update: sends aiAssistedFields after an accepted suggestion and omits it when none', () => {
    const { fixture, component, update } = setup('r1');
    component.submit();
    expect(sentOf(update, 1)).not.toHaveProperty('aiAssistedFields');
    component.form.controls.description.setValue('Handles the till.');
    const tracker = fixture.debugElement.injector.get(AiAssistTracker);
    tracker.mark('description', 'CorrectEnglish', 'en');
    component.submit();
    expect(sentOf(update, 1)['aiAssistedFields']).toEqual([{ field: 'description', mode: 'CorrectEnglish', language: 'en' }]);
    expect(tracker.count()).toBe(0);
  });

  it('create: sends aiAssistedFields after an accepted suggestion and omits it when none', () => {
    const { fixture, component, create } = setup(null);
    component.form.patchValue({ name: 'Cashier', description: 'Handles the till.', scopeType: 'Company' });
    component.submit();
    expect(create).toHaveBeenCalledTimes(1);
    expect(sentOf(create, 0)).not.toHaveProperty('aiAssistedFields');
    const tracker = fixture.debugElement.injector.get(AiAssistTracker);
    tracker.mark('description', 'Shorter');
    component.submit();
    expect(sentOf(create, 0)['aiAssistedFields']).toEqual([{ field: 'description', mode: 'Shorter' }]);
  });

  it('create: a marker on a blank description is not sent', () => {
    const { fixture, component, create } = setup(null);
    component.form.patchValue({ name: 'Cashier', description: '  ', scopeType: 'Company' });
    fixture.debugElement.injector.get(AiAssistTracker).mark('description', 'Shorter');
    component.submit();
    expect(sentOf(create, 0)).not.toHaveProperty('aiAssistedFields');
  });
});
