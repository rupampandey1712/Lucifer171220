import { expect, test } from '@playwright/test';

/** Demo listings get CC0 360° tours at seed time. Open one, look around, walk to another room. */
test('guest takes a 360° virtual tour of a listing', async ({ page }) => {
  await page.goto('/search?hasTour=true');
  const card = page.locator('main article').first();
  await expect(card.getByText('360° tour')).toBeVisible();
  await card.locator('a').first().click();

  await page.getByRole('button', { name: /Take the 360° tour/ }).click();
  const tour = page.getByRole('dialog', { name: /360° tour of/ });
  await expect(tour).toBeVisible();
  await expect(tour.locator('canvas')).toBeVisible({ timeout: 20_000 }); // WebGL panorama rendered

  const rooms = tour.getByRole('navigation', { name: 'Rooms' }).getByRole('button');
  expect(await rooms.count()).toBeGreaterThanOrEqual(3);
  await expect(rooms.first()).toHaveAttribute('aria-current', 'true');
  await rooms.nth(1).click();
  await expect(rooms.nth(1)).toHaveAttribute('aria-current', 'true', { timeout: 15_000 });

  // Look around: dragging rotates the view without errors.
  const box = (await tour.locator('canvas').boundingBox())!;
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  await page.mouse.down();
  await page.mouse.move(box.x + box.width / 2 - 300, box.y + box.height / 2, { steps: 10 });
  await page.mouse.up();

  await tour.getByRole('button', { name: 'Close tour' }).click();
  await expect(tour).toBeHidden();
});
