const fs = require('node:fs/promises');
const path = require('node:path');
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

async function main() {
    const dir = path.resolve(process.argv[2]);
    assert.equal(await fs.readFile(path.join(dir, '.artificial-fixture'), 'utf8'), 'workspace test data\n');
    const shortcut = await fs.readFile(path.join(dir, 'owner-open.url'), 'utf8');
    const boot = new URL(shortcut.split(/\r?\n/).find(line => line.startsWith('URL=')).slice(4));
    assert.equal(boot.hostname, '127.0.0.1');
    const browser = await chromium.launch({ channel: 'msedge' });
    try {
        const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
        const errors = [];
        page.on('pageerror', e => errors.push(e.name));
        await page.goto(boot.href);
        const view = page.locator('.view-search');
        const input = view.getByRole('searchbox', { name: 'Поиск', exact: true });
        const cancel = view.getByRole('button', { name: 'Отменить поиск' });
        await input.waitFor();
        await view.locator('.object-count').filter({ hasText: /Найдено/ }).waitFor();
        const api = async (route, data, token) => {
            const response = await page.request.fetch(boot.origin + '/api' + route, {
                method: data ? 'POST' : 'GET', data,
                headers: token ? { Authorization: 'Bearer ' + token } : { 'X-Archive-UI': '1' }
            });
            assert.equal(response.status(), 200);
            return response.json();
        };
        const target = (await api('/collections')).find(c => c.name === 'Kimi').id;
        const collector = await api('/profiles', { name: 'Synthetic search', kind: 'collector',
            readCollections: [], writeCollection: target });
        const payload = '🦉 \uE000 🐦 ⟦fake⟧ **ПрОекТАМИ** MixedCase <img src=x onerror="window.stolen=1"> C:\\Repo\\_%! ';
        await api('/collector/ingest/' + target, { source: 'Kimi', account: 'search-ui', id: 'tab',
            title: 'Search UI probe', messages: [{ id: 'a', role: 'user', text: payload }] }, collector.token);
        const submit = async text => { await input.fill(text); await input.press('Enter'); };
        const row = view.locator('.object-list').getByRole('button', { name: 'Search UI probe', exact: true });
        await submit('проект');
        await row.click();
        const snippet = view.locator('.match-snippet p');
        await snippet.waitFor();
        assert.equal(await snippet.textContent(), payload);
        assert.deepEqual(await snippet.locator('mark').allTextContents(), ['ПрОекТАМИ']);
        assert.equal(await snippet.locator('img,script').count(), 0);
        assert.equal(await page.evaluate(() => window.stolen), undefined);
        console.log('PASS Unicode, source markers, case, Markdown and injection');

        // Delay only the response after the actual HTTP request. Deliberately
        // ignore AbortSignal here so a stale success can arrive out of order.
        await page.evaluate(() => {
            const real = window.fetch;
            window.probes = [];
            window.fetch = async (url, opts) => {
                if (url !== '/api/workspace/items') return real(url, opts);
                const { text } = JSON.parse(opts.body);
                window.probes.push(text);
                if (text !== 'delayed') return real(url, opts);
                window.pendingSignal = opts.signal;
                const response = await real(url, opts);
                await new Promise(resolve => { window.release = resolve; });
                return response;
            };
        });
        await submit('delayed');
        await page.waitForFunction(() => window.release);
        await view.getByText('Идёт поиск…', { exact: true }).waitFor();
        await cancel.click();
        await view.getByText('Поиск отменён', { exact: true }).waitFor();
        assert(await page.evaluate(() => window.pendingSignal.aborted));
        assert(await input.isEditable());
        await submit('MixedCase');
        await row.waitFor();
        await page.evaluate(() => window.release());
        await page.waitForFunction(() => !document.querySelector('.view-search [aria-busy=true]'));
        assert.equal(await row.count(), 1);
        console.log('PASS delayed query, explicit cancellation, subsequent result');

        await page.evaluate(() => { window.probes = []; window.release = null; });
        await submit('delayed');
        await page.waitForFunction(() => window.release);
        await input.evaluate(node => {
            for (let i = 0; i < 25; ++i) {
                node.value = i === 24 ? 'MixedCase' : 'intermediate' + i;
                node.form.requestSubmit();
            }
        });
        await cancel.waitFor({ state: 'hidden' });
        assert.deepEqual(await page.evaluate(() => window.probes), ['delayed', 'MixedCase']);
        assert(await page.evaluate(() => window.pendingSignal.aborted));
        await page.evaluate(() => window.release());
        await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
        assert.equal(await row.count(), 1);
        assert.deepEqual(errors, []);
        console.log('PASS burst coalesced, stale response ignored, no page errors');
    } finally { await browser.close(); }
}

main().catch(error => { console.error(error.name, String(error.message).split('\n')[0].replace(/https?:\S+/g, '[url]'), error.stack.match(/search-ui\.cjs:\d+/)?.[0]); process.exitCode = 1; });
