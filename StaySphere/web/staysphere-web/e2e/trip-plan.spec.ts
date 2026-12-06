import { expect, test } from '@playwright/test';

/** Book a stay soon enough that seeded experiences run during it, then open the trip and its day-by-day plan. */
test('a confirmed stay gets a day-by-day plan', async ({ page }) => {
  await page.goto('/login');
  await page.getByLabel('Email').fill('guest@example.local');
  await page.getByLabel('Password').fill('Passw0rd!Demo');
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();

  const offset = 8 + Math.floor(Math.random() * 15);
  const day = (n: number) => new Date(Date.now() + n * 86_400_000).toISOString().slice(0, 10);
  await page.goto(`/search?location=Barcelona&instantBook=true&checkIn=${day(offset)}&checkOut=${day(offset + 3)}&guests=1`);
  await page.locator('article a').first().click();
  await expect(page.getByLabel('Price breakdown')).toBeVisible();
  await page.getByRole('button', { name: 'Reserve' }).click();
  await expect(page.getByRole('heading', { name: 'Confirm and pay' })).toBeVisible();
  const reservationId = page.url().split('/book/')[1].split(/[?#]/)[0];
  await page.getByRole('button', { name: /Confirm and pay/ }).click();
  await page.getByRole('button', { name: 'Pay now' }).click();
  await expect(page.getByRole('heading', { name: /You're going to/ })).toBeVisible({ timeout: 15_000 });

  await page.goto(`/trips/${reservationId}`);
  const plan = page.getByRole('region', { name: 'Your trip plan' });
  await expect(plan).toBeVisible({ timeout: 15_000 });
  await expect(plan.getByRole('heading', { name: 'Arrival' })).toBeVisible();
  await expect(plan.getByRole('heading', { name: 'Departure' })).toBeVisible();
  await expect(plan.getByText(/check out by/i)).toBeVisible();
});
