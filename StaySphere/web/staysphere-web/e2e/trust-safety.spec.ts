import { expect, test } from '@playwright/test';

async function logIn(page: import('@playwright/test').Page, email: string, password: string) {
  await page.goto('/login');
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();
}

/**
 * A new guest asks a host to pay off-platform: contact details are hidden, the guest is told payments must stay on
 * StaySphere, and the request lands in the admin's trust & safety queue, where it's reviewed.
 */
test('an off-platform payment request is masked, warned about and reviewed by an admin', async ({ browser, page }) => {
  const email = `e2e-trust-${Date.now()}@example.com`;
  const password = 'Str0ngPassword!';
  const register = await page.request.post('/api/v1/auth/register', { data: { email, password, displayName: 'Trust Tester' } });
  expect(register.ok()).toBeTruthy();
  // A letters-only marker (digits would look like a phone number) to find this run's alert.
  const marker = `villa${Math.random().toString(36).replace(/[^a-z]/g, '').slice(0, 8)}`;

  await logIn(page, email, password);
  await page.goto('/search?location=Lisbon');
  await page.locator('article a').first().click();
  await page.getByRole('button', { name: 'Message the host' }).click();
  await page.getByRole('dialog').getByLabel('Message', { exact: true })
    .fill(`About the ${marker}: can I pay you directly by bank transfer? Write to me at trust.tester@gmail.com`);
  await page.getByRole('button', { name: 'Send message' }).click();
  await expect(page).toHaveURL(/\/messages\//);

  await expect(page.getByText(/Write to me at \[contact hidden\]/).first()).toBeVisible();
  await expect(page.getByText('trust.tester@gmail.com')).toHaveCount(0);
  await expect(page.getByRole('note').first()).toContainText('Payments must go through StaySphere');

  const adminContext = await browser.newContext();
  const admin = await adminContext.newPage();
  await logIn(admin, 'admin@example.local', 'Passw0rd!Demo');
  await admin.goto('/admin/trust');
  await expect(admin.getByRole('heading', { name: 'Trust & safety' })).toBeVisible();
  await admin.getByLabel('Rule').selectOption('OFF_PLATFORM_PAYMENT');

  const card = admin.getByRole('listitem').filter({ hasText: marker });
  await expect(card).toContainText('Off-platform payment request');
  await expect(card).toContainText('Trust Tester');
  await expect(card).not.toContainText('gmail.com');
  await card.getByLabel(/Review note/).fill('Reminded the guest to pay on the platform');
  await card.getByRole('button', { name: 'Dismiss' }).click();
  await expect(card).toHaveCount(0);

  await admin.getByRole('button', { name: 'Resolved' }).click();
  await expect(admin.getByRole('listitem').filter({ hasText: marker })).toContainText('Reminded the guest to pay on the platform');
  await adminContext.close();
});
