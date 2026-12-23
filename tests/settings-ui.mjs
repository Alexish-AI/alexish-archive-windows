// Browser check for the 0.8.0 settings layout against a synthetic API.
// No real archive, personal data, PostgreSQL or installed application is touched.
import http from 'node:http';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawn } from 'node:child_process';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const staticRoot = path.resolve(here, '../src/Archive/wwwroot');
const mime = { '.html':'text/html; charset=utf-8', '.js':'text/javascript; charset=utf-8', '.css':'text/css; charset=utf-8',
    '.svg':'image/svg+xml', '.png':'image/png', '.ico':'image/x-icon', '.woff2':'font/woff2' };
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const state = {
    settings: { backupEnabled: false, backupDirectory: 'D:\\ExistingBackup', backupIntervalHours: 24, backupRetentionDays: 0,
        codexRoot: '', extensionOrigins: [], autostart: false, openOnStartup: false, notifyProblems: true, notifyBackups: true },
    preferences: {}, calls: [], settingsWrites: [], browseRequests: [], journalIssues: [], journalEntries: []
};
const sendJson = (res, value, status = 200) => {
    if (res.destroyed || res.writableEnded) return;
    res.writeHead(status, { 'content-type': 'application/json; charset=utf-8' });
    res.end(JSON.stringify(value));
};
const readBody = async req => { let body = ''; for await (const chunk of req) body += chunk; return body ? JSON.parse(body) : {}; };
const server = http.createServer(async (req, res) => {
    try {
        const url = new URL(req.url, 'http://127.0.0.1');
        const p = url.pathname;
        if (p === '/api/language' && req.method === 'GET') return sendJson(res, { language: 'ru' });
        if (p === '/api/language' && req.method === 'PUT') { res.writeHead(204); return res.end(); }
        if (p === '/api/status') {
            const s = state.settings;
            return sendJson(res, { state: { color: 'green', lastSave: null, issues: [] }, setupComplete: true, codexRoot: s.codexRoot,
                suggestedCodexRoot: 'C:\\Synthetic\\Codex', backupDirectory: s.backupDirectory, backupEnabled: s.backupEnabled,
                backupIntervalHours: s.backupIntervalHours, backupRetentionDays: s.backupRetentionDays, collectionPaused: false,
                openOnStartup: s.openOnStartup, notifyProblems: s.notifyProblems, notifyBackups: s.notifyBackups,
                autostart: s.autostart, extensionOrigins: s.extensionOrigins, version: '0.8.0' });
        }
        if (p === '/api/viewer-browsers') return sendJson(res, { selectedId: 'synthetic-browser', browsers: [{ id: 'synthetic-browser', name: 'Synthetic Browser' }] });
        if (p === '/api/workspace/preferences' && req.method === 'GET') return sendJson(res, state.preferences);
        if (p.startsWith('/api/workspace/preferences/') && req.method === 'PUT') {
            const key = decodeURIComponent(p.slice('/api/workspace/preferences/'.length));
            state.preferences[key] = await readBody(req); res.writeHead(204); return res.end();
        }
        if (p === '/api/workspace/journal') return sendJson(res, { active: state.journalIssues, health: { color: 'green', issues: [] }, entries: state.journalEntries });
        if (p === '/api/workspace/operation-feed') return sendJson(res, { active: [], recent: [] });
        if (p === '/api/workspace/facets') return sendJson(res, { sources: [], models: [], formats: [], projects: [], importStamp: 1 });
        if (p === '/api/workspace/projects/options') return sendJson(res, []);
        if (p === '/api/workspace/storage') return sendJson(res, { root: 'C:\\Synthetic\\Archive', free: 10000000000,
            stats: { database: 123456, attachments: 234567, exports: 345678, shared: 2, missingReferences: 0 } });
        if (p === '/api/workspace/storage/location' && req.method === 'GET') return sendJson(res, { current: 'C:\\Synthetic\\Archive', previous: null, status: null });
        if (p === '/api/workspace/storage/location' && req.method === 'POST') {
            const body = await readBody(req); state.calls.push({ path: p, body });
            return sendJson(res, { id: 'move-synthetic', automaticRestart: false }, 202);
        }
        if (p === '/api/workspace/storage/validate') {
            const body = await readBody(req); state.calls.push({ path: p, body });
            if (!body.destination || body.destination.includes('inside')) return sendJson(res, { ok: false, error: 'Выбери отдельную папку на локальном диске.' });
            return sendJson(res, { ok: true, destination: body.destination, requiredBytes: 5000000000, availableBytes: 10000000000 });
        }
        if (p === '/api/workspace/storage/progress/move-synthetic') return sendJson(res, { stage: 'copying', state: 'running', percent: 40 });
        if (p === '/api/workspace/storage/open') { state.calls.push({ path: p }); res.writeHead(204); return res.end(); }
        if (p === '/api/settings' && req.method === 'POST') {
            const body = await readBody(req);
            const sections = { general: ['viewerBrowser', 'openOnStartup', 'notifyProblems', 'autostart'],
                imports: ['codexRoot'], backup: ['backupDirectory', 'backupIntervalHours', 'backupRetentionDays', 'backupEnabled', 'notifyBackups'],
                connections: ['extensionOrigin'] };
            if (body.section) {
                const allowed = sections[body.section];
                if (!allowed) return sendJson(res, { error: 'Неизвестный раздел настроек.' }, 400);
                const extra = Object.keys(body).find(key => key !== 'section' && !allowed.includes(key));
                if (extra) return sendJson(res, { error: 'Параметр «' + extra + '» не относится к разделу «' + body.section + '».' }, 400);
            }
            state.settingsWrites.push(body);
            for (const [key, value] of Object.entries(body)) if (key !== 'section') state.settings[key] = value;
            return sendJson(res, {});
        }
        if (p === '/api/browse-directory' && req.method === 'POST') {
            const body = await readBody(req); state.browseRequests.push(body);
            const paths = { codex: 'C:\\Synthetic\\Codex', backup: 'D:\\BackupSynthetic', storage: 'D:\\ArchiveMoved',
                import: 'C:\\Synthetic\\Downloads', restore: 'C:\\Synthetic\\Restore', installers: 'C:\\Synthetic\\Installers' };
            return sendJson(res, { path: paths[body.purpose] || 'C:\\Synthetic\\Folder' });
        }
        if (p === '/api/workspace/about') return sendJson(res, { version: '0.8.0', build: 'test', notes: '' });
        if (/^\/api\/workspace\/llm\/(models|usage|jobs|schedules)$/.test(p)) return sendJson(res, []);
        if (p === '/api/imports') return sendJson(res, []);
        if (p.startsWith('/api/')) return sendJson(res, {});
        const file = p === '/' ? '/index.html' : p;
        const full = path.resolve(staticRoot, '.' + file);
        if (!full.startsWith(staticRoot + path.sep) && full !== staticRoot) { res.writeHead(404); return res.end(); }
        const data = await fs.promises.readFile(full);
        res.writeHead(200, { 'content-type': mime[path.extname(full)] || 'application/octet-stream' });
        res.end(data);
    } catch { try { if (!res.headersSent) res.writeHead(500); res.end(); } catch { } }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const port = server.address().port;
const profile = await fs.promises.mkdtemp(path.join(os.tmpdir(), 'alexish-settings-ui-'));
const candidates = [process.env.ALEXISH_TEST_BROWSER,
    'C:/Program Files/BraveSoftware/Brave-Browser/Application/brave.exe',
    'C:/Program Files/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files/Google/Chrome/Application/chrome.exe'].filter(Boolean);
const browserPath = candidates.find(candidate => fs.existsSync(candidate));
assert.ok(browserPath, 'Set ALEXISH_TEST_BROWSER to an installed Chromium-based browser');
const cdpPort = 19342;
const browser = spawn(browserPath, ['--headless=new', '--disable-gpu', '--no-first-run', '--disable-extensions',
    '--remote-debugging-port=' + cdpPort, '--user-data-dir=' + profile, '--window-size=1400,950', 'about:blank'], { stdio:'ignore' });
let target, socket;
try {
    for (let i = 0; i < 100; i++) {
        try {
            const list = await (await fetch(`http://127.0.0.1:${cdpPort}/json/list`)).json();
            target = list.find(item => item.type === 'page');
            if (target) break;
        } catch { }
        await wait(150);
    }
    assert.ok(target, 'headless browser did not open a debugging target');
    socket = new WebSocket(target.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => { socket.addEventListener('open', resolve, { once:true }); socket.addEventListener('error', reject, { once:true }); });
    let sequence = 0;
    const pending = new Map(), errors = [];
    socket.addEventListener('message', event => {
        const message = JSON.parse(typeof event.data === 'string' ? event.data : Buffer.from(event.data).toString());
        if (message.id && pending.has(message.id)) {
            const item = pending.get(message.id); pending.delete(message.id);
            message.error ? item.reject(new Error(message.error.message)) : item.resolve(message.result);
        } else if (message.method === 'Runtime.exceptionThrown') errors.push(message.params.exceptionDetails.text || 'exception');
    });
    const send = (method, params = {}) => new Promise((resolve, reject) => {
        const id = ++sequence; pending.set(id, { resolve, reject }); socket.send(JSON.stringify({ id, method, params }));
    });
    const evaluate = async expression => {
        const result = await send('Runtime.evaluate', { expression, awaitPromise:true, returnByValue:true });
        if (result.exceptionDetails) throw new Error(result.exceptionDetails.text);
        return result.result.value;
    };
    const until = async (expression, ms = 5000) => {
        const started = Date.now();
        while (Date.now() - started < ms) { if (await evaluate(expression)) return; await wait(100); }
        assert.fail('timed out waiting for: ' + expression + ' errors=' + JSON.stringify(errors));
    };
    await send('Runtime.enable'); await send('Page.enable');
    const expected = ['Общие', 'Оформление', 'Хранилище', 'Импорт и сбор данных', 'Резервное копирование',
        'Языковые модели', 'Подключения и доступ', 'Категории чатов', 'Текущие задачи', 'О программе'];
    const shotDir = process.env.ALEXISH_SETTINGS_SCREENSHOTS ? path.resolve(process.env.ALEXISH_SETTINGS_SCREENSHOTS) : null;
    if (shotDir) await fs.promises.mkdir(shotDir, { recursive: true });
    async function screenshot(index, name) {
        if (!shotDir) return;
        const shot = await send('Page.captureScreenshot', { format: 'png', captureBeyondViewport: false });
        await fs.promises.writeFile(path.join(shotDir, String(index).padStart(2, '0') + '-' + name + '.png'), Buffer.from(shot.data, 'base64'));
    }
    const openSettings = async () => {
        await send('Page.navigate', { url: `http://127.0.0.1:${port}/?section=settings` });
        await until(`document.readyState==='complete' && document.querySelectorAll('.settings-categories button').length===10`, 8000);
        await until(`document.querySelector('.settings-content > .settings-section:not([hidden]) > h2')?.textContent==='Общие'`);
    };
    await openSettings();
    const names = await evaluate(`[...document.querySelectorAll('.settings-categories button')].map(button=>button.textContent)`);
    assert.deepEqual(names, expected);
    const general = await evaluate(`(() => { const active=document.querySelector('.settings-content > .settings-section:not([hidden])');
        return { text:active.innerText, disabledSetup:!!active.querySelector('[name=setupComplete]'),
            checkboxes:[...active.querySelectorAll('input[type=checkbox]')].map(input=>({ parent:getComputedStyle(input.parentElement).flexDirection,
                first:input.parentElement.firstElementChild===input, name:input.name })) }; })()`);
    assert.match(general.text, /Запускать при входе в Windows в свёрнутом виде/);
    assert.equal(general.disabledSetup, false);
    assert.ok(general.checkboxes.length >= 3 && general.checkboxes.every(item => item.parent === 'row' && item.first));
    await screenshot(1, 'general');

    const categories = [
        ['Оформление', 'appearance', 2], ['Хранилище', 'storage', 3], ['Импорт и сбор данных', 'import', 4],
        ['Резервное копирование', 'backup', 5], ['Языковые модели', 'models', 6], ['Подключения и доступ', 'connections', 7],
        ['Категории чатов', 'categories', 8], ['Текущие задачи', 'tasks', 9], ['О программе', 'about', 10]
    ];
    for (const [name, key, number] of categories) {
        await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent===${JSON.stringify(name)}).click(); })()`);
        await until(`document.querySelector('.settings-content > .settings-section:not([hidden]) > h2')?.textContent===${JSON.stringify(name)}`);
        await wait(120);
        if (key === 'appearance') {
            const text = await evaluate(`document.querySelector('.settings-content > .settings-section:not([hidden])').innerText`);
            assert.match(text, /Шрифт интерфейса/); assert.match(text, /Шрифт кода/);
        }
        if (key === 'storage') {
            const text = await evaluate(`document.querySelector('.settings-content > .settings-section:not([hidden])').innerText`);
            assert.match(text, /Расположение рабочего архива/); assert.match(text, /Вы можете перенести архив на другой диск/);
            assert.match(text, /База данных архива/); assert.doesNotMatch(text, /Хеши с повторными ссылками|База PostgreSQL/);
            assert.match(text, /Текущее расположение/);
        }
        await screenshot(number, key);
    }

    // Storage: open folder, safe validation refusal, remembered browse purpose, validation and confirmation.
    await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='Хранилище').click(); })()`);
    await until(`document.querySelector('.settings-content > .settings-section:not([hidden])')?.innerText.includes('Открыть папку')`);
    await evaluate(`(() => [...document.querySelectorAll('.settings-content > .settings-section:not([hidden]) button')].find(button=>button.textContent==='Открыть папку').click())()`);
    for (let i = 0; i < 20 && !state.calls.some(item => item.path === '/api/workspace/storage/open'); i++) await wait(100);
    assert.ok(state.calls.some(item => item.path === '/api/workspace/storage/open'));
    await evaluate(`(() => [...document.querySelectorAll('.settings-content > .settings-section:not([hidden]) button')].find(button=>button.textContent==='Изменить расположение').click())()`);
    await until(`!![...document.querySelectorAll('dialog[open] input[name=destination]')].length`);
    await evaluate(`(() => { const dialog=[...document.querySelectorAll('dialog[open]')].find(node=>node.querySelector('input[name=destination]'));
        const input=dialog.querySelector('input[name=destination]'); input.value='C:\\\\Synthetic\\\\Archive\\\\inside';
        input.dispatchEvent(new Event('input',{bubbles:true}));
        [...dialog.querySelectorAll('button')].find(button=>button.textContent==='Проверить расположение').click(); })()`);
    await until(`[...document.querySelectorAll('dialog[open] p[role=status]')].some(node=>node.textContent.includes('отдельную папку'))`);
    assert.equal(await evaluate(`[...[...document.querySelectorAll('dialog[open]')].find(node=>node.querySelector('input[name=destination]')).querySelectorAll('button')].find(button=>button.textContent==='Перенести архив').disabled`), true);
    await evaluate(`(() => { const dialog=[...document.querySelectorAll('dialog[open]')].find(node=>node.querySelector('input[name=destination]'));
        [...dialog.querySelectorAll('button')].find(button=>button.textContent==='Выбрать папку').click(); })()`);
    await until(`[...document.querySelectorAll('dialog[open] input[name=destination]')].some(input=>input.value==='D:\\\\ArchiveMoved')`);
    assert.deepEqual(state.browseRequests.at(-1), { purpose: 'storage', initial: 'C:\\Synthetic\\Archive\\inside' });
    await evaluate(`(() => { const dialog=[...document.querySelectorAll('dialog[open]')].find(node=>node.querySelector('input[name=destination]'));
        [...dialog.querySelectorAll('button')].find(button=>button.textContent==='Проверить расположение').click(); })()`);
    await until(`[...document.querySelectorAll('dialog[open] p[role=status]')].some(node=>node.textContent.includes('Папка подходит'))`);
    assert.equal(await evaluate(`[...[...document.querySelectorAll('dialog[open]')].find(node=>node.querySelector('input[name=destination]')).querySelectorAll('button')].find(button=>button.textContent==='Перенести архив').disabled`), false);
    await evaluate(`(() => { const dialog=[...document.querySelectorAll('dialog[open]')].find(node=>node.querySelector('input[name=destination]'));
        [...dialog.querySelectorAll('button')].find(button=>button.textContent==='Перенести архив').click(); })()`);
    await until(`[...document.querySelectorAll('dialog[open] p')].some(node=>node.textContent.includes('Перенос начался'))`);
    const moveCall = state.calls.find(item => item.path === '/api/workspace/storage/location');
    assert.equal(moveCall?.body?.confirmed, true); assert.equal(moveCall?.body?.destination, 'D:\\ArchiveMoved');
    await until(`[...document.querySelectorAll('dialog[open] p')].some(node=>node.textContent.includes('40%'))`);
    await evaluate(`[...document.querySelectorAll('dialog[open]')].find(node=>node.querySelector('input[name=destination]')).close()`);

    // Import: Codex browse carries its own purpose and fills the field.
    await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='Импорт и сбор данных').click(); })()`);
    await until(`document.querySelector('.settings-content > .settings-section:not([hidden]) > h2')?.textContent==='Импорт и сбор данных'`);
    const importText = await evaluate(`document.querySelector('.settings-content > .settings-section:not([hidden])').innerText`);
    assert.match(importText, /Папка журналов Codex/); assert.match(importText, /Импорт выгрузки/);
    await evaluate(`(() => [...document.querySelectorAll('.settings-content > .settings-section:not([hidden]) button')].find(button=>button.textContent==='Выбрать папку').click())()`);
    await until(`document.querySelector('input[name=codexRoot]')?.value==='C:\\\\Synthetic\\\\Codex'`);
    assert.equal(state.browseRequests.at(-1).purpose, 'codex');

    // Independent sections: hidden drafts must neither apply nor block another
    // section's save, and must remain in their own form when switching back.
    await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='Резервное копирование').click(); })()`);
    await until(`document.querySelector('#settings-backup-form h2')?.textContent==='Резервное копирование'`);
    await evaluate(`document.querySelector('input[name=backupEnabled]').click()`);
    assert.equal(await evaluate(`document.querySelector('input[name=backupEnabled]').checked`), true);
    await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='Общие').click(); })()`);
    await until(`document.querySelector('#settings-form > h2')?.textContent==='Общие'`);
    await evaluate(`(() => { document.querySelector('input[name=openOnStartup]').click();
        [...document.querySelectorAll('#settings-form button[type=submit]')].find(button=>button.textContent==='Сохранить').click(); })()`);
    for (let i = 0; i < 30 && !state.settingsWrites.some(body => body.section === 'general'); i++) await wait(100);
    const generalWrite = state.settingsWrites.find(body => body.section === 'general');
    assert.ok(generalWrite, 'general section was not saved');
    assert.equal(Object.hasOwn(generalWrite, 'backupEnabled'), false);
    assert.equal(state.settings.openOnStartup, true);
    assert.equal(state.settings.backupEnabled, false, 'hidden backup draft was applied by General Save');
    await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='Резервное копирование').click(); })()`);
    await until(`document.querySelector('#settings-backup-form h2')?.textContent==='Резервное копирование'`);
    assert.equal(await evaluate(`document.querySelector('input[name=backupEnabled]').checked`), true, 'unsaved backup draft was lost when switching');
    await evaluate(`(() => { const input=document.querySelector('input[name=backupIntervalHours]'); input.value='721';
        [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='Импорт и сбор данных').click(); })()`);
    await until(`document.querySelector('#settings-import-form h2')?.textContent==='Импорт и сбор данных'`);
    await evaluate(`(() => { [...document.querySelectorAll('#settings-import-form button[type=submit]')][0].click(); })()`);
    for (let i = 0; i < 30 && !state.settingsWrites.some(body => body.section === 'imports'); i++) await wait(100);
    const importWrite = state.settingsWrites.find(body => body.section === 'imports');
    assert.ok(importWrite, 'import section was blocked by a hidden invalid backup field');
    assert.equal(importWrite.codexRoot, 'C:\\Synthetic\\Codex');
    assert.equal(state.settings.codexRoot, 'C:\\Synthetic\\Codex');
    assert.equal(state.settings.backupIntervalHours, 24, 'hidden invalid backup value was applied');
    assert.equal(state.settings.backupEnabled, false);
    await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='Резервное копирование').click(); })()`);
    await until(`document.querySelector('#settings-backup-form h2')?.textContent==='Резервное копирование'`);
    assert.equal(await evaluate(`document.querySelector('input[name=backupIntervalHours]').value`), '721', 'invalid backup draft was lost when switching');
    assert.equal(await evaluate(`document.querySelector('#settings-backup-form').checkValidity()`), false);
    assert.equal(await evaluate(`document.querySelector('#settings-backup-form input[name=backupIntervalHours]').matches(':invalid')`), true);
    const beforeBadBackup = state.settingsWrites.length;
    await evaluate(`(() => { [...document.querySelectorAll('#settings-backup-form button[type=submit]')][0].click(); })()`);
    await wait(250);
    assert.equal(state.settingsWrites.length, beforeBadBackup, 'invalid backup form was submitted or blocked another section');
    const rejectedScope = await evaluate(`(async()=>{const r=await fetch('/api/settings',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({section:'general',backupEnabled:true})});return r.status;})()`);
    assert.equal(rejectedScope, 400);
    assert.equal(state.settings.backupEnabled, false);
    await openSettings();

    // Backup: checkbox is left of text, browse has its own purpose, and opt-in survives reload.
    await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='Резервное копирование').click(); })()`);
    await until(`document.querySelector('.settings-content > .settings-section:not([hidden]) > h2')?.textContent==='Резервное копирование'`);
    const optInLayout = await evaluate(`(() => { const input=document.querySelector('input[name=backupEnabled]'); const label=input.parentElement;
        return { direction:getComputedStyle(label).flexDirection, first:label.firstElementChild===input }; })()`);
    assert.deepEqual(optInLayout, { direction:'row', first:true });
    await evaluate(`document.querySelector('input[name=backupEnabled]').click()`);
    await wait(100);
    await evaluate(`(() => { const b=[...document.querySelectorAll('.settings-content > .settings-section:not([hidden]) button')].find(button=>button.textContent==='Выбрать папку'); b.click(); })()`);
    await until(`document.querySelector('input[name=backupDirectory]')?.value==='D:\\\\BackupSynthetic'`);
    assert.equal(state.browseRequests.at(-1).purpose, 'backup');
    await evaluate(`(() => { const section=document.querySelector('.settings-content > .settings-section:not([hidden])');
        [...section.querySelectorAll('button[type=submit]')][0].click(); })()`);
    for (let i = 0; i < 30 && !state.settingsWrites.some(body => body.backupEnabled === true && body.backupDirectory === 'D:\\BackupSynthetic'); i++) await wait(100);
    const backupWrite = state.settingsWrites.find(body => body.backupEnabled === true && body.backupDirectory === 'D:\\BackupSynthetic');
    assert.ok(backupWrite, 'backup settings were not saved');
    await openSettings();
    await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='Резервное копирование').click(); })()`);
    await until(`document.querySelector('.settings-content > .settings-section:not([hidden]) > h2')?.textContent==='Резервное копирование'`);
    const persisted = await evaluate(`({ enabled:document.querySelector('input[name=backupEnabled]')?.checked,
        directory:document.querySelector('input[name=backupDirectory]')?.value })`);
    assert.equal(persisted.enabled, true); assert.equal(persisted.directory, 'D:\\BackupSynthetic');
    assert.equal(await evaluate(`document.querySelector('input[name=setupComplete]')?.disabled===true`), false);

    // Old journal records keep their stored legacy routes; the key chooses the
    // current settings section, and new sections stay left-aligned when scaled.
    const now = new Date().toISOString();
    state.journalIssues = [
        { key:'backup-config', severity:'yellow', text:'Автоматическое резервирование включено, но не выбрана папка.', route:'general', count:1, since:now, lastSeen:now },
        { key:'codex-root', severity:'yellow', text:'Настроенная папка журналов Codex недоступна.', route:'general', count:1, since:now, lastSeen:now },
        { key:'agent-lan', severity:'yellow', text:'Сетевой доступ требует проверки.', route:'maintenance', count:1, since:now, lastSeen:now },
        { key:'storage-move', severity:'yellow', text:'Перенос хранилища не завершён.', route:'general', count:1, since:now, lastSeen:now },
        { key:'restore', severity:'yellow', text:'Восстановление архива не завершено.', route:'general', count:1, since:now, lastSeen:now }
    ];
    state.journalEntries = [
        { id:'hist-sftp', kind:'health', time:now, severity:'yellow', title:'Копия сохранена локально. Отправка на SFTP не завершена.',
            data:{ key:'backup-sftp' }, route:'general', cause:null, action:null }
    ];
    state.preferences.general = { ...(state.preferences.general || {}), fontSize:22 };
    await openSettings();
    await evaluate(`(() => { [...document.querySelectorAll('.settings-journal .journal-controls button')].find(button=>button.textContent==='Обновить').click(); })()`);
    await until(`!!document.querySelector('.settings-journal .health-entry[data-key="backup-config"] .journal-go')`, 8000);
    const journalRoutes = [
        ['backup-config', 'Резервное копирование'], ['codex-root', 'Импорт и сбор данных'],
        ['agent-lan', 'Подключения и доступ'], ['storage-move', 'Хранилище'], ['restore', 'Резервное копирование']
    ];
    for (const [key, heading] of journalRoutes) {
        await evaluate(`document.querySelector('.settings-journal .health-entry[data-key=${JSON.stringify(key)}] .journal-go').click()`);
        await until(`document.querySelector('.settings-content > .settings-section:not([hidden]) > h2, .settings-form > .settings-section:not([hidden]) > h2')?.textContent===${JSON.stringify(heading)}`);
    }
    await evaluate(`(() => { const entry=[...document.querySelectorAll('.settings-journal .history-entry')].find(node=>node.dataset.journalId==='history:hist-sftp');
        [...entry.querySelectorAll('button')].find(button=>button.textContent==='Перейти к разделу').click(); })()`);
    await until(`document.querySelector('.settings-content > .settings-section:not([hidden]) > h2, .settings-form > .settings-section:not([hidden]) > h2')?.textContent==='Резервное копирование'`);
    for (const width of [1420, 947, 710]) {
        await send('Emulation.setDeviceMetricsOverride', { width, height: 900, deviceScaleFactor: 1, mobile: false });
        await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='О программе').click(); })()`);
        await until(`document.querySelector('.settings-content > .settings-section:not([hidden]) > h2')?.textContent==='О программе'`);
        await wait(150);
        const layout = await evaluate(`(() => { const content=document.querySelector('.settings-content');
            const menu=[...document.querySelectorAll('.settings-categories button')].map(button=>({ align:getComputedStyle(button).textAlign,
                justify:getComputedStyle(button).justifyContent }));
            const section=content.querySelector(':scope > .settings-section:not([hidden])');
            const rect=node=>{const r=node.getBoundingClientRect();return {left:Math.round(r.left),right:Math.round(r.right),width:Math.round(r.width)};};
            return { pageOverflow:document.documentElement.scrollWidth-window.innerWidth,
                contentOverflow:content.scrollWidth-content.clientWidth, menu,
                content:rect(content), section:section?rect(section):null, sectionWidth:section?getComputedStyle(section).width:null,
                contentPadding:getComputedStyle(content).padding,
                offenders:[...content.querySelectorAll('*')].filter(node=>node.getBoundingClientRect().right>content.getBoundingClientRect().right+1)
                    .slice(0,8).map(node=>({ tag:node.tagName, cls:node.className, text:(node.textContent||'').slice(0,80),
                        right:Math.round(node.getBoundingClientRect().right), contentRight:Math.round(content.getBoundingClientRect().right) })) }; })()`);
        assert.ok(layout.pageOverflow <= 1, `settings page overflows at width ${width}: ${layout.pageOverflow}px`);
        assert.ok(layout.contentOverflow <= 1, `settings content overflows at width ${width}: ${layout.contentOverflow}px ${JSON.stringify({content:layout.content,section:layout.section,sectionWidth:layout.sectionWidth,padding:layout.contentPadding,offenders:layout.offenders})}`);
        assert.ok(layout.menu.every(item => item.align === 'left' && ['flex-start', 'start', 'flow-start'].includes(item.justify)), 'settings menu labels are not left-aligned: ' + JSON.stringify(layout.menu));
    }
    await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='Общие').click(); })()`);
    await until(`document.querySelector('#settings-form > h2')?.textContent==='Общие'`);
    const scaled = await evaluate(`(() => { const rootSize=parseFloat(getComputedStyle(document.documentElement).fontSize);
        const heading=parseFloat(getComputedStyle(document.querySelector('#settings-form > h2')).fontSize);
        const group=parseFloat(getComputedStyle(document.querySelector('#settings-form .settings-group h3')).fontSize);
        return { rootSize, heading, group }; })()`);
    assert.equal(scaled.rootSize, 22);
    assert.ok(scaled.heading >= 20 && scaled.group >= 18 && scaled.group < scaled.heading, 'settings headings did not scale with the chosen font size');
    await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='Импорт и сбор данных').click(); })()`);
    await until(`document.querySelector('#settings-import-form h2')?.textContent==='Импорт и сбор данных'`);
    const wording = await evaluate(`({ codexHint:document.querySelector('#settings-import-form p.muted').textContent,
        codexPlaceholder:document.querySelector('input[name=codexRoot]').placeholder })`);
    assert.match(wording.codexHint, /сначала откроется CODEX_HOME, если он доступен/);
    assert.equal(wording.codexPlaceholder, '');
    await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='Резервное копирование').click(); })()`);
    await until(`document.querySelector('#settings-backup-form h2')?.textContent==='Резервное копирование'`);
    const backupCopy = await evaluate(`({ label:document.querySelector('#settings-backup-form label[for]')?.textContent || document.querySelector('#settings-backup-form').innerText,
        placeholder:document.querySelector('input[name=backupDirectory]').placeholder,
        intervalLabel:document.querySelector('#settings-backup-form').innerText })`);
    assert.equal(backupCopy.placeholder, '');
    assert.match(backupCopy.intervalLabel, /Интервал между копиями, ч \(0 — только вручную\)/);
    await send('Emulation.clearDeviceMetricsOverride');
    delete state.preferences.general;
    assert.deepEqual(errors, []);
    console.log('PASS settings UI 0.8.0: ten ordered sections, grouped/left-aligned checkboxes, no setup-complete control, storage dialog validation/progress, purpose-specific path browsing, backup opt-in persistence, no page errors');
} finally {
    try { socket?.close(); } catch { }
    try {
        if (browser.exitCode === null) {
            const exited = new Promise(resolve => browser.once('exit', resolve));
            browser.kill();
            await Promise.race([exited, wait(2500)]);
        }
    } catch { }
    await new Promise(resolve => server.close(resolve));
    for (let attempt = 0; attempt < 5; attempt++) {
        try { await fs.promises.rm(profile, { recursive:true, force:true }); break; }
        catch { await wait(400); }
    }
}
