// AA-090-locale headless Chromium regression against a synthetic API.
// Covers: ten-language picker with autonyms, switching + reload persistence,
// legacy ru-RU/en-US values, unknown fallback with preserved selection, RTL
// readability (Arabic), number/date formatting, journal/operations/settings
// labels, chat preview, legacy dialog translation and user text preservation.
// No real archive, PostgreSQL, installed app, profile or personal data is used.
import http from 'node:http';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawn } from 'node:child_process';
import assert from 'node:assert/strict';
import { fileURLToPath, pathToFileURL } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const staticRoot = path.resolve(here, '../src/Archive/wwwroot');
const { LANGUAGES, canonicalLanguage, resolveLanguage } = await import(pathToFileURL(path.join(staticRoot, 'locales/languages.js')).href);
const { catalogFor } = await import(pathToFileURL(path.join(staticRoot, 'locales/index.js')).href);
const mime = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8',
    '.svg': 'image/svg+xml', '.png': 'image/png', '.ico': 'image/x-icon', '.woff2': 'font/woff2', '.woff': 'font/woff', '.ttf': 'font/ttf', '.json': 'application/json' };
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const clone = value => JSON.parse(JSON.stringify(value));
const CHAT_A = '11111111-1111-1111-1111-111111111111';
const FILE_A = '44444444-4444-4444-4444-444444444444';
const userTitle = 'Синтетический <b>заголовок</b> & «цитата»';
const userMessage = 'Синтетическое сообщение пользователя: привет, мир & проверка.';
const syntheticIssue = { key: 'backup', severity: 'yellow', text: 'Synthetic backup issue from server', cause: 'Серверная причина на русском', action: 'Серверное действие на русском', route: 'backup', count: 2, since: '2026-01-21T12:00:00Z', lastSeen: '2026-01-21T12:30:00Z' };
const syntheticEntry = { id: 7, kind: 'health', severity: 'yellow', title: 'Synthetic server health title', detail: '', data: { key: 'request' }, cause: null, action: null, route: null, time: '2026-01-21T12:25:00Z' };
const messages = [
    { id: '00000000-0000-0000-0000-000000000001', external_id: 'm1', role: 'user', text: userMessage, length: userMessage.length,
        version: 0, original_preview: null, bookmarked: false, time: '2026-01-21T12:24:04.042Z', source_time: '2026-01-21T12:24:04.042Z',
        received_at: '2026-12-13T23:55:38.949Z', parent_id: null, source_created_at: '2026-01-21T12:24:04.042Z', source_updated_at: null,
        exported_at: null, archive_added_at: '2026-12-13T23:55:38.949Z', archive_modified_at: null, attachments: [], missing: [] },
    { id: '00000000-0000-0000-0000-000000000002', external_id: 'm2', role: 'assistant', text: 'Synthetic assistant reply.', length: 27,
        version: 0, original_preview: null, bookmarked: false, time: '2026-01-21T12:25:04.042Z', source_time: '2026-01-21T12:25:04.042Z',
        received_at: '2026-12-13T23:55:38.949Z', parent_id: '00000000-0000-0000-0000-000000000001', source_created_at: '2026-01-21T12:25:04.042Z',
        source_updated_at: null, exported_at: null, archive_added_at: '2026-12-13T23:55:38.949Z', archive_modified_at: null,
        attachments: [], missing: [] }
];
const chat = { id: CHAT_A, title: userTitle, original_title: userTitle, source: 'ChatGPT', model: 'synthetic', hidden: false, model_access: false,
    category: null, title_version: 0, source_created_at: null, source_updated_at: '2026-01-21T12:31:30.237Z', exported_at: null,
    archive_added_at: '2026-12-13T23:55:38.949Z', archive_modified_at: null, linked_message_time: null, event_count: 0 };
const chatPage = () => ({ chat, messages, offset: 0, total: messages.length, limit: 40 });
const chatItem = { entity: 'chat', type: 'chat', id: CHAT_A, name: userTitle, source: 'ChatGPT', model: 'synthetic', archived: false,
    parentArchived: false, added: '2026-12-13T23:55:38.949Z', changed: '2026-12-14T00:00:00Z', sourceCreatedAt: null,
    sourceUpdatedAt: '2026-01-21T12:31:30.237Z', exportedAt: null, archiveAddedAt: '2026-12-13T23:55:38.949Z', archiveModifiedAt: null,
    linkedMessageTime: null, lastMessageAt: '2026-01-21T12:30:17.457Z', firstMessageAt: '2026-01-21T12:24:04.042Z', size: null,
    mime: null, format: null, relevance: null, projects: [], libraries: [] };
const fileItem = { entity: 'file', type: 'document', id: FILE_A, name: 'Synthetic note.md', source: 'Synthetic', model: null,
    chatId: null, chatName: null, archived: false, parentArchived: false, added: '2026-12-15T10:00:00Z', changed: '2026-12-15T10:00:00Z',
    archiveAddedAt: '2026-12-15T10:00:00Z', archiveModifiedAt: null, sourceCreatedAt: '2026-01-21T10:00:00Z', sourceUpdatedAt: null,
    exportedAt: null, size: 60, mime: 'text/markdown', format: 'md', projects: [], libraries: [] };
const state = {
    language: 'ru',
    legacyResponse: false,
    puts: [],
    preferences: {
        general: { start: 'settings', theme: 'light' },
        'chats.list': { order: ['name', 'date'], visible: ['name', 'date'], widths: {}, sort: 'date', desc: true, date: 'short',
            bytes: 'auto', chatDate: 'lastMessage', chatDateVersion: 2, mode: 'list' }
    },
    itemsBodies: []
};
const sendJson = (res, value, status = 200) => {
    if (res.destroyed || res.writableEnded) return;
    res.writeHead(status, { 'content-type': 'application/json; charset=utf-8' });
    res.end(JSON.stringify(value));
};
const readBody = async req => { let body = ''; for await (const chunk of req) body += chunk; return body ? JSON.parse(body) : undefined; };
const server = http.createServer(async (req, res) => {
    try {
        const url = new URL(req.url, 'http://127.0.0.1');
        const p = url.pathname;
        if (p === '/api/language' && req.method === 'GET') {
            // `legacyResponse` emulates an older server/cached client pair that
            // only knows the { language } shape; the new shape adds metadata.
            if (state.legacyResponse) return sendJson(res, { language: state.language });
            const resolved = resolveLanguage(state.language);
            return sendJson(res, { language: resolved.selected, effective: resolved.effective, direction: resolved.direction, supported: resolved.supported });
        }
        if (p === '/api/language' && req.method === 'PUT') {
            const body = await readBody(req);
            state.puts.push(clone(body));
            const canonical = canonicalLanguage(body?.language);
            if (!canonical) return sendJson(res, { error: 'Unsupported interface language.' }, 400);
            state.language = canonical;
            res.writeHead(204); return res.end();
        }
        if (p === '/api/workspace/preferences' && req.method === 'GET') return sendJson(res, state.preferences);
        if (p.startsWith('/api/workspace/preferences/') && req.method === 'PUT') {
            state.preferences[decodeURIComponent(p.slice('/api/workspace/preferences/'.length))] = await readBody(req);
            res.writeHead(204); return res.end();
        }
        if (p === '/api/workspace/facets') return sendJson(res, { sources: ['ChatGPT'], models: ['synthetic-model'], formats: ['md'], projects: [], importStamp: 1 });
        if (p === '/api/workspace/projects/options' && req.method === 'GET') return sendJson(res, []);
        if (p === '/api/status') return sendJson(res, { state: { color: 'yellow', lastSave: '2026-01-21T12:24:04.042Z',
            issues: [{ ...syntheticIssue, cause: null, action: null }] }, setupComplete: true, codexRoot: '', suggestedCodexRoot: null,
            backupDirectory: '', backupIntervalHours: 0, backupRetentionDays: 0, collectionPaused: false, openOnStartup: false,
            notifyProblems: true, notifyBackups: true, autostart: false, extensionOrigins: [], version: '0.9.0-test' });
        if (p === '/api/viewer-browsers') return sendJson(res, { selectedId: null, browsers: [] });
        if (p === '/api/workspace/operation-feed') return sendJson(res, { serverTime: new Date().toISOString(),
            active: [{ id: 'op-1', kind: 'backup', title: 'Server task title', subject: null, stage: 'copying', state: 'running',
                done: 5, total: 10, unit: 'bytes', percent: 50, perSecond: 1024, elapsedSeconds: 65, secondsRemaining: 30,
                estimatedCompletion: '2026-01-21T12:35:00Z', startedAt: '2026-01-21T12:30:00Z', canCancel: true, error: null }],
            recent: [] });
        if (p === '/api/workspace/journal') return sendJson(res, { active: [syntheticIssue], health: { color: 'yellow', issues: [syntheticIssue] }, entries: [syntheticEntry] });
        if (p === '/api/workspace/diagnostics/history') return sendJson(res, []);
        if (p === '/api/workspace/about') return sendJson(res, { version: '0.9.0-test', build: 'synthetic', notes: '' });
        if (p === '/api/workspace/items' && req.method === 'POST') {
            state.itemsBodies.push(await readBody(req));
            return sendJson(res, { items: [chatItem, fileItem], total: 2 });
        }
        if (p === '/api/workspace/chats/' + CHAT_A && ['GET', 'POST'].includes(req.method)) return sendJson(res, chatPage());
        if (p === '/api/workspace/chats/' + CHAT_A + '/branches') return sendJson(res, { nodes: {} });
        if (p.startsWith('/api/')) return sendJson(res, {});
        const file = p === '/' ? '/index.html' : p;
        const full = path.resolve(staticRoot, '.' + file);
        if (!full.startsWith(staticRoot + path.sep) && full !== staticRoot) { res.writeHead(404); return res.end(); }
        let data;
        try { data = await fs.promises.readFile(full); } catch { res.writeHead(404); return res.end(); }
        res.writeHead(200, { 'content-type': mime[path.extname(full)] || 'application/octet-stream' });
        res.end(data);
    } catch (error) { try { if (!res.headersSent) res.writeHead(500); res.end(String(error)); } catch { } }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const port = server.address().port;
const profile = await fs.promises.mkdtemp(path.join(os.tmpdir(), 'alexish-locale-ui-'));
const candidates = [process.env.ALEXISH_TEST_BROWSER, 'C:/Program Files/BraveSoftware/Brave-Browser/Application/brave.exe',
    'C:/Program Files/Microsoft/Edge/Application/msedge.exe', 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files/Google/Chrome/Application/chrome.exe'].filter(Boolean);
const browserPath = candidates.find(candidate => fs.existsSync(candidate));
assert.ok(browserPath, 'Set ALEXISH_TEST_BROWSER to an installed Chromium-based browser');
const cdpPort = 19470 + Math.floor(Math.random() * 400);
const browser = spawn(browserPath, ['--headless=new', '--disable-gpu', '--no-first-run', '--disable-extensions',
    '--remote-debugging-port=' + cdpPort, '--user-data-dir=' + profile, '--window-size=1400,950', 'about:blank'], { stdio: 'ignore' });
let socket;
let failures = 0;
try {
    let target;
    for (let i = 0; i < 120; i++) {
        try { const list = await (await fetch(`http://127.0.0.1:${cdpPort}/json/list`)).json(); target = list.find(item => item.type === 'page'); if (target) break; } catch { }
        await wait(150);
    }
    assert.ok(target, 'headless browser did not open a debugging target');
    socket = new WebSocket(target.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => { socket.addEventListener('open', resolve, { once: true }); socket.addEventListener('error', reject, { once: true }); });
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
        const result = await send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
        if (result.exceptionDetails) throw new Error(result.exceptionDetails.text + ' ' + (result.exceptionDetails.exception?.description || ''));
        return result.result.value;
    };
    const until = async (expression, ms = 8000) => {
        const started = Date.now();
        while (Date.now() - started < ms) {
            try { if (await evaluate(expression)) return; } catch { /* navigation may replace the execution context */ }
            await wait(120);
        }
        assert.fail('timed out waiting for: ' + expression);
    };
    const pass = name => { failures = 0; console.log('PASS ' + name); };
    const navigate = async (query = '?section=settings') => {
        await send('Page.navigate', { url: `http://127.0.0.1:${port}/${query}` });
        await wait(200);
        await until(`document.readyState==='complete' && !!document.querySelector('#global-status') && !!document.querySelector('#primary-navigation button[data-section="settings"]') && document.querySelectorAll('#settings-form select').length>=2 && document.documentElement.dataset.section==='settings'`);
        // The journal panel polls every 10 s by default; a visibility-change
        // event makes it load immediately while the settings view is visible.
        await evaluate(`document.dispatchEvent(new Event('visibilitychange'))`);
        await until(`!!document.querySelector('.settings-journal .active-problems .journal-entry') && !!document.querySelector('.settings-journal .history-list .journal-entry p.journal-line') && !!document.querySelector('#global-operation-summary')`);
    };
    const navLabels = () => evaluate(`[...document.querySelectorAll('#primary-navigation button')].map(button => button.getAttribute('aria-label'))`);
    const pickLanguage = code => evaluate(`(() => { const select=[...document.querySelectorAll('#settings-form select')].find(item=>item.options.length===10);
        select.value=${JSON.stringify(code)}; select.dispatchEvent(new Event('change',{bubbles:true})); })()`);
    await send('Runtime.enable'); await send('Page.enable');
    await send('Emulation.setTimezoneOverride', { timezoneId: 'UTC' });

    // 1. Every language boots with the right <html lang/dir>, navigation labels,
    // autonym picker, legacy dialog text, journal labels and operation labels.
    for (const language of LANGUAGES) {
        state.language = language.code; state.legacyResponse = false;
        await navigate();
        const catalog = catalogFor(language.code);
        const view = await evaluate(`(() => {
            const select=[...document.querySelectorAll('#settings-form select')].find(item=>item.options.length===10);
            const journal=document.querySelector('.settings-journal');
            return {
                lang: document.documentElement.lang, dir: document.documentElement.dir,
                selected: document.documentElement.dataset.language, section: document.documentElement.dataset.section,
                nav: [...document.querySelectorAll('#primary-navigation button')].map(button=>button.getAttribute('aria-label')),
                options: [...select.options].map(option=>({value:option.value,label:option.textContent})), value: select.value,
                settingsHeading: document.querySelector('#settings-form > h2')?.textContent,
                importHeading: document.querySelector('#import-dialog h2')?.textContent,
                importSource: document.querySelector('#import-dialog label')?.textContent,
                journalTitle: journal.querySelector('h2')?.textContent,
                journalFilters: [...journal.querySelectorAll('.journal-filter option')].map(option=>option.textContent),
                journalCause: journal.querySelector('.active-problems .journal-entry .journal-cause')?.textContent,
                journalAction: journal.querySelector('.active-problems .journal-entry .journal-action')?.textContent,
                journalKind: journal.querySelector('.active-problems .journal-entry .journal-kind')?.textContent,
                journalHistoryCause: journal.querySelector('.history-list .journal-entry p.journal-line')?.textContent,
                pageOverflow: document.documentElement.scrollWidth - window.innerWidth
            }; })()`);
        assert.equal(view.lang, language.code, 'html lang for ' + language.code);
        assert.equal(view.dir, language.dir, 'html dir for ' + language.code);
        assert.equal(view.selected, language.code);
        assert.equal(view.section, 'settings');
        assert.deepEqual(view.nav, ['search', 'chats', 'projects', 'library', 'memory', 'archive', 'settings', 'help'].map(key => catalog.sections[key]),
            'navigation labels for ' + language.code);
        assert.deepEqual(view.options, LANGUAGES.map(item => ({ value: item.code, label: item.name })), 'autonyms are untranslated');
        assert.equal(view.value, language.code, 'picker shows the selected code');
        assert.equal(view.settingsHeading, catalog.strings.settingsGeneral, 'general settings heading for ' + language.code);
        assert.equal(view.importHeading, catalog.legacy['Импорт выгрузки'], 'static dialog heading for ' + language.code);
        assert.ok(view.importSource.startsWith(catalog.legacy['Источник']), 'static dialog label for ' + language.code + ': ' + view.importSource);
        assert.equal(view.journalTitle, catalog.operations.journal, 'journal heading for ' + language.code);
        assert.deepEqual(view.journalFilters, [catalog.operations.filterAll, catalog.operations.filterImportant, catalog.operations.filterCritical]);
        const expectedCause = language.code === 'ru' ? syntheticIssue.cause : catalog.journalFallback.backup[0];
        const expectedAction = language.code === 'ru' ? syntheticIssue.action : catalog.journalFallback.backup[1];
        assert.equal(view.journalCause, catalog.operations.cause + ': ' + expectedCause, 'journal cause for ' + language.code);
        assert.equal(view.journalAction, catalog.operations.suggestedAction + ': ' + expectedAction, 'journal action for ' + language.code);
        assert.equal(view.journalKind, catalog.operations.journalKinds.health);
        assert.equal(view.journalHistoryCause, catalog.operations.cause + ': ' + catalog.journalFallback.request[0], 'history fallback cause is localized for ' + language.code);
        assert.ok(view.pageOverflow <= 1, 'settings page overflows in ' + language.code + ': ' + view.pageOverflow);
        if (language.code === 'ru') {
            assert.ok(view.journalCause.includes(syntheticIssue.cause), 'Russian UI keeps the server cause as before');
        } else {
            assert.ok(!/[\u0400-\u04ff]/.test(view.journalCause + view.journalAction), 'non-Russian UI has no Russian server fallback: ' + language.code);
        }

        // Operation center labels come from the same locale catalog.
        await evaluate(`document.querySelector('#global-operation-summary').click()`);
        await until(`document.querySelector('#operations-dialog')?.open && !!document.querySelector('#operations-dialog .operation-list:not(.recent) .operation-card')`);
        const op = await evaluate(`(() => { const dialog=document.querySelector('#operations-dialog'); const card=dialog.querySelector('.operation-list:not(.recent) .operation-card');
            return { heading: dialog.querySelector('#operations-heading').textContent, title: card.querySelector('.operation-title').textContent,
                state: card.querySelector('.operation-state').textContent, labels: [...card.querySelectorAll('.operation-metric dt')].map(node=>node.textContent),
                volume: card.querySelector('.operation-metric dd').textContent }; })()`);
        assert.equal(op.heading, catalog.operations.tasksTitle, 'operation dialog heading for ' + language.code);
        assert.match(op.title, new RegExp(catalog.operations.kinds.backup.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')), 'operation kind for ' + language.code);
        assert.equal(op.state, catalog.operations.states.running, 'operation state for ' + language.code);
        for (const label of [catalog.operations.volume, catalog.operations.speed, catalog.operations.elapsed, catalog.operations.remaining, catalog.operations.finish]) {
            assert.ok(op.labels.includes(label), `operation metric ${label} for ${language.code}: ${op.labels.join(' | ')}`);
        }
        await evaluate(`document.querySelector('#operations-dialog').close()`);
        pass('boot, navigation, picker, journal and operations labels: ' + language.code);
    }

    // 2. Language switch persists through a reload; only the selection is written.
    state.language = 'de'; state.legacyResponse = false; state.puts.length = 0;
    await navigate();
    const putsBefore = state.puts.length;
    await pickLanguage('fr');
    const catalogFr = catalogFor('fr');
    await until(`document.documentElement.lang==='fr' && document.documentElement.dataset.section==='settings' && [...document.querySelectorAll('#primary-navigation button')][6]?.getAttribute('aria-label')===${JSON.stringify(catalogFr.sections.settings)} && [...document.querySelectorAll('#settings-form select')].find(s=>s.options.length===10)?.value==='fr' && !!document.querySelector('.settings-journal h2')`);
    assert.deepEqual(state.puts.slice(putsBefore), [{ language: 'fr' }], 'PUT /api/language writes the selected code only');
    assert.equal(state.language, 'fr');
    await send('Page.reload'); await wait(250);
    await until(`document.readyState==='complete' && document.documentElement.lang==='fr' && [...document.querySelectorAll('#settings-form select')].find(s=>s.options.length===10)?.value==='fr' && !!document.querySelector('.settings-journal h2') && [...document.querySelectorAll('#primary-navigation button')][6]?.getAttribute('aria-label')===${JSON.stringify(catalogFr.sections.settings)}`);
    assert.equal(state.puts.length, putsBefore + 1, 'reload reads the saved language without writing settings again');
    pass('language switch through the settings picker reloads in French and survives a reload');

    // 3. Arabic is RTL: dir attribute, computed direction, mirrored layout,
    // no horizontal overflow and user text preserved.
    await pickLanguage('ar');
    await until(`document.documentElement.lang==='ar' && document.documentElement.dir==='rtl' && document.documentElement.dataset.section==='settings' && [...document.querySelectorAll('#settings-form select')].find(s=>s.options.length===10)?.value==='ar' && !!document.querySelector('.settings-journal h2')`);
    const rtl = await evaluate(`(() => { const nav=document.querySelector('#primary-navigation'), main=document.querySelector('.workspace-main');
        const navRect=nav.getBoundingClientRect(), mainRect=main.getBoundingClientRect(); const navStyle=getComputedStyle(nav);
        return { dir:document.documentElement.dir, bodyDirection:getComputedStyle(document.body).direction,
            navOnRight:navRect.left>mainRect.left, navLeft:Math.round(navRect.left), mainLeft:Math.round(mainRect.left),
            borderLeft:navStyle.borderLeftWidth, borderRight:navStyle.borderRightWidth,
            overflow:document.documentElement.scrollWidth-window.innerWidth,
            selectValue:[...document.querySelectorAll('#settings-form select')].find(s=>s.options.length===10)?.value,
            heading:document.querySelector('#settings-form > h2')?.textContent }; })()`);
    assert.equal(rtl.dir, 'rtl'); assert.equal(rtl.bodyDirection, 'rtl'); assert.ok(rtl.navOnRight, JSON.stringify(rtl));
    assert.equal(rtl.borderLeft, '1px'); assert.equal(rtl.borderRight, '0px');
    assert.ok(rtl.overflow <= 1, 'RTL page overflow: ' + rtl.overflow);
    assert.equal(rtl.selectValue, 'ar');
    assert.equal(rtl.heading, catalogFor('ar').strings.settingsGeneral);
    pass('Arabic switches html dir=rtl, mirrors the navigation and keeps the settings layout readable');

    // 4. Chats list, formatting and chat preview in German and Arabic: user
    // text is never translated or interpreted as markup, labels come from the catalog.
    for (const code of ['de', 'ar']) {
        state.language = code;
        await navigate();
        const catalog = catalogFor(code);
        await evaluate(`document.querySelector('#primary-navigation button[data-section="chats"]').click()`);
        await until(`document.documentElement.dataset.section==='chats' && document.querySelectorAll('.view-chats .row-name').length>=2 && !!document.querySelector('.view-chats .object-count')?.textContent`);
        const list = await evaluate(`(() => { const view=document.querySelector('.view-chats'); const row=[...view.querySelectorAll('.row-name')].find(node=>node.textContent.includes('Синтетический'));
            const date=row?.closest('tr')?.querySelector('td[title]')?.textContent || '';
            return { title: row?.textContent, injected: !!row?.querySelector('b'), count: view.querySelector('.object-count').textContent,
                headers: [...view.querySelectorAll('th .column-sort')].map(node=>node.textContent.trim()),
                dateText: [...(row?.closest('tr')?.querySelectorAll('td') || [])].map(node=>node.textContent),
                expectedDate: new Intl.DateTimeFormat(${JSON.stringify(code)}, { dateStyle:'short', timeStyle:'short' }).format(new Date('2026-01-21T12:30:17.457Z')) }; })()`);
        assert.equal(list.title, 'ChatGPT · ' + userTitle, 'user chat title stays verbatim in ' + code);
        assert.equal(list.injected, false, 'user title is not interpreted as HTML in ' + code);
        assert.equal(list.count, catalog.strings.listCount(2), 'localized list count in ' + code);
        assert.ok(list.headers.includes(catalog.strings.chatName), 'localized title column in ' + code + ': ' + list.headers.join(','));
        assert.ok(list.dateText.includes(list.expectedDate), `date formatting for ${code}: expected ${list.expectedDate}, cells ${JSON.stringify(list.dateText)}`);
        await evaluate(`[...document.querySelectorAll('.view-chats .row-name')].find(node=>node.textContent.includes('Синтетический')).click()`);
        await until(`!!document.querySelector('.chat-preview') && document.querySelectorAll('.chat-preview .chat-message').length>=2`);
        const preview = await evaluate(`(() => { const preview=document.querySelector('.chat-preview');
            return { authors:[...preview.querySelectorAll('.chat-message .chat-author')].map(node=>node.textContent),
                userText: preview.querySelector('.chat-message[data-role="user"] .text')?.innerText || '',
                actions: preview.querySelector('.chat-actions summary')?.textContent,
                title: preview.querySelector('.chat-title, h2')?.textContent || '' }; })()`);
        assert.equal(preview.authors[0], catalog.strings.userRole, 'user role label in ' + code);
        assert.equal(preview.authors[1], catalog.strings.assistantRole, 'assistant role label in ' + code);
        assert.ok(preview.userText.includes(userMessage), 'user message text stays unchanged in ' + code);
        assert.equal(preview.actions, catalog.strings.actions, 'chat actions label in ' + code);
        pass('chats list formatting, user-text preservation and chat preview: ' + code);
    }
    assert.equal(await evaluate(`document.documentElement.dir`), 'rtl');

    // 5. Legacy ru-RU/en-US responses (old server or cached client shape) and
    // unknown stored selection: English fallback, choice preserved, no writes.
    state.language = 'en-US'; state.legacyResponse = true; state.puts.length = 0;
    await navigate();
    let legacy = await evaluate(`({ lang:document.documentElement.lang, dir:document.documentElement.dir,
        heading:document.querySelector('#settings-form > h2')?.textContent,
        value:[...document.querySelectorAll('#settings-form select')].find(s=>s.options.length===10)?.value })`);
    assert.deepEqual(legacy, { lang: 'en', dir: 'ltr', heading: catalogFor('en').strings.settingsGeneral, value: 'en' });
    assert.equal(state.language, 'en-US', 'displaying legacy en-US does not rewrite the stored value');
    state.language = 'ru-RU'; state.legacyResponse = true;
    await navigate();
    legacy = await evaluate(`({ lang:document.documentElement.lang, dir:document.documentElement.dir,
        heading:document.querySelector('#settings-form > h2')?.textContent,
        value:[...document.querySelectorAll('#settings-form select')].find(s=>s.options.length===10)?.value })`);
    assert.deepEqual(legacy, { lang: 'ru', dir: 'ltr', heading: catalogFor('ru').strings.settingsGeneral, value: 'ru' });
    state.legacyResponse = false;
    state.language = 'sv-SE'; state.puts.length = 0;
    await navigate();
    const unknown = await evaluate(`({ lang:document.documentElement.lang, dir:document.documentElement.dir,
        selected:document.documentElement.dataset.language, heading:document.querySelector('#settings-form > h2')?.textContent,
        nav:[...document.querySelectorAll('#primary-navigation button')][6]?.getAttribute('aria-label'),
        value:[...document.querySelectorAll('#settings-form select')].find(s=>s.options.length===10)?.value,
        options:[...[...document.querySelectorAll('#settings-form select')].find(s=>s.options.length===10).options].length })`);
    assert.equal(unknown.lang, 'en', 'unknown selection renders the English catalog');
    assert.equal(unknown.dir, 'ltr'); assert.equal(unknown.selected, 'sv-SE', 'raw selection is preserved in the DOM');
    assert.equal(unknown.heading, catalogFor('en').strings.settingsGeneral);
    assert.equal(unknown.nav, catalogFor('en').sections.settings);
    assert.equal(unknown.value, 'en'); assert.equal(unknown.options, 10);
    assert.equal(state.language, 'sv-SE', 'loading a page never overwrites the stored selection');
    assert.equal(state.puts.length, 0, 'no settings write happens while resolving fallback');
    // Choosing a real language explicitly replaces the fallback selection.
    await pickLanguage('de');
    await until(`document.documentElement.lang==='de' && document.documentElement.dataset.section==='settings' && [...document.querySelectorAll('#settings-form select')].find(s=>s.options.length===10)?.value==='de' && !!document.querySelector('.settings-journal h2')`);
    assert.deepEqual(state.puts, [{ language: 'de' }]);
    pass('legacy ru-RU/en-US and unknown stored values normalize or fall back without losing the selection');

    assert.deepEqual(errors, [], 'no uncaught page errors');
    console.log('ALL LOCALE UI CHECKS PASSED');
} finally {
    try { socket?.close(); } catch { }
    try { browser.kill(); } catch { }
    await new Promise(resolve => server.close(resolve));
    try { await wait(300); fs.rmSync(profile, { recursive: true, force: true }); } catch { }
}
