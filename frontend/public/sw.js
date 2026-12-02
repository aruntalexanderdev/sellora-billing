/*
 * Sellora service worker: Web Push only. No fetch handler and no caching on purpose (no offline side effects).
 * Payload (generic text, never amounts or cost prices): { title, body, url, tag, icon }  - `data.url` is also accepted.
 */

/** Returns a same-origin relative path ("/stock/transfers/1?x=2") or "/" when the value is missing or not safe. */
function safeTargetUrl(raw, origin) {
  if (typeof raw !== 'string' || raw.length === 0) return '/';
  // Only app-relative paths: one leading slash. Rejects "//host", "/\host", absolute and javascript: URLs, control characters.
  if (raw[0] !== '/' || raw[1] === '/' || raw[1] === '\\' || /[\u0000-\u001f\\]/.test(raw)) return '/';
  try {
    const u = new URL(raw, origin);
    if (u.origin !== origin) return '/';
    return u.pathname + u.search + u.hash;
  } catch {
    return '/';
  }
}

function parsePush(event) {
  try {
    return event.data ? event.data.json() : {};
  } catch {
    return {};
  }
}

self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', (event) => event.waitUntil(self.clients.claim()));

self.addEventListener('push', (event) => {
  const p = parsePush(event);
  const data = p.data && typeof p.data === 'object' ? p.data : {};
  const title = typeof p.title === 'string' && p.title ? p.title : 'Sellora';
  const url = safeTargetUrl(p.url || data.url, self.location.origin);
  const tag = typeof p.tag === 'string' && p.tag ? p.tag : (typeof data.tag === 'string' ? data.tag : undefined);
  event.waitUntil(
    self.registration.showNotification(title, {
      body: typeof p.body === 'string' ? p.body : '',
      icon: '/icons/icon-192.png',
      badge: '/icons/icon-192.png',
      tag, // same tag collapses repeated notifications
      renotify: !!tag,
      data: { url },
    }),
  );
});

self.addEventListener('notificationclick', (event) => {
  event.notification.close();
  const url = safeTargetUrl(event.notification.data && event.notification.data.url, self.location.origin);
  event.waitUntil(
    self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then(async (list) => {
      const existing = list.find((c) => new URL(c.url).origin === self.location.origin);
      if (existing) {
        try {
          const focused = await existing.focus();
          const target = focused || existing;
          if ('navigate' in target) return await target.navigate(url);
          target.postMessage({ type: 'sellora-navigate', url });
          return undefined;
        } catch {
          // fall through to opening a window
        }
      }
      return self.clients.openWindow(url);
    }),
  );
});
