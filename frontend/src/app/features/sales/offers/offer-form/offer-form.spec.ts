import { HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError, type Observable } from 'rxjs';
import { ContextService } from '../../../../core/context/context.service';
import { PriceLevelsService } from '../../../../shared/pricing/price-levels';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { BAG, SNACKS, detail } from '../offers.fixtures';
import type { OfferDetail, SaveOfferRequest } from '../offers.models';
import { OffersService } from '../offers.service';
import { OfferForm } from './offer-form';

describe('OfferForm', () => {
  function setup(opts: { id?: string; company?: boolean; loaded?: OfferDetail; create?: () => Observable<OfferDetail>; command?: () => Observable<OfferDetail>; approve?: boolean } = {}) {
    const company = opts.company ?? true;
    const create = vi.fn<(r: SaveOfferRequest) => Observable<OfferDetail>>(opts.create ?? (() => of(detail())));
    const update = vi.fn<(id: string, r: SaveOfferRequest) => Observable<OfferDetail>>(() => of(detail()));
    const command = vi.fn<(...a: unknown[]) => Observable<OfferDetail>>(opts.command ?? (() => of(detail({ status: 'Active' }))));
    const toast = { show: vi.fn() };
    const codes = new Set(company ? ['Offers.Manage', ...(opts.approve ? ['Offers.Approve'] : [])] : []);
    TestBed.configureTestingModule({
      imports: [OfferForm],
      providers: [
        provideRouter([]),
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap(opts.id ? { id: opts.id } : {}) } } },
        { provide: OffersService, useValue: { create, update, command, get: () => of(opts.loaded ?? detail()), items: () => of({ categories: [], products: [], hasMore: false, exact: false }) } },
        { provide: PriceLevelsService, useValue: { list: () => throwError(() => new Error('no access')) } },
        { provide: ToastService, useValue: toast },
        { provide: ContextService, useValue: { accessScope: signal(company ? 'CompanyWide' : 'AssignedBranches'), companyPermissions: signal(codes), workingBranch: signal({ id: 'k', name: 'Kochi' }), allowedBranches: signal([{ id: 'k', name: 'Kochi' }, { id: 't', name: 'Thrissur' }]) } },
      ],
    });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(OfferForm);
    fixture.detectChanges();
    const component = fixture.componentInstance;
    const el: HTMLElement = fixture.nativeElement;
    const fill = () => {
      component.form.patchValue({ name: ' Snack Week ', value: 20, startsAt: '2026-12-28T00:00', endsAt: '2027-01-03T00:00' });
      component.onTargets([SNACKS]);
      fixture.detectChanges();
    };
    return { fixture, component, el, create, update, command, toast, navigate, fill };
  }

  it('creates and publishes a company offer for all branches at Retail', () => {
    const { component, create, command, navigate, fill } = setup();
    fill();
    component.save(true);
    expect(create).toHaveBeenCalledWith({
      name: 'Snack Week', description: null, kind: 'LinePercent', value: 20, maxDiscount: null, minBillAmount: null, startsAt: '2026-12-28T00:00', endsAt: '2027-01-03T00:00', weekdays: 127,
      windowStart: null, windowEnd: null, priceLevels: ['Retail'], targets: [{ targetType: 'Category', productId: null, productUnitId: null, categoryId: 'snk', subcategoryId: null }],
      allBranches: true, branchIds: [], allowBelowCost: false,
    });
    expect(command).toHaveBeenCalledWith('o1', 'submit', 7);
    expect(navigate).toHaveBeenCalledWith(['/sales/offers', 'o1']);
    expect(component.hasUnsavedChanges()).toBe(false);
  });

  it('saves a draft without submitting', () => {
    const { component, command, fill } = setup();
    fill();
    component.save(false);
    expect(command).not.toHaveBeenCalled();
  });

  it('shows a branch user their branch only: no branch choice, no below-cost, and neither is sent', () => {
    const { component, el, create, fill } = setup({ company: false });
    fill();
    component.form.patchValue({ allowBelowCost: true });
    expect(el.querySelector('[data-testid="all-branches"]')).toBeNull();
    expect(el.querySelector('[data-testid="below-cost"]')).toBeNull();
    expect(el.textContent).toContain('Submit for approval');
    component.save(false);
    expect(create.mock.calls[0][0]).toMatchObject({ allBranches: false, branchIds: [], allowBelowCost: false });
  });

  it('says in plain words what the offer does', () => {
    const { component, el, fixture, fill } = setup();
    expect(el.querySelector('[data-testid="summary"]')!.textContent).toContain('Enter the discount');
    fill();
    component.form.patchValue({ maxDiscount: 50, allBranches: false });
    component.toggleBranch('t');
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="summary"]')!.textContent).toMatch(/20% off, up to ₹50 on Snacks\. Every day, from 28 Dec 2026.* to 3 Jan 2027.*For Thrissur, Retail customers\./);
  });

  it('marks what is missing and sends nothing', () => {
    const { component, create } = setup();
    component.form.patchValue({ kind: 'BillAmount', startsAt: '2026-12-28T00:00', endsAt: '2026-12-28T00:00', windowStart: '17:00', allBranches: false });
    component.save(true);
    expect(Object.keys(component.errors()).sort()).toEqual(['branchIds', 'endsAt', 'minBillAmount', 'name', 'value', 'windowEnd']);
    expect(create).not.toHaveBeenCalled();
  });

  it('drops what no longer fits when the type changes', () => {
    const { component } = setup();
    component.onTargets([SNACKS, BAG]);
    component.form.controls.kind.setValue('LineAmount');
    component.onKind();
    expect(component.targets()).toEqual([BAG]);
    component.form.controls.kind.setValue('BillPercent');
    component.onKind();
    expect(component.targets()).toEqual([]);
  });

  it('puts server errors on their fields and explains a conflict', () => {
    const { component, fill } = setup({ create: () => throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { targets: ['Select valid items and categories.'] } } })) });
    fill();
    component.save(false);
    expect(component.errors()['targets']).toBe('Select valid items and categories.');
    expect(component.saving()).toBeNull();
  });

  it('keeps the saved draft when only the submit fails, so a retry cannot create a second offer', () => {
    const { component, navigate, toast, fill } = setup({ command: () => throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { endsAt: ['The end of this offer has already passed.'] } } })) });
    fill();
    component.save(true);
    expect(navigate).toHaveBeenCalledWith(['/sales/offers', 'o1']);
    expect(toast.show).toHaveBeenLastCalledWith(expect.stringContaining('already passed'));
  });

  it('edits an approved branch offer: fills the form, warns about approval, sends the version and does not submit', () => {
    const loaded = detail({ status: 'Active', branch: { id: 'k', code: 'KOC', name: 'Kochi' }, allBranches: false });
    const { component, el, update, command } = setup({ id: 'o1', company: false, loaded });
    expect(component.form.getRawValue()).toMatchObject({ startsAt: '2026-12-26T00:00', endsAt: '2027-01-03T21:30', windowStart: '17:00', windowEnd: '19:00', weekdays: [true, true, true, true, true, false, false] });
    expect(el.textContent).toContain('it stops until the company approves it again');
    expect(component.hasUnsavedChanges()).toBe(false);
    component.save(component.canSubmit());
    expect(update.mock.calls[0][1]).toMatchObject({ version: 7, weekdays: 31, maxDiscount: 50 });
    expect(command).not.toHaveBeenCalled();
  });
});
