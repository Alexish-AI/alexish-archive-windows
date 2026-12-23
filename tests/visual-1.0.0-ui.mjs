// Headless Chromium visual/layout regression for the 1.0.0 release.
// Uses the real web UI with a synthetic loopback API only: no archive, database,
// installed application, profile or external network is used. With --output it
// also saves anonymized PNG frames for manual review (never committed except
// the two public README showcase images chosen separately).
import http from 'node:http';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawn } from 'node:child_process';
import assert from 'node:assert/strict';
import { fileURLToPath, pathToFileURL } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const staticRoot = path.resolve(here, '../src/Archive/wwwroot');
const { LANGUAGES, resolveLanguage } = await import(pathToFileURL(path.join(staticRoot, 'locales/languages.js')).href);
const { catalogFor } = await import(pathToFileURL(path.join(staticRoot, 'locales/index.js')).href);
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const args = process.argv.slice(2);
const outputArg = args.indexOf('--output');
const outputDir = outputArg >= 0 ? path.resolve(args[outputArg + 1]) : null;
if (outputDir) fs.mkdirSync(outputDir, { recursive: true });
const mime = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8',
    '.svg': 'image/svg+xml', '.png': 'image/png', '.ico': 'image/x-icon', '.woff2': 'font/woff2', '.woff': 'font/woff',
    '.ttf': 'font/ttf', '.json': 'application/json' };
const sendJson = (res, value, status = 200) => {
    if (res.destroyed || res.writableEnded) return;
    res.writeHead(status, { 'content-type': 'application/json; charset=utf-8' });
    res.end(JSON.stringify(value));
};
const readBody = async req => { let body = ''; for await (const chunk of req) body += chunk; return body ? JSON.parse(body) : undefined; };
const clone = value => JSON.parse(JSON.stringify(value));
const NOW = '2026-05-06T09:30:00.000Z';

// Fictional, neutral sample conversations. They contain no real people,
// accounts, identifiers, URLs or tokens.
const ruChats = [
 ['Письмо клиенту о переносе встречи', 'ChatGPT', 'GPT-5', [
  ['user', 'Помоги написать короткое письмо клиенту: мы вынуждены перенести встречу с четверга на следующую неделю. Нужно вежливо предложить два варианта времени.'],
  ['assistant', 'Конечно. Черновик письма:\n\nЗдравствуйте, Анна!\n\nК сожалению, встреча в четверг не сможет состояться. Предлагаем перенести её на вторник, 12 мая, в 11:00 или на среду, 13 мая, в 15:00. Подскажите, пожалуйста, какой вариант вам удобнее.\n\nС уважением,\nкоманда проекта'],
  ['user', 'Сделай тон чуть теплее и добавь, что материалы вышлем заранее.'],
  ['assistant', 'Хорошо. Вот более тёплый вариант:\n\nЗдравствуйте, Анна!\n\nСпасибо за понимание. Нам очень жаль, что встреча в четверг не может пройти по плану. Можем перенести её на вторник, 12 мая, в 11:00 или на среду, 13 мая, в 15:00? Программу и все материалы пришлём заранее, чтобы у вас было время с ними познакомиться.\n\nС теплом,\nкоманда проекта']]],
 ['Поездка в Казань на выходные: план на два дня', 'Claude', 'Claude Sonnet', []],
 ['Домашний хлеб на закваске без сахара', 'ChatGPT', 'GPT-5', []],
 ['Как объяснить ребёнку дроби', 'Gemini', 'Gemini Pro', []],
 ['План обучения Python с нуля', 'DeepSeek', 'DeepSeek V3', []],
 ['Балконный сад: полив на время отпуска', 'Claude', 'Claude Sonnet', []],
 ['Подбор ноутбука для учёбы', 'ChatGPT', 'GPT-5', []],
 ['Почему небо голубое? Ответ для ребёнка', 'Gemini', 'Gemini Pro', []],
 ['Ремонт кухни с небольшим бюджетом', 'Grok', 'Grok 4', []],
 ['Английские фразы для поездки', 'ChatGPT', 'GPT-5', []],
 ['У фикуса желтеют листья', 'Claude', 'Claude Sonnet', []],
 ['Короткая тренировка без инвентаря', 'DeepSeek', 'DeepSeek V3', []],
 ['Разбор семейного фотоархива', 'ChatGPT', 'GPT-5', []],
 ['Что проверить перед продажей велосипеда', 'Gemini', 'Gemini Pro', []]
];
const enChats = [
 ['Moving our Thursday meeting to next week', 'ChatGPT', 'GPT-5', [
  ['user', 'Help me write a short email to a client. We need to move Thursday\u2019s meeting to next week and offer two alternative times.'],
  ['assistant', 'Here is a draft:\n\nHello Anna,\n\nUnfortunately, Thursday\u2019s meeting cannot go ahead as planned. Could we move it to Tuesday, 12 May, at 11:00 or Wednesday, 13 May, at 15:00? Please let us know which time works better for you.\n\nBest regards,\nProject team'],
  ['user', 'Could you make it a little warmer and mention that the materials will be shared beforehand?'],
  ['assistant', 'Of course. Here is a warmer version:\n\nHello Anna,\n\nThank you for your understanding. We are very sorry that Thursday\u2019s meeting cannot take place as planned. Could we move it to Tuesday, 12 May, at 11:00 or Wednesday, 13 May, at 15:00? We will send the agenda and all materials beforehand so that you have time to look through them.\n\nWarm regards,\nProject team']]],
 ['Weekend trip to Valencia: a two-day plan', 'Claude', 'Claude Sonnet', []],
 ['Sourdough bread with less sugar', 'ChatGPT', 'GPT-5', []],
 ['Explaining fractions to a ten-year-old', 'Gemini', 'Gemini Pro', []],
 ['A gentle plan for learning Python', 'DeepSeek', 'DeepSeek V3', []],
 ['Balcony garden: watering while away', 'Claude', 'Claude Sonnet', []],
 ['Choosing a laptop for university', 'ChatGPT', 'GPT-5', []],
 ['Why is the sky blue? An answer for a child', 'Gemini', 'Gemini Pro', []],
 ['Kitchen renovation on a modest budget', 'Grok', 'Grok 4', []],
 ['Everyday English phrases for a trip', 'ChatGPT', 'GPT-5', []],
 ['Ficus leaves are turning yellow', 'Claude', 'Claude Sonnet', []],
 ['Short workout without equipment', 'DeepSeek', 'DeepSeek V3', []],
 ['Sorting photos from a family archive', 'ChatGPT', 'GPT-5', []],
 ['What to check before selling a used bike', 'Gemini', 'Gemini Pro', []]
];
const ruIssue = { key: 'backup', severity: 'yellow', text: 'Резервная копия ещё не создавалась', cause: 'Резервное копирование ещё не настроено', action: 'Выберите папку для резервных копий', route: 'backup', count: 1, since: '2026-05-06T08:00:00Z', lastSeen: '2026-05-06T09:30:00Z' };
function buildFixture(language) {
    const defs = language === 'ru' ? ruChats : enChats;
    const base = Date.parse('2026-05-05T15:20:00.000Z');
    const chats = defs.map((def, index) => {
        const [title, source, model, dialog] = def;
        const at = new Date(base - index * 3600_000 * 19).toISOString();
        const messages = dialog.map(([role, text], number) => ({
            id: '00000000-0000-0000-0000-' + String(index + 1).padStart(4, '0') + String(number + 1).padStart(8, '0'),
            external_id: 'm' + (number + 1), role, text, length: text.length, version: 0, original_preview: null,
            bookmarked: false, time: new Date(Date.parse(at) + number * 65_000).toISOString(),
            source_time: new Date(Date.parse(at) + number * 65_000).toISOString(), received_at: NOW,
            parent_id: number ? '00000000-0000-0000-0000-' + String(index + 1).padStart(4, '0') + String(number).padStart(8, '0') : null,
            source_created_at: new Date(Date.parse(at) + number * 65_000).toISOString(), source_updated_at: null,
            exported_at: null, archive_added_at: NOW, archive_modified_at: null, attachments: [], missing: []
        }));
        const chat = { id: '11111111-1111-1111-1111-' + String(index + 1).padStart(12, '0'), title, original_title: title,
            source, model, hidden: false, model_access: false, category: null, title_version: 0, source_created_at: at,
            source_updated_at: at, exported_at: null, archive_added_at: NOW, archive_modified_at: null,
            linked_message_time: null, event_count: 0 };
        const item = { entity: 'chat', type: 'chat', id: chat.id, name: title, source, model, archived: false,
            parentArchived: false, added: NOW, changed: at, sourceCreatedAt: at, sourceUpdatedAt: at, exportedAt: null,
            archiveAddedAt: NOW, archiveModifiedAt: null, linkedMessageTime: null,
            lastMessageAt: new Date(Date.parse(at) + Math.max(0, dialog.length - 1) * 65_000).toISOString(), firstMessageAt: at,
            size: null, mime: null, format: null, relevance: null, projects: [], libraries: [] };
        return { chat, messages, item };
    });
    return { chats, sources: [...new Set(defs.map(def => def[1]))], models: [...new Set(defs.map(def => def[2]))] };
}
const state = { language: 'ru', journal: false, empty: false, requests: [] };
let fixture = buildFixture('ru');
const preferences = { general: { start: 'search', theme: 'light' },
    'chats.list': { order: ['name', 'date'], visible: ['name', 'date'], widths: {}, sort: 'date', desc: true, date: 'short',
        bytes: 'auto', chatDate: 'lastMessage', chatDateVersion: 2, mode: 'list' } };
const server = http.createServer(async (req, res) => {
    try {
        const url = new URL(req.url, 'http://127.0.0.1');
        const p = url.pathname;
        if (p.startsWith('/api/')) state.requests.push({ method: req.method, pathname: p });
        if (p === '/api/language' && req.method === 'GET') {
            if (state.language === 'ru' || state.language === 'en') return sendJson(res, { language: state.language });
            const resolved = resolveLanguage(state.language);
            return sendJson(res, { language: resolved.selected, effective: resolved.effective, direction: resolved.direction, supported: resolved.supported });
        }
        if (p === '/api/language' && req.method === 'PUT') { state.language = (await readBody(req)).language; res.writeHead(204); return res.end(); }
        if (p === '/api/workspace/preferences' && req.method === 'GET') return sendJson(res, preferences);
        if (p.startsWith('/api/workspace/preferences/') && req.method === 'PUT') { await readBody(req); res.writeHead(204); return res.end(); }
        if (p === '/api/workspace/facets') return sendJson(res, { sources: fixture.sources, models: fixture.models, formats: ['md', 'pdf', 'docx'], projects: [], importStamp: 1 });
        if (p === '/api/workspace/projects/options' && req.method === 'GET') return sendJson(res, []);
        const issue = clone(ruIssue);
        if (p === '/api/status') return sendJson(res, { state: { color: state.journal ? 'yellow' : 'green', lastSave: NOW, issues: state.journal ? [issue] : [] },
            setupComplete: true, codexRoot: '', suggestedCodexRoot: null, backupDirectory: '', backupIntervalHours: 24,
            backupRetentionDays: 30, collectionPaused: false, openOnStartup: false, notifyProblems: true, notifyBackups: true,
            autostart: false, extensionOrigins: [], version: '1.0.0' });
        if (p === '/api/viewer-browsers') return sendJson(res, { selectedId: null, browsers: [] });
        if (p === '/api/workspace/operation-feed') return sendJson(res, { serverTime: NOW, active: [], recent: [] });
        if (p === '/api/workspace/journal') return sendJson(res, { active: state.journal ? [issue] : [], health: { color: state.journal ? 'yellow' : 'green', issues: state.journal ? [issue] : [] }, entries: [] });
        if (p === '/api/workspace/diagnostics/history') return sendJson(res, []);
        if (p === '/api/workspace/about') return sendJson(res, { version: '1.0.0', build: 'synthetic', notes: '' });
        if (p === '/api/workspace/items' && req.method === 'POST') {
            const body = await readBody(req);
            if (body?.section === 'search' || state.empty) return sendJson(res, { items: [], total: 0 });
            return sendJson(res, { items: fixture.chats.map(chat => chat.item), total: fixture.chats.length });
        }
        const chatMatch = p.match(/^\/api\/workspace\/chats\/([0-9-]+)$/);
        if (chatMatch) {
            const found = fixture.chats.find(entry => entry.chat.id === chatMatch[1]);
            if (!found) return sendJson(res, { error: 'not found' }, 404);
            return sendJson(res, { chat: found.chat, messages: found.messages, offset: 0, total: found.messages.length, limit: 40 });
        }
        if (p.startsWith('/api/workspace/chats/') && p.endsWith('/branches')) return sendJson(res, { nodes: {} });
        if (p.startsWith('/api/workspace/chats/') && p.endsWith('/position')) { if (req.method === 'GET') return sendJson(res, null); res.writeHead(204); return res.end(); }
        if (p.startsWith('/api/')) return sendJson(res, {});
        const file = p === '/' ? '/index.html' : p;
        const full = path.resolve(staticRoot, '.' + file);
        if (!full.startsWith(staticRoot + path.sep) && full !== staticRoot) { res.writeHead(404); return res.end(); }
        let data; try { data = await fs.promises.readFile(full); } catch { res.writeHead(404); return res.end(); }
        res.writeHead(200, { 'content-type': mime[path.extname(full)] || 'application/octet-stream' }); res.end(data);
    } catch (error) { try { if (!res.headersSent) res.writeHead(500); res.end(String(error)); } catch { } }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const port = server.address().port;
const profile = await fs.promises.mkdtemp(path.join(os.tmpdir(), 'alexish-visual-ui-'));
const candidates = [process.env.ALEXISH_TEST_BROWSER, 'C:/Program Files/BraveSoftware/Brave-Browser/Application/brave.exe',
    'C:/Program Files/Microsoft/Edge/Application/msedge.exe', 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files/Google/Chrome/Application/chrome.exe'].filter(Boolean);
const browserPath = candidates.find(candidate => fs.existsSync(candidate));
assert.ok(browserPath, 'Set ALEXISH_TEST_BROWSER to an installed Chromium-based browser');
const cdpPort = 19970 + Math.floor(Math.random() * 400);
const browser = spawn(browserPath, ['--headless=new', '--disable-gpu', '--no-first-run', '--disable-extensions', '--no-default-browser-check',
    '--disable-background-networking', '--remote-debugging-port=' + cdpPort, '--user-data-dir=' + profile, '--window-size=1440,900', 'about:blank'], { stdio: 'ignore' });
let socket; let failures = 0; const measurements = [];
try {
    let target;
    for (let i = 0; i < 160; i++) {
        try { const list = await (await fetch(`http://127.0.0.1:${cdpPort}/json/list`)).json(); target = list.find(item => item.type === 'page'); if (target) break; } catch { }
        await wait(150);
    }
    assert.ok(target, 'headless browser did not open a debugging target');
    socket = new WebSocket(target.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => { socket.addEventListener('open', resolve, { once: true }); socket.addEventListener('error', reject, { once: true }); });
    let sequence = 0; const pending = new Map(); const pageErrors = []; const logErrors = [];
    socket.addEventListener('message', event => {
        const message = JSON.parse(typeof event.data === 'string' ? event.data : Buffer.from(event.data).toString());
        if (message.id && pending.has(message.id)) {
            const item = pending.get(message.id); pending.delete(message.id);
            message.error ? item.reject(new Error(message.error.message)) : item.resolve(message.result);
        } else if (message.method === 'Runtime.exceptionThrown') pageErrors.push(message.params.exceptionDetails.text || 'exception');
        else if (message.method === 'Runtime.consoleAPICalled' && message.params.type === 'error') logErrors.push('console.error');
        else if (message.method === 'Network.requestWillBeSent') {
            const uri = message.params.request.url;
            if (!uri.startsWith(`http://127.0.0.1:${port}/`) && !uri.startsWith('data:') && !uri.startsWith('blob:') && !uri.startsWith('about:')) logErrors.push('external request: ' + uri.slice(0, 80));
        }
    });
    const send = (method, params = {}) => new Promise((resolve, reject) => { const id = ++sequence; pending.set(id, { resolve, reject }); socket.send(JSON.stringify({ id, method, params })); });
    const evaluate = async expression => {
        const result = await send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
        if (result.exceptionDetails) throw new Error(result.exceptionDetails.text + ' ' + (result.exceptionDetails.exception?.description || ''));
        return result.result.value;
    };
    const until = async (expression, ms = 10000) => {
        const started = Date.now();
        while (Date.now() - started < ms) {
            try { if (await evaluate(expression)) return; } catch { /* navigation replaces the execution context */ }
            await wait(120);
        }
        assert.fail('timed out waiting for: ' + expression);
    };
    const viewport = (width, height) => send('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile: false });
    const shot = async name => {
        if (!outputDir) return;
        const result = await send('Page.captureScreenshot', { format: 'png', captureBeyondViewport: false });
        await fs.promises.writeFile(path.join(outputDir, name + '.png'), Buffer.from(result.data, 'base64'));
    };
    const navigate = async query => {
        await send('Page.navigate', { url: `http://127.0.0.1:${port}/${query}` });
        await wait(200);
        await until(`document.readyState==='complete' && !!document.querySelector('#primary-navigation button[data-section="settings"]') && !!document.querySelector('#global-status')`);
    };
    const openChats = async () => {
        await navigate('?section=settings');
        await evaluate(`document.querySelector('#primary-navigation button[data-section="chats"]').click()`);
        await until(`document.documentElement.dataset.section==='chats' && document.querySelectorAll('.view-chats .row-name').length>=14`);
    };
    const pass = (name, data) => { failures = 0; measurements.push({ name, ...data }); console.log('PASS ' + name + ' ' + JSON.stringify(data)); };
    await send('Runtime.enable'); await send('Page.enable'); await send('Network.enable');
    await send('Emulation.setTimezoneOverride', { timezoneId: 'UTC' });
    const layout = () => evaluate(`(() => { const doc=document.documentElement, vw=window.innerWidth;
        const visible=el=>el.getClientRects().length>0;
        const nav=[...document.querySelectorAll('#primary-navigation button')].filter(visible).map(el=>{const r=el.getBoundingClientRect(); return {left:r.left,right:r.right,top:r.top,bottom:r.bottom};});
        const badNav=nav.filter(r=>r.left < -1 || r.right > vw + 1 || r.top < -1 || r.bottom > window.innerHeight + 1).length;
        const box=selector=>{const el=document.querySelector(selector); if(!el||!visible(el)) return null; const r=el.getBoundingClientRect(); return {left:Math.round(r.left),right:Math.round(r.right),width:Math.round(r.width),height:Math.round(r.height),text:(el.textContent||'').trim().slice(0,50)};};
        const navRect=document.querySelector('#primary-navigation').getBoundingClientRect(); const mainRect=document.querySelector('.workspace-main').getBoundingClientRect();
        return { lang:doc.lang, dir:doc.dir, section:doc.dataset.section, innerWidth:vw, innerHeight:window.innerHeight,
            overflow:doc.scrollWidth-vw, badNav, navOnRight:navRect.left>mainRect.left,
            navWidth:Math.round(navRect.width), mainWidth:Math.round(mainRect.width),
            title:box('.chat-heading .preview-heading, .chat-heading'),
            rows:document.querySelectorAll('.view-chats .row-name').length,
            messages:document.querySelectorAll('.chat-preview .chat-message').length,
            helpTopics:document.querySelectorAll('.help-view .help-topic, .help-topic').length,
            journal:(()=>{const el=document.querySelector('.settings-journal'); if(!el) return null; const r=el.getBoundingClientRect();
                return {width:Math.round(r.width), height:Math.round(r.height), entries:el.querySelectorAll('.journal-entry').length,
                    heading:(el.querySelector('h2')?.textContent||'').trim().slice(0,60),
                    description:(el.querySelector('.active-problems .journal-description')?.textContent||'').trim(),
                    descriptionHidden:!!el.querySelector('.active-problems .journal-description')?.hidden,
                    originalHidden:!!el.querySelector('.active-problems .journal-original')?.hidden,
                    originalSummary:(el.querySelector('.active-problems .journal-original summary')?.textContent||'').trim(),
                    originalText:(el.querySelector('.active-problems .journal-original-text')?.textContent||'').trim(),
                    originalDir:el.querySelector('.active-problems .journal-original-text')?.getAttribute('dir')||''};})(),
            picker:!!document.querySelector('#settings-form select'),
            banner:(document.querySelector('.settings-banner h1')?.textContent||'').trim(),
            undefinedText:(document.body.innerText||'').includes('undefined'),
            dateInfo:(()=>{const sc=document.querySelector('.view-chats .object-list-scroll');
                const th=document.querySelector('.view-chats thead th[data-column="date"]');
                const td=document.querySelector('.view-chats tbody tr td:nth-child(2)');
                const firstTh=document.querySelector('.view-chats thead th[data-column="name"]');
                if(!sc||!th||!td||!firstTh) return null; const sr=sc.getBoundingClientRect(), tr=th.getBoundingClientRect();
                return {scrollable:sc.scrollWidth>sc.clientWidth+1, scrollWidth:sc.scrollWidth, clientWidth:sc.clientWidth,
                    dateWidth:Math.round(tr.width), dateInside:tr.left>=sr.left-1 && tr.right<=sr.right+1,
                    dateComplete:td.scrollWidth<=td.clientWidth+1, dateText:(td.textContent||'').trim(), firstWidth:Math.round(firstTh.getBoundingClientRect().width)};})(),
            bodyHasHorizontalScroll:document.body.scrollWidth>vw+1 }; })()`);
    for (const language of LANGUAGES) {
        const code = language.code;
        fixture = buildFixture(code);
        state.language = code; state.journal = false; state.empty = true;
        await viewport(1440, 900);
        // 1. First launch of a fresh archive: the start page is the empty search.
        await navigate('?section=search');
        await until(`document.documentElement.dataset.section==='search' && document.readyState==='complete'`);
        await wait(350);
        let m = await layout();
        assert.equal(m.lang, code); assert.equal(m.dir, language.dir); assert.ok(m.overflow <= 1, 'first-run overflow ' + m.overflow);
        assert.equal(m.badNav, 0, 'navigation fits in first-run ' + code);
        assert.equal(m.navOnRight, code === 'ar', 'navigation side in ' + code);
        assert.equal(m.undefinedText, false, 'no undefined text in first-run ' + code);
        const first = await evaluate(`(()=>{const btn=document.querySelector('.empty-search-import'); if(!btn) return {button:false};
            const r=btn.getBoundingClientRect(); return {button:true,text:(btn.textContent||'').trim(),
                visible:btn.getClientRects().length>0 && r.width>0 && r.height>0,
                inside:r.left>=0 && r.right<=window.innerWidth && r.top>=0 && r.bottom<=window.innerHeight};})()`);
        assert.equal(first.button, true, 'empty archive offers the import-settings action in ' + code);
        assert.equal(first.text, catalogFor(code).strings.importSettings, 'localized empty-search action in ' + code);
        assert.ok(first.visible && first.inside, 'empty-search action is visible inside the viewport in ' + code + ': ' + JSON.stringify(first));
        await shot(code + '-first');
        pass('first-run ' + code, { overflow: m.overflow, badNav: m.badNav, dir: m.dir, action: first.text });
        if (code === 'ru' || code === 'en') {
            await evaluate(`document.querySelector('.empty-search-import').click()`);
            await until(`document.documentElement.dataset.section==='settings' && !!document.querySelector('#settings-import-form') && document.querySelector('#settings-import-form').getClientRects().length>0`);
            const opened = await evaluate(`(()=>{const form=document.querySelector('#settings-import-form'); const r=form.getBoundingClientRect();
                return {section:document.documentElement.dataset.section, visible:r.width>0&&r.height>0&&r.top<window.innerHeight&&r.bottom>0};})()`);
            assert.deepEqual(opened, { section: 'settings', visible: true }, 'empty-search action opens the import settings form in ' + code);
            await shot(code + '-first-import-settings');
            pass('empty-search action opens import settings ' + code, opened);
            // An explicit query with no results keeps the old "no match" text and no action button.
            state.empty = false;
            await navigate('?section=search');
            await until(`!!document.querySelector('.view-search .empty-search-import')`);
            await evaluate(`(()=>{const input=document.querySelector('.view-search .search-form input[type="search"]');
                input.value='zzzz'; input.dispatchEvent(new Event('input',{bubbles:true}));
                document.querySelector('.view-search .search-form').requestSubmit();})()`);
            await until(`!!document.querySelector('.view-search .empty-list') && (document.querySelector('.view-search .empty-list').textContent||'').trim().length>0 && !document.querySelector('.view-search .empty-search-import')`);
            const noMatch = await evaluate(`({text:(document.querySelector('.view-search .empty-list')?.textContent||'').trim(), button:!!document.querySelector('.view-search .empty-search-import')})`);
            assert.equal(noMatch.button, false, 'explicit query does not show the import action in ' + code);
            assert.ok(noMatch.text.endsWith(catalogFor(code).strings.noMatch), 'explicit query keeps localized no-match text in ' + code + ': ' + noMatch.text);
            await shot(code + '-search-nomatch');
            pass('explicit zero-result query keeps noMatch ' + code, noMatch);
        }
        // 2. Chats: realistic list and an open conversation in the reader.
        state.empty = false;
        await openChats();
        await evaluate(`document.querySelector('.view-chats .row-name').click()`);
        await until(`document.querySelectorAll('.chat-preview .chat-message').length>=4`);
        await wait(250);
        m = await layout();
        assert.ok(m.rows >= 14, 'chats rows ' + code + ': ' + m.rows);
        assert.ok(m.messages >= 4, 'chat messages ' + code + ': ' + m.messages);
        assert.ok(m.overflow <= 1, 'chats overflow ' + code + ': ' + m.overflow);
        assert.ok(m.title && m.title.text.length > 0, 'chat title visible in ' + code);
        assert.equal(m.badNav, 0, 'navigation fits in chats ' + code);
        assert.equal(m.navOnRight, code === 'ar', 'navigation side in chats ' + code);
        assert.equal(m.undefinedText, false, 'no undefined text in chats ' + code);
        await shot(code + '-chats');
        pass('chats ' + code, { overflow: m.overflow, rows: m.rows, messages: m.messages, titleWidth: m.title.width, navWidth: m.navWidth, mainWidth: m.mainWidth });
        // 3. Settings with the persistent journal panel.
        state.journal = true;
        await navigate('?section=settings');
        await until(`document.documentElement.dataset.section==='settings' && !!document.querySelector('.settings-journal h2')`);
        await evaluate(`document.dispatchEvent(new Event('visibilitychange'))`);
        await until(`!!document.querySelector('.settings-journal .active-problems .journal-entry')`);
        await wait(200);
        m = await layout();
        assert.ok(m.picker, 'language picker in settings ' + code);
        assert.ok(m.journal && m.journal.width > 150 && m.journal.entries > 0 && m.journal.heading.length > 0, 'journal visible in ' + code + ': ' + JSON.stringify(m.journal));
        assert.equal(m.banner, catalogFor(code).sections.settings, 'settings banner heading in ' + code + ': ' + m.banner);
        assert.equal(m.undefinedText, false, 'no undefined text in settings ' + code);
        const catalog = catalogFor(code);
        if (code === 'ru') {
            assert.ok(m.journal.description.length > 0 && !m.journal.descriptionHidden && m.journal.description === ruIssue.text, 'Russian interface keeps the server description');
            assert.equal(m.journal.originalHidden, true, 'Russian interface does not duplicate the original record');
        } else {
            assert.equal(m.journal.descriptionHidden, false, 'localized main description stays visible: ' + JSON.stringify(m.journal));
            assert.equal(m.journal.description, catalog.journalFallback.backup[0], 'localized main description in ' + code);
            assert.equal(m.journal.originalHidden, false, 'original record is available in ' + code);
            assert.equal(m.journal.originalSummary, catalog.strings.originalRecord, 'translated summary label in ' + code);
            assert.equal(m.journal.originalText, ruIssue.text, 'original server text is preserved in ' + code);
            assert.equal(m.journal.originalDir, 'auto', 'original text direction is automatic');
        }
        assert.ok(m.overflow <= 1, 'settings overflow ' + code + ': ' + m.overflow);
        assert.equal(m.badNav, 0, 'navigation fits in settings ' + code);
        await shot(code + '-settings');
        pass('settings ' + code, { overflow: m.overflow, journalWidth: m.journal.width, navWidth: m.navWidth, mainWidth: m.mainWidth, banner: m.banner });
        if (code !== 'ru') {
            const openedOriginal = await evaluate(`(()=>{const d=document.querySelector('.settings-journal .active-problems .journal-original'); d.open=true;
                const p=d.querySelector('.journal-original-text'); const r=p.getBoundingClientRect();
                return {open:d.open, text:p.textContent, dir:p.getAttribute('dir'), summary:d.querySelector('summary').textContent,
                    visible:p.getClientRects().length>0 && r.width>0 && r.height>0};})()`);
            assert.deepEqual(openedOriginal, { open: true, text: ruIssue.text, dir: 'auto', summary: catalog.strings.originalRecord, visible: true },
                'expanded original record in ' + code);
            await shot(code + '-settings-original');
            if (code === 'de') {
                const kept = await evaluate(`(async()=>{const p=document.querySelector('.settings-journal .active-problems .journal-original-text');
                    const range=document.createRange(); range.selectNodeContents(p); const sel=getSelection(); sel.removeAllRanges(); sel.addRange(range);
                    document.dispatchEvent(new Event('visibilitychange')); await new Promise(r=>setTimeout(r,500));
                    const d=p.closest('details'); return {selected:getSelection().toString(), open:d.open, text:p.textContent, sameNode:p.isConnected};})()`);
                assert.deepEqual(kept, { selected: ruIssue.text, open: true, text: ruIssue.text, sameNode: true }, 'selection and original record survive polling');
                pass('original record selection survives polling de', { selectedLength: kept.selected.length });
                await evaluate(`getSelection().removeAllRanges()`);
            }
            pass('original record expands ' + code, { summary: openedOriginal.summary });
        }
        // 4. Offline help opened from the section navigation.
        state.journal = false;
        await evaluate(`document.querySelector('#primary-navigation button[data-section="help"]').click()`);
        await until(`document.documentElement.dataset.section==='help' && !!document.querySelector('.help-view')`);
        await wait(250);
        m = await layout();
        assert.ok(m.helpTopics >= 1 || (await evaluate(`!!document.querySelector('.help-view')`)), 'help visible in ' + code);
        assert.ok(m.overflow <= 1, 'help overflow ' + code + ': ' + m.overflow);
        assert.equal(m.undefinedText, false, 'no undefined text in help ' + code);
        await shot(code + '-help');
        pass('help ' + code, { overflow: m.overflow, dir: m.dir });
        // 5. Narrow window: navigation, chat list and reader still fit.
        await viewport(920, 760);
        await openChats();
        await evaluate(`document.querySelector('.view-chats .row-name').click()`);
        await until(`document.querySelectorAll('.chat-preview .chat-message').length>=4`);
        await wait(250);
        m = await layout();
        assert.ok(m.overflow <= 1, 'narrow overflow ' + code + ': ' + m.overflow);
        assert.equal(m.badNav, 0, 'navigation fits narrow ' + code);
        assert.ok(m.title && m.title.width > 40, 'title readable narrow ' + code + ': ' + JSON.stringify(m.title));
        assert.ok(m.messages >= 4, 'messages visible narrow ' + code);
        assert.equal(m.undefinedText, false, 'no undefined text narrow ' + code);
        assert.ok(m.dateInfo && m.dateInfo.dateComplete && m.dateInfo.dateInside,
            'default chat columns keep the date readable in narrow ' + code + ': ' + JSON.stringify(m.dateInfo));
        await shot(code + '-narrow');
        pass('narrow ' + code, { overflow: m.overflow, navWidth: m.navWidth, mainWidth: m.mainWidth, titleWidth: m.title.width, date: m.dateInfo });
        if (code === 'ru') {
            for (const dateMode of ['date', 'iso']) {
                preferences['chats.list'].date = dateMode;
                await openChats();
                await evaluate(`document.querySelector('.view-chats .row-name').click()`);
                await until(`document.querySelectorAll('.chat-preview .chat-message').length>=4`);
                await wait(150);
                const modeLayout = await layout();
                assert.ok(modeLayout.dateInfo && modeLayout.dateInfo.dateComplete && modeLayout.dateInfo.dateInside,
                    'narrow default columns keep the ' + dateMode + ' date readable: ' + JSON.stringify(modeLayout.dateInfo));
                pass('narrow date format ' + dateMode + ' ru', modeLayout.dateInfo);
            }
            preferences['chats.list'].date = 'short';
        }
        if (code === 'ru') {
            await openChats();
            const beforeResize = await layout();
            await evaluate(`(()=>{const h=document.querySelector('.view-chats thead th[data-column="name"] .column-resizer');
                for(let i=0;i<6;i++) h.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowRight',bubbles:true}));})()`);
            await wait(200);
            const resized = await layout();
            assert.ok(resized.dateInfo.firstWidth > beforeResize.dateInfo.firstWidth + 40, 'manual keyboard column resize widens the name column: ' + beforeResize.dateInfo.firstWidth + ' -> ' + resized.dateInfo.firstWidth);
            assert.ok(resized.dateInfo.scrollable, 'manual widening keeps horizontal scrolling available: ' + JSON.stringify(resized.dateInfo));
            pass('manual column resize remains available ru', { before: beforeResize.dateInfo.firstWidth, after: resized.dateInfo.firstWidth, scrollable: resized.dateInfo.scrollable });
            await openChats(); // fresh page: this synthetic server ignores preference writes
        }
        await viewport(1440, 900);
    }
    assert.deepEqual(pageErrors, [], 'no uncaught page errors');
    assert.deepEqual(logErrors, [], 'no console/external request errors');
    if (outputDir) await fs.promises.writeFile(path.join(outputDir, 'measurements.json'), JSON.stringify(measurements, null, 1));
    console.log('ALL VISUAL UI CHECKS PASSED: ' + measurements.length);
} finally {
    try { socket?.close(); } catch { }
    try { browser.kill(); } catch { }
    await new Promise(resolve => server.close(resolve));
    try { await wait(300); fs.rmSync(profile, { recursive: true, force: true }); } catch { }
}
