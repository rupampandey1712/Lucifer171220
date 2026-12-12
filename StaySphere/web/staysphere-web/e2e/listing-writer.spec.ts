import { expect, test } from '@playwright/test';

/** A host drafts a new listing, has the writer describe it, and keeps the draft. */
test('a host writes a listing with the AI listing writer', async ({ page }) => {
  await page.goto('/login');
  await page.getByLabel('Email').fill('host@example.local');
  await page.getByLabel('Password').fill('Passw0rd!Demo');
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();

  await page.goto('/host/properties/new');
  await page.getByRole('button', { name: 'Cabin', exact: true }).click();
  await page.getByRole('button', { name: 'Create draft' }).click();
  await expect(page).toHaveURL(/\/edit\?step=1/);
  await page.getByRole('button', { name: /^Step \d+: Description/ }).click();

  await page.getByLabel(/What makes your place special/).fill('Wood-panelled living room\nForest trails from the door');
  await page.getByRole('radio', { name: 'Professional' }).check({ force: true });
  await page.getByRole('button', { name: 'Write a draft' }).click();
  await expect(page.getByTestId('draft-title')).toContainText(/cabin/i);
  await expect(page.getByTestId('draft-description')).toContainText('Forest trails from the door');

  await page.getByRole('button', { name: 'Use both' }).click();
  await expect(page.getByRole('textbox', { name: 'Description' })).toHaveValue(/Forest trails from the door/);
  await expect(page.getByText(/Title set to/)).toBeVisible();

  // Autosaved: it's still there after a reload, and the title moved to Basics.
  await expect(page.getByText('Draft saved')).toBeVisible();
  await page.goto(page.url().replace(/step=\d+/, 'step=2'));
  await expect(page.getByRole('textbox', { name: 'Title' })).toHaveValue(/cabin/i);
});
