import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError, type Observable } from 'rxjs';
import { PriceLevelsService } from '../../../../shared/pricing/price-levels';
import { ConfirmDialogService } from '../../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { detail } from '../offers.fixtures';
import type { OfferDetail as Model } from '../offers.models';
import { OffersService } from '../offers.service';
import { OfferDetail } from './offer-detail';

const KOCHI = { id: 'k', code: 'KOC', name: 'Kochi' };

describe('OfferDetail', () => {
  function setup(loaded: Model, opts: { command?: () => Observable<Model>; confirm?: boolean } = {}) {
    const get = vi.fn(() => of(loaded));
    const command = vi.fn<(...a: unknown[]) => Observable<Model>>(opts.command ?? (() => of(detail({ status: 'Active', actions: ['Pause'], version: 8 }))));
    const reject = vi.fn<(...a: unknown[]) => Observable<Model>>(() => of(detail({ status: 'Rejected', actions: [] }, { rejectionReason: 'Too high.' })));
    TestBed.configureTestingModule({
      imports: [OfferDetail],
      providers: [
        provideRouter([]),
        { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ id: 'o1' }) } } },
        { provide: OffersService, useValue: { get, command, reject } },
        { provide: PriceLevelsService, useValue: { list: () => of([{ code: 'Retail', name: 'Shop price', sortOrder: 0 }]) } },
        { provide: ConfirmDialogService, useValue: { ask: () => Promise.resolve(opts.confirm ?? true) } },
        { provide: ToastService, useValue: { show: vi.fn() } },
      ],
    });
    const fixture = TestBed.createComponent(OfferDetail);
    fixture.detectChanges();
    const el: HTMLElement = fixture.nativeElement;
    const has = (id: string) => el.querySelector(`[data-testid="${id}"]`) !== null;
    return { fixture, component: fixture.componentInstance, el, has, get, command, reject };
  }

  it('shows exactly the buttons the server allows, and the terms in words', () => {
    const { el, has } = setup(detail({ status: 'Pending', branch: KOCHI, actions: ['Approve', 'Reject'] }));
    expect(['approve', 'reject', 'edit', 'submit', 'pause', 'end', 'delete'].filter(has)).toEqual(['approve', 'reject']);
    expect(el.textContent).toContain('starts only after you approve it');
    expect(el.textContent).toContain('Snacks (42 items)');
    expect(el.textContent).toContain('Shop price');
  });

  it('approves with the version it shows', () => {
    const { fixture, component, el, command } = setup(detail({ status: 'Pending', branch: KOCHI, actions: ['Approve'] }));
    component.approve();
    fixture.detectChanges();
    expect(command).toHaveBeenCalledWith('o1', 'approve', 7);
    expect(el.querySelector('[data-testid="offer-status"]')!.textContent).toContain('Active');
  });

  it('rejects only with a reason and then shows it', () => {
    const { fixture, component, el, reject } = setup(detail({ status: 'Pending', branch: KOCHI, actions: ['Reject'] }));
    component.reject(null);
    expect(reject).not.toHaveBeenCalled();
    component.reject('Too high.');
    fixture.detectChanges();
    expect(reject).toHaveBeenCalledWith('o1', 7, 'Too high.');
    expect(el.querySelector('[data-testid="rejection"]')!.textContent).toContain('Too high.');
  });

  it('asks before ending', async () => {
    const no = setup(detail({ status: 'Active', actions: ['End'] }), { confirm: false });
    await no.component.end();
    expect(no.command).not.toHaveBeenCalled();
  });

  it('on a conflict explains it and loads the new state', () => {
    const { fixture, component, el, get } = setup(detail({ status: 'Active', actions: ['Pause'] }), { command: () => throwError(() => new HttpErrorResponse({ status: 409, error: { title: 'x' } })) });
    component.pause();
    fixture.detectChanges();
    expect(get).toHaveBeenCalledTimes(2);
    expect(el.querySelector('[data-testid="offer-error"]')!.textContent).toContain('changed elsewhere');
  });

  it('tells a branch user that a company offer is read-only', () => {
    expect(setup(detail({ status: 'Active', actions: [] })).el.textContent).toContain('can see it but not change it');
  });
});
