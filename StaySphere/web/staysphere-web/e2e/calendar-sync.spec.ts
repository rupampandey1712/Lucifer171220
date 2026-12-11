import { expect, test } from '@playwright/test';

/** A host finds their listing's iCal link, the feed serves a real calendar, and unsafe import addresses are refused. */
test('a host shares their calendar with other booking sites', async ({ page }) => {
  await page.goto('/login');
  await page.getByLabel('Email').fill('host@example.local');
  await page.getByLabel('Password').fill('Passw0rd!Demo');
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();

  await page.goto('/host/properties');
  await page.getByRole('link', { name: 'Calendar sync' }).first().click();
  await expect(page.getByRole('heading', { name: 'Calendar sync' })).toBeVisible();

  const link = await page.getByLabel('Your calendar link').inputValue();
  expect(link).toMatch(/\/api\/v1\/calendar\/[\w-]+\.ics$/);
  const feed = await page.request.get(new URL(link).pathname);
  expect(feed.status()).toBe(200);
  expect(feed.headers()['content-type']).toContain('text/calendar');
  expect(await feed.text()).toMatch(/^BEGIN:VCALENDAR\r\n[\s\S]*END:VCALENDAR\r\n$/);

  await page.getByLabel('Name').fill('Office server');
  await page.getByLabel('Calendar link (.ics)').fill('https://10.0.0.8/private.ics');
  await page.getByRole('button', { name: 'Import' }).click();
  await expect(page.getByText(/public web address/)).toBeVisible();
  await expect(page.getByText('No calendars imported yet')).toBeVisible();
});
