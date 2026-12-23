// Browser-free runtime check of updates-panel.js against a tiny fake DOM and
// an in-process fake API. It exercises the real panel code (copied together
// with its small static dependencies into a disposable temp module directory)
// without launching Chromium or creating windows. The separate browser
// scenario tests/updates-ui.mjs remains available for acceptance.
import test, { after } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { pathToFileURL, fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const wwwroot = path.resolve(here, '../src/Archive/wwwroot');
const files = ['updates-panel.js', 'updates-i18n.js', 'workspace-components.js', 'workspace-strings.js',
    'workspace-english.js', 'workspace-format.js'];

class FakeNode {
    constructor(tag) {
        this.tagName = String(tag).toLowerCase();
        this.attributes = {};
        this.children = [];
        this.listeners = new Map();
        this.disabled = false;
        this.checked = false;
        this.value = '';
        this.className = '';
    }
    setAttribute(name, value) { this.attributes[name] = String(value); if (name === 'class') this.className = String(value); }
    getAttribute(name) { return name in this.attributes ? this.attributes[name] : null; }
    append(...items) {
        for (const item of items) {
            if (item === null || item === undefined) continue;
            this.children.push(item instanceof FakeNode ? item : { text: String(item) });
        }
    }
    replaceChildren(...items) { this.children = []; this.append(...items); }
    get textContent() {
        return this.children.map(child => child instanceof FakeNode ? child.textContent : child.text).join('');
    }
    set textContent(value) { this.children = [{ text: String(value) }]; }
    addEventListener(type, callback) {
        if (!this.listeners.has(type)) this.listeners.set(type, []);
        this.listeners.get(type).push(callback);
    }
    async dispatch(type) {
        const event = { type, target: this, preventDefault() { } };
        const results = [];
        for (const callback of this.listeners.get(type) || []) results.push(callback(event));
        return Promise.all(results);
    }
    get valueAsNumber() { return Number(this.value); }
    matches(selector) {
        if (selector.startsWith('.')) return this.className.split(/\s+/).includes(selector.slice(1));
        if (selector.startsWith('#')) return this.attributes.id === selector.slice(1);
        const named = selector.match(/^([a-z0-9]+)\[name=([^\]]+)\]$/i);
        if (named) return this.tagName === named[1].toLowerCase() && this.attributes.name === named[2];
        return this.tagName === selector.toLowerCase();
    }
    querySelectorAll(selector) {
        const result = [];
        const visit = node => {
            for (const child of node.children) {
                if (!(child instanceof FakeNode)) continue;
                if (child.matches(selector)) result.push(child);
                visit(child);
            }
        };
        visit(this);
        return result;
    }
    querySelector(selector) { return this.querySelectorAll(selector)[0] || null; }
    findByText(tag, text) { return this.querySelectorAll(tag).find(node => node.textContent === text) || null; }
}

class FakeDocument {
    constructor() {
        this.documentElement = { lang: 'ru', dir: 'ltr', attributes: {}, setAttribute(name, value) { this[name] = String(value); this.attributes[name] = String(value); }, getAttribute(name) { return this.attributes[name] ?? null; } };
    }
    createElement(tag) { return new FakeNode(tag); }
}

const temp = await fs.promises.mkdtemp(path.join(os.tmpdir(), 'alexish-updates-panel-'));
const previousDocument = globalThis.document;
{
    await fs.promises.writeFile(path.join(temp, 'package.json'), '{"type":"module"}');
    for (const name of files) await fs.promises.copyFile(path.join(wwwroot, name), path.join(temp, name));
    await fs.promises.cp(path.join(wwwroot, 'locales'), path.join(temp, 'locales'), { recursive: true });
    globalThis.document = new FakeDocument();
    const { createUpdatesPanel } = await import(pathToFileURL(path.join(temp, 'updates-panel.js')).href);

    const titles = {
        ru: 'Проверки обновлений', en: 'Update checks', es: 'Comprobaciones de actualizaciones', de: 'Update-Prüfungen',
        fr: 'Vérifications des mises à jour', 'pt-BR': 'Verificações de atualizações', 'zh-CN': '更新检查',
        ja: 'アップデートの確認', ko: '업데이트 확인', ar: 'فحوصات التحديثات'
    };

    function fixture() {
        document.documentElement.lang = 'ru';
        document.documentElement.dir = 'ltr';
        const state = {
            settings: { directory: null, checkEnabled: false, intervalHours: 24, networkEnabled: false,
                networkAvailable: false, currentVersion: '0.8.2' },
            calls: [], browse: [], nextStatus: null, browsePath: 'C:\\Synthetic\\Installers'
        };
        const guardErrors = [];
        const copy = () => ({ ...state.settings });
        const api = async (route, body, options = {}) => {
            const method = options.method || (body === undefined ? 'GET' : 'POST');
            state.calls.push({ route, method, body: body === undefined ? null : JSON.parse(JSON.stringify(body)) });
            if (route === '/workspace/updates') return copy();
            if (route === '/workspace/updates/settings' && method === 'PUT') {
                if (body.checkEnabled && !body.directory) throw new Error('folder required');
                if (!Number.isInteger(body.intervalHours) || body.intervalHours < 1 || body.intervalHours > 720) throw new Error('invalid interval');
                state.settings.directory = body.directory || null;
                state.settings.checkEnabled = !!body.checkEnabled;
                state.settings.intervalHours = body.intervalHours;
                state.settings.networkEnabled = state.settings.networkAvailable && !!body.networkEnabled;
                return copy();
            }
            if (route === '/workspace/updates/check' && method === 'POST') {
                const directory = body?.directory || state.settings.directory;
                if (!directory) throw new Error('folder required');
                state.settings.directory = directory;
                const status = state.nextStatus || 'newer';
                return { status, version: status === 'none' ? null : status === 'newer' ? '9.1.0' : '0.8.2',
                    newer: status === 'newer', directory, checkedAt: '2026-12-22T10:30:00Z' };
            }
            if (route === '/browse-directory') { state.browse.push(body); return { path: state.browsePath }; }
            throw new Error('Unexpected API route: ' + route);
        };
        const guard = callback => async (...args) => {
            try { return await callback(...args); } catch (error) { guardErrors.push(String(error)); }
        };
        const panel = createUpdatesPanel({ api, guard });
        return { state, guardErrors, panel };
    }

    test('panel renders safe defaults and all ten languages using the isolated module', async () => {
        const { panel, state, guardErrors } = fixture();
        await panel.refresh();
        assert.equal(panel.querySelector('h3').textContent, titles.ru);
        assert.match(panel.querySelector('.update-folder-line').textContent, /Папка ещё не выбрана/);
        assert.equal(panel.querySelector('.update-check-now').textContent, 'Проверить обновления в папке');
        assert.equal(panel.querySelector('input[name=updateCheckEnabled]').disabled, true);
        assert.equal(panel.querySelector('input[name=updateCheckEnabled]').checked, false);
        assert.equal(panel.querySelector('input[name=updateCheckIntervalHours]').value, '24');
        assert.equal(panel.querySelector('input[name=updateNetworkEnabled]').disabled, true);
        assert.match(panel.querySelector('.update-network-hint').textContent, /Сетевой канал выключен/);
        assert.match(panel.querySelector('.update-local-limits').textContent, /Подпись файла при локальной проверке не проверяется/);
        for (const [language, title] of Object.entries(titles)) {
            document.documentElement.lang = language;
            await panel.refresh();
            assert.equal(panel.querySelector('h3').textContent, title, language + ' title');
            assert.equal(document.documentElement.dir, language === 'ar' ? 'rtl' : 'ltr', language + ' direction');
            assert.equal(panel.getAttribute('dir'), language === 'ar' ? 'rtl' : 'ltr', language + ' panel direction');
            assert.equal(panel.querySelector('input[name=updateNetworkEnabled]').disabled, true);
        }
        document.documentElement.lang = 'zz-ZZ';
        await panel.refresh();
        assert.equal(panel.querySelector('h3').textContent, 'Update checks');
        document.documentElement.lang = 'pt-PT';
        await panel.refresh();
        assert.equal(panel.querySelector('h3').textContent, titles['pt-BR']);
        document.documentElement.lang = 'ru';
        await panel.refresh();
        assert.deepEqual(guardErrors, []);
        assert.equal(state.calls.some(call => call.route.includes('/network')), false);
        assert.equal(state.calls.every(call => call.route === '/workspace/updates'), true);
    });

    test('explicit check picks and remembers a folder, then reuses it and shows localized results', async () => {
        const { panel, state, guardErrors } = fixture();
        await panel.refresh();
        await panel.querySelector('.update-check-now').dispatch('click');
        await new Promise(resolve => setTimeout(resolve, 0));
        assert.equal(panel.querySelector('.update-check-result').textContent, 'Найден установщик новой версии 9.1.0.');
        assert.equal(state.settings.directory, 'C:\\Synthetic\\Installers');
        assert.deepEqual(state.browse, [{ purpose: 'installers' }]);
        assert.match(panel.querySelector('.update-folder-line').textContent, /C:\\Synthetic\\Installers/);
        assert.equal(panel.querySelector('.update-check-now').textContent, 'Проверить обновления');
        assert.equal(panel.querySelector('input[name=updateCheckEnabled]').disabled, false);
        state.nextStatus = 'current';
        await panel.querySelector('.update-check-now').dispatch('click');
        await new Promise(resolve => setTimeout(resolve, 0));
        assert.equal(panel.querySelector('.update-check-result').textContent,
            'Последний установщик в папке — 0.8.2. Текущая версия такая же или новее.');
        assert.equal(state.browse.length, 1);
        const checks = state.calls.filter(call => call.route === '/workspace/updates/check');
        assert.equal(checks.length, 2);
        assert.equal(checks.at(-1).body.directory, 'C:\\Synthetic\\Installers');
        state.nextStatus = 'none';
        await panel.querySelector('.update-check-now').dispatch('click');
        await new Promise(resolve => setTimeout(resolve, 0));
        assert.equal(panel.querySelector('.update-check-result').textContent, 'В папке нет установщиков Alexish Archive.');
        document.documentElement.lang = 'en';
        await panel.refresh();
        assert.equal(panel.querySelector('.update-check-result').textContent, 'This folder contains no Alexish Archive installers.');
        state.nextStatus = 'newer';
        await panel.querySelector('.update-check-now').dispatch('click');
        await new Promise(resolve => setTimeout(resolve, 0));
        assert.equal(panel.querySelector('.update-check-result').textContent, 'Found an installer for the newer version 9.1.0.');
        document.documentElement.lang = 'ar';
        await panel.refresh();
        assert.equal(document.documentElement.dir, 'rtl');
        assert.equal(panel.querySelector('.update-check-result').textContent.includes('9.1.0'), true);
        assert.deepEqual(guardErrors, []);
    });

    test('schedule is voluntary, validates interval and sends the complete update settings', async () => {
        const { panel, state, guardErrors } = fixture();
        state.settings.directory = 'C:\\Synthetic\\Installers';
        await panel.refresh();
        const enabled = panel.querySelector('input[name=updateCheckEnabled]');
        const interval = panel.querySelector('input[name=updateCheckIntervalHours]');
        assert.equal(enabled.checked, false);
        interval.value = '6';
        await interval.dispatch('input');
        enabled.checked = true;
        await enabled.dispatch('change');
        await panel.querySelector('.update-save-schedule').dispatch('click');
        await new Promise(resolve => setTimeout(resolve, 0));
        assert.equal(panel.querySelector('.update-schedule-status').textContent, 'Расписание сохранено.');
        assert.equal(state.settings.checkEnabled, true);
        assert.equal(state.settings.intervalHours, 6);
        const puts = state.calls.filter(call => call.route === '/workspace/updates/settings');
        assert.equal(puts.length, 1);
        assert.deepEqual(puts[0].body, { directory: 'C:\\Synthetic\\Installers', checkEnabled: true,
            intervalHours: 6, networkEnabled: false });
        const input = panel.querySelector('input[name=updateCheckIntervalHours]');
        input.value = '0';
        await input.dispatch('input');
        await panel.querySelector('.update-save-schedule').dispatch('click');
        await new Promise(resolve => setTimeout(resolve, 0));
        assert.equal(panel.querySelector('.update-schedule-status').textContent, 'Укажи целый интервал от 1 до 720 часов.');
        assert.equal(state.calls.filter(call => call.route === '/workspace/updates/settings').length, 1);
        assert.equal(state.settings.intervalHours, 6);
        assert.deepEqual(guardErrors, []);
        assert.equal(state.calls.some(call => call.route.includes('/network')), false);
    });

    test('choose-folder command saves the folder and preserves unsaved schedule values only after explicit save', async () => {
        const { panel, state, guardErrors } = fixture();
        await panel.refresh();
        await panel.querySelector('.update-choose-folder').dispatch('click');
        await new Promise(resolve => setTimeout(resolve, 0));
        assert.equal(state.settings.directory, 'C:\\Synthetic\\Installers');
        assert.equal(state.settings.checkEnabled, false);
        assert.equal(state.settings.intervalHours, 24);
        assert.equal(state.calls.filter(call => call.route === '/workspace/updates/settings').length, 1);
        assert.equal(panel.querySelector('.update-folder-line').textContent.includes('C:\\Synthetic\\Installers'), true);
        assert.equal(panel.querySelector('.update-check-now').textContent, 'Проверить обновления');
        assert.deepEqual(guardErrors, []);
    });
}

after(async () => {
    if (previousDocument === undefined) delete globalThis.document;
    else globalThis.document = previousDocument;
    await fs.promises.rm(temp, { recursive: true, force: true });
});
