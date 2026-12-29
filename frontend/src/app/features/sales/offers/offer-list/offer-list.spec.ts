import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Subject, of } from 'rxjs';
import { AuthService } from '../../../../core/auth/auth.service';
import { detail } from '../offers.fixtures';
import type { OfferList as Page, OfferListQuery } from '../offers.models';
import { OffersService } from '../offers.service';
import { OfferList } from './offer-list';

const page = (name: string): Page => ({ items: [{ ...detail().offer, name, status: 'Active' }], total: 1, page: 1, pageSize: 20, counts: { Active: 1, Pending: 2 } });

describe('OfferList', () => {
  function setup(list: (q: OfferListQuery) => unknown, manage = true) {
    const spy = vi.fn(list);
    TestBed.configureTestingModule({ imports: [OfferList], providers: [provideRouter([]), { provide: OffersService, useValue: { list: spy } }, { provide: AuthService, useValue: { hasPermission: () => manage } }] });
    const fixture = TestBed.createComponent(OfferList);
    fixture.detectChanges();
    return { fixture, el: fixture.nativeElement as HTMLElement, component: fixture.componentInstance, spy };
  }

  it('lists offers in words and gives tabs only to statuses that have offers', () => {
    const { el } = setup(() => of(page('Snack Week')));
    expect(el.textContent).toContain('20% off, up to ₹50');
    expect(el.textContent).toContain('All (3)');
    expect(el.querySelector('[data-testid="tab-Pending"]')!.textContent).toContain('Pending approval (2)');
    expect(el.querySelector('[data-testid="tab-Ended"]')).toBeNull();
  });

  it('filters by tab, and a late answer of the previous tab is ignored', () => {
    const first = new Subject<Page>();
    const { fixture, el, component, spy } = setup((q) => (q.status ? of(page('Waiting')) : first));
    component.setStatus('Pending');
    first.next(page('Late'));
    fixture.detectChanges();
    expect(spy.mock.calls[1][0]).toMatchObject({ status: 'Pending', page: 1 });
    expect(el.textContent).toContain('Waiting');
    expect(el.textContent).not.toContain('Late');
  });

  it('hides New offer without the permission', () => {
    expect(setup(() => of(page('x')), false).el.querySelector('[data-testid="new-offer"]')).toBeNull();
  });
});
