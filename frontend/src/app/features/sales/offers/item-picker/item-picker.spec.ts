import { TestBed } from '@angular/core/testing';
import { Subject, of, throwError, type Observable } from 'rxjs';
import type { OfferPickerQuery, OfferPickerResult, OfferTarget } from '../offers.models';
import { OffersService } from '../offers.service';
import { OfferItemPicker, PICKER_DEBOUNCE_MS } from './item-picker';

const SNACKS = { targetType: 'Category' as const, id: 'snk', name: 'Snacks', productCount: 42 };
const CHIPS = { productId: 'chips', productUnitId: null, name: 'Banana Chips', unitName: null, sku: 'CHP', categoryName: 'Snacks', barcode: '8901' };
const result = (over: Partial<OfferPickerResult> = {}): OfferPickerResult => ({ categories: [], products: [], hasMore: false, exact: false, ...over });

describe('OfferItemPicker', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  function setup(answer: (q: OfferPickerQuery) => Observable<OfferPickerResult>, byUnit = false) {
    const items = vi.fn(answer);
    TestBed.configureTestingModule({ imports: [OfferItemPicker], providers: [{ provide: OffersService, useValue: { items } }] });
    const fixture = TestBed.createComponent(OfferItemPicker);
    fixture.componentRef.setInput('value', []);
    fixture.componentRef.setInput('byUnit', byUnit);
    fixture.detectChanges();
    const el: HTMLElement = fixture.nativeElement;
    const input = el.querySelector<HTMLInputElement>('[data-testid="picker-search"]')!;
    const type = (text: string) => {
      input.value = text;
      input.dispatchEvent(new Event('input'));
      vi.advanceTimersByTime(PICKER_DEBOUNCE_MS);
      fixture.detectChanges();
    };
    const enter = () => {
      input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
      fixture.detectChanges();
    };
    const picked = () => fixture.componentInstance.value().map((t: OfferTarget) => t.name);
    return { fixture, el, items, type, enter, picked };
  }

  it('starts with the categories, ticks one with its item count and removes it from the picked list', () => {
    const { fixture, el, picked } = setup(() => of(result({ categories: [SNACKS] })));
    el.querySelector<HTMLInputElement>('[data-testid="pick-category"]')!.click();
    fixture.detectChanges();
    expect(picked()).toEqual(['Snacks']);
    const chip = el.querySelector<HTMLButtonElement>('[data-testid="picked"]')!;
    expect(chip.textContent).toContain('42 items');
    chip.click();
    expect(picked()).toEqual([]);
  });

  it('searches once after typing and lists categories and items together', () => {
    const { el, items, type } = setup((q) => of(q.search ? result({ categories: [SNACKS], products: [CHIPS] }) : result()));
    type('sna');
    expect(items).toHaveBeenCalledTimes(2); // browse, then the search
    expect(items.mock.calls[1][0]).toMatchObject({ search: 'sna', byUnit: false, page: 1 });
    expect(el.textContent).toContain('Snacks');
    expect(el.textContent).toContain('Banana Chips');
  });

  it('adds a scanned barcode at once and clears the box; the same scan twice adds it once', () => {
    const { fixture, el, type, enter, picked } = setup((q) => of(q.search === '8901' ? result({ products: [CHIPS], exact: true }) : result()));
    for (let i = 0; i < 2; i++) {
      type('8901');
      enter();
    }
    fixture.detectChanges();
    expect(picked()).toEqual(['Banana Chips']);
    expect(el.querySelector<HTMLInputElement>('[data-testid="picker-search"]')!.value).toBe('');
  });

  it('still adds a scanned item when the server answers slower than the typing delay', () => {
    const slow = new Subject<OfferPickerResult>();
    const { fixture, el, items, picked } = setup((q) => (q.search ? slow : of(result())));
    const input = el.querySelector<HTMLInputElement>('[data-testid="picker-search"]')!;
    input.value = '8901';
    input.dispatchEvent(new Event('input'));
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' })); // a scanner sends Enter at once
    vi.advanceTimersByTime(PICKER_DEBOUNCE_MS * 2);
    slow.next(result({ products: [CHIPS], exact: true }));
    fixture.detectChanges();
    expect(items.mock.calls.filter(([q]) => q.search === '8901')).toHaveLength(1);
    expect(picked()).toEqual(['Banana Chips']);
  });

  it('says so when a scanned code is unknown, and adds nothing for a plain search', () => {
    const { el, type, enter, picked } = setup((q) => of(q.search === 'chips' ? result({ products: [CHIPS] }) : result()));
    type('999');
    enter();
    expect(el.textContent).toContain('Nothing found for 999.');
    type('chips');
    enter();
    expect(picked()).toEqual([]);
  });

  it('with a flat amount shows units and lets categories only be opened', () => {
    const bag = { ...CHIPS, productUnitId: 'box', unitName: 'Box' };
    const { fixture, el, items, picked } = setup((q) => of(q.categoryId ? result({ products: [bag] }) : result({ categories: [SNACKS] })), true);
    expect(el.querySelector('[data-testid="pick-category"]')).toBeNull();
    el.querySelector<HTMLButtonElement>('[data-testid="open-category"]')!.click();
    fixture.detectChanges();
    expect(items.mock.calls.at(-1)![0]).toMatchObject({ categoryId: 'snk', byUnit: true });
    el.querySelector<HTMLInputElement>('[data-testid="pick-product"]')!.click();
    expect(fixture.componentInstance.value()[0]).toMatchObject({ productId: 'chips', productUnitId: 'box' });
    expect(picked()).toEqual(['Banana Chips']);
  });

  it('appends the next page and keeps an old answer from replacing a newer one', () => {
    const slow = new Subject<OfferPickerResult>();
    const { fixture, el, type } = setup((q) => (q.search === 'a' ? slow : of(result({ products: [{ ...CHIPS, productId: `p${q.page}`, name: `Item ${q.page}` }], hasMore: q.page === 1 }))));
    type('it');
    el.querySelector<HTMLButtonElement>('[data-testid="picker-more"]')!.click();
    fixture.detectChanges();
    expect(el.querySelectorAll('[data-testid="pick-product"]')).toHaveLength(2);
    type('a');
    type('item');
    slow.next(result());
    fixture.detectChanges();
    expect(el.querySelectorAll('[data-testid="pick-product"]')).toHaveLength(1);
  });

  it('offers a retry when loading fails', () => {
    const { el } = setup(() => throwError(() => new Error('x')));
    expect(el.textContent).toContain('could not be loaded');
  });
});
