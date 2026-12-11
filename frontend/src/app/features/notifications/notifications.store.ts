import { DestroyRef, Injectable, computed, effect, inject, signal, untracked } from '@angular/core';
import { Router } from '@angular/router';
import { Title } from '@angular/platform-browser';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { ContextService } from '../../core/context/context.service';
import { ToastService } from '../../shared/ui/toast/toast.service';
import { renderNotification } from './notification-renderer';
import { documentRoute } from './notification-routes';
import type { NotificationDto, NotificationGroup, NotificationTab, NotificationTargetDto } from './notifications.models';
import { NotificationsRealtimeService } from './notifications-realtime.service';
import { NotificationsService } from './notifications.service';

export const POLL_INTERVAL_MS = 45_000;
export const BADGE_CAP = 99;
const TITLE_PREFIX = /^\(\d+\+?\)\s+/;
const BASE_TITLE = 'Sellora';

/** "99+" above the cap (AC21). Shared by the bell badge and the tab title. */
export function formatBadge(n: number): string {
  return n > BADGE_CAP ? `${BADGE_CAP}+` : String(n);
}

export function isPinnedAction(n: NotificationDto): boolean {
  return n.kind === 'Action' && n.isOpen;
}

/** Groups by document (`groupKey`), newest first; groups holding an open Action item are pinned on top (BR11/BR12). */
export function groupNotifications(items: NotificationDto[]): NotificationGroup[] {
  const byKey = new Map<string, NotificationDto[]>();
  for (const n of items) {
    const list = byKey.get(n.groupKey) ?? [];
    list.push(n);
    byKey.set(n.groupKey, list);
  }
  const groups: NotificationGroup[] = [];
  for (const [key, list] of byKey) {
    const sorted = [...list].sort((a, b) => b.publishedAt.localeCompare(a.publishedAt));
    const pinned = sorted.find(isPinnedAction);
    groups.push({ key, items: sorted, head: pinned ?? sorted[0], isAction: !!pinned });
  }
  return groups.sort((a, b) => Number(b.isAction) - Number(a.isAction) || b.head.publishedAt.localeCompare(a.head.publishedAt));
}

export type OpenResult = 'opened' | 'not-found' | 'no-access' | 'unavailable' | 'failed';

/**
 * Bell state. `refresh()` is the single entry point for every trigger (timer, focus, visibility, and later the N2 SignalR
 * "refresh" signal / reconnect).
 */
@Injectable({ providedIn: 'root' })
export class NotificationsStore {
  private readonly api = inject(NotificationsService);
  private readonly toast = inject(ToastService);
  private readonly router = inject(Router);
  private readonly context = inject(ContextService);
  private readonly auth = inject(AuthService);
  private readonly realtime = inject(NotificationsRealtimeService);
  private readonly title = inject(Title);
  private readonly destroyRef = inject(DestroyRef);

  private readonly _unread = signal(0);
  private readonly _unreadActions = signal(0);
  private readonly _items = signal<NotificationDto[]>([]);
  private readonly _tab = signal<NotificationTab>('all');
  private readonly _loading = signal(false);
  private readonly _chime = signal(this.readChimePref());

  readonly unread = this._unread.asReadonly();
  readonly unreadActions = this._unreadActions.asReadonly();
  readonly items = this._items.asReadonly();
  readonly tab = this._tab.asReadonly();
  readonly loading = this._loading.asReadonly();
  readonly chimeEnabled = this._chime.asReadonly();
  readonly badge = computed(() => formatBadge(this._unread()));
  readonly groups = computed(() => groupNotifications(this._items()));

  private timer: ReturnType<typeof setInterval> | null = null;
  private started = false;
  private seeded = false;
  private lastLatest: string | null = null;
  private knownActionIds = new Set<string>();
  private newestSeen: string | null = null;
  private panelOpen = false;
  private refreshing: Promise<void> | null = null;
  private identity: string | null = null;

  /** Who the store's state belongs to: user + company. Any change (sign-out, other user, company switch) clears it. */
  private readonly identityKey = computed(() => {
    const u = this.auth.currentUser();
    return u ? `${u.id}:${u.companyId ?? ''}` : null;
  });

  constructor() {
    effect(() => {
      const key = this.identityKey();
      untracked(() => {
        const previous = this.identity;
        this.identity = key;
        if (previous === null && key === null) return;
        if (previous === key) return;
        if (previous !== null) this.reset();
        this._chime.set(this.readChimePref());
        if (key === null) this.realtime.stop();
        else if (this.started && (previous !== null || !this.realtime.active)) this.connectRealtime();
        if (key !== null && this.started) void this.refresh();
      });
    });
  }

  private readonly onVisibility = () => {
    if (document.visibilityState === 'visible') {
      void this.refresh();
      this.schedule();
      this.realtime.ensureConnected();
    } else {
      this.unschedule();
    }
  };
  private readonly onFocus = () => {
    void this.refresh();
    this.realtime.ensureConnected();
  };

  /** Starts polling + focus/visibility triggers. Idempotent. */
  start(): void {
    if (this.started) return;
    this.started = true;
    this.baseTitle();
    document.addEventListener('visibilitychange', this.onVisibility);
    window.addEventListener('focus', this.onFocus);
    this.destroyRef.onDestroy(() => this.stop());
    void this.refresh();
    this.connectRealtime();
    if (document.visibilityState !== 'hidden') this.schedule();
  }

  private connectRealtime(): void {
    this.realtime.start(() => void this.refresh());
  }

  stop(): void {
    if (!this.started) return;
    this.started = false;
    this.realtime.stop();
    this.unschedule();
    document.removeEventListener('visibilitychange', this.onVisibility);
    window.removeEventListener('focus', this.onFocus);
    this.applyTitle(0);
  }

  /** Clears everything (sign-out / company switch). */
  reset(): void {
    this._unread.set(0);
    this._unreadActions.set(0);
    this._items.set([]);
    this.seeded = false;
    this.lastLatest = null;
    this.knownActionIds.clear();
    this.newestSeen = null;
    this.applyTitle(0);
  }

  /** Single refresh entry point: refetches the count, toasts new Action items, and reloads the list if the panel is open. */
  refresh(): Promise<void> {
    if (!this.auth.isAuthenticated()) return Promise.resolve();
    if (this.refreshing) return this.refreshing;
    this.refreshing = this.doRefresh().finally(() => (this.refreshing = null));
    return this.refreshing;
  }

  private async doRefresh(): Promise<void> {
    try {
      const count = await firstValueFrom(this.api.unreadCount());
      const prevActions = this._unreadActions();
      this._unread.set(count.unread);
      this._unreadActions.set(count.unreadActions);
      this.applyTitle(count.unread);
      const changed = (count.latest ?? null) !== this.lastLatest || count.unreadActions > prevActions || !this.seeded;
      this.lastLatest = count.latest ?? null;
      if (count.unreadActions > 0 && changed) await this.detectNewActions(!this.seeded);
      this.seeded = true;
      if (this.panelOpen) await this.loadTab(this._tab(), true);
    } catch {
      // Polling failures are silent; the next tick retries.
    }
  }

  private async detectNewActions(seedOnly: boolean): Promise<void> {
    const page = await firstValueFrom(this.api.list('action', 1, 50));
    const fresh = page.items.filter((n) => n.kind === 'Action' && !this.knownActionIds.has(n.id));
    for (const n of page.items) this.knownActionIds.add(n.id);
    if (seedOnly || fresh.length === 0) return;
    const first = renderNotification(fresh[0]).text;
    this.toast.show(fresh.length === 1 ? first : `${first} (+${fresh.length - 1} more need action)`, 6000);
    if (this._chime()) this.playChime();
  }

  // ---- panel -------------------------------------------------------------------------------------------------------

  setPanelOpen(open: boolean): void {
    this.panelOpen = open;
    if (open) void this.loadTab(this._tab());
  }

  async loadTab(tab: NotificationTab, silent = false): Promise<void> {
    this._tab.set(tab);
    if (!silent) this._loading.set(true);
    try {
      const page = await firstValueFrom(this.api.list(tab, 1, 50));
      if (this._tab() !== tab) return;
      this._items.set(page.items);
      for (const n of page.items) {
        if (!this.newestSeen || n.publishedAt > this.newestSeen) this.newestSeen = n.publishedAt;
      }
    } catch {
      // keep the previous list
    } finally {
      this._loading.set(false);
    }
  }

  /** Per-item tick: optimistic removal (BR9), rolled back by a reload on failure. */
  async markRead(ids: string[]): Promise<void> {
    if (ids.length === 0) return;
    const set = new Set(ids);
    const removed = this._items().filter((n) => set.has(n.id));
    this._items.update((list) => list.filter((n) => !set.has(n.id)));
    this._unread.update((c) => Math.max(0, c - removed.length));
    this._unreadActions.update((c) => Math.max(0, c - removed.filter((n) => n.kind === 'Action').length));
    this.applyTitle(this._unread());
    try {
      await firstValueFrom(ids.length === 1 ? this.api.markRead(ids[0]) : this.api.markManyRead(ids));
    } catch {
      this.toast.error('Could not mark as read. Please try again.');
    }
    void this.refresh();
  }

  async readAll(): Promise<void> {
    const upTo = this.newestSeen ?? new Date().toISOString();
    this._items.set([]);
    try {
      await firstValueFrom(this.api.readAll(upTo));
    } catch {
      this.toast.error('Could not mark all as read. Please try again.');
    }
    await this.refresh();
    if (this.panelOpen) await this.loadTab(this._tab(), true);
  }

  /** Click: resolve the target, switch the working branch if needed, then navigate. Never shows an error page (BR17). */
  async open(n: Pick<NotificationDto, 'id'> & Partial<Pick<NotificationDto, 'documentNo'>>): Promise<OpenResult> {
    let target: NotificationTargetDto;
    try {
      target = await firstValueFrom(this.api.target(n.id));
    } catch {
      this.toast.warning('This notification is no longer available.');
      void this.refresh();
      return 'unavailable';
    }
    if (target.status === 'NotFound') {
      this.toast.warning('This item no longer exists.');
      return 'not-found';
    }
    if (target.status === 'NoAccess') {
      this.toast.warning("You don't have access to this item any more.");
      return 'no-access';
    }
    const route = documentRoute(target.documentType, target.documentId, this.context.hasPermission('Inventory.Edit'), n.documentNo ?? null);
    if (!route) {
      this.toast.warning('This notification has no page to open.');
      return 'failed';
    }
    if (target.switchToBranchId && target.switchToBranchId !== this.context.workingBranchId()) {
      const ok = await this.context.switchBranch(target.switchToBranchId, { reroute: false });
      if (!ok) return 'failed';
    }
    await this.router.navigateByUrl(route);
    return 'opened';
  }

  // ---- chime -------------------------------------------------------------------------------------------------------

  setChime(on: boolean): void {
    this._chime.set(on);
    try {
      localStorage.setItem(this.chimeKey(), on ? '1' : '0');
    } catch {
      // storage unavailable: preference lasts for the session only
    }
  }

  private chimeKey(): string {
    return `sellora.notifications.chime.${this.auth.currentUser()?.id ?? 'anon'}`;
  }

  private readChimePref(): boolean {
    try {
      return localStorage.getItem(this.chimeKey()) === '1';
    } catch {
      return false;
    }
  }

  private playChime(): void {
    try {
      const Ctx = window.AudioContext ?? (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
      if (!Ctx) return;
      const ctx = new Ctx();
      const osc = ctx.createOscillator();
      const gain = ctx.createGain();
      osc.frequency.value = 880;
      gain.gain.value = 0.05;
      osc.connect(gain).connect(ctx.destination);
      osc.start();
      osc.stop(ctx.currentTime + 0.25);
      osc.onended = () => void ctx.close();
    } catch {
      // autoplay blocked or unsupported: silent
    }
  }

  // ---- internals ---------------------------------------------------------------------------------------------------

  private schedule(): void {
    this.unschedule();
    this.timer = setInterval(() => void this.refresh(), POLL_INTERVAL_MS);
  }

  private unschedule(): void {
    if (this.timer) clearInterval(this.timer);
    this.timer = null;
  }

  private baseTitle(): string {
    const current = this.title.getTitle().replace(TITLE_PREFIX, '');
    return current || BASE_TITLE;
  }

  private applyTitle(unread: number): void {
    const base = this.baseTitle();
    this.title.setTitle(unread > 0 ? `(${formatBadge(unread)}) ${base}` : base);
  }
}
