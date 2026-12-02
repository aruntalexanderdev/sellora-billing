import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AuthService } from '../../../core/auth/auth.service';
import { PUSH_MARKER_KEY, WebPushService, urlBase64ToBytes } from './web-push.service';

const API = 'https://api.test';
const flush = () => new Promise((r) => setTimeout(r, 0));

interface Env { sub: ReturnType<typeof makeSub>; subscribe: ReturnType<typeof vi.fn>; getSubscription: ReturnType<typeof vi.fn>; register: ReturnType<typeof vi.fn>; requestPermission: ReturnType<typeof vi.fn> }

function makeSub(endpoint = 'https://push.example/abc') {
  return { endpoint, unsubscribe: vi.fn(() => Promise.resolve(true)), toJSON: () => ({ endpoint, keys: { p256dh: 'P256', auth: 'AUTH' } }) };
}

function setup(opts: { permission?: NotificationPermission; request?: NotificationPermission; existing?: boolean; ua?: string; standalone?: boolean; supported?: boolean } = {}): Env {
  const sub = makeSub();
  const subscribe = vi.fn(() => Promise.resolve(sub));
  const getSubscription = vi.fn(() => Promise.resolve(opts.existing ? sub : null));
  const register = vi.fn(() => Promise.resolve({}));
  const requestPermission = vi.fn(() => Promise.resolve(opts.request ?? 'granted'));
  const nav = navigator as unknown as Record<string, unknown>;
  const define = (k: string, v: unknown) => Object.defineProperty(navigator, k, { value: v, configurable: true });
  if (opts.supported === false) {
    define('serviceWorker', undefined);
    delete nav['serviceWorker'];
    delete (window as unknown as Record<string, unknown>)['PushManager'];
    delete (window as unknown as Record<string, unknown>)['Notification'];
  } else {
    define('serviceWorker', { register, ready: Promise.resolve({ pushManager: { subscribe, getSubscription } }) });
    vi.stubGlobal('PushManager', class {});
    vi.stubGlobal('Notification', Object.assign(function () {}, { permission: opts.permission ?? 'default', requestPermission }));
  }
  define('userAgent', opts.ua ?? 'Mozilla/5.0 Chrome');
  define('standalone', opts.standalone);
  return { sub, subscribe, getSubscription, register, requestPermission };
}

function create() {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), { provide: AuthService, useValue: { currentUser: () => ({ id: 'u1' }) } }],
  });
  return { svc: TestBed.inject(WebPushService), http: TestBed.inject(HttpTestingController) };
}

async function init(svc: WebPushService, http: HttpTestingController, vapid: 'ok' | 404 = 'ok') {
  const p = svc.init();
  await flush();
  const req = http.match((r) => r.url.endsWith('/push/vapid-public-key'));
  if (req.length) vapid === 'ok' ? req[0].flush({ publicKey: 'BAQAAA' }) : req[0].flush(null, { status: 404, statusText: 'Not Found' });
  await p;
}

describe('WebPushService', () => {
  beforeEach(() => { localStorage.clear(); vi.stubGlobal('matchMedia', () => ({ matches: false })); });
  afterEach(() => { vi.unstubAllGlobals(); TestBed.resetTestingModule(); });

  it('registers the worker without prompting and is off until the user opts in (AC48)', async () => {
    const env = setup();
    const { svc, http } = create();
    await init(svc, http);
    expect(env.register).toHaveBeenCalledWith('/sw.js');
    expect(env.requestPermission).not.toHaveBeenCalled();
    expect(svc.state()).toBe('off');
  });

  it('granted: subscribes with userVisibleOnly and PUTs the subscription (AC49)', async () => {
    const env = setup();
    const { svc, http } = create();
    await init(svc, http);
    const p = svc.enable();
    await flush(); await flush();
    const put = http.expectOne((r) => r.method === 'PUT' && r.url.endsWith('/push/subscriptions'));
    expect(env.subscribe).toHaveBeenCalledWith({ userVisibleOnly: true, applicationServerKey: expect.any(Uint8Array) });
    expect(put.request.body).toEqual({ endpoint: 'https://push.example/abc', p256dh: 'P256', auth: 'AUTH', userAgent: 'Mozilla/5.0 Chrome' });
    put.flush(null, { status: 204, statusText: 'No Content' });
    await p;
    expect(svc.state()).toBe('enabled');
    expect(JSON.parse(localStorage.getItem(PUSH_MARKER_KEY)!)).toEqual({ userId: 'u1', endpoint: 'https://push.example/abc' });
  });

  it('denied: nothing is subscribed or sent', async () => {
    const env = setup({ request: 'denied' });
    const { svc, http } = create();
    await init(svc, http);
    await svc.enable();
    expect(env.subscribe).not.toHaveBeenCalled();
    http.expectNone((r) => r.method === 'PUT');
    expect(svc.state()).toBe('blocked');
  });

  it('already blocked in the browser shows the blocked state', async () => {
    setup({ permission: 'denied' });
    const { svc, http } = create();
    await init(svc, http);
    expect(svc.state()).toBe('blocked');
  });

  it('unsupported browser hides the option and makes no API call', async () => {
    setup({ supported: false });
    const { svc, http } = create();
    await init(svc, http);
    expect(svc.state()).toBe('hidden');
    http.expectNone((r) => true);
  });

  it('VAPID 404 (push not configured) hides the option and never registers the worker', async () => {
    const env = setup();
    const { svc, http } = create();
    await init(svc, http, 404);
    expect(svc.state()).toBe('hidden');
    expect(env.register).not.toHaveBeenCalled();
  });

  it('iOS Safari outside the home-screen app shows the Add-to-Home-Screen hint (AC54)', async () => {
    setup({ supported: false, ua: 'Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) Safari', standalone: false });
    const { svc, http } = create();
    await init(svc, http);
    expect(svc.state()).toBe('ios-install');
  });

  it('turn off: DELETE with the endpoint, then unsubscribes', async () => {
    const env = setup({ existing: true, permission: 'granted' });
    localStorage.setItem(PUSH_MARKER_KEY, JSON.stringify({ userId: 'u1', endpoint: env.sub.endpoint }));
    const { svc, http } = create();
    await init(svc, http);
    expect(svc.state()).toBe('enabled');
    const p = svc.disable();
    await flush(); await flush();
    const del = http.expectOne((r) => r.method === 'DELETE' && r.url.endsWith('/push/subscriptions'));
    expect(del.request.params.get('endpoint')).toBe(env.sub.endpoint);
    del.flush(null, { status: 204, statusText: 'No Content' });
    await p;
    expect(env.sub.unsubscribe).toHaveBeenCalled();
    expect(svc.state()).toBe('off');
    expect(localStorage.getItem(PUSH_MARKER_KEY)).toBeNull();
  });

  it('a subscription recorded for a different user is not shown as enabled', async () => {
    const env = setup({ existing: true, permission: 'granted' });
    localStorage.setItem(PUSH_MARKER_KEY, JSON.stringify({ userId: 'someone-else', endpoint: env.sub.endpoint }));
    const { svc, http } = create();
    await init(svc, http);
    expect(svc.state()).toBe('off');
  });

  it('sign-out cleanup sends DELETE synchronously and unsubscribes the browser subscription', async () => {
    const env = setup({ existing: true, permission: 'granted' });
    localStorage.setItem(PUSH_MARKER_KEY, JSON.stringify({ userId: 'u1', endpoint: env.sub.endpoint }));
    const { svc, http } = create();
    svc.signOutCleanup();
    const del = http.expectOne((r) => r.method === 'DELETE' && r.url.endsWith('/push/subscriptions'));
    expect(del.request.params.get('endpoint')).toBe(env.sub.endpoint);
    del.flush(null, { status: 204, statusText: 'No Content' });
    await flush(); await flush();
    expect(env.sub.unsubscribe).toHaveBeenCalled();
    expect(localStorage.getItem(PUSH_MARKER_KEY)).toBeNull();
  });

  it('sign-out cleanup does nothing when this browser never opted in', () => {
    setup();
    const { svc, http } = create();
    svc.signOutCleanup();
    http.expectNone((r) => true);
  });

  it('decodes a url-safe base64 VAPID key', () => {
    expect(Array.from(urlBase64ToBytes('AQID'))).toEqual([1, 2, 3]);
    expect(Array.from(urlBase64ToBytes('_-8'))).toEqual([255, 239]);
  });
});
