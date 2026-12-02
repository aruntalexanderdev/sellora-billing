import { Injectable, InjectionToken, inject } from '@angular/core';
import { HttpTransportType, HubConnectionBuilder } from '@microsoft/signalr';
import { environment } from '../../../environments/environment';
import { AuthService } from '../../core/auth/auth.service';

export const REFRESH_DEBOUNCE_MS = 400;
export const HUB_PATH = '/hubs/notifications';

/** The slice of SignalR's HubConnection this feature uses (keeps the service testable). */
export interface RealtimeHub {
  on(method: string, handler: () => void): void;
  onreconnected(handler: () => void): void;
  onclose(handler: (error?: Error) => void): void;
  start(): Promise<void>;
  stop(): Promise<void>;
}

export type HubFactory = (url: string, accessToken: () => string) => RealtimeHub;

/** Backoff for (re)starting after a failed start or a closed connection: never gives up, capped at a minute. */
export const RESTART_DELAYS_MS = [2_000, 5_000, 15_000, 30_000, 60_000];

/** SignalR's own reconnect: keep trying (the default stops after ~42 s, e.g. while the API is asleep or restarting). */
export const reconnectPolicy = {
  nextRetryDelayInMilliseconds: (ctx: { previousRetryCount: number }) => [0, 2_000, 10_000, 30_000][ctx.previousRetryCount] ?? 60_000,
};

/** The hub lives on the API origin, outside `/api/v1`. */
export function hubUrl(apiBaseUrl: string = environment.apiBaseUrl): string {
  try {
    return new URL(apiBaseUrl, window.location.origin).origin + HUB_PATH;
  } catch {
    return HUB_PATH;
  }
}

export const HUB_FACTORY = new InjectionToken<HubFactory>('NOTIFICATIONS_HUB_FACTORY', {
  providedIn: 'root',
  factory: () => (url, accessToken) =>
    new HubConnectionBuilder()
      .withUrl(url, { accessTokenFactory: accessToken, withCredentials: false, transport: HttpTransportType.WebSockets | HttpTransportType.ServerSentEvents | HttpTransportType.LongPolling })
      .withAutomaticReconnect(reconnectPolicy)
      .build(),
});

/**
 * N2: SignalR "refresh" signal (no payload). Every signal and every reconnect triggers `onRefresh` (debounced); failures are
 * silent because the store's polling remains the fallback (AC32). A failed start or a closed connection is retried with
 * backoff until `stop()`, so real-time comes back after the API sleeps or restarts.
 */
@Injectable({ providedIn: 'root' })
export class NotificationsRealtimeService {
  private readonly auth = inject(AuthService);
  private readonly factory = inject(HUB_FACTORY);

  private hub: RealtimeHub | null = null;
  private onRefresh: (() => void) | null = null;
  private isConnected = false;
  private debounce: ReturnType<typeof setTimeout> | null = null;
  private retry: ReturnType<typeof setTimeout> | null = null;
  private attempt = 0;
  private loggedFailure = false;

  /** True only while a connection is established (not merely created). */
  get connected(): boolean {
    return this.isConnected;
  }

  /** True from `start()` until `stop()`, whether connected, connecting or waiting to retry. */
  get active(): boolean {
    return this.onRefresh !== null;
  }

  /** (Re)connects; any previous connection is dropped first. */
  start(onRefresh: () => void): void {
    this.stop();
    this.onRefresh = onRefresh;
    this.attempt = 0;
    this.connect();
  }

  /** Reconnects now if wanted but not connected (e.g. tab focus); a no-op while connected or when never started. */
  ensureConnected(): void {
    if (!this.onRefresh || this.isConnected || this.hub) return;
    this.clearRetry();
    this.connect();
  }

  stop(): void {
    this.onRefresh = null;
    this.clearRetry();
    if (this.debounce) clearTimeout(this.debounce);
    this.debounce = null;
    this.isConnected = false;
    const hub = this.hub;
    this.hub = null;
    if (hub) void hub.stop().catch(() => undefined);
  }

  private connect(): void {
    if (!this.onRefresh || !this.auth.isAuthenticated()) return;
    let hub: RealtimeHub;
    try {
      hub = this.factory(hubUrl(), () => this.auth.accessToken() ?? '');
      hub.on('refresh', () => this.trigger());
      hub.onreconnected(() => {
        if (this.hub !== hub) return;
        this.isConnected = true;
        this.trigger();
      });
      hub.onclose(() => {
        if (this.hub !== hub) return; // stopped on purpose or replaced
        this.hub = null;
        this.isConnected = false;
        this.scheduleRetry();
      });
    } catch (e) {
      this.logOnce(e);
      this.scheduleRetry();
      return;
    }
    this.hub = hub;
    hub.start().then(
      () => {
        if (this.hub !== hub) return;
        this.isConnected = true;
        this.attempt = 0;
        this.trigger(); // catch up on anything missed while disconnected
      },
      (e) => {
        this.logOnce(e);
        if (this.hub !== hub) return;
        this.hub = null;
        void hub.stop().catch(() => undefined);
        this.scheduleRetry();
      },
    );
  }

  private scheduleRetry(): void {
    if (!this.onRefresh || this.retry) return;
    const delay = RESTART_DELAYS_MS[Math.min(this.attempt, RESTART_DELAYS_MS.length - 1)];
    this.attempt++;
    this.retry = setTimeout(() => {
      this.retry = null;
      this.connect();
    }, delay);
  }

  private clearRetry(): void {
    if (this.retry) clearTimeout(this.retry);
    this.retry = null;
  }

  private trigger(): void {
    const onRefresh = this.onRefresh;
    if (!onRefresh) return;
    if (this.debounce) clearTimeout(this.debounce);
    this.debounce = setTimeout(() => {
      this.debounce = null;
      onRefresh();
    }, REFRESH_DEBOUNCE_MS);
  }

  private logOnce(e: unknown): void {
    if (this.loggedFailure) return;
    this.loggedFailure = true;
    console.debug('Notifications real-time unavailable; falling back to polling.', e);
  }
}
