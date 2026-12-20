import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Browser, type Page } from '@playwright/test';

// Automated checks catch roughly a third of accessibility problems; the keyboard tests below cover the interactive
// patterns axe can't judge. See docs/architecture.md (Accessibility) for the manual checklist.
const TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'];

async function expectNoViolations(page: Page, label: string) {
  await page.waitForLoadState('networkidle').catch(() => undefined);
  await expect(page.locator('#main h1').first()).toBeVisible();
  // Cards fade in; mid-animation their text is translucent and axe reports false contrast failures. Wait for every
  // finite animation (spinners loop forever and are skipped) before measuring.
  await page.evaluate(() => Promise.all(document.getAnimations()
    .filter((a) => a.effect?.getComputedTiming().iterations !== Infinity)
    .map((a) => a.finished.catch(() => undefined))));
  const { violations } = await new AxeBuilder({ page }).withTags(TAGS).analyze();
  const summary = violations.map((v) => `${v.id} (${v.impact}): ${v.help}\n${v.nodes.slice(0, 3).map((n) => `    ${n.target.join(' ')}`).join('\n')}`);
  expect(summary, `axe violations on ${label}`).toEqual([]);
}

async function signIn(browser: Browser, email: string) {
  // A fresh context per person: axe needs pages it created, and sessions mustn't leak between roles.
  const page = await (await browser.newContext()).newPage();
  await page.goto('/login');
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill('Passw0rd!Demo');
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();
  return page;
}

test.describe('axe: no WCAG 2.2 AA violations', () => {
  test('public pages', async ({ page }) => {
    for (const path of ['/', '/search?location=Lisbon', '/login', '/register', '/forgot-password', '/auth/callback?error=state', '/become-a-host', '/no-such-page']) {
      await page.goto(path);
      await expectNoViolations(page, path);
    }
    await page.goto('/search?location=Lisbon');
    await page.locator('article a').first().click();
    await page.waitForURL(/\/property\//);
    await expectNoViolations(page, 'property page');
  });

  test('guest pages', async ({ browser }) => {
    test.setTimeout(120_000);
    const page = await signIn(browser, 'guest@example.local');
    for (const path of ['/trips', '/favorites', '/messages', '/notifications', '/profile', '/price-alerts', '/split-payments', '/support']) {
      await page.goto(path);
      await expectNoViolations(page, path);
    }
  });

  test('host and admin pages', async ({ browser }) => {
    test.setTimeout(150_000);
    const host = await signIn(browser, 'host@example.local');
    for (const path of ['/host', '/host/properties', '/host/calendar', '/host/cleaning', '/host/reservations', '/host/earnings', '/host/performance', '/host/properties/new']) {
      await host.goto(path);
      await expectNoViolations(host, path);
    }
    const admin = await signIn(browser, 'admin@example.local');
    for (const path of ['/admin', '/admin/users', '/admin/payments', '/admin/trust', '/admin/audit']) {
      await admin.goto(path);
      await expectNoViolations(admin, path);
    }
  });
});

test.describe('keyboard and screen reader behaviour', () => {
  test('skip link jumps past the header to the main content', async ({ page }) => {
    await page.goto('/');
    await expect(page.getByRole('heading', { name: 'Find your next stay' })).toBeVisible();
    await page.keyboard.press('Tab');
    const skip = page.getByRole('link', { name: 'Skip to content' });
    await expect(skip).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(page).toHaveURL(/#main$/);
  });

  test('navigating announces the new page, moves focus to its heading and updates the tab title', async ({ page }) => {
    await page.goto('/');
    await page.getByRole('link', { name: 'Host your home' }).first().click();
    const heading = page.locator('#main h1');
    await expect(heading).toBeFocused();
    await expect(page.getByTestId('route-announcer')).toHaveText(/· StaySphere$/);
    await expect(page).toHaveTitle(await page.getByTestId('route-announcer').textContent() ?? '');
  });

  test('account menu works with arrow keys and Escape', async ({ page }) => {
    await page.goto('/');
    const button = page.getByRole('button', { name: /Account menu/ });
    await button.focus();
    await page.keyboard.press('Enter');
    const menu = page.getByRole('menu', { name: 'Account' });
    await expect(menu.getByRole('menuitem', { name: 'Log in' })).toBeFocused();
    await page.keyboard.press('ArrowDown');
    await expect(menu.getByRole('menuitem', { name: 'Sign up' })).toBeFocused();
    await page.keyboard.press('End');
    await expect(menu.getByRole('menuitem').last()).toBeFocused();
    await page.keyboard.press('ArrowDown'); // wraps to the top
    await expect(menu.getByRole('menuitem', { name: 'Log in' })).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(menu).toBeHidden();
    await expect(button).toBeFocused();
    await expect(button).toHaveAttribute('aria-expanded', 'false');
  });

  test('dialogs keep focus inside and give it back when closed', async ({ page }) => {
    await page.goto('/search?location=Lisbon');
    const opener = page.getByRole('button', { name: /^Filters/ });
    await opener.click();
    const dialog = page.getByRole('dialog', { name: 'Filters' });
    await expect(dialog).toBeVisible();
    for (let i = 0; i < 60; i++) {
      await page.keyboard.press('Tab');
      expect(await dialog.evaluate((d) => d.contains(document.activeElement))).toBe(true);
    }
    await page.keyboard.press('Escape');
    await expect(dialog).toBeHidden();
    await expect(opener).toBeFocused();
  });

  test('destination suggestions are a combobox you can drive from the keyboard', async ({ page }) => {
    await page.goto('/');
    const where = page.getByRole('combobox', { name: 'Where' });
    await where.fill('Lis');
    const option = page.getByRole('listbox', { name: 'Suggested destinations' }).getByRole('option').first();
    await expect(option).toBeVisible();
    const text = (await option.textContent())!.trim();
    await where.press('ArrowDown');
    await expect(where).toHaveAttribute('aria-activedescendant', (await option.getAttribute('id'))!);
    await where.press('Enter');
    await expect(where).toHaveValue(text.split(',')[0]);
    await expect(page.getByRole('listbox')).toBeHidden();
  });

  test('the AI assistant opens with focus in its message field and closes with Escape', async ({ page }) => {
    await page.goto('/');
    const toggle = page.getByRole('button', { name: 'Ask AI travel assistant' });
    await toggle.click();
    await expect(page.getByLabel('Message the assistant')).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(page.getByRole('dialog', { name: 'AI travel assistant' })).toBeHidden();
    await expect(toggle).toBeFocused();
  });

  test('reduced motion turns off animations', async ({ browser }) => {
    const context = await browser.newContext({ reducedMotion: 'reduce' });
    const page = await context.newPage();
    await page.goto('/');
    const duration = await page.locator('body').evaluate(() => {
      const probe = document.createElement('div');
      probe.className = 'animate-fade-in';
      document.body.append(probe);
      return getComputedStyle(probe).animationDuration;
    });
    expect(parseFloat(duration)).toBeLessThan(0.01);
    await context.close();
  });
});
