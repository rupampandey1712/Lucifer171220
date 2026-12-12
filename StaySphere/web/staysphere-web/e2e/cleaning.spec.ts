import { expect, test } from '@playwright/test';

/** A host builds a cleaning team; the cleaner's private link opens their schedule and stops working once removed. */
test('a host adds a cleaner who opens their schedule link', async ({ page }) => {
  const name = `E2E Cleaner ${Date.now().toString(36)}`;

  await page.goto('/login');
  await page.getByLabel('Email').fill('host@example.local');
  await page.getByLabel('Password').fill('Passw0rd!Demo');
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();

  await page.goto('/host');
  await page.getByRole('link', { name: 'Cleaning' }).first().click();
  await expect(page.getByRole('heading', { name: 'Cleaning', exact: true })).toBeVisible();
  await expect(page.getByText('To clean')).toBeVisible();

  await page.getByRole('tab', { name: /Team/ }).click();
  await page.getByLabel('Name').fill(name);
  await page.getByRole('button', { name: 'Add to team' }).click();
  const open = page.getByRole('link', { name: `Open ${name}'s schedule` });
  await expect(open).toBeVisible();
  const link = await open.getAttribute('href');
  expect(link).toMatch(/^\/cleaning\/[\w-]+$/);

  await page.getByRole('tab', { name: 'Listing settings' }).click();
  await expect(page.getByLabel('Default cleaner').first()).toBeVisible();

  // The cleaner needs no account: the link alone shows their schedule.
  const cleaner = await page.context().browser()!.newPage();
  await cleaner.goto(link!);
  await expect(cleaner.getByRole('heading', { name: `Hi ${name}` })).toBeVisible();

  // Removing the cleaner switches the link off.
  await page.getByRole('tab', { name: /Team/ }).click();
  page.once('dialog', (d) => d.accept());
  await page.getByRole('button', { name: `Remove ${name}` }).click();
  await expect(page.getByRole('link', { name: `Open ${name}'s schedule` })).toHaveCount(0);
  await cleaner.reload();
  await expect(cleaner.getByText("This link doesn't work any more")).toBeVisible();
  await cleaner.close();
});
