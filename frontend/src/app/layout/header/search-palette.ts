import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, ElementRef, computed, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { Subject, catchError, map, of, switchMap, timer } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { ContextService } from '../../core/context/context.service';
import { formatMoney } from '../../features/notifications/notification-renderer';
import { ManualSearchService } from '../../features/manuals/manual-search';
import { SettingsService } from '../../features/masters/settings/settings.service';
import { addRecentSearch, clearRecentSearches, readRecentSearches } from '../../features/search/recent-searches';
import { productTarget, resultTarget, seeAllTarget, type SearchTarget } from '../../features/search/search-routes';
import {
  SEARCH_DEBOUNCE_MS,
  SEARCH_GROUP_LABELS,
  SEARCH_MAX_LENGTH,
  SEARCH_MIN_LENGTH,
  type SearchGroup,
  type SearchItem,
  type SearchResponse,
  type SearchType,
} from '../../features/search/search.models';
import { SearchService } from '../../features/search/search.service';
import { searchActions, searchScreens } from '../shell/command-search';
import { GlobalSearchState } from './global-search.state';

type Status = 'idle' | 'loading' | 'ready' | 'error' | 'rateLimited' | 'disabled' | 'scopeDenied' | 'typesDenied' | 'invalid';

type Row =
  | { index: number; kind: 'recent'; label: string; term: string }
  | { index: number; kind: 'screen'; label: string; link: string; sub: string | null }
  | { index: number; kind: 'action'; label: string; link: string }
  | { index: number; kind: 'item'; type: string; item: SearchItem }
  | { index: number; kind: 'seeall'; type: string; label: string }
  | { index: number; kind: 'manual'; label: string; sub: string | null; slug: string; section: string | null };

type DraftRow = Row extends infer R ? (R extends { index: number } ? Omit<R, 'index'> : never) : never;

interface Section {
  key: string;
  label: string;
  notice: string | null;
  rows: Row[];
}

interface Trigger {
  q: string;
  immediate: boolean;
  /** Ask without `scope=company` (retry after company_scope_denied). */
  branchOnly?: boolean;
}

const SCREEN_LIMIT = 5;
const ACTION_LIMIT = 3;
const ORDER = Object.keys(SEARCH_GROUP_LABELS);
const FOCUSABLE = 'a[href], button:not([disabled]), input:not([disabled]):not([type="hidden"]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

/**
 * Global search command palette (GS-D2/D3/D4): grouped results, keyboard navigation across groups, barcode jump, "Go to screen"
 * and per-user+company recent searches. Lives in the shell (outside the header, whose backdrop-filter would trap a fixed overlay);
 * the header only opens it. Full-screen on mobile (CSS).
 */
@Component({
  selector: 'app-search-palette',
  standalone: true,
  templateUrl: './search-palette.html',
  styleUrl: './search-palette.scss',
  host: { '[class.gs-open]': 'state.isOpen()' },
})
export class SearchPalette {
  readonly state = inject(GlobalSearchState);
  private readonly service = inject(SearchService);
  private readonly auth = inject(AuthService);
  private readonly context = inject(ContextService);
  private readonly router = inject(Router);
  private readonly settings = inject(SettingsService);
  private readonly manualSearch = inject(ManualSearchService);
  private readonly destroyRef = inject(DestroyRef);

  private readonly panelRef = viewChild<ElementRef<HTMLElement>>('panel');
  /** Company base currency, for items the server returns without a currencyCode. */
  private readonly baseCurrency = signal<string | null>(null);
  private baseCurrencyRequested = false;
  private readonly inputRef = viewChild<ElementRef<HTMLInputElement>>('input');
  private readonly trigger$ = new Subject<Trigger>();
  private restoreFocus: HTMLElement | null = null;

  readonly query = signal('');
  readonly status = signal<Status>('idle');
  /** The term the current `response` belongs to (never show results for older text as if they were current). */
  readonly resolvedTerm = signal('');
  readonly response = signal<SearchResponse | null>(null);
  readonly activeIndex = signal(0);
  private readonly userMoved = signal(false);
  private readonly recentVersion = signal(0);

  readonly maxLength = SEARCH_MAX_LENGTH;
  readonly trimmed = computed(() => this.query().trim());
  readonly isShort = computed(() => this.trimmed().length < SEARCH_MIN_LENGTH);

  private readonly recent = computed(() => {
    this.recentVersion();
    const user = this.auth.currentUser();
    const company = this.context.company();
    return user && company ? readRecentSearches(user.id, company.id) : [];
  });

  private readonly gates = {
    hasPermission: (code: string) => this.auth.hasPermission(code),
    hasGovernance: (code: string) => this.context.hasGovernance(code),
  };

  /** "Go to screen" (GS-D3): label, keywords or menu group, from 2 characters (GS-D33). */
  private readonly screens = computed(() => (this.isShort() ? [] : searchScreens(this.trimmed(), this.gates, SCREEN_LIMIT)));

  /** Quick actions (GS-D33): create screens the user may open. */
  private readonly actions = computed(() => (this.isShort() ? [] : searchActions(this.trimmed(), this.gates, ACTION_LIMIT)));

  private readonly manualResult = computed(() => (this.isShort() ? { hits: [], hasMore: false } : this.manualSearch.search(this.trimmed())));

  readonly sections = computed<Section[]>(() => {
    const out: { key: string; label: string; notice: string | null; rows: DraftRow[] }[] = [];
    const push = (key: string, label: string, rows: DraftRow[], notice: string | null = null) => out.push({ key, label, notice, rows });
    const q = this.trimmed();

    if (!q) {
      const recent = this.recent();
      if (recent.length) push('recent', 'Recent searches', recent.map((term) => ({ kind: 'recent' as const, label: term, term })));
    } else if (this.isShort()) {
      const recent = this.recent().filter((t) => t.toLowerCase().includes(q.toLowerCase()));
      if (recent.length) push('recent', 'Recent searches', recent.map((term) => ({ kind: 'recent' as const, label: term, term })));
    }

    const actions = this.actions();
    if (actions.length) push('actions', 'Quick actions', actions.map((a) => ({ kind: 'action' as const, label: a.label, link: a.routerLink })));

    // A screen that is also a quick action (New Sale) is listed once, as the action.
    const screens = this.screens().filter((s) => !actions.some((a) => a.routerLink === s.routerLink));
    if (screens.length) push('screens', 'Go to screen', screens.map((s) => ({ kind: 'screen' as const, label: s.label, link: s.routerLink, sub: s.path })));

    const res = this.response();
    if (res && this.resolvedTerm() === q) {
      const groups = [...res.groups].sort((a, b) => ORDER.indexOf(a.type) - ORDER.indexOf(b.type));
      for (const g of groups) push(`g-${g.type}`, this.labelOf(g.type), this.groupRows(g), g.failed ? "Couldn't search this group. Try again." : null);
    }

    // Manuals are searched locally (static files), so they show even while the server search is pending or failed.
    const manuals = this.manualResult();
    if (manuals.hits.length) {
      const rows: DraftRow[] = manuals.hits.map((m) => ({ kind: 'manual' as const, label: m.title, sub: m.snippet, slug: m.slug, section: m.section }));
      // "See all" (GS-D3/D32): the Manuals page filtered by the term, listing every matching manual and section.
      if (manuals.hasMore) rows.push({ kind: 'seeall' as const, type: 'manuals', label: 'See all manuals' });
      push('manuals', 'Manuals', rows);
    }

    let index = 0;
    return out.map((s) => ({ ...s, rows: s.rows.map((r) => ({ ...r, index: index++ }) as Row) }));
  });

  readonly options = computed<Row[]>(() => this.sections().flatMap((s) => s.rows));
  readonly activeId = computed(() => (this.options().length ? this.optionId(this.activeIndex()) : null));

  readonly hasGroups = computed(() => this.sections().some((s) => (s.key.startsWith('g-') || s.key === 'manuals') && s.rows.length > 0));
  readonly showEmpty = computed(() => this.status() === 'ready' && !this.hasGroups() && this.resolvedTerm() === this.trimmed());
  readonly errorText = computed(() => {
    switch (this.status()) {
      case 'rateLimited':
        return 'Too many searches. Please wait a moment and try again.';
      case 'disabled':
        return 'Search is not enabled for this company.';
      case 'scopeDenied':
        return 'Company view needs company-level permission for these results.';
      case 'typesDenied':
        return "You don't have access to these record types.";
      case 'invalid':
        return 'Search text is too long or invalid.';
      case 'error':
        return 'Search is unavailable right now. Check your connection and try again.';
      default:
        return null;
    }
  });
  readonly liveText = computed(() => {
    switch (this.status()) {
      case 'loading':
        return 'Searching…';
      case 'ready':
        return this.showEmpty() ? 'No results' : `${this.options().filter((o) => o.kind === 'item' || o.kind === 'manual').length} results`;
      default:
        return this.errorText() ?? '';
    }
  });
  readonly showRecentClear = computed(() => this.sections().some((s) => s.key === 'recent'));

  constructor() {
    this.trigger$
      .pipe(
        switchMap((t) => {
          const short = t.q.length < (t.immediate ? 1 : SEARCH_MIN_LENGTH);
          if (short) return of<{ status: Status; q: string; res: SearchResponse | null }>({ status: 'idle', q: t.q, res: null });
          this.status.set('loading');
          return timer(t.immediate ? 0 : SEARCH_DEBOUNCE_MS).pipe(
            switchMap(() => (t.branchOnly ? this.service.search(t.q, undefined, false) : this.service.search(t.q))),
            map((res) => ({ status: 'ready' as Status, q: t.q, res })),
            catchError((err: unknown) => of({ status: this.statusOf(err), q: t.q, res: null })),
          );
        }),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe((r) => {
        this.status.set(r.status);
        this.response.set(r.res);
        this.resolvedTerm.set(r.q);
        // Highlight the first record, not a quick action or screen above it: Enter after a search opens a result.
        this.activeIndex.set(Math.max(0, this.options().findIndex((o) => o.kind === 'item' || o.kind === 'manual')));
        this.userMoved.set(false);
        if (r.res?.barcodeProductId && this.pendingEnter) this.jumpToBarcode(r.res.barcodeProductId);
        this.pendingEnter = false;
      });

    // Open / close side effects: focus management and a clean state.
    effect(() => {
      if (this.state.isOpen()) {
        untracked(() => {
          this.restoreFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null;
          this.recentVersion.update((v) => v + 1);
          this.loadBaseCurrency();
          this.manualSearch.preload();
          setTimeout(() => this.inputRef()?.nativeElement.focus());
        });
      }
    });

    // Capture phase so the palette wins Ctrl/Cmd+K over the sidebar's menu search when the feature is on (AC14).
    const onKey = (e: KeyboardEvent) => this.onGlobalKeydown(e);
    document.addEventListener('keydown', onKey, true);
    this.destroyRef.onDestroy(() => document.removeEventListener('keydown', onKey, true));

    // Losing the feature (e.g. a context refresh) closes the palette.
    effect(() => {
      if (!this.state.enabled()) untracked(() => this.state.hide());
    });
  }

  private pendingEnter = false;

  onGlobalKeydown(e: KeyboardEvent): void {
    if (e.key?.toLowerCase() !== 'k' || !(e.ctrlKey || e.metaKey) || e.altKey || e.shiftKey) return;
    if (!this.state.enabled() || e.repeat || e.isComposing) return;
    if (!this.state.isOpen() && document.querySelector('dialog[open], [role="alertdialog"], [aria-modal="true"]')) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    if (this.state.isOpen()) this.inputRef()?.nativeElement.focus();
    else this.state.show();
  }

  onInput(value: string): void {
    this.query.set(value);
    // New text, new list: highlight the first row again (manual and screen rows change on every keystroke).
    this.activeIndex.set(0);
    this.userMoved.set(false);
    this.status.update((s) => (s === 'rateLimited' || s === 'disabled' || s === 'scopeDenied' || s === 'typesDenied' || s === 'invalid' ? 'idle' : s));
    this.trigger$.next({ q: value.trim(), immediate: false });
  }

  onKeydown(e: KeyboardEvent): void {
    const n = this.options().length;
    switch (e.key) {
      case 'ArrowDown':
        e.preventDefault();
        if (n) this.move((this.activeIndex() + 1) % n);
        break;
      case 'ArrowUp':
        e.preventDefault();
        if (n) this.move((this.activeIndex() - 1 + n) % n);
        break;
      case 'Enter':
        e.preventDefault();
        this.enter();
        break;
      case 'Escape':
        e.preventDefault();
        e.stopPropagation();
        this.close();
        break;
    }
  }

  /** Enter: barcode jump (AC11) unless the user picked a row with the arrows; else the highlighted row; else search now. */
  enter(): void {
    const q = this.trimmed();
    if (!q) {
      this.activateActive();
      return;
    }
    const res = this.response();
    const current = !!res && this.resolvedTerm() === q;
    if (current && res.barcodeProductId && !this.userMoved()) {
      this.jumpToBarcode(res.barcodeProductId);
      return;
    }
    if (current && this.options().length && this.options()[this.activeIndex()]) {
      this.activateActive();
      return;
    }
    if (!current || this.status() === 'error') {
      // Nothing for this text yet (still debouncing, or a 1-character exact lookup): ask now, then jump if it is a barcode.
      this.pendingEnter = true;
      this.trigger$.next({ q, immediate: true });
      return;
    }
    this.activateActive();
  }

  activateActive(): void {
    const row = this.options()[this.activeIndex()];
    if (row) this.activate(row);
  }

  activate(row: Row): void {
    switch (row.kind) {
      case 'recent':
        this.query.set(row.term);
        this.trigger$.next({ q: row.term, immediate: true });
        this.inputRef()?.nativeElement.focus();
        return;
      case 'screen':
      case 'action':
        this.go({ commands: [row.link] }, false);
        return;
      case 'item':
        this.go(resultTarget(row.type, row.item), true);
        return;
      case 'seeall':
        this.go(seeAllTarget(row.type, this.trimmed()), true);
        return;
      case 'manual':
        this.go({ commands: ['/manuals', row.slug], fragment: row.section ?? undefined }, true);
        return;
    }
  }

  clearRecent(): void {
    const user = this.auth.currentUser();
    const company = this.context.company();
    if (user && company) clearRecentSearches(user.id, company.id);
    this.recentVersion.update((v) => v + 1);
  }

  /** After company_scope_denied: repeat the search for the active branch only. */
  retryBranchOnly(): void {
    this.trigger$.next({ q: this.trimmed(), immediate: true, branchOnly: true });
  }

  /** aria-modal focus trap: Tab / Shift+Tab wrap inside the dialog (desktop panel and the full-screen mobile overlay alike). */
  onPanelKeydown(e: KeyboardEvent): void {
    if (e.key !== 'Tab') return;
    const panel = this.panelRef()?.nativeElement;
    if (!panel) return;
    const items = Array.from(panel.querySelectorAll<HTMLElement>(FOCUSABLE)).filter((el) => !el.hasAttribute('disabled'));
    if (!items.length) {
      e.preventDefault();
      return;
    }
    const first = items[0];
    const last = items[items.length - 1];
    const active = document.activeElement;
    if (e.shiftKey && (active === first || !panel.contains(active))) {
      e.preventDefault();
      last.focus();
    } else if (!e.shiftKey && (active === last || !panel.contains(active))) {
      e.preventDefault();
      first.focus();
    }
  }

  retry(): void {
    this.trigger$.next({ q: this.trimmed(), immediate: true });
  }

  onBackdrop(): void {
    this.close();
  }

  close(): void {
    this.state.hide();
    this.query.set('');
    this.response.set(null);
    this.resolvedTerm.set('');
    this.status.set('idle');
    this.trigger$.next({ q: '', immediate: false }); // cancels anything in flight
    const target = this.restoreFocus;
    this.restoreFocus = null;
    setTimeout(() => target?.focus());
  }

  optionId(index: number): string {
    return `gs-opt-${index}`;
  }

  labelOf(type: string): string {
    return SEARCH_GROUP_LABELS[type as SearchType] ?? type;
  }

  amount(item: SearchItem): string | null {
    if (item.amount === null) return null;
    const code = item.currencyCode || this.baseCurrency();
    // No known currency yet (settings still loading / unavailable): show the bare number rather than a guessed symbol.
    return code ? formatMoney(item.amount, code) : item.amount.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }

  private loadBaseCurrency(): void {
    if (this.baseCurrencyRequested) return;
    this.baseCurrencyRequested = true;
    this.settings.get().subscribe({
      next: (s) => this.baseCurrency.set(s.baseCurrencyCode || null),
      error: () => (this.baseCurrencyRequested = false),
    });
  }

  private groupRows(g: SearchGroup): DraftRow[] {
    const rows: DraftRow[] = g.items.slice(0, 5).map((item) => ({ kind: 'item' as const, type: g.type, item }));
    if (g.hasMore || g.items.length > 5) rows.push({ kind: 'seeall' as const, type: g.type, label: `See all ${this.labelOf(g.type).toLowerCase()}` });
    return rows;
  }

  private move(index: number): void {
    this.userMoved.set(true);
    this.activeIndex.set(index);
    document.getElementById(this.optionId(index))?.scrollIntoView?.({ block: 'nearest' });
  }

  private jumpToBarcode(productId: string): void {
    this.go(productTarget(productId), true);
  }

  private go(target: (SearchTarget & { fragment?: string }) | null, remember: boolean): void {
    if (!target) return;
    if (remember) this.remember();
    this.restoreFocus = null; // navigation moves focus to the new page
    this.state.hide();
    this.query.set('');
    this.response.set(null);
    this.status.set('idle');
    const extras = { ...(target.queryParams ? { queryParams: target.queryParams } : {}), ...(target.fragment ? { fragment: target.fragment } : {}) };
    void this.router.navigate(target.commands, Object.keys(extras).length ? extras : undefined);
  }

  private remember(): void {
    const q = this.trimmed();
    const user = this.auth.currentUser();
    const company = this.context.company();
    if (q.length >= 1 && user && company) addRecentSearch(user.id, company.id, q);
  }

  private statusOf(err: unknown): Status {
    if (err instanceof HttpErrorResponse) {
      if (err.status === 429) return 'rateLimited';
      const code = (err.error as { code?: string } | null)?.code;
      if (err.status === 403 && code === 'feature_disabled') return 'disabled';
      if (err.status === 403 && code === 'company_scope_denied') return 'scopeDenied';
      if (err.status === 403 && code === 'search_types_denied') return 'typesDenied';
      if (err.status === 400) return 'invalid';
    }
    return 'error';
  }
}
