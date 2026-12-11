import { expect, test } from '@playwright/test';

/**
 * A guest chooses the language messages are translated into, and the message they write is tagged with its detected
 * language. (The e2e stack runs without an AI model, so translation itself is covered by API and component tests.)
 */
test('a guest picks a translation language and their message language is detected', async ({ page }) => {
  const email = `e2e-lang-${Date.now()}@example.com`;
  const password = 'Str0ngPassword!';
  expect((await page.request.post('/api/v1/auth/register', { data: { email, password, displayName: 'Lena Lang' } })).ok()).toBeTruthy();

  await page.goto('/login');
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();

  await page.goto('/profile');
  const language = page.getByLabel('Language for translated messages');
  await expect(language.locator('option')).toHaveCount(28);
  await language.selectOption('es');
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText('Profile updated')).toBeVisible();
  await page.reload();
  await expect(page.getByLabel('Language for translated messages')).toHaveValue('es');

  await page.goto('/search?location=Lisbon');
  await page.locator('article a').first().click();
  await page.getByRole('button', { name: 'Message the host' }).click();
  await page.getByRole('dialog').getByLabel('Message', { exact: true }).fill('Hola, ¿podemos llegar mañana a las tres de la tarde?');
  const history = page.waitForResponse((r) => /\/api\/v1\/conversations\/[\w-]+\/messages\?/.test(r.url()) && r.request().method() === 'GET');
  await page.getByRole('button', { name: 'Send message' }).click();
  await expect(page).toHaveURL(/\/messages\//);
  const items = (await (await history).json()).items as { body: string; language?: string }[];
  expect(items.at(-1)?.body).toContain('¿podemos llegar');
  expect(items.at(-1)?.language).toBe('es');
});
