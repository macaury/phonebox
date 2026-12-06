// Settings › General is the four settings that change how the panel looks (Appearance, Display, Night mode and OLED
// burn-in protection), shown together. Every other card keeps its own area and opens alone from its row, and the old
// links to the four (#s/device/night, #s/device/display, #s/device/oled, #s/system/appearance) still open the same
// card and are rewritten to the new address. The saved settings do not change.
const { test, expect } = require('@playwright/test');

const VISUAL = ['appearance', 'display', 'night', 'oled'];
const card = (page, slug) => page.locator(`#general .card[data-slug="${slug}"]`);
const shownSlugs = (page) => page.evaluate(() => [...document.querySelectorAll('#general .card')]
  .filter((c) => c.getClientRects().length > 0).map((c) => c.dataset.slug).sort());

// where every card the index offers lives, as the cards declare it: nothing but the four may sit in General
const AREA_OF = {
  weather: 'data', ping: 'data', stocks: 'data', calendars: 'data', photos: 'data', feeds: 'data', camera: 'data',
  console: 'connections', ha: 'connections', mqtt: 'connections', discord: 'connections', steam: 'connections',
  slack: 'connections', klipper: 'connections', bambu: 'connections', octoprint: 'connections', obs: 'connections',
  phoneMic: 'device', pageSwitch: 'device', kiosk: 'device', battery: 'device', deviceBatteries: 'device', bridge: 'device',
  cursor: 'ai', pi: 'ai', gentleShell: 'ai', antigravity: 'ai', vibe: 'ai', llamaswap: 'ai', approvals: 'ai', quotas: 'ai',
  control: 'system', conn: 'system', phones: 'system', wifi: 'system', updates: 'system',
};

test('General is the first area of the index and holds the four visual cards', async ({ page }) => {
  await page.goto('/settings/#s/layout');
  const first = page.locator('#nav .idx-group').first();
  await expect(first).toHaveAttribute('data-area', 'general');
  // titled with the same string as the section's own heading (s.nav.general)
  await expect(first.locator('.idx-title')).toHaveText((await page.locator('#general > h2').textContent()).trim());
  const rows = await first.locator('a[data-slug]').evaluateAll((as) => as.map((a) => [a.dataset.slug, a.getAttribute('href')]));
  expect(rows.map((r) => r[0]).sort()).toEqual(VISUAL);
  for (const [slug, href] of rows) expect(href).toBe('#s/general/' + slug);
});

test('the four cards declare the general area, with the ids and slugs they had', async ({ page }) => {
  await page.goto('/settings/#general');
  const cards = await page.evaluate(() => [...document.querySelectorAll('#general .card')].map((c) => ({ slug: c.dataset.slug, area: c.dataset.area, id: c.id })));
  expect(cards.filter((c) => c.area === 'general').map((c) => c.slug).sort()).toEqual(VISUAL);
  expect(cards.find((c) => c.slug === 'appearance').id).toBe('appearanceSettings');
  expect(cards).toHaveLength(40);
  // every other card is still where it was
  for (const c of cards.filter((c) => c.area !== 'general')) expect(c.area, c.slug).toBe(AREA_OF[c.slug]);
  expect(cards.map((c) => c.slug).filter((s) => !VISUAL.includes(s)).sort()).toEqual(Object.keys(AREA_OF).sort());
});

test('#general and #s/general show exactly the four visual cards together', async ({ page }) => {
  for (const hash of ['#general', '#s/general']) {
    await page.goto('/settings/' + hash);
    await expect(page.locator('section#general')).toHaveClass(/\bon\b/);
    await expect(card(page, 'display')).toBeVisible();
    expect(await shownSlugs(page), hash).toEqual(VISUAL);
    // the breadcrumb belongs to one open setting, not to the group
    await expect(page.locator('#crumb')).toBeHidden();
  }
  // cards that live in other areas are not offered there, whatever their system
  await expect(card(page, 'weather')).toBeHidden();
  await expect(page.locator('#mqttCard')).toBeHidden();
  await expect(card(page, 'wifi')).toBeHidden();
});

test('#s/general/<setting> opens one of the four alone, under General', async ({ page }) => {
  await page.goto('/settings/#s/layout');
  for (const slug of VISUAL) {
    await page.goto('/settings/#s/general/' + slug);
    expect(await shownSlugs(page), slug).toEqual([slug]);
    const title = (await card(page, slug).locator('h3').textContent()).trim();
    await expect(page.locator('#crumb')).toHaveText('General › ' + title);
    await expect(page.locator(`#nav a[data-slug="${slug}"]`)).toHaveAttribute('aria-current', 'page');
    await expect(page.locator('#nav a[aria-current]')).toHaveCount(1);
  }
});

test('the old links to the four open the same card and the address becomes #s/general/<setting>', async ({ page }) => {
  const OLD = [['#s/device/night', 'night'], ['#s/device/display', 'display'], ['#s/device/oled', 'oled'], ['#s/system/appearance', 'appearance']];
  for (const [old, slug] of OLD) {
    await page.goto('about:blank');
    await page.goto('/settings/' + old);
    await expect(page, old).toHaveURL(new RegExp('#s/general/' + slug + '$'));
    expect(await shownSlugs(page), old).toEqual([slug]);
    await expect(page.locator(`#nav a[data-slug="${slug}"]`)).toHaveAttribute('aria-current', 'page');
    // the address was replaced, not added to: Back leaves the page instead of landing on the old link
    await page.goBack();
    await expect(page, old).toHaveURL('about:blank');
  }
});

test('an old link followed inside the open page is rewritten without a history entry of its own', async ({ page }) => {
  await page.goto('/settings/#general');
  await page.evaluate(() => { location.hash = '#s/device/night'; });
  await expect(page).toHaveURL(/#s\/general\/night$/);
  expect(await shownSlugs(page)).toEqual(['night']);
  await page.goBack();
  await expect(page).toHaveURL(/#general$/);
  expect((await shownSlugs(page)).length).toBe(4);
});

test('every other card opens alone from its own area, and a General link to one of them goes there', async ({ page }) => {
  await page.goto('/settings/#s/layout');
  const rows = await page.locator('#nav a[data-slug]:not(.idx-off)').evaluateAll((as) => as.map((a) => [a.dataset.slug, a.getAttribute('href')]));
  // the cards one system lacks (phone mic, device batteries, phone bridge) have their own specs in settings-index
  const others = rows.filter(([slug]) => !VISUAL.includes(slug) && !['phoneMic', 'deviceBatteries', 'bridge'].includes(slug));
  expect(others.length).toBeGreaterThan(25);
  for (const [slug, href] of others) {
    expect(href, slug).toBe(`#s/${AREA_OF[slug]}/${slug}`);
    await page.goto('/settings/' + href);
    expect(await shownSlugs(page), href).toEqual([slug]);
    await expect(page, href + ' keeps its address').toHaveURL(new RegExp(href.replace(/[/#]/g, '\\$&') + '$'));
  }
  // asking General for one of them opens it where it lives, and the address says where that is
  await page.goto('/settings/#s/general/mqtt');
  await expect(page).toHaveURL(/#s\/connections\/mqtt$/);
  expect(await shownSlugs(page)).toEqual(['mqtt']);
  await expect(page.locator('#crumb')).toHaveText('Connections › MQTT');
  // a setting no area has shows the four-card overview and leaves the address alone
  await page.goto('/settings/#s/general/not-a-setting');
  await expect(page).toHaveURL(/#s\/general\/not-a-setting$/);
  expect(await shownSlugs(page)).toEqual(VISUAL);
});

test('the breadcrumb names the card\'s own area', async ({ page }) => {
  for (const [hash, crumb] of [
    ['#s/connections/mqtt', 'Connections › MQTT'],
    ['#s/device/kiosk', 'Device › Kiosk'],
    ['#s/system/updates', 'System › Updates'],
    ['#s/data/weather', 'Widgets & data › Weather'],
  ]) {
    await page.goto('/settings/' + hash);
    await expect(page.locator('#crumb'), hash).toHaveText(crumb);
  }
});

test('clicking the General title opens the four cards together, and the group stays listed', async ({ page }) => {
  await page.goto('/settings/#s/connections/mqtt');
  const home = page.locator('#idx-toggle-general');
  // a link to the page, not a fold
  await expect(home).not.toHaveAttribute('aria-expanded', /.*/);
  await home.click();
  await expect(page).toHaveURL(/#general$/);
  expect(await shownSlugs(page)).toEqual(VISUAL);
  await expect(page.locator('#crumb')).toBeHidden();
  await expect(home).toHaveAttribute('aria-current', 'page');
  await expect(page.locator('#idx-links-general a[data-slug]')).toHaveCount(4);
  // clicked again it stays open, and the four rows stay listed
  await home.click();
  expect(await shownSlugs(page)).toEqual(VISUAL);
  await expect(page.locator('#idx-links-general a[data-slug]:visible')).toHaveCount(4);
  // a row opens one card alone, and the title is no longer the current page
  await page.locator('#idx-links-general a[data-slug="night"]').click();
  await expect(page).toHaveURL(/#s\/general\/night$/);
  expect(await shownSlugs(page)).toEqual(['night']);
  await expect(home).not.toHaveAttribute('aria-current', /.*/);
});

test('"All sections" lists Webhooks and Advanced, and no longer a General row', async ({ page }) => {
  await page.goto('/settings/#s/layout');
  await expect(page.locator('#nav .idx-rest a')).toHaveText(['Webhooks', 'Advanced']);
  expect(await page.locator('#nav .idx-rest a').evaluateAll((as) => as.map((a) => a.getAttribute('href')))).toEqual(['#webhooks', '#advanced']);
  await expect(page.locator('#nav a[href="#general"]')).toHaveCount(0);
});

test('the General intro says what the area holds and points to the menu', async ({ page }) => {
  await page.goto('/settings/#general');
  await expect(page.locator('#general > .lead')).toHaveText(
    'How the panel looks on the phone: appearance, display, night mode and burn-in protection. Everything else is in the menu on the left.');
});

test('the area heading follows the language, like the section title', async ({ page }) => {
  await page.goto('/panel/style.css');
  await page.evaluate(() => localStorage.setItem('pb-demo-config', JSON.stringify({ display: { language: 'de', theme: 'default' }, pages: [] })));
  await page.goto('/settings/#general');
  await expect(page.locator('html')).toHaveAttribute('lang', 'de');
  const title = (await page.locator('#general > h2').textContent()).trim();
  expect(title).not.toMatch(/^s\./);
  await expect(page.locator('#nav .idx-group[data-area="general"] .idx-title')).toHaveText(title);
});

test('filtering by the area name lists its four settings', async ({ page }) => {
  await page.goto('/settings/#s/layout');
  await page.locator('#idxFilter').fill('general');
  await expect(page.locator('#nav .idx-group[data-area="general"] a[data-slug]:visible')).toHaveCount(4);
  await expect(page.locator('#nav a[data-slug="mqtt"]')).toBeHidden();
});

test('the saved settings keep their format: edits in the moved cards and in others land at the same paths', async ({ page }) => {
  await page.goto('/settings/#general');
  await page.evaluate(() => {
    window.__puts = [];
    const real = window.fetch;
    window.fetch = (url, opts) => {
      if (String(url) === '/api/settings' && opts?.method === 'PUT') window.__puts.push(JSON.parse(opts.body));
      return real(url, opts);
    };
  });
  await page.locator('[data-bind="display.idleDimMin"]').fill('7');
  await page.goto('/settings/#s/general/night');
  await page.locator('[data-bind="night.start"]').fill('23:17');
  await page.goto('/settings/#s/data/weather');
  await page.locator('[data-bind="weather.city"]').fill('Abtown');
  await page.goto('/settings/#s/connections/mqtt');
  await page.locator('[data-bind="mqtt.host"]').fill('broker.example');
  await expect(page.locator('#save')).toBeEnabled();
  await page.locator('#save').click();
  await expect(page.locator('#save')).toBeDisabled();
  const sent = await page.evaluate(() => window.__puts);
  expect(sent).toHaveLength(1);
  const cfg = sent[0];
  expect(cfg.display.idleDimMin).toBe(7);
  expect(cfg.night.start).toBe('23:17');
  expect(cfg.weather.city).toBe('Abtown');
  expect(cfg.mqtt.host).toBe('broker.example');
  // the area is only a place in the index: no section of its own in the settings file
  for (const key of ['general', 'appearance']) expect(Object.keys(cfg), key).not.toContain(key);
});
