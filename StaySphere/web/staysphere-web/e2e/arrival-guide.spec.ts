import { expect, test, type Page } from '@playwright/test';

async function login(page: Page, email: string) {
  await page.goto('/login');
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill('Passw0rd!Demo');
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();
}

/** The host writes a check-in guide with an encrypted door code; it survives a reload. */
test('a host sets up digital check-in for a listing', async ({ page }) => {
  await login(page, 'host@example.local');
  await page.goto('/host/properties');
  await page.getByRole('link', { name: 'Check-in guide' }).first().click();
  await expect(page.getByRole('heading', { name: 'Check-in guide' })).toBeVisible();

  const code = `${Math.floor(1000 + Math.random() * 9000)}#`;
  await page.getByLabel('Getting there').fill('Metro L3 to Liceu, then two minutes on foot.');
  await page.getByLabel('Door or lockbox code').fill(code);
  await page.getByLabel('Wi-Fi name').fill('StaySphere-Guest');
  await page.getByRole('button', { name: 'Save guide' }).click();
  await expect(page.getByText('Check-in guide saved')).toBeVisible();

  await page.reload();
  await expect(page.getByLabel('Door or lockbox code')).toHaveValue(code);
});

/** A guest with a stay months away sees when the guide opens, but no address or code yet. */
test('a guest sees when check-in details unlock', async ({ page }) => {
  await login(page, 'guest@example.local');
  const day = (n: number) => new Date(Date.now() + n * 86_400_000).toISOString().slice(0, 10);
  await page.goto('/search?location=Barcelona');
  await page.locator('article a').first().click();
  const url = new URL(page.url());
  // Random dates far out; try others if an earlier run already booked them.
  for (let attempt = 0; attempt < 6; attempt++) {
    const offset = 200 + Math.floor(Math.random() * 150);
    url.searchParams.set('checkIn', day(offset));
    url.searchParams.set('checkOut', day(offset + 2));
    await page.goto(url.toString());
    await expect(page.getByLabel('Price breakdown')).toBeVisible();
    if (await page.getByRole('button', { name: 'Reserve' }).isEnabled()) break;
  }
  await page.getByRole('button', { name: 'Reserve' }).click();
  await page.getByRole('button', { name: /Confirm and pay/ }).click();
  await page.getByRole('button', { name: 'Pay now' }).click();
  await expect(page.getByRole('heading', { name: /You're going to/ })).toBeVisible({ timeout: 15_000 });
  await page.getByRole('link', { name: 'View trip' }).click();

  const checkIn = page.locator('#arrival');
  await expect(checkIn.getByRole('heading', { name: 'Check-in' })).toBeVisible();
  await expect(checkIn).toContainText(/opens on|closer to your stay/);
  await expect(checkIn.getByText('Door code')).toHaveCount(0);
});
