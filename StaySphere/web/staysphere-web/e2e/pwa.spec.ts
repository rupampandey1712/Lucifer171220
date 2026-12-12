/// <reference lib="dom" />
import { expect, test, type Page } from '@playwright/test';

/** The service worker only exists in production builds (Docker/nginx or `vite preview`), not on the dev server. */
async function hasServiceWorker(page: Page) {
  const res = await page.request.get('/sw.js');
  return res.ok() && (res.headers()['content-type'] ?? '').includes('javascript');
}

async function waitForServiceWorker(page: Page) {
  await page.waitForFunction(async () => {
    const registration = await navigator.serviceWorker.getRegistration();
    return registration?.active?.state === 'activated' && !!navigator.serviceWorker.controller;
  }, undefined, { timeout: 30_000 });
}

test('StaySphere installs as an app and opens saved trips offline', async ({ page, context }) => {
  test.skip(!(await hasServiceWorker(page)), 'needs a production build');

  // Installable: a manifest with app icons, and a service worker that controls the page.
  await page.goto('/');
  const manifestUrl = await page.locator('link[rel="manifest"]').getAttribute('href');
  const manifest = await (await page.request.get(manifestUrl!)).json();
  expect(manifest).toMatchObject({ name: 'StaySphere', display: 'standalone', start_url: '/?source=pwa' });
  expect(manifest.icons.map((i: { sizes: string; purpose: string }) => `${i.sizes} ${i.purpose}`)).toEqual(expect.arrayContaining(['192x192 any', '512x512 any', '512x512 maskable']));
  await waitForServiceWorker(page);

  // Sign in and open the trips list while online, so it's saved on the device.
  await page.goto('/login');
  await page.getByLabel('Email').fill('guest@example.local');
  await page.getByLabel('Password').fill('Passw0rd!Demo');
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();
  const trips = page.waitForResponse((r) => /\/api\/v1\/reservations\?/.test(r.url()) && r.ok());
  await page.goto('/trips');
  await trips;
  await expect(page.getByRole('heading', { name: 'Trips', exact: true })).toBeVisible();
  const online = await page.locator('main').innerText();

  // No connection: the app still opens (from the cached shell) as the same person, with the saved trips.
  await context.setOffline(true);
  await page.reload();
  await expect(page.getByRole('status').filter({ hasText: "You're offline" })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Trips', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Account menu' })).toBeVisible();
  expect(await page.locator('main').innerText()).toBe(online);

  // Back online: the session is restored for real.
  await context.setOffline(false);
  await expect(page.getByRole('status').filter({ hasText: "You're offline" })).toHaveCount(0);
  await expect(page.getByText('Reconnecting to your account…')).toHaveCount(0);

  // Account → This device offers notifications and removing saved data.
  await page.goto('/profile');
  await expect(page.getByRole('heading', { name: 'This device' })).toBeVisible();
  await expect(page.getByText('Saved for offline')).toBeVisible();

  // Logging out removes the person's saved data from the device.
  expect(await page.evaluate(() => caches.has('ss-private'))).toBe(true);
  await page.getByRole('button', { name: 'Account menu' }).click();
  await page.getByRole('menuitem', { name: 'Log out' }).click();
  await expect.poll(() => page.evaluate(() => caches.has('ss-private'))).toBe(false);
  expect(await page.evaluate(() => localStorage.getItem('ss-offline-user'))).toBeNull();
});
