import { expect, test, type Page } from '@playwright/test';

async function logIn(page: Page, email: string, password: string) {
  await page.goto('/login');
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();
}

/** The organizer books and pays, splits the cost with a friend, and the friend pays their part with a card. */
test('a friend pays their share of a split trip', async ({ browser }) => {
  const organizer = await (await browser.newContext()).newPage();
  const friend = await (await browser.newContext()).newPage();

  await logIn(organizer, 'guest@example.local', 'Passw0rd!Demo');
  const offset = 40 + Math.floor(Math.random() * 200);
  const day = (n: number) => new Date(Date.now() + n * 86_400_000).toISOString().slice(0, 10);
  await organizer.goto(`/search?location=Lisbon&instantBook=true&checkIn=${day(offset)}&checkOut=${day(offset + 2)}&guests=2`);
  await organizer.locator('main article a').first().click();
  await organizer.getByRole('button', { name: 'Reserve' }).click();
  await expect(organizer.getByRole('heading', { name: 'Confirm and pay' })).toBeVisible();
  const reservationId = organizer.url().split('/book/')[1].split(/[?#]/)[0];
  await organizer.getByRole('button', { name: /Confirm and pay/ }).click();
  await organizer.getByRole('button', { name: 'Pay now' }).click();
  await expect(organizer.getByRole('heading', { name: /You're going to/ })).toBeVisible({ timeout: 15_000 });

  // The friend has an account under the address the organizer invites.
  const email = `split-${Date.now()}@example.test`;
  const registered = await friend.request.post('/api/v1/auth/register', { data: { email, password: 'Sup3r-Secret-Pass!', displayName: 'Robin Friend' } });
  expect(registered.ok()).toBeTruthy();

  await organizer.goto(`/trips/${reservationId}`);
  const section = organizer.getByRole('region', { name: 'Split the cost' });
  await section.getByLabel("Friend's email").fill(email);
  await section.getByRole('button', { name: 'Add' }).click();
  await expect(section.getByText(/2 people · about/)).toBeVisible();
  await section.getByRole('button', { name: 'Invite 1 friend' }).click();
  await expect(section.getByText(email)).toBeVisible();
  await expect(section.getByText('Pending')).toBeVisible();

  // Friend: a declined card first, then a good one.
  await logIn(friend, email, 'Sup3r-Secret-Pass!');
  await friend.goto('/split-payments');
  await friend.getByRole('button', { name: /^Pay / }).click();
  await friend.getByLabel('Card number').fill('4000 0000 0000 0002');
  await friend.getByRole('button', { name: /^Pay / }).last().click();
  await expect(friend.getByRole('alert').filter({ hasText: 'Last attempt failed' })).toBeVisible();
  await friend.getByLabel('Card number').fill('4242 4242 4242 4242'); // the form stays open to try another card
  await friend.getByRole('button', { name: /^Pay / }).last().click();
  await expect(friend.getByText(/Paid .* with •••• 4242/)).toBeVisible();

  // Organizer sees the friend paid and the money coming back.
  await organizer.reload();
  await expect(section.getByText('Paid', { exact: true })).toBeVisible();
  await expect(section.getByText('Back to you').locator('..')).not.toContainText('0.00');
});
