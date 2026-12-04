import { NgTemplateOutlet } from '@angular/common';
import { Component, ElementRef, computed, effect, inject, input, output, signal, untracked, viewChild } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink } from '@angular/router';
import { filter, map } from 'rxjs';
import type { SidebarNavGroup, SidebarNavItem } from './sidebar.types';

const OPEN_STATE_KEY = 'sellora.navGroupsOpen';

// Sibling routes often share a URL prefix (e.g. "/sales" and "/sales/new" both have their own
// sidebar item), so `routerLinkActive`'s default prefix matching lights up more than one item at
// once. Instead, pick the single longest matching routerLink across every item in the sidebar —
// this also keeps a parent item (e.g. "Sales") highlighted on pages that have no sidebar entry of
// their own, like a sale's detail view.
function isPrefixMatch(url: string, link: string): boolean {
  return url === link || url.startsWith(link.endsWith('/') ? link : `${link}/`);
}

function writeOpenState(state: Record<string, boolean>): void {
  try {
    localStorage.setItem(OPEN_STATE_KEY, JSON.stringify(state));
  } catch {
    // per-viewer convenience only — safe to ignore storage failures
  }
}

/** A modal or another handler owns the keyboard: leave Ctrl/⌘+K alone. */
function keyboardOwnedElsewhere(event: KeyboardEvent): boolean {
  return (
    event.defaultPrevented ||
    event.repeat ||
    event.isComposing ||
    document.querySelector('dialog[open], [role="dialog"], [role="alertdialog"], [aria-modal="true"]') !== null
  );
}

function readOpenState(): Record<string, boolean> {
  try {
    const raw = localStorage.getItem(OPEN_STATE_KEY);
    const parsed: unknown = raw ? JSON.parse(raw) : {};
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return {};
    return Object.fromEntries(Object.entries(parsed).filter(([, v]) => typeof v === 'boolean')) as Record<string, boolean>;
  } catch {
    return {};
  }
}

export interface SidebarSubgroupView {
  key: string;
  label: string;
  items: SidebarNavItem[];
  open: boolean;
}

export interface SidebarGroupView {
  key: string;
  label: string;
  /** Section divider to render above this group ('' = none). */
  sectionLabel: string;
  standalone: boolean;
  items: SidebarNavItem[];
  subgroups: SidebarSubgroupView[];
  count: number;
  open: boolean;
}

@Component({
  selector: 'app-sidebar',
  standalone: true,
  imports: [RouterLink, NgTemplateOutlet],
  templateUrl: './sidebar.html',
  styleUrl: './sidebar.scss',
  host: {
    '[class.sb-open]': 'open()',
    '(document:keydown)': 'onDocumentKeydown($event)',
  },
})
export class Sidebar {
  private readonly router = inject(Router);

  readonly navGroups = input.required<SidebarNavGroup[]>();
  readonly companyName = input('');
  readonly branchName = input('');
  readonly open = input(false);
  /** A menu entry was chosen (click or Enter in search). */
  readonly navigated = output<void>();
  /** Ctrl/⌘+K while the sidebar is collapsed: the shell opens it so the search box can take focus. */
  readonly openRequested = output<void>();

  private readonly searchInput = viewChild<ElementRef<HTMLInputElement>>('searchInput');

  readonly query = signal('');
  /** Explicit user choices only; a group without an entry follows "open when it holds the active page". */
  private readonly openState = signal<Record<string, boolean>>(readOpenState());

  private readonly currentUrl = toSignal(
    this.router.events.pipe(
      filter((e): e is NavigationEnd => e instanceof NavigationEnd),
      map((e) => e.urlAfterRedirects.split(/[?#]/)[0]),
    ),
    { initialValue: this.router.url.split(/[?#]/)[0] },
  );

  readonly activeLink = computed(() => {
    const url = this.currentUrl();
    let best: string | null = null;
    for (const group of this.navGroups()) {
      for (const item of [...group.items, ...group.subgroups.flatMap((s) => s.items)]) {
        if (isPrefixMatch(url, item.routerLink) && (best === null || item.routerLink.length > best.length)) {
          best = item.routerLink;
        }
      }
    }
    return best;
  });

  readonly view = computed<SidebarGroupView[]>(() => {
    const q = this.query().trim().toLowerCase();
    const active = this.activeLink();
    const stored = this.openState();
    const matches = (it: SidebarNavItem) => !q || it.label.toLowerCase().includes(q);
    const holdsActive = (items: SidebarNavItem[]) => items.some((it) => it.routerLink === active);
    const isOpen = (key: string, items: SidebarNavItem[]) => (q ? true : (stored[key] ?? holdsActive(items)));

    const result: SidebarGroupView[] = [];
    let lastSection: string | undefined;
    for (const g of this.navGroups()) {
      const items = g.items.filter(matches);
      const subgroups = g.subgroups
        .map((s) => {
          const key = `${g.key}-${s.key}`;
          const sItems = s.items.filter(matches);
          return { key, label: s.label, items: sItems, open: isOpen(key, s.items) };
        })
        .filter((s) => s.items.length > 0);
      const count = items.length + subgroups.reduce((n, s) => n + s.items.length, 0);
      if (count === 0) continue;

      const sectionLabel = g.section && g.section !== lastSection ? g.section : '';
      if (g.section) lastSection = g.section;
      const allLeaves = [...g.items, ...g.subgroups.flatMap((s) => s.items)];
      result.push({
        key: g.key,
        label: g.label,
        sectionLabel,
        standalone: g.standalone,
        items,
        subgroups,
        count,
        open: g.standalone || isOpen(g.key, allLeaves),
      });
    }
    return result;
  });

  readonly hasQuery = computed(() => this.query().trim().length > 0);
  readonly firstMatch = computed(() => {
    const g = this.view()[0];
    return g ? (g.items[0] ?? g.subgroups[0]?.items[0] ?? null) : null;
  });

  toggle(key: string, currentlyOpen: boolean): void {
    if (this.hasQuery()) return;
    this.openState.update((s) => ({ ...s, [key]: !currentlyOpen }));
    writeOpenState(this.openState());
  }

  constructor() {
    // Arriving on a page (link, search, deep link) always reveals its entry: forget an earlier "collapsed" choice
    // for the group and subgroup that hold it. The user can collapse them again afterwards.
    effect(() => {
      const active = this.activeLink();
      if (!active) return;
      untracked(() => {
        const holders: string[] = [];
        for (const g of this.navGroups()) {
          if (g.items.some((it) => it.routerLink === active)) holders.push(g.key);
          for (const s of g.subgroups) {
            if (s.items.some((it) => it.routerLink === active)) holders.push(g.key, `${g.key}-${s.key}`);
          }
        }
        const state = this.openState();
        if (!holders.some((k) => state[k] === false)) return;
        const next = { ...state };
        for (const k of holders) delete next[k];
        this.openState.set(next);
        writeOpenState(next);
      });
    });
  }

  onSearchInput(event: Event): void {
    this.query.set((event.target as HTMLInputElement).value);
  }

  onSearchKeydown(event: KeyboardEvent): void {
    if (event.key === 'Enter') {
      const target = this.firstMatch();
      if (!target) return;
      event.preventDefault();
      void this.router.navigateByUrl(target.routerLink);
      this.itemChosen();
    } else if (event.key === 'Escape') {
      this.clearSearch();
      (event.target as HTMLInputElement).blur();
    }
  }

  itemChosen(): void {
    this.clearSearch();
    this.navigated.emit();
  }

  clearSearch(): void {
    this.query.set('');
    const el = this.searchInput()?.nativeElement;
    if (el) el.value = '';
  }

  onDocumentKeydown(event: KeyboardEvent): void {
    if (event.key?.toLowerCase() !== 'k' || !(event.ctrlKey || event.metaKey) || event.altKey || event.shiftKey) return;
    if (keyboardOwnedElsewhere(event)) return;
    event.preventDefault();
    if (!this.open()) this.openRequested.emit();
    // The shell re-renders the sidebar open on the next tick; focus after that.
    setTimeout(() => this.searchInput()?.nativeElement.focus());
  }
}
