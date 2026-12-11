import { expect, test } from '@playwright/test';

/** Watch a stay's price from the listing, then find it under Price alerts and stop watching. */
test('a guest watches the price of a stay', async ({ page }) => {
  await page.goto('/login');
  await page.getByLabel('Email').fill('guest@example.local');
  await page.getByLabel('Password').fill('Passw0rd!Demo');
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();

  const offset = 60 + Math.floor(Math.random() * 250);
  const day = (n: number) => new Date(Date.now() + n * 86_400_000).toISOString().slice(0, 10);
  await page.goto(`/search?location=Barcelona&checkIn=${day(offset)}&checkOut=${day(offset + 4)}&guests=2`);
  await page.locator('main article a').first().click();
  await expect(page.getByLabel('Price breakdown')).toBeVisible();
  const title = (await page.getByRole('heading', { level: 1 }).innerText()).trim();

  await page.getByRole('button', { name: 'Watch price for these dates' }).click();
  await page.getByLabel(/Also tell me when it's below/).fill('100');
  await page.getByRole('button', { name: 'Watch price', exact: true }).click();
  await expect(page.getByRole('button', { name: /Watching the price/ })).toBeVisible();

  await page.goto('/price-alerts');
  const item = page.getByRole('listitem').filter({ hasText: title });
  await expect(item).toBeVisible();
  await expect(item).toContainText('target');
  await item.getByRole('button', { name: /Remove alert/ }).click();
  await expect(item).toHaveCount(0);
});
