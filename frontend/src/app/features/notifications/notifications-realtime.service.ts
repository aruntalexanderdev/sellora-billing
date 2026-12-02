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
  start(): Promise<void>;
  stop(): Promise<void>;
}

export type HubFactory = (url: string, accessToken: () => string) => RealtimeHub;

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
      .withAutomaticReconnect()
      .build(),
});

/**
 * N2: SignalR "refresh" signal (no payload). Every signal and every reconnect triggers `onRefresh` (debounced); failures are
 * silent because the store's polling remains the fallback (AC32).
 */
@Injectable({ providedIn: 'root' })
export class NotificationsRealtimeService {
  private readonly auth = inject(AuthService);
  private readonly factory = inject(HUB_FACTORY);

  private hub: RealtimeHub | null = null;
  private debounce: ReturnType<typeof setTimeout> | null = null;
  private loggedFailure = false;

  get connected(): boolean {
    return this.hub !== null;
  }

  /** (Re)connects; any previous connection is dropped first. */
  start(onRefresh: () => void): void {
    this.stop();
    if (!this.auth.isAuthenticated()) return;
    const trigger = () => {
      if (this.debounce) clearTimeout(this.debounce);
      this.debounce = setTimeout(() => {
        this.debounce = null;
        onRefresh();
      }, REFRESH_DEBOUNCE_MS);
    };
    let hub: RealtimeHub;
    try {
      hub = this.factory(hubUrl(), () => this.auth.accessToken() ?? '');
      hub.on('refresh', trigger);
      hub.onreconnected(trigger);
    } catch (e) {
      this.logOnce(e);
      return;
    }
    this.hub = hub;
    hub.start().catch((e) => {
      this.logOnce(e);
      if (this.hub === hub) this.hub = null;
      void hub.stop().catch(() => undefined);
    });
  }

  stop(): void {
    if (this.debounce) clearTimeout(this.debounce);
    this.debounce = null;
    const hub = this.hub;
    this.hub = null;
    if (hub) void hub.stop().catch(() => undefined);
  }

  private logOnce(e: unknown): void {
    if (this.loggedFailure) return;
    this.loggedFailure = true;
    console.debug('Notifications real-time unavailable; falling back to polling.', e);
  }
}
