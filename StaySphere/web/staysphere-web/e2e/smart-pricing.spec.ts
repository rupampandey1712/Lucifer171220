import { expect, test } from '@playwright/test';

test('host reviews an explained price suggestion and applies it', async ({ page }) => {
  await page.goto('/login');
  await page.getByLabel('Email').fill('host@example.local');
  await page.getByLabel('Password').fill('Passw0rd!Demo');
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();

  await page.goto('/host/properties');
  await page.getByRole('link', { name: 'Smart pricing' }).first().click();
  await expect(page.getByRole('heading', { name: 'Smart pricing' })).toBeVisible();
  await expect(page.getByText('Similar places nearby', { exact: true })).toBeVisible();
  await expect(page.getByRole('list', { name: 'Suggested nightly prices' }).getByRole('listitem')).toHaveCount(60);

  // Apply a price that differs from the current one, then check it became the listing's price.
  const price = page.getByLabel(/Nightly price/);
  const current = Number(((await page.getByText('Your price').locator('..').innerText()).match(/[\d,.]+/) ?? ['0'])[0].replace(/,/g, ''));
  await price.fill(String(current + 7));
  await page.getByRole('button', { name: 'Apply price' }).click();
  await expect(page.getByText(/Nightly price set to/)).toBeVisible();
  await expect(page.getByRole('button', { name: 'Already applied' })).toBeVisible();
});
