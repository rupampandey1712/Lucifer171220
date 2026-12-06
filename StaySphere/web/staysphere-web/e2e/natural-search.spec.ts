import { expect, test } from '@playwright/test';

// Works on any stack: without an AI key the rules parser answers. Seed data has listings in Lisbon.
test('guest describes a trip in plain words and lands on matching results', async ({ page }) => {
  await page.goto('/');
  await page.getByLabel('Describe your trip').fill('apartment in Lisbon for 2 under 400');
  await page.getByRole('button', { name: 'Search with description' }).click();

  await expect(page).toHaveURL(/\/search\?.*location=Lisbon/);
  await expect(page).toHaveURL(/guests=2/);
  await expect(page).toHaveURL(/maxPrice=400/);
  const banner = page.getByRole('status').filter({ hasText: 'Searching for:' });
  await expect(banner).toContainText('Lisbon');
  await expect(banner).toContainText('2 guests');
  await expect(page.locator('main article').first()).toBeVisible();

  await banner.getByRole('button', { name: 'Dismiss' }).click();
  await expect(banner).toBeHidden();
  await expect(page).toHaveURL(/location=Lisbon/); // filters stay
});
