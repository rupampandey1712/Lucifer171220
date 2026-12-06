import { expect, test } from '@playwright/test';

// The workers' review-insights job builds digests shortly after the stack starts (seeded listings have several reviews).
test('guests filter by what reviews say and see the digest on the listing', async ({ page }) => {
  await expect(async () => {
    const res = await page.request.get('/api/v1/search/properties?tags=spotless&pageSize=1');
    expect((await res.json()).totalCount).toBeGreaterThan(0);
  }).toPass({ timeout: 60_000 });

  await page.goto('/search');
  await page.getByRole('button', { name: 'Spotless' }).click();
  await expect(page).toHaveURL(/tags=spotless/);
  await page.locator('main article a').first().click();

  const card = page.getByRole('heading', { name: 'What guests say' }).locator('..');
  await expect(card).toBeVisible();
  await expect(card).toContainText('Spotless');
});
