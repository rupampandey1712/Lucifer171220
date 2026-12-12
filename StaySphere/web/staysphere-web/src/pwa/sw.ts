/// <reference lib="webworker" />
/**
 * StaySphere service worker. Built by the `staysphere-pwa` Vite plugin into /sw.js, which fills in the build version
 * and the precache list. Strategies are in sw-routes.ts.
 */
import { CACHES, LIMITS, isStorable, safeLink, strategyFor } from './sw-routes';

declare const self: ServiceWorkerGlobalScope;
declare const __SW_VERSION__: string;
declare const __SW_PRECACHE__: string[];

const VERSION = __SW_VERSION__;
const SHELL = CACHES.shell(VERSION);
const NETWORK_TIMEOUT_MS = 5000;

// ------------------------------------------------------------------ lifecycle

self.addEventListener('install', (event) => {
  event.waitUntil((async () => {
    const cache = await caches.open(SHELL);
    // cache: 'reload' skips the HTTP cache so a new version never precaches stale files.
    await cache.addAll(['/index.html', ...__SW_PRECACHE__].map((url) => new Request(url, { cache: 'reload' })));
    // First install: take over straight away. Updates wait until the person chooses to reload (see register.ts).
    if (!self.registration.active) await self.skipWaiting();
  })());
});

self.addEventListener('activate', (event) => {
  event.waitUntil((async () => {
    const keep = new Set<string>([SHELL, CACHES.assets, CACHES.media, CACHES.publicApi, CACHES.privateApi]);
    for (const name of await caches.keys()) if (name.startsWith('ss-') && !keep.has(name)) await caches.delete(name);
    await self.clients.claim();
  })());
});

self.addEventListener('message', (event) => {
  if (event.data?.type === 'SKIP_WAITING') void self.skipWaiting();
});

// ------------------------------------------------------------------ fetch

self.addEventListener('fetch', (event) => {
  const request = event.request;
  const strategy = strategyFor(request.method, new URL(request.url), self.location.origin, request.mode);
  switch (strategy) {
    case 'shell': event.respondWith(appShell(request)); break;
    case 'asset': event.respondWith(cacheFirst(request, CACHES.assets)); break;
    case 'media': event.respondWith(cacheFirst(request, CACHES.media)); break;
    case 'public-api': event.respondWith(networkFirst(request, CACHES.publicApi)); break;
    case 'private-api': event.respondWith(networkFirst(request, CACHES.privateApi)); break;
    default: break; // the browser handles it
  }
});

/** Every app page is the same single-page shell; serve it from the cache so the app opens offline. */
async function appShell(request: Request): Promise<Response> {
  const cached = await caches.match('/index.html', { cacheName: SHELL });
  if (cached) return cached;
  try {
    return await fetch(request);
  } catch {
    return offlinePage();
  }
}

async function cacheFirst(request: Request, cacheName: string): Promise<Response> {
  const cached = await caches.match(request, { ignoreVary: true });
  if (cached) return cached;
  const response = await fetch(request);
  if (isStorable(response.status, response.type, response.headers.get('Cache-Control'))) await put(cacheName, request, response.clone());
  return response;
}

/**
 * Fresh data when there's a connection; the saved copy when there isn't (or the network takes too long and a saved
 * copy exists). Matching ignores Vary and the Authorization header, so a copy saved while signed in is still found
 * offline, where the app has no access token.
 */
async function networkFirst(request: Request, cacheName: string): Promise<Response> {
  const network = fetch(request).then(async (response) => {
    if (isStorable(response.status, response.type, response.headers.get('Cache-Control'))) await put(cacheName, request, response.clone());
    // A signed-out answer means the saved copies belong to a session that has ended.
    if (response.status === 401 && cacheName === CACHES.privateApi) await caches.delete(CACHES.privateApi);
    return response;
  });
  network.catch(() => undefined); // a late failure after a saved copy was served is not an error
  const cached = caches.open(cacheName).then((c) => c.match(request.url, { ignoreVary: true }));
  const timeout = new Promise<undefined>((resolve) => setTimeout(resolve, NETWORK_TIMEOUT_MS));
  try {
    const first = await Promise.race([network, timeout.then(() => cached)]);
    if (first) return first;
    return await network;
  } catch {
    const saved = await cached;
    if (saved) return saved;
    throw new TypeError('Offline and nothing saved for this request.');
  }
}

async function put(cacheName: string, request: Request, response: Response): Promise<void> {
  const cache = await caches.open(cacheName);
  await cache.put(request.url, response);
  const limit = LIMITS[cacheName];
  if (!limit) return;
  const keys = await cache.keys();
  for (const key of keys.slice(0, Math.max(0, keys.length - limit))) await cache.delete(key);
}

function offlinePage(): Response {
  return new Response(
    '<!doctype html><meta name="viewport" content="width=device-width,initial-scale=1"><title>Offline · StaySphere</title>' +
      '<body style="font-family:system-ui;padding:2rem;text-align:center"><h1>You\'re offline</h1><p>Connect to the internet to open StaySphere.</p>',
    { status: 503, headers: { 'Content-Type': 'text/html; charset=utf-8' } },
  );
}

// ------------------------------------------------------------------ push

interface PushData { id?: string; type?: string; title?: string; body?: string; link?: string }

self.addEventListener('push', (event) => {
  let data: PushData;
  try {
    data = (event.data?.json() as PushData) ?? {};
  } catch {
    data = { body: event.data?.text() };
  }
  event.waitUntil(self.registration.showNotification(data.title || 'StaySphere', {
    body: data.body ?? '',
    icon: '/icons/icon-192.png',
    badge: '/icons/badge-96.png',
    tag: data.id,
    data: { link: safeLink(data.link) },
  }));
});

self.addEventListener('notificationclick', (event) => {
  event.notification.close();
  const url = new URL(safeLink(event.notification.data?.link), self.location.origin).href;
  event.waitUntil((async () => {
    const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
    const open = windows.find((w) => new URL(w.url).origin === self.location.origin);
    if (open) {
      await open.focus();
      await open.navigate(url).catch(() => undefined);
      return;
    }
    await self.clients.openWindow(url);
  })());
});

/** Not in TypeScript's lib yet: fired when the push service replaces a subscription. */
interface PushSubscriptionChangeEvent extends ExtendableEvent {
  readonly oldSubscription: PushSubscription | null;
  readonly newSubscription: PushSubscription | null;
}

self.addEventListener('pushsubscriptionchange', ((event: PushSubscriptionChangeEvent) => {
  event.waitUntil((async () => {
    const old = event.oldSubscription;
    if (!old) return; // nothing to prove ownership with; the app re-subscribes next time it opens
    const key = old.options?.applicationServerKey ?? (await (await fetch('/api/v1/push')).json()).publicKey;
    if (!key) return;
    const next = event.newSubscription ?? (await self.registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key }));
    const json = next.toJSON();
    await fetch('/api/v1/push/renew', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ oldEndpoint: old.endpoint, endpoint: next.endpoint, p256dh: json.keys?.p256dh, auth: json.keys?.auth }),
    });
  })());
}) as EventListener);
