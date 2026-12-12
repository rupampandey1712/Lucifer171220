/**
 * How the service worker treats each request. Kept free of DOM and worker types so the app, the worker and the tests
 * can all import it.
 */

export const CACHES = {
  shell: (version: string) => `ss-shell-${version}`,
  /** Hashed build files that weren't precached (charts, the 360° viewer), cached when first used. */
  assets: 'ss-assets',
  media: 'ss-media',
  /** Public API data (listings, feature flags) for offline viewing. */
  publicApi: 'ss-public',
  /** The signed-in user's own data (trips, messages). Cleared on sign-out and when the session ends. */
  privateApi: 'ss-private',
} as const;

/** Limits per runtime cache (oldest entries go first). */
export const LIMITS: Record<string, number> = { [CACHES.assets]: 60, [CACHES.media]: 250, [CACHES.publicApi]: 80, [CACHES.privateApi]: 120 };

export type Strategy =
  | 'shell' // app page navigation → the cached app shell
  | 'asset' // hashed build file → cache first
  | 'media' // listing photos → cache first
  | 'public-api' // network first, saved copy offline
  | 'private-api' // network first, saved copy offline (signed-in data)
  | 'network'; // not handled

/** Paths the server answers itself (API, media, docs, SEO pages); everything else is an app page. */
const SERVER_PATHS = /^\/(api|hubs|media|swagger|openapi|seo)(\/|$)|^\/(robots\.txt|sitemap\.xml|sw\.js|manifest\.webmanifest)$/;

const ID = '[0-9a-fA-F-]{36}';
const PUBLIC_API = [
  /^\/api\/v1\/features$/,
  new RegExp(`^/api/v1/properties/${ID}$`),
  new RegExp(`^/api/v1/properties/${ID}/reviews/summary$`),
];
/**
 * Signed-in data worth having on a trip without a connection. Anything the API marks no-store (door codes, private
 * links, calendar feeds, attachments) is never saved, whatever the path.
 */
const PRIVATE_API = [
  /^\/api\/v1\/reservations$/,
  new RegExp(`^/api/v1/reservations/${ID}$`),
  new RegExp(`^/api/v1/reservations/${ID}/trip-plan$`),
  /^\/api\/v1\/conversations$/,
  new RegExp(`^/api/v1/conversations/${ID}/messages$`),
  /^\/api\/v1\/favorites\/ids$/,
];

export function strategyFor(method: string, url: URL, origin: string, mode: string): Strategy {
  if (method !== 'GET' || url.origin !== origin) return 'network';
  const path = url.pathname;
  if (mode === 'navigate') return SERVER_PATHS.test(path) ? 'network' : 'shell';
  if (path.startsWith('/assets/')) return 'asset';
  if (path.startsWith('/media/')) return 'media';
  if (PUBLIC_API.some((r) => r.test(path))) return 'public-api';
  if (PRIVATE_API.some((r) => r.test(path))) return 'private-api';
  return 'network';
}

/** Whether a response may be kept: a complete 200 the server didn't mark no-store. */
export function isStorable(status: number, type: string, cacheControl: string | null): boolean {
  return status === 200 && type !== 'opaque' && !/\bno-store\b/i.test(cacheControl ?? '');
}

/** Only links inside the app are opened from a notification. */
export function safeLink(link: unknown): string {
  return typeof link === 'string' && link.startsWith('/') && !link.startsWith('//') && !link.startsWith('/\\') ? link : '/notifications';
}

/**
 * Which build files to precache: the app shell plus every route chunk, except very large optional ones (the charts
 * library and the 360° viewer), which are cached the first time they're used.
 */
export function precacheList(files: { fileName: string; size: number; isEntry?: boolean }[], maxBytes = 300_000): string[] {
  return files
    .filter((f) => /\.(js|css)$/.test(f.fileName) && (f.isEntry || f.size <= maxBytes))
    .map((f) => `/${f.fileName}`)
    .sort();
}
