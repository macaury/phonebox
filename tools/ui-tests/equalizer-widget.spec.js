const { test, expect } = require('@playwright/test');

// The Equalizer widget (Linux with PipeWire): ten faders and an on/off button over the agent's
// /api/controls/command/equalizer. Elsewhere the agent says it is unavailable and the widget shows that.
async function show(page, os) {
  await page.addInitScript((os) => { window.__demoOs = os; }, os);
  await page.goto('/panel/style.css');
  await page.evaluate(() => {
    localStorage.clear();
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, shortcuts: [],
      pages: [{ id: 'controls', title: 'Controls', widgets: [{ id: 'eq', type: 'equalizer', x: 0, y: 0, w: 12, h: 6, options: {} }] }] }));
  });
  await page.goto('/panel/');
}
const state = (page) => page.evaluate(async () => (await (await fetch('/agent/api/controls/state')).json()).equalizer);

test('the equalizer says it is Linux-only on Windows', async ({ page }) => {
  await show(page, 'windows');
  await expect(page.getByText('The equalizer is available on Linux only', { exact: true })).toBeVisible();
  await expect(page.getByRole('slider')).toHaveCount(0);
});

test('the equalizer turns on, moves a band and resets on Linux', async ({ page }) => {
  await show(page, 'linux');
  await expect(page.getByText('Equalizer off', { exact: true })).toBeVisible();
  await expect(page.getByRole('slider')).toHaveCount(10);
  await page.getByRole('button', { name: 'Turn on', exact: true }).click();
  await expect(page.getByText('Equalizer on', { exact: true })).toBeVisible();
  const band = page.getByRole('slider', { name: '1000 Hz', exact: true });
  await band.focus(); await band.press('ArrowRight'); await band.press('ArrowRight');
  // half-dB steps: two presses are +1 dB, sent to the agent in tenths of a dB
  await expect.poll(async () => (await state(page)).gains[5]).toBe(1);
  await page.getByRole('button', { name: 'Reset', exact: true }).click();
  await expect.poll(async () => (await state(page)).gains[5]).toBe(0);
  await page.getByRole('button', { name: 'Turn off', exact: true }).click();
  await expect(page.getByText('Equalizer off', { exact: true })).toBeVisible();
});
