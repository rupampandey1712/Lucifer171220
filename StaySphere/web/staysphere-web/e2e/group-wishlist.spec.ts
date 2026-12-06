import { expect, test, type Page } from '@playwright/test';

async function logIn(page: Page, email: string, password: string) {
  await page.goto('/login');
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();
}

/** Two people in two browsers: the owner's open page updates live (SignalR) when a friend joins and votes. */
test('friends plan together and see each other\'s votes live', async ({ browser }) => {
  const owner = await (await browser.newContext()).newPage();
  const friend = await (await browser.newContext()).newPage();
  const name = `Trip ${Date.now()}`;

  // Owner: create the list and add a place.
  await logIn(owner, 'guest@example.local', 'Passw0rd!Demo');
  await owner.goto('/wishlists');
  await owner.getByLabel('New wishlist name').fill(name);
  await owner.getByRole('button', { name: 'Create' }).click();
  await expect(owner.getByRole('heading', { name })).toBeVisible();
  const invite = (await owner.getByLabel('Invite link').innerText()).trim();
  const listUrl = owner.url();

  await owner.goto('/search?location=Lisbon');
  await owner.locator('main article a').first().click();
  await owner.getByRole('button', { name: 'Group wishlist' }).click();
  await owner.getByRole('menuitem', { name }).click();
  await expect(owner.getByText(`Added to “${name}”`)).toBeVisible();
  await owner.goto(listUrl);
  const places = owner.getByRole('list', { name: 'Places, best voted first' });
  await expect(places.getByRole('listitem')).toHaveCount(1);
  await expect(places.getByLabel('Score')).toHaveText('+1');

  // Friend: sign up, open the invite link, join and vote the place down.
  const email = `friend-${Date.now()}@example.test`;
  const registered = await friend.request.post('/api/v1/auth/register', { data: { email, password: 'Sup3r-Secret-Pass!', displayName: 'Robin Friend' } });
  expect(registered.ok()).toBeTruthy();
  await logIn(friend, email, 'Sup3r-Secret-Pass!');
  await friend.goto(new URL(invite).pathname);
  await friend.getByRole('button', { name: 'Join wishlist' }).click();
  await expect(friend.getByRole('heading', { name })).toBeVisible();
  await friend.getByRole('button', { name: /^Dislike / }).click();

  // Owner's page was never reloaded: the vote arrives over the real-time hub.
  await expect(places.getByLabel('Score')).toHaveText('0', { timeout: 10_000 });
  await expect(places.getByText('👎 Robin')).toBeVisible();
  await expect(owner.getByText(/Robin/).first()).toBeVisible();
});
