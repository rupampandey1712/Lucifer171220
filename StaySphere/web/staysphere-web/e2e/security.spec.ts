import { expect, test, type Page } from '@playwright/test';

// Browser-side checks for attacks the API tests can't see: what a stored payload does when the SPA renders it, and
// where a crafted login link sends people. Server-side attacks are covered in tests/StaySphere.IntegrationTests/WebSecurityTests.cs.

async function signIn(page: Page, url = '/login') {
  await page.goto(url);
  await page.getByLabel('Email').fill('guest@example.local');
  await page.getByLabel('Password').fill('Passw0rd!Demo');
  await page.getByRole('button', { name: 'Log in' }).click();
}

test('script in a message is shown as text and never runs', async ({ page }) => {
  const dialogs: string[] = [];
  page.on('dialog', (d) => { dialogs.push(d.message()); void d.dismiss(); });
  const marker = `xss-${Date.now()}`;
  const payload = `<img src=x onerror="window.__pwned='${marker}';alert(1)"><script>window.__pwned='${marker}'</script>`;

  await signIn(page);
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();
  await page.goto('/search?location=Lisbon');
  await page.locator('article a').first().click();
  await page.getByRole('button', { name: 'Message the host' }).click();
  await page.getByRole('dialog').getByLabel('Message', { exact: true }).fill(payload);
  await page.getByRole('button', { name: 'Send message' }).click();
  await expect(page).toHaveURL(/\/messages\//);

  await expect(page.getByText(payload, { exact: true }).last()).toBeVisible();
  await page.reload();
  await expect(page.getByText(payload, { exact: true }).last()).toBeVisible();
  expect(await page.evaluate(() => (window as unknown as { __pwned?: string }).__pwned)).toBeUndefined();
  expect(dialogs).toEqual([]);
  // No element was created from the payload.
  expect(await page.locator('img[src="x"]').count()).toBe(0);
});

for (const target of ['//evil.example/phish', '/\\evil.example/phish', 'https://evil.example/phish', 'javascript:alert(1)']) {
  test(`login never redirects off the site (returnTo=${target})`, async ({ page }) => {
    await signIn(page, `/login?returnTo=${encodeURIComponent(target)}`);
    await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();
    expect(new URL(page.url()).origin).toBe(new URL(test.info().project.use.baseURL!).origin);
    expect(page.url()).not.toContain('evil.example');
  });
}

test('a provider sign-in that fails explains why and offers a way back', async ({ page }) => {
  await page.goto('/auth/callback?returnTo=%2Ftrips&error=state');
  await expect(page.getByRole('heading', { name: "We couldn't sign you in" })).toBeVisible();
  await expect(page.getByRole('alert').filter({ hasText: 'another browser' })).toBeVisible();
  await page.getByRole('link', { name: 'Back to log in' }).click();
  await expect(page).toHaveURL(/\/login$/);
});
