// The rosé theme changes the metric colours, which widgets resolve once when they are built, so these checks look at
// what a built widget carries, not only at the stylesheet.
const { test, expect } = require('@playwright/test');

async function show(page, display = {}) {
  await page.goto('/panel/style.css');
  await page.evaluate((display) => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, shortcuts: [],
      display: { idleReturnSec: 0, ...display },
      pages: [{ id: 'theme', title: 'Theme', widgets: [
        { id: 'cpu', type: 'stat', x: 0, y: 0, w: 4, h: 3, options: { metric: 'cpu' } },
        { id: 'gauge', type: 'gauge', x: 4, y: 0, w: 4, h: 3, options: { metric: 'gpu' } },
      ] }] }));
  }, display);
  await page.goto('/panel/');
  await expect(page.locator('.w-stat').first()).toBeVisible();
}

test('the rosé theme reaches <html>, turns CPU pink and lights the cards', async ({ page }) => {
  await show(page, { theme: 'rose' });
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'rose');
  await expect.poll(() => page.locator('.w-stat').first().evaluate((n) => n.style.getPropertyValue('--c'))).toBe('#ff6eb4');
  const card = await page.locator('.w-stat').first().evaluate((n) => {
    const s = getComputedStyle(n);
    return { shadow: s.boxShadow, image: s.backgroundImage };
  });
  expect(card.shadow).toContain('rgba(255, 110, 180');
  expect(card.image).toContain('linear-gradient');
});

test('the rosé theme keeps its pink over the stock accent, but not over a chosen one', async ({ page }) => {
  await show(page, { theme: 'rose', accent: '#2dd4bf' });
  await expect.poll(() => page.evaluate(() => document.documentElement.style.getPropertyValue('--accent'))).toBe('rgb(255, 110, 180)');
  await show(page, { theme: 'rose', accent: '#3366ff' });
  await expect.poll(() => page.evaluate(() => document.documentElement.style.getPropertyValue('--accent'))).toBe('rgb(51, 102, 255)');
});

test('a surface chosen under Appearance wins over the rosé cards', async ({ page }) => {
  await show(page, { theme: 'rose', appearance: { style: 'flat' } });
  const shadow = await page.locator('.w-stat').first().evaluate((n) => getComputedStyle(n).boxShadow);
  expect(shadow).not.toContain('rgba(255, 110, 180');
});

test('e-ink drops the rosé glow and backdrop', async ({ page }) => {
  await show(page, { theme: 'rose', eInk: true });
  expect(await page.evaluate(() => getComputedStyle(document.body, '::before').display)).toBe('none');
  expect(await page.locator('.w-stat').first().evaluate((n) => getComputedStyle(n).boxShadow)).toBe('none');
});
