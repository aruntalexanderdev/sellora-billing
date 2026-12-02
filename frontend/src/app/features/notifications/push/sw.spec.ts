// Vite glob import (not in the Angular ImportMeta typings): loads the real worker source as text.
// @ts-expect-error import.meta.glob is provided by the Vitest/Vite runtime
const globbed = import.meta.glob('../../../../../public/sw.js', { query: '?raw', import: 'default', eager: true }) as Record<string, string>;
const swSource = Object.values(globbed)[0];

type Listener = (e: unknown) => void;

function loadWorker(origin = 'https://app.sellora.test') {
  const listeners: Record<string, Listener> = {};
  const shown: { title: string; options: Record<string, unknown> }[] = [];
  const opened: string[] = [];
  const navigated: string[] = [];
  const clientsList: unknown[] = [];
  const self = {
    location: { origin },
    addEventListener: (t: string, l: Listener) => (listeners[t] = l),
    skipWaiting: () => undefined,
    registration: { showNotification: (title: string, options: Record<string, unknown>) => { shown.push({ title, options }); return Promise.resolve(); } },
    clients: {
      claim: () => Promise.resolve(),
      matchAll: () => Promise.resolve(clientsList),
      openWindow: (u: string) => { opened.push(u); return Promise.resolve(null); },
    },
  };
  const safeTargetUrl = new Function('self', `${swSource}\nreturn safeTargetUrl;`)(self) as (raw: unknown, origin: string) => string;
  return { listeners, shown, opened, navigated, clientsList, safeTargetUrl, origin };
}

async function fire(w: ReturnType<typeof loadWorker>, type: string, event: Record<string, unknown>) {
  let pending: Promise<unknown> = Promise.resolve();
  w.listeners[type]({ ...event, waitUntil: (p: Promise<unknown>) => (pending = p) });
  await pending;
}

describe('service worker (sw.js)', () => {
  it('safeTargetUrl keeps same-origin relative paths and rejects everything else', () => {
    const { safeTargetUrl: f, origin } = loadWorker();
    expect(f('/stock/transfers/42?tab=a#x', origin)).toBe('/stock/transfers/42?tab=a#x');
    for (const bad of ['https://evil.example/x', '//evil.example/x', '/\\evil.example', 'javascript:alert(1)', 'stock/x', '', null, undefined, 5, '/a\nb']) {
      expect(f(bad, origin)).toBe('/');
    }
  });

  it('push shows a generic notification with tag and a sanitised url', async () => {
    const w = loadWorker();
    await fire(w, 'push', { data: { json: () => ({ title: 'Transfer needs approval', body: 'Open Sellora', tag: 'tr-1', url: 'https://evil.example/' }) } });
    expect(w.shown[0].title).toBe('Transfer needs approval');
    expect(w.shown[0].options['tag']).toBe('tr-1');
    expect(w.shown[0].options['data']).toEqual({ url: '/' });
  });

  it('push tolerates a missing or malformed payload', async () => {
    const w = loadWorker();
    await fire(w, 'push', { data: { json: () => { throw new Error('bad'); } } });
    expect(w.shown[0].title).toBe('Sellora');
  });

  it('click focuses and navigates an existing same-origin window', async () => {
    const w = loadWorker();
    const client = { url: `${w.origin}/dashboard`, focus: () => Promise.resolve(client), navigate: (u: string) => { w.navigated.push(u); return Promise.resolve(); } };
    w.clientsList.push(client);
    const close = vi.fn();
    await fire(w, 'notificationclick', { notification: { close, data: { url: '/stock/transfers/42' } } });
    expect(close).toHaveBeenCalled();
    expect(w.navigated).toEqual(['/stock/transfers/42']);
    expect(w.opened).toEqual([]);
  });

  it('click opens a window when none exists and never opens an external url', async () => {
    const w = loadWorker();
    await fire(w, 'notificationclick', { notification: { close: vi.fn(), data: { url: 'https://evil.example/phish' } } });
    expect(w.opened).toEqual(['/']);
  });
});
