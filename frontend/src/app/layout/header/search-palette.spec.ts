import { HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { ContextService } from '../../core/context/context.service';
import { readRecentSearches } from '../../features/search/recent-searches';
import type { SearchResponse } from '../../features/search/search.models';
import { SettingsService } from '../../features/masters/settings/settings.service';
import { SearchService } from '../../features/search/search.service';
import { HeaderSearch } from './header-search';
import { GlobalSearchState } from './global-search.state';
import { SearchPalette } from './search-palette';

const item = (id: string, title: string) => ({ id, title, subtitle: null, badge: null, date: null, amount: null });
const response = (over: Partial<SearchResponse> = {}): SearchResponse => ({
  groups: [
    { type: 'invoices', items: [item('i1', 'INV-1'), item('i2', 'INV-2')], hasMore: true, failed: false },
    { type: 'products', items: [item('p1', 'Rice')], hasMore: false, failed: false },
  ],
  partial: false,
  barcodeProductId: null,
  ...over,
});

function setup(opts: { enabled?: boolean; permissions?: string[]; baseCurrency?: string } = {}) {
  const enabled = signal(opts.enabled ?? true);
  const perms = new Set(opts.permissions ?? ['Sales.View', 'Inventory.View']);
  const search = vi.fn();
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: SettingsService, useValue: { get: () => of({ baseCurrencyCode: opts.baseCurrency ?? 'AED' }) } },
      { provide: SearchService, useValue: { search } },
      {
        provide: ContextService,
        useValue: {
          isFeatureEnabled: () => enabled(),
          company: signal({ id: 'c1', name: 'Co' }),
          hasGovernance: () => false,
          companyView: signal(false),
        },
      },
      { provide: AuthService, useValue: { currentUser: signal({ id: 'u1' }), hasPermission: (c: string) => perms.has(c) } },
    ],
  });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const fixture = TestBed.createComponent(SearchPalette);
  fixture.detectChanges();
  const state = TestBed.inject(GlobalSearchState);
  return { fixture, state, search, navigate, enabled };
}

function open(fixture: ComponentFixture<SearchPalette>, state: GlobalSearchState): HTMLInputElement {
  state.show();
  fixture.detectChanges();
  return (fixture.nativeElement as HTMLElement).querySelector('[data-testid="gs-input"]') as HTMLInputElement;
}

function type(fixture: ComponentFixture<SearchPalette>, input: HTMLInputElement, value: string): void {
  input.value = value;
  input.dispatchEvent(new Event('input'));
  fixture.detectChanges();
}

function key(fixture: ComponentFixture<SearchPalette>, input: HTMLInputElement, k: string): void {
  input.dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true, cancelable: true }));
  fixture.detectChanges();
}

const text = (f: ComponentFixture<unknown>) => (f.nativeElement as HTMLElement).textContent ?? '';

describe('SearchPalette', () => {
  beforeEach(() => {
    localStorage.clear();
    vi.useFakeTimers();
  });
  afterEach(() => vi.useRealTimers());

  it('sends no request below the minimum length and shows the hint (AC8)', () => {
    const { fixture, state, search } = setup();
    const input = open(fixture, state);
    type(fixture, input, 'a');
    vi.advanceTimersByTime(600);
    expect(search).not.toHaveBeenCalled();
    expect(text(fixture)).toContain('at least 2 characters');
  });

  it('debounces keystrokes into one request for the final text (AC9)', () => {
    const { fixture, state, search } = setup();
    search.mockReturnValue(of(response()));
    const input = open(fixture, state);
    for (const v of ['in', 'inv', 'invo']) {
      type(fixture, input, v);
      vi.advanceTimersByTime(100);
    }
    expect(search).not.toHaveBeenCalled();
    vi.advanceTimersByTime(250);
    expect(search).toHaveBeenCalledTimes(1);
    expect(search).toHaveBeenCalledWith('invo');
  });

  it('a slower, older response never replaces newer results (switchMap)', () => {
    const { fixture, state, search } = setup();
    const first = new Subject<SearchResponse>();
    search.mockReturnValueOnce(first).mockReturnValueOnce(of(response({ groups: [{ type: 'products', items: [item('p9', 'Newest')], hasMore: false, failed: false }] })));
    const input = open(fixture, state);
    type(fixture, input, 'ri');
    vi.advanceTimersByTime(250);
    type(fixture, input, 'rice');
    vi.advanceTimersByTime(250);
    first.next(response());
    fixture.detectChanges();
    expect(text(fixture)).toContain('Newest');
    expect(text(fixture)).not.toContain('INV-1');
  });

  it('groups results, moves across groups with the arrow keys and opens the highlighted row on Enter (AC15)', () => {
    const { fixture, state, search, navigate } = setup();
    search.mockReturnValue(of(response()));
    const input = open(fixture, state);
    type(fixture, input, 'inv');
    vi.advanceTimersByTime(250);
    fixture.detectChanges();
    const headings = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.gs-heading')).map((e) => e.textContent?.trim());
    expect(headings).toContain('Sales invoices');
    expect(headings).toContain('Products');
    expect(text(fixture)).toContain('See all sales invoices');
    // options: INV-1, INV-2, See all, Rice
    key(fixture, input, 'ArrowDown');
    key(fixture, input, 'ArrowDown');
    key(fixture, input, 'ArrowDown');
    expect(input.getAttribute('aria-activedescendant')).toBe('gs-opt-3');
    key(fixture, input, 'Enter');
    expect(navigate).toHaveBeenCalledWith(['/inventory/stock', 'p1'], undefined);
    expect(readRecentSearches('u1', 'c1')).toEqual(['inv']);
  });

  it('"See all" opens the module list with the term (AC7)', () => {
    const { fixture, state, search, navigate } = setup();
    search.mockReturnValue(of(response()));
    const input = open(fixture, state);
    type(fixture, input, 'inv');
    vi.advanceTimersByTime(250);
    key(fixture, input, 'ArrowDown');
    key(fixture, input, 'ArrowDown');
    key(fixture, input, 'Enter');
    expect(navigate).toHaveBeenCalledWith(['/sales'], { queryParams: { search: 'inv' } });
  });

  it('Enter on a barcode opens the product directly (AC11)', () => {
    const { fixture, state, search, navigate } = setup();
    search.mockReturnValue(of(response({ barcodeProductId: 'pBar' })));
    const input = open(fixture, state);
    type(fixture, input, '8901234567890');
    vi.advanceTimersByTime(250);
    key(fixture, input, 'Enter');
    expect(navigate).toHaveBeenCalledWith(['/inventory/stock', 'pBar'], undefined);
  });

  it('Enter right after typing (before the debounce) searches now and jumps on a barcode hit; one character is allowed here', () => {
    const { fixture, state, search, navigate } = setup();
    search.mockReturnValue(of(response({ barcodeProductId: 'pBar' })));
    const input = open(fixture, state);
    type(fixture, input, '7');
    key(fixture, input, 'Enter');
    vi.advanceTimersByTime(1);
    expect(search).toHaveBeenCalledWith('7');
    expect(navigate).toHaveBeenCalledWith(['/inventory/stock', 'pBar'], undefined);
  });

  it('no barcode match: no navigation, grouped results stay (AC12)', () => {
    const { fixture, state, search, navigate } = setup();
    search.mockReturnValue(of(response({ groups: [], barcodeProductId: null })));
    const input = open(fixture, state);
    type(fixture, input, '000111');
    vi.advanceTimersByTime(250);
    key(fixture, input, 'Enter');
    fixture.detectChanges();
    expect(navigate).not.toHaveBeenCalled();
    expect(text(fixture)).toContain('No results');
  });

  it('shows a retry message on 429 (AC23) and a notice for a failed group', () => {
    const { fixture, state, search } = setup();
    search.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 429, error: { code: 'rate_limited' } })));
    const input = open(fixture, state);
    type(fixture, input, 'rice');
    vi.advanceTimersByTime(250);
    fixture.detectChanges();
    expect(text(fixture)).toContain('Too many searches');

    search.mockReturnValueOnce(of(response({ partial: true, groups: [{ type: 'purchases', items: [], hasMore: false, failed: true }] })));
    type(fixture, input, 'rice2');
    vi.advanceTimersByTime(250);
    fixture.detectChanges();
    expect(text(fixture)).toContain("Couldn't search this group");
  });

  it('offers "Go to screen" only for screens the user may open (AC18)', () => {
    const { fixture, state } = setup({ permissions: ['Sales.View'] });
    const input = open(fixture, state);
    type(fixture, input, 'purch');
    expect(text(fixture)).not.toContain('Purchases');
    type(fixture, input, 'sales');
    expect(text(fixture)).toContain('Go to screen');
    expect(text(fixture)).toContain('Sales Returns');
  });

  it('Ctrl+K opens the palette and Esc closes it (AC14)', () => {
    const { fixture, state } = setup();
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'k', ctrlKey: true, bubbles: true, cancelable: true }));
    fixture.detectChanges();
    expect(state.isOpen()).toBe(true);
    const input = (fixture.nativeElement as HTMLElement).querySelector('[data-testid="gs-input"]') as HTMLInputElement;
    key(fixture, input, 'Escape');
    expect(state.isOpen()).toBe(false);
  });

  it('shows recent searches for an empty box and picking one searches it (BR5/BR12)', () => {
    localStorage.setItem('sellora.recentSearches.u1.c1', JSON.stringify(['rice']));
    const { fixture, state, search } = setup();
    search.mockReturnValue(of(response()));
    const input = open(fixture, state);
    expect(text(fixture)).toContain('Recent searches');
    key(fixture, input, 'Enter');
    vi.advanceTimersByTime(1);
    expect(search).toHaveBeenCalledWith('rice');
  });

  it('with the feature off, Ctrl+K does nothing and the palette cannot be opened (AC27)', () => {
    const { fixture, state } = setup({ enabled: false });
    const stop = vi.fn();
    const e = new KeyboardEvent('keydown', { key: 'k', ctrlKey: true, bubbles: true, cancelable: true });
    e.stopImmediatePropagation = stop;
    document.dispatchEvent(e);
    state.show();
    fixture.detectChanges();
    expect(state.isOpen()).toBe(false);
    expect(stop).not.toHaveBeenCalled();
    expect(e.defaultPrevented).toBe(false);
  });

  describe('amount currency', () => {
    const withAmount = (currencyCode?: string | null) => response({ groups: [{ type: 'invoices', items: [{ ...item('i1', 'INV-1'), amount: 1234.5, currencyCode }], hasMore: false, failed: false }] });
    const run = (r: SearchResponse, base?: string) => {
      const ctx = setup({ baseCurrency: base });
      ctx.search.mockReturnValue(of(r));
      const input = open(ctx.fixture, ctx.state);
      type(ctx.fixture, input, 'inv');
      vi.advanceTimersByTime(300);
      ctx.fixture.detectChanges();
      return text(ctx.fixture);
    };
    it('uses the item currencyCode', () => {
      const t = run(withAmount('USD'));
      expect(t).toContain('$1,234.50');
      expect(t).not.toContain('₹');
    });
    it('falls back to the company base currency when currencyCode is null', () => {
      const t = run(withAmount(null), 'AED');
      expect(t).toMatch(/AED\s?1,234\.50/);
      expect(t).not.toContain('₹');
    });
  });

  describe('error mapping', () => {
    const fail = (status: number, code?: string, companyView = false) => {
      const ctx = setup();
      ctx.search.mockReturnValue(throwError(() => new HttpErrorResponse({ status, error: code ? { code } : null })));
      const input = open(ctx.fixture, ctx.state);
      type(ctx.fixture, input, 'inv');
      vi.advanceTimersByTime(300);
      ctx.fixture.detectChanges();
      void companyView;
      return ctx;
    };
    it('403 company_scope_denied explains and offers a branch-only retry', () => {
      const ctx = fail(403, 'company_scope_denied');
      expect(text(ctx.fixture)).toContain('Company view needs company-level permission');
      ctx.search.mockReturnValue(of(response()));
      ((ctx.fixture.nativeElement as HTMLElement).querySelector('[data-testid="gs-branch-retry"]') as HTMLElement).click();
      vi.advanceTimersByTime(10);
      expect(ctx.search).toHaveBeenLastCalledWith('inv', undefined, false);
    });
    it('403 search_types_denied', () => {
      expect(text(fail(403, 'search_types_denied').fixture)).toContain("You don't have access to these record types");
    });
    it('400 invalid text', () => {
      expect(text(fail(400).fixture)).toContain('Search text is too long or invalid');
    });
    it('429 and network errors keep their messages', () => {
      expect(text(fail(429).fixture)).toContain('Too many searches');
      TestBed.resetTestingModule();
      expect(text(fail(0).fixture)).toContain('Search is unavailable');
    });
  });

  describe('focus trap', () => {
    const tab = (fixture: ComponentFixture<SearchPalette>, shiftKey: boolean) => {
      const panel = (fixture.nativeElement as HTMLElement).querySelector('.gs-panel') as HTMLElement;
      const ev = new KeyboardEvent('keydown', { key: 'Tab', shiftKey, bubbles: true, cancelable: true });
      (document.activeElement ?? panel).dispatchEvent(ev);
      return ev;
    };
    it('wraps Tab and Shift+Tab inside the dialog', () => {
      const { fixture, state } = setup();
      document.body.appendChild(fixture.nativeElement);
      const input = open(fixture, state);
      const close = (fixture.nativeElement as HTMLElement).querySelector('.gs-close') as HTMLElement;
      close.focus();
      expect(tab(fixture, false).defaultPrevented).toBe(true);
      expect(document.activeElement).toBe(input);
      expect(tab(fixture, true).defaultPrevented).toBe(true);
      expect(document.activeElement).toBe(close);
      fixture.nativeElement.remove();
    });
    it('restores focus to the trigger on close', () => {
      const trigger = document.createElement('button');
      document.body.appendChild(trigger);
      trigger.focus();
      const { fixture, state } = setup();
      document.body.appendChild(fixture.nativeElement);
      open(fixture, state);
      fixture.componentInstance.close();
      vi.advanceTimersByTime(10);
      expect(document.activeElement).toBe(trigger);
      trigger.remove();
      fixture.nativeElement.remove();
    });
  });
});

describe('HeaderSearch feature switch (AC27/AC28)', () => {
  function mount(enabled: boolean) {
    TestBed.configureTestingModule({
      providers: [{ provide: ContextService, useValue: { isFeatureEnabled: (c: string) => enabled && c === 'GlobalSearch' } }],
    });
    const f = TestBed.createComponent(HeaderSearch);
    f.detectChanges();
    return f;
  }

  it('renders the bar and the mobile icon only when GlobalSearch is enabled', () => {
    const on = mount(true).nativeElement as HTMLElement;
    expect(on.querySelector('[data-testid="gs-open-bar"]')).not.toBeNull();
    expect(on.querySelector('[data-testid="gs-open-icon"]')).not.toBeNull();
  });

  it('renders nothing when disabled', () => {
    const off = mount(false).nativeElement as HTMLElement;
    expect(off.querySelector('button')).toBeNull();
  });
});
