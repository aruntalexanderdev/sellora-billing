import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { environment } from '../../../../environments/environment';
import { AuthService } from '../../../core/auth/auth.service';
import type { PushState, PushSubscriptionRequest, VapidPublicKeyDto } from './push.models';

const BASE_URL = `${environment.apiBaseUrl}/push`;
export const PUSH_MARKER_KEY = 'sellora.push.subscription';

interface PushMarker {
  userId: string;
  endpoint: string;
}

export function urlBase64ToBytes(b64: string): Uint8Array<ArrayBuffer> {
  const padded = (b64 + '='.repeat((4 - (b64.length % 4)) % 4)).replace(/-/g, '+').replace(/_/g, '/');
  const raw = atob(padded);
  const bytes = new Uint8Array(new ArrayBuffer(raw.length));
  for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i);
  return bytes;
}

function isIos(): boolean {
  const ua = navigator.userAgent ?? '';
  // iPadOS 13+ reports as Mac with touch points.
  return /iPad|iPhone|iPod/.test(ua) || (/Macintosh/.test(ua) && (navigator.maxTouchPoints ?? 0) > 1);
}

function isStandalone(): boolean {
  return (navigator as { standalone?: boolean }).standalone === true || (typeof matchMedia === 'function' && matchMedia('(display-mode: standalone)').matches);
}

function readMarker(): PushMarker | null {
  try {
    const raw = localStorage.getItem(PUSH_MARKER_KEY);
    return raw ? (JSON.parse(raw) as PushMarker) : null;
  } catch {
    return null;
  }
}

function writeMarker(m: PushMarker | null): void {
  try {
    if (m) localStorage.setItem(PUSH_MARKER_KEY, JSON.stringify(m));
    else localStorage.removeItem(PUSH_MARKER_KEY);
  } catch {
    // ignore storage failures
  }
}

/**
 * Web Push opt-in (N5, AC48-AC54). Never prompts on its own: `init()` only registers the service worker and reads state;
 * the permission prompt happens in `enable()`, which the UI calls from a click.
 */
@Injectable({ providedIn: 'root' })
export class WebPushService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);

  readonly state = signal<PushState>('checking');
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);

  private vapidKey: string | null = null;
  private initPromise: Promise<void> | null = null;

  private get supported(): boolean {
    return typeof navigator !== 'undefined' && 'serviceWorker' in navigator && typeof window !== 'undefined' && 'PushManager' in window && 'Notification' in window;
  }

  /** Registers the worker (when supported) and resolves the opt-in state. Safe to call repeatedly. */
  init(): Promise<void> {
    return (this.initPromise ??= this.doInit());
  }

  private async doInit(): Promise<void> {
    try {
      if (typeof navigator === 'undefined') return this.state.set('hidden');
      const iosBrowser = isIos() && !isStandalone();
      // iOS Safari outside the home-screen app has no PushManager: explain instead of hiding (AC54).
      if (!this.supported && !iosBrowser) return this.state.set('hidden');
      if (!(await this.loadVapidKey())) return this.state.set('hidden');
      if (iosBrowser) return this.state.set('ios-install');

      await navigator.serviceWorker.register('/sw.js');
      await this.refreshState();
    } catch {
      this.state.set('hidden');
    }
  }

  private async loadVapidKey(): Promise<boolean> {
    try {
      const res = await firstValueFrom(this.http.get<VapidPublicKeyDto>(`${BASE_URL}/vapid-public-key`));
      this.vapidKey = res.publicKey || null;
    } catch (e) {
      // 404 = push not configured on the server; any other failure also hides the option for this session.
      if (!(e instanceof HttpErrorResponse)) throw e;
      this.vapidKey = null;
    }
    return this.vapidKey !== null;
  }

  private async refreshState(): Promise<void> {
    if (Notification.permission === 'denied') return this.state.set('blocked');
    const sub = await this.currentSubscription();
    const marker = readMarker();
    const mine = !!sub && Notification.permission === 'granted' && marker?.endpoint === sub.endpoint && marker.userId === this.auth.currentUser()?.id;
    this.state.set(mine ? 'enabled' : 'off');
  }

  private async currentSubscription(): Promise<PushSubscription | null> {
    const reg = await navigator.serviceWorker.ready;
    return reg.pushManager.getSubscription();
  }

  /** Must be called from a user gesture. */
  async enable(): Promise<void> {
    if (this.busy() || (this.state() !== 'off' && this.state() !== 'blocked') || !this.vapidKey) return;
    this.busy.set(true);
    this.error.set(null);
    try {
      const permission = await Notification.requestPermission();
      if (permission !== 'granted') {
        this.state.set(permission === 'denied' ? 'blocked' : 'off');
        return;
      }
      const reg = await navigator.serviceWorker.ready;
      const sub = await reg.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: urlBase64ToBytes(this.vapidKey) });
      const json = sub.toJSON();
      const body: PushSubscriptionRequest = {
        endpoint: sub.endpoint,
        p256dh: json.keys?.['p256dh'] ?? '',
        auth: json.keys?.['auth'] ?? '',
        userAgent: navigator.userAgent?.slice(0, 256),
      };
      try {
        await firstValueFrom(this.http.put<void>(`${BASE_URL}/subscriptions`, body));
      } catch (e) {
        await sub.unsubscribe().catch(() => false);
        throw e;
      }
      writeMarker({ userId: this.auth.currentUser()?.id ?? '', endpoint: sub.endpoint });
      this.state.set('enabled');
    } catch {
      this.error.set('Could not turn on desktop notifications. Please try again.');
    } finally {
      this.busy.set(false);
    }
  }

  async disable(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set(null);
    try {
      const sub = await this.currentSubscription();
      if (sub) {
        await firstValueFrom(this.http.delete<void>(`${BASE_URL}/subscriptions`, { params: { endpoint: sub.endpoint } })).catch(() => undefined);
        await sub.unsubscribe();
      }
      writeMarker(null);
      this.state.set('off');
    } catch {
      this.error.set('Could not turn off desktop notifications. Please try again.');
    } finally {
      this.busy.set(false);
    }
  }

  /**
   * Called by AuthService.logout BEFORE the session is cleared (the DELETE needs the bearer token), so the next user of a shared
   * terminal does not receive this user's pushes. The endpoint is read synchronously from the marker; everything is best effort.
   */
  signOutCleanup(): void {
    const marker = readMarker();
    writeMarker(null);
    this.state.set('off');
    this.initPromise = null;
    if (!marker || typeof navigator === 'undefined' || !('serviceWorker' in navigator)) return;
    this.http.delete<void>(`${BASE_URL}/subscriptions`, { params: { endpoint: marker.endpoint } }).subscribe({ error: () => {} });
    void navigator.serviceWorker.ready
      .then((reg) => reg.pushManager.getSubscription())
      .then((sub) => sub?.unsubscribe())
      .catch(() => undefined);
  }
}
