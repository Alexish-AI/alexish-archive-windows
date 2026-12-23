const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require('playwright');

async function run() {
  const root = path.resolve(process.argv[2]);
  // This scenario changes settings. Refuse to run it against a real archive.
  assert.equal(path.basename(root), 'browser-fixture');
  const shortcut = await fs.readFile(path.join(root, 'owner-open.url'), 'utf8');
  const url = new URL(shortcut.split(/\r?\n/).find(line => line.startsWith('URL=')).slice(4));
  assert.equal(url.hostname, '127.0.0.1');
  const browser = await chromium.launch({ channel: 'msedge' });
  const preference = path.join(root, 'viewer-browser.json');
  const original = JSON.parse(await fs.readFile(preference, 'utf8'));

  try {
    const page = await browser.newPage();
    await page.goto(url.href);
    const { selectedId, browsers } = await page.evaluate(async () => {
      const response = await fetch('/api/viewer-browsers');
      if (!response.ok) throw Error('Could not read the installed browsers');
      return response.json();
    });
    assert.equal(selectedId, original);
    assert.ok(browsers.length > 1, 'Testing a change requires two installed browsers');
    assert.ok(browsers.every(item => Object.keys(item).sort().join(',') === 'id,name'));

    await page.getByRole('navigation', { name: 'Разделы архива' }).getByRole('button', { name: 'Настройки', exact: true }).click();
    const select = page.getByLabel('Браузер архива');
    await select.waitFor({ state: 'visible' });
    assert.equal(await select.inputValue(), original);
    const replacement = browsers.find(item => item.id !== original && /Chrome/.test(item.name))
      ?? browsers.find(item => item.id !== original);
    await select.selectOption(replacement.id);
    await page.locator('#settings-form button[type=submit]').click();
    await select.waitFor({ state: 'hidden' });
    assert.equal(JSON.parse(await fs.readFile(preference, 'utf8')), replacement.id);

    await page.reload();
    await page.getByRole('navigation', { name: 'Разделы архива' }).getByRole('button', { name: 'Настройки', exact: true }).click();
    await select.waitFor({ state: 'visible' });
    assert.equal(await select.inputValue(), replacement.id);
    const rejected = await page.evaluate(async () => fetch('/api/settings', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-Archive-UI': '1' },
      body: JSON.stringify({ viewerBrowser: 'not-an-installed-browser' })
    }).then(response => response.status));
    assert.equal(rejected, 400);
    assert.equal(JSON.parse(await fs.readFile(preference, 'utf8')), replacement.id);
    console.log(`PASS settings loaded ${original}, saved and retained ${replacement.name}, rejected an invalid selection`);
  } finally {
    await browser.close();
  }
}

run().catch(error => {
  console.error(error.message);
  process.exitCode = 1;
});
