import { CACHES, isStorable, precacheList, safeLink, strategyFor } from './sw-routes';
import { PRIVATE_CACHE, SAVED_DATA_CACHES } from './session';

const origin = 'https://staysphere.test';
const id = '0190c0de-0000-7000-8000-000000000001';
const route = (path: string, mode = 'cors', method = 'GET') => strategyFor(method, new URL(path, origin), origin, mode);

describe('service worker routing', () => {
  it('serves every app page from the cached shell, but never server pages', () => {
    expect(route('/', 'navigate')).toBe('shell');
    expect(route(`/trips/${id}`, 'navigate')).toBe('shell');
    expect(route('/cleaning/abc', 'navigate')).toBe('shell');
    for (const path of ['/api/v1/calendar/x.ics', '/swagger', '/media/a.jpg', '/robots.txt', '/sitemap.xml', '/seo/property/1', '/hubs/realtime'])
      expect(route(path, 'navigate')).toBe('network');
  });

  it('keeps build files and photos, and saves selected API data for offline use', () => {
    expect(route('/assets/index-abc.js')).toBe('asset');
    expect(route('/media/properties/1/photo.webp')).toBe('media');
    expect(route('/api/v1/features')).toBe('public-api');
    expect(route(`/api/v1/properties/${id}`)).toBe('public-api');
    expect(route('/api/v1/reservations?scope=upcoming&pageSize=50')).toBe('private-api');
    expect(route(`/api/v1/reservations/${id}`)).toBe('private-api');
    expect(route(`/api/v1/conversations/${id}/messages?pageSize=100`)).toBe('private-api');
  });

  it('never saves door codes, payments, writes, other sites or anything else', () => {
    expect(route(`/api/v1/reservations/${id}/arrival-guide`)).toBe('network');
    expect(route(`/api/v1/reservations/${id}/payment`)).toBe('network');
    expect(route('/api/v1/auth/refresh', 'cors', 'POST')).toBe('network');
    expect(route('/api/v1/reservations', 'cors', 'POST')).toBe('network');
    expect(route('/api/v1/cleaning/token')).toBe('network');
    expect(route('/api/v1/admin/users')).toBe('network');
    expect(strategyFor('GET', new URL('https://tile.openstreetmap.org/1/1/1.png'), origin, 'no-cors')).toBe('network');
  });

  it('only stores complete responses the server allows to be stored', () => {
    expect(isStorable(200, 'basic', 'private, max-age=0')).toBe(true);
    expect(isStorable(200, 'basic', 'no-store')).toBe(false);
    expect(isStorable(200, 'basic', 'private, no-store')).toBe(false);
    expect(isStorable(206, 'basic', null)).toBe(false);
    expect(isStorable(401, 'basic', null)).toBe(false);
    expect(isStorable(200, 'opaque', null)).toBe(false);
  });

  it('opens only in-app links from notifications', () => {
    expect(safeLink('/trips/1')).toBe('/trips/1');
    for (const bad of ['https://evil.example', '//evil.example', '/\\evil.example', 'javascript:alert(1)', undefined, 42])
      expect(safeLink(bad)).toBe('/notifications');
  });

  it('precaches the shell and route chunks but not the big optional libraries or source maps', () => {
    const list = precacheList([
      { fileName: 'assets/index-a.js', size: 450_000, isEntry: true },
      { fileName: 'assets/index-a.css', size: 78_000 },
      { fileName: 'assets/TripsPage-b.js', size: 20_000 },
      { fileName: 'assets/charts-c.js', size: 467_000 },
      { fileName: 'assets/index.module-d.js', size: 670_000 },
      { fileName: 'assets/index-a.js.map', size: 1_000 },
      { fileName: 'index.html', size: 1_000 },
    ]);
    expect(list).toEqual(['/assets/TripsPage-b.js', '/assets/index-a.css', '/assets/index-a.js']);
  });

  it('the app clears the same caches the worker fills', () => {
    expect(PRIVATE_CACHE).toBe(CACHES.privateApi);
    expect(SAVED_DATA_CACHES).toEqual([CACHES.privateApi, CACHES.publicApi, CACHES.media]);
  });
});
