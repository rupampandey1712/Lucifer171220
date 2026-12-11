import { expect, test } from '@playwright/test';

/** Opening a listing counts a view; the host sees views, bookings and occupancy on the performance dashboard. */
test('a host reviews listing performance', async ({ page }) => {
  // An anonymous visitor's listing view is recorded (de-duplicated by the API).
  await page.goto('/search?location=Lisbon');
  const viewed = page.waitForResponse((r) => /\/api\/v1\/properties\/[\w-]+\/view$/.test(r.url()) && r.request().method() === 'POST');
  await page.locator('article a').first().click();
  expect((await viewed).status()).toBe(204);

  await page.goto('/login');
  await page.getByLabel('Email').fill('host@example.local');
  await page.getByLabel('Password').fill('Passw0rd!Demo');
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();

  await page.goto('/host');
  await page.getByRole('link', { name: 'Performance' }).first().click();
  await expect(page.getByRole('heading', { name: 'Performance', exact: true })).toBeVisible();
  await expect(page.getByRole('group', { name: 'Occupancy' })).toContainText('%');
  await expect(page.getByRole('region', { name: 'Booking funnel' })).toContainText('Viewed the listing');

  await page.getByRole('button', { name: '12 months' }).click();
  await expect(page.getByText('(weekly)')).toBeVisible();
  await expect(page.getByRole('region', { name: 'Responsiveness' })).toBeVisible();

  // The old analytics address still works.
  await page.goto('/host/analytics');
  await expect(page).toHaveURL(/\/host\/performance$/);
});
