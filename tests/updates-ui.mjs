// Separate browser acceptance scenario for the update-check panel. It uses
// only synthetic in-page API stubs and a disposable headless Chromium profile;
// no real archive, network endpoint, installer or owner data is involved.
// Run only where starting a headless browser is allowed:
//   node tests/updates-ui.mjs
// (This scenario was intentionally NOT executed in the restricted AA-090 run.)
import http from 'node:http';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import net from 'node:net';
import { spawn } from 'node:child_process';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const staticRoot = path.resolve(here, '../src/Archive/wwwroot');
const mime = { '.js': 'text/javascript; charset=utf-8', '.html': 'text/html; charset=utf-8' };
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const titles = {
    ru: 'Проверки обновлений', en: 'Update checks', es: 'Comprobaciones de actualizaciones', de: 'Update-Prüfungen',
    fr: 'Vérifications des mises à jour', 'pt-BR': 'Verificações de atualizações', 'zh-CN': '更新检查',
    ja: 'アップデートの確認', ko: '업데이트 확인', ar: 'فحوصات التحديثات'
};

const pageHtml = `<!doctype html>
<html lang="ru"><head><meta charset="utf-8"><title>Synthetic update panel</title></head>
<body><main id="host"></main>
<script type="module">
import { createUpdatesPanel } from '/updates-panel.js';
const state = {
    settings: { directory: null, checkEnabled: false, intervalHours: 24, networkEnabled: false,
        networkAvailable: false, currentVersion: '0.8.2' },
    calls: [], browse: [], nextStatus: null, browsePath: 'C:\\\\Synthetic\\\\Installers'
};
window.__state = state;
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
    if (route === '/browse-directory') {
        state.browse.push(JSON.parse(JSON.stringify(body)));
        return { path: state.browsePath };
    }
    throw new Error('Unexpected API route: ' + route);
};
const guard = callback => async (...args) => {
    try { return await callback(...args); } catch (error) { window.__guardError = String(error); }
};
const panel = createUpdatesPanel({ api, guard });
window.__panel = panel;
document.getElementById('host').append(panel);
await panel.refresh();
window.__ready = true;
</script></body></html>`;

const server = http.createServer(async (req, res) => {
    try {
        const url = new URL(req.url, 'http://127.0.0.1');
        if (url.pathname === '/') {
            res.writeHead(200, { 'content-type': 'text/html; charset=utf-8' });
            return res.end(pageHtml);
        }
        const file = path.resolve(staticRoot, '.' + url.pathname);
        if (!file.startsWith(staticRoot + path.sep)) { res.writeHead(404); return res.end(); }
        const data = await fs.promises.readFile(file);
        res.writeHead(200, { 'content-type': mime[path.extname(file)] || 'application/octet-stream' });
        res.end(data);
    } catch { try { if (!res.headersSent) res.writeHead(404); res.end(); } catch { } }
});
const freePort = () => new Promise((resolve, reject) => {
    const probe = net.createServer();
    probe.once('error', reject);
    probe.listen(0, '127.0.0.1', () => { const { port } = probe.address(); probe.close(() => resolve(port)); });
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const port = server.address().port;
const cdpPort = await freePort();
const profile = await fs.promises.mkdtemp(path.join(os.tmpdir(), 'alexish-updates-ui-'));
const candidates = [process.env.ALEXISH_TEST_BROWSER,
    'C:/Program Files/BraveSoftware/Brave-Browser/Application/brave.exe',
    'C:/Program Files/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files/Google/Chrome/Application/chrome.exe'].filter(Boolean);
const browserPath = candidates.find(candidate => fs.existsSync(candidate));
assert.ok(browserPath, 'Set ALEXISH_TEST_BROWSER to an installed Chromium-based browser');
const browser = spawn(browserPath, ['--headless=new', '--disable-gpu', '--no-first-run', '--disable-extensions',
    '--disable-background-networking', '--disable-component-update', '--remote-debugging-port=' + cdpPort,
    '--user-data-dir=' + profile, '--window-size=1400,950', 'about:blank'], { stdio: 'ignore', windowsHide: true });
let socket;
let passed = 0;
const check = (value, name) => { assert.ok(value, name); passed++; console.log('PASS ' + name); };
try {
    let target;
    for (let attempt = 0; attempt < 120; attempt++) {
        try {
            const list = await (await fetch('http://127.0.0.1:' + cdpPort + '/json/list')).json();
            target = list.find(item => item.type === 'page');
            if (target) break;
        } catch { }
        await wait(150);
    }
    assert.ok(target, 'headless Chromium did not expose a debugging target');
    socket = new WebSocket(target.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => {
        socket.addEventListener('open', resolve, { once: true });
        socket.addEventListener('error', reject, { once: true });
    });
    let sequence = 0;
    const pending = new Map();
    const pageErrors = [];
    socket.addEventListener('message', event => {
        const message = JSON.parse(typeof event.data === 'string' ? event.data : Buffer.from(event.data).toString());
        if (message.id && pending.has(message.id)) {
            const item = pending.get(message.id); pending.delete(message.id);
            message.error ? item.reject(new Error(message.error.message)) : item.resolve(message.result);
        } else if (message.method === 'Runtime.exceptionThrown') {
            pageErrors.push(message.params.exceptionDetails.exception?.description || message.params.exceptionDetails.text || 'exception');
        }
    });
    const send = (method, params = {}) => new Promise((resolve, reject) => {
        const id = ++sequence; pending.set(id, { resolve, reject });
        socket.send(JSON.stringify({ id, method, params }));
    });
    const evaluate = async expression => {
        const result = await send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
        if (result.exceptionDetails) throw new Error(result.exceptionDetails.exception?.description || result.exceptionDetails.text);
        return result.result.value;
    };
    const until = async (expression, ms = 6000) => {
        const started = Date.now();
        while (Date.now() - started < ms) {
            if (await evaluate(expression)) return;
            await wait(60);
        }
        assert.fail('Timed out waiting for: ' + expression + ' pageErrors=' + JSON.stringify(pageErrors));
    };
    await send('Runtime.enable'); await send('Page.enable');
    await send('Page.navigate', { url: 'http://127.0.0.1:' + port + '/' });
    await until('window.__ready === true');
    await until(`document.querySelector('.update-checks h3')?.textContent === ${JSON.stringify(titles.ru)}`);

    // Every language is selected only through document.documentElement.lang.
    for (const [language, title] of Object.entries(titles)) {
        await evaluate(`document.documentElement.lang = ${JSON.stringify(language)}; window.__panel.refresh()`);
        await until(`document.querySelector('.update-checks h3')?.textContent === ${JSON.stringify(title)}`);
        const view = await evaluate(`({ title: document.querySelector('.update-checks h3')?.textContent,
            dir: document.documentElement.dir, panelDir: document.querySelector('.update-checks')?.getAttribute('dir'),
            networkDisabled: document.querySelector('input[name=updateNetworkEnabled]')?.disabled,
            networkText: document.querySelector('.update-network-hint')?.textContent })`);
        check(view.title === title, `язык ${language}: заголовок взят из изолированного модуля`);
        check(view.dir === (language === 'ar' ? 'rtl' : 'ltr') && view.panelDir === view.dir,
            `язык ${language}: направление ${language === 'ar' ? 'RTL' : 'LTR'}`);
        check(view.networkDisabled === true && view.networkText.length > 20,
            `язык ${language}: отключённый сетевой канал и его ограничение видны`);
    }

    // Unknown language falls back to English; regional tags map to requested locales.
    for (const [language, title] of [['zz-ZZ', titles.en], ['es-MX', titles.es], ['pt-PT', titles['pt-BR']], ['fr-CA', titles.fr]]) {
        await evaluate(`document.documentElement.lang = ${JSON.stringify(language)}; window.__panel.refresh()`);
        await until(`document.querySelector('.update-checks h3')?.textContent === ${JSON.stringify(title)}`);
        check(true, `языковой тег ${language} выбирает ${title}`);
    }

    // Russian interaction: first explicit check asks for a folder and remembers it.
    await evaluate(`document.documentElement.lang = 'ru'; window.__panel.refresh()`);
    await until(`document.querySelector('.update-check-now')?.textContent === 'Проверить обновления в папке'`);
    check(await evaluate(`document.querySelector('.update-folder-line')?.textContent.includes('Папка ещё не выбрана')`),
        'до первой проверки папка не выбрана');
    check(await evaluate(`document.querySelector('input[name=updateNetworkEnabled]')?.disabled === true`),
        'сетевой канал нельзя включить без опубликованного источника и доверенного сертификата');
    await evaluate(`document.querySelector('.update-check-now').click()`);
    await until(`document.querySelector('.update-check-result')?.textContent === 'Найден установщик новой версии 9.1.0.'`);
    const first = await evaluate(`({ state: window.__state, folder: document.querySelector('.update-folder-line')?.textContent,
        button: document.querySelector('.update-check-now')?.textContent })`);
    check(first.state.settings.directory === 'C:\\Synthetic\\Installers' && first.state.browse.length === 1 &&
        first.state.browse[0].purpose === 'installers' && first.state.calls.some(call => call.route === '/workspace/updates/check' &&
            call.body.directory === 'C:\\Synthetic\\Installers') && first.folder.includes('C:\\Synthetic\\Installers') &&
        first.button === 'Проверить обновления',
        'явная проверка выбирает папку, запоминает её и показывает понятный результат');
    await evaluate(`window.__state.nextStatus = 'current'; document.querySelector('.update-check-now').click()`);
    await until(`document.querySelector('.update-check-result')?.textContent === 'Последний установщик в папке — 0.8.2. Текущая версия такая же или новее.'`);
    check(await evaluate(`window.__state.browse.length === 1 &&
        window.__state.calls.filter(call => call.route === '/workspace/updates/check').length === 2 &&
        window.__state.calls.filter(call => call.route === '/workspace/updates/check').at(-1).body.directory === 'C:\\\\Synthetic\\\\Installers'`),
        'повторная проверка использует запомненную папку без диалога выбора');
    await evaluate(`window.__state.nextStatus = 'none'; document.querySelector('.update-check-now').click()`);
    await until(`document.querySelector('.update-check-result')?.textContent === 'В папке нет установщиков Alexish Archive.'`);
    check(true, 'пустая папка даёт отдельное понятное сообщение');

    // Voluntary schedule: off by default; saved only by explicit button click.
    check(await evaluate(`document.querySelector('input[name=updateCheckEnabled]').checked === false &&
        document.querySelector('input[name=updateCheckIntervalHours]').value === '24'`),
        'расписание по умолчанию выключено, интервал 24 часа');
    await evaluate(`(() => { const input=document.querySelector('input[name=updateCheckIntervalHours]');
        input.value='6'; input.dispatchEvent(new Event('input', { bubbles:true }));
        document.querySelector('input[name=updateCheckEnabled]').click();
        document.querySelector('.update-save-schedule').click(); })()`);
    await until(`document.querySelector('.update-schedule-status')?.textContent === 'Расписание сохранено.'`);
    const schedule = await evaluate(`({ state: window.__state.settings,
        puts: window.__state.calls.filter(call => call.route === '/workspace/updates/settings') })`);
    check(schedule.state.checkEnabled === true && schedule.state.intervalHours === 6 && schedule.puts.length === 1 &&
        schedule.puts[0].body.checkEnabled === true && schedule.puts[0].body.intervalHours === 6 &&
        schedule.puts[0].body.directory === 'C:\\Synthetic\\Installers' && schedule.puts[0].body.networkEnabled === false,
        'добровольное расписание и интервал сохраняются явной командой вместе с папкой');
    const putsBeforeInvalid = schedule.puts.length;
    await evaluate(`(() => { const input=document.querySelector('input[name=updateCheckIntervalHours]');
        input.value='0'; input.dispatchEvent(new Event('input', { bubbles:true }));
        document.querySelector('.update-save-schedule').click(); })()`);
    await until(`document.querySelector('.update-schedule-status')?.textContent === 'Укажи целый интервал от 1 до 720 часов.'`);
    check(await evaluate(`window.__state.calls.filter(call => call.route === '/workspace/updates/settings').length === ${putsBeforeInvalid}`),
        'недопустимый интервал отклоняется до сохранения');
    check(await evaluate(`!window.__state.calls.some(call => call.route.includes('/network'))`),
        'в интерфейсе не выполняется сетевых запросов обновлений');

    // English UI uses the same isolated module and remembered folder.
    await evaluate(`document.documentElement.lang = 'en'; window.__state.nextStatus = 'newer'; window.__panel.refresh()`);
    await until(`document.querySelector('.update-check-now')?.textContent === 'Check for updates'`);
    await evaluate(`document.querySelector('.update-check-now').click()`);
    await until(`document.querySelector('.update-check-result')?.textContent === 'Found an installer for the newer version 9.1.0.'`);
    check(await evaluate(`document.documentElement.dir === 'ltr' && !window.__guardError`),
        'английский резерв и результат работают без ошибок страницы');
    check(pageErrors.length === 0, 'в безоконном Chromium нет исключений страницы');
    console.log(`ALL ${passed} UPDATE UI CHECKS PASSED (browser was started only by this separate acceptance scenario)`);
} finally {
    try { socket?.close(); } catch { }
    try { browser.kill(); } catch { }
    await new Promise(resolve => server.close(resolve));
    await wait(300);
    try { await fs.promises.rm(profile, { recursive: true, force: true }); } catch { }
}
