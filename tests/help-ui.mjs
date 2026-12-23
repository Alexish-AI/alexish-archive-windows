// Headless Chromium check for the built-in local help center.
// Synthetic API and data only; a temporary browser profile, no visible window,
// no installed application, PostgreSQL or personal files are touched.
import http from 'node:http';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawn } from 'node:child_process';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';
import { helpContent } from '../src/Archive/wwwroot/workspace-help-content.js';
import { HELP_LOCALES, helpText, helpSectionName } from '../src/Archive/wwwroot/workspace-help-i18n.js';

const here = path.dirname(fileURLToPath(import.meta.url));
const staticRoot = path.resolve(here, '../src/Archive/wwwroot');
const mime = { '.html':'text/html; charset=utf-8', '.js':'text/javascript; charset=utf-8', '.css':'text/css; charset=utf-8',
    '.svg':'image/svg+xml', '.png':'image/png', '.ico':'image/x-icon', '.woff2':'font/woff2', '.woff':'font/woff', '.ttf':'font/ttf' };
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const clone = value => JSON.parse(JSON.stringify(value));
const js = value => JSON.stringify(value);

const TOPICS = ['start','import','search','chats','dates','zoom','projects','library','memory','missing','archive','journal','conflicts','backup','storage','settings','access','llm','update','diagnostics'];
const SECTION_TOPICS = { search:'search', chats:'chats', projects:'projects', library:'library', memory:'memory', archive:'archive', settings:'settings' };

function fold(value) {
    let output = '';
    for (const point of String(value)) output += point.toLowerCase().normalize('NFKD').replace(/\p{M}/gu, '').replace(/ё/g, 'е');
    return output;
}

function searchable(locale, id) {
    const topic = helpContent[locale].topics[id];
    return [topic.title, topic.summary, ...topic.steps, topic.note || '', ...(topic.keywords || [])].join('\n');
}

function uniqueTerm(locale, target = 'journal') {
    const data = helpContent[locale];
    const others = TOPICS.filter(id => id !== target).map(id => fold(searchable(locale, id))).join('\n');
    const title = data.topics[target].title;
    const candidates = [];
    if (['zh-CN', 'ja'].includes(locale)) {
        for (let length = Math.min(8, title.length); length >= 2; length--)
            for (let start = 0; start + length <= title.length; start++) candidates.push(title.slice(start, start + length));
    }
    candidates.push(...title.split(/\s+/u), ...(data.topics[target].keywords || []));
    for (const text of candidates) {
        const token = String(text).trim();
        if (token.length < 2 || !/^[\p{L}\p{N}]+$/u.test(token)) continue;
        const folded = fold(token);
        if (folded.length >= 2 && !others.includes(folded)) return token;
    }
    assert.fail('no unique localized search term for ' + locale);
}

// The help content must be complete and genuinely localized for every locale.
for (const locale of HELP_LOCALES) {
    const data = helpContent[locale];
    assert.equal(data.groups.flatMap(group => group.ids).length, TOPICS.length, locale + ' group topic count');
    assert.equal(Object.keys(data.topics).length, TOPICS.length, locale + ' topic count');
    for (const id of TOPICS) {
        const topic = data.topics[id];
        assert.ok(topic.title && topic.summary && topic.note, locale + ' ' + id + ' text');
        assert.ok(topic.steps.length >= 4, locale + ' ' + id + ' steps');
        assert.ok(topic.keywords.length >= 2, locale + ' ' + id + ' keywords');
    }
    for (const key of ['title','contents','searchLabel','searchPlaceholder','clearSearch','searchStatus','searchNone',
        'noResultsTitle','noResultsText','noResultsToc','backTo','backAria','openHelp','article','previousTopic','nextTopic','steps','note','position']) {
        const value = helpText(locale, key, { count: 1, current: 1, total: 2, section: 'X' });
        assert.ok(value && value !== key && value !== '{' + key + '}', locale + ' UI ' + key);
    }
    if (locale !== 'en') {
        assert.notEqual(data.topics.search.title, helpContent.en.topics.search.title, locale + ' title is not English');
        assert.notEqual(data.topics.backup.summary, helpContent.en.topics.backup.summary, locale + ' summary is not English');
    }
}

const state = {
    preferences: { general: { start: 'search', theme: 'light' } },
    itemsRequests: [], preferenceWrites: []
};
const sendJson = (res, value, status = 200) => {
    if (res.destroyed || res.writableEnded) return;
    res.writeHead(status, { 'content-type': 'application/json; charset=utf-8' });
    res.end(JSON.stringify(value));
};
const readBody = async req => { let body = ''; for await (const chunk of req) body += chunk; return body ? JSON.parse(body) : undefined; };
const resultItem = index => ({
    entity: 'chat', type: 'chat', id: '00000000-0000-0000-0000-' + String(index + 1).padStart(12, '0'),
    chatId: '00000000-0000-0000-0000-' + String(index + 1).padStart(12, '0'),
    name: 'Synthetic result ' + String(index + 1).padStart(3, '0'), source: 'Synthetic', model: 'synthetic',
    archived: false, parentArchived: false, added: '2026-12-15T10:00:00Z', changed: '2026-12-15T10:00:00Z',
    archiveAddedAt: '2026-12-15T10:00:00Z', archiveModifiedAt: null, sourceCreatedAt: null, sourceUpdatedAt: null,
    exportedAt: null, linkedMessageAt: null, size: null, mime: null, format: null, relevance: 1, projects: [], libraries: []
});
const searchItems = Array.from({ length: 120 }, (_, index) => resultItem(index));
const statusPayload = () => ({
    state: { color: 'green', lastSave: null, issues: [] }, setupComplete: true, codexRoot: '', suggestedCodexRoot: null,
    backupDirectory: '', backupIntervalHours: 0, backupRetentionDays: 0, collectionPaused: false, openOnStartup: false,
    notifyProblems: true, notifyBackups: true, autostart: false, extensionOrigins: [], version: '0.8.2'
});

const server = http.createServer(async (req, res) => {
    try {
        const url = new URL(req.url, 'http://127.0.0.1');
        const p = url.pathname;
        if (p === '/api/language' && req.method === 'GET') return sendJson(res, { language: 'ru' });
        if (p === '/api/workspace/preferences' && req.method === 'GET') return sendJson(res, state.preferences);
        if (p.startsWith('/api/workspace/preferences/') && req.method === 'PUT') {
            const key = decodeURIComponent(p.slice('/api/workspace/preferences/'.length));
            const value = await readBody(req);
            state.preferences[key] = value; state.preferenceWrites.push({ key, value: clone(value) });
            res.writeHead(204); return res.end();
        }
        if (p === '/api/status') return sendJson(res, statusPayload());
        if (p === '/api/viewer-browsers') return sendJson(res, { selectedId: null, browsers: [] });
        if (p === '/api/workspace/facets') return sendJson(res, { sources: ['Synthetic'], models: ['synthetic'], formats: ['md'], projects: [], importStamp: 1 });
        if (p === '/api/workspace/projects/options') return sendJson(res, []);
        if (p === '/api/workspace/libraries' && req.method === 'GET') return sendJson(res, []);
        if (p === '/api/workspace/projects/list' && req.method === 'POST') return sendJson(res, { items: [], total: 0 });
        if (p === '/api/workspace/items' && req.method === 'POST') {
            const body = await readBody(req) || {};
            state.itemsRequests.push(body);
            if (body.section === 'search') {
                const offset = Number(body.offset) || 0, limit = Number(body.limit) || 60;
                return sendJson(res, { items: searchItems.slice(offset, offset + limit), total: searchItems.length });
            }
            return sendJson(res, { items: [], total: 0 });
        }
        if (p === '/api/workspace/operation-feed') return sendJson(res, { active: [], recent: [], serverTime: new Date().toISOString() });
        if (p === '/api/workspace/journal') return sendJson(res, { active: [], health: { color: 'green', issues: [] }, entries: [] });
        if (p === '/api/workspace/about') return sendJson(res, { version: '0.8.2', build: 'synthetic', notes: '' });
        if (p === '/api/workspace/storage') return sendJson(res, { root: 'C:\\Synthetic\\Archive', free: 1000000000,
            stats: { database: 1, attachments: 2, exports: 3, shared: 0, missingReferences: 0 } });
        if (p === '/api/workspace/storage/location' && req.method === 'GET') return sendJson(res, { current: 'C:\\Synthetic\\Archive', previous: null, status: null });
        if (p.startsWith('/api/')) return sendJson(res, {});
        const filePath = p === '/' ? '/index.html' : p;
        const full = path.resolve(staticRoot, '.' + filePath);
        if (!full.startsWith(staticRoot + path.sep) && full !== staticRoot) { res.writeHead(404); return res.end(); }
        const data = await fs.promises.readFile(full);
        res.writeHead(200, { 'content-type': mime[path.extname(full)] || 'application/octet-stream' });
        res.end(data);
    } catch (error) { try { if (!res.headersSent) res.writeHead(500); res.end(String(error)); } catch {} }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const port = server.address().port;
const profile = await fs.promises.mkdtemp(path.join(os.tmpdir(), 'alexish-help-ui-'));
const candidates = [process.env.ALEXISH_TEST_BROWSER, 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files/Microsoft/Edge/Application/msedge.exe', 'C:/Program Files/Google/Chrome/Application/chrome.exe',
    'C:/Program Files/BraveSoftware/Brave-Browser/Application/brave.exe'].filter(Boolean);
const browserPath = candidates.find(candidate => fs.existsSync(candidate));
assert.ok(browserPath, 'Set ALEXISH_TEST_BROWSER to an installed Chromium-based browser');
const browser = spawn(browserPath, ['--headless=new', '--disable-gpu', '--no-first-run', '--disable-extensions', '--lang=ru',
    '--remote-debugging-port=0', '--user-data-dir=' + profile, '--window-size=1400,950', 'about:blank'], { stdio: 'ignore' });
let socket;
try {
    let cdpPort;
    for (let i = 0; i < 120 && !cdpPort; i++) {
        try { cdpPort = Number((await fs.promises.readFile(path.join(profile, 'DevToolsActivePort'), 'utf8')).split(/\r?\n/)[0]); } catch {}
        if (!cdpPort) await wait(100);
    }
    assert.ok(cdpPort, 'headless browser did not publish a debugging port');
    let target;
    for (let i = 0; i < 80 && !target; i++) {
        try { target = (await (await fetch(`http://127.0.0.1:${cdpPort}/json/list`)).json()).find(item => item.type === 'page'); } catch {}
        if (!target) await wait(150);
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
        if (result.exceptionDetails) throw new Error(result.exceptionDetails.text + ': ' + expression);
        return result.result.value;
    };
    const until = async (expression, ms = 7000) => {
        const started = Date.now();
        while (Date.now() - started < ms) { if (await evaluate(expression)) return; await wait(80); }
        assert.fail('timed out: ' + expression);
    };
    const pressF1 = async () => {
        await send('Input.dispatchKeyEvent', { type: 'rawKeyDown', key: 'F1', code: 'F1', windowsVirtualKeyCode: 112, nativeVirtualKeyCode: 112 });
        await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'F1', code: 'F1', windowsVirtualKeyCode: 112, nativeVirtualKeyCode: 112 });
    };
    const focusSearchHelp = async () => {
        if (await evaluate(`document.documentElement.dataset.section !== 'help'`)) {
            await evaluate(`document.querySelector('#primary-navigation button[data-section="help"]').click()`);
            await until(`document.documentElement.dataset.section === 'help' && !document.querySelector('.help-view').hidden`);
        }
    };
    const clearHelpSearch = async () => {
        await evaluate(`document.querySelector('.help-search-clear').click()`);
        await until(`document.querySelectorAll('.help-toc-item').length === 20 && document.querySelector('.help-search-input').value === ''`);
    };

    await send('Runtime.enable'); await send('Page.enable');
    await send('Page.navigate', { url: `http://127.0.0.1:${port}/?section=search` });
    await until(`document.readyState === 'complete' && !!document.querySelector('#global-status') && document.querySelectorAll('.view-search tbody tr').length >= 60`);
    assert.equal(await evaluate(`document.documentElement.dataset.section`), 'search');
    assert.equal(await evaluate(`document.querySelector('.view-search .help-trigger')?.textContent`), 'ⓘ');
    assert.equal(await evaluate(`document.querySelector('.view-search .help-trigger')?.getAttribute('aria-label')`),
        helpText('ru', 'openHelp', { section: helpSectionName('ru', 'search') }));

    // Every section has its own info trigger and opens the matching instruction.
    for (const id of ['search', 'chats', 'projects', 'library', 'memory', 'archive', 'settings']) {
        await evaluate(`document.querySelector('#primary-navigation button[data-section="${id}"]').click()`);
        await until(`document.documentElement.dataset.section === '${id}' && !!document.querySelector('.help-trigger[data-help-section="${id}"]') && document.querySelector('.help-trigger[data-help-section="${id}"]').getClientRects().length > 0`);
        assert.equal(await evaluate(`document.querySelector('.help-trigger[data-help-section="${id}"]').textContent`), 'ⓘ');
        assert.equal(await evaluate(`document.querySelector('.help-trigger[data-help-section="${id}"]').getAttribute('aria-label')`),
            helpText('ru', 'openHelp', { section: helpSectionName('ru', id) }));
        await evaluate(`document.querySelector('.help-trigger[data-help-section="${id}"]').click()`);
        await until(`document.documentElement.dataset.section === 'help' && !document.querySelector('.help-view').hidden`);
        const expected = helpContent.ru.topics[SECTION_TOPICS[id]].title;
        await until(`document.querySelector('.help-topic-title')?.textContent === ${js(expected)}`);
        assert.equal(await evaluate(`document.querySelector('.help-toc-item[aria-current="true"]')?.dataset.topic`), SECTION_TOPICS[id]);
        assert.equal(await evaluate(`document.querySelector('.help-back').textContent`),
            helpText('ru', 'backTo', { section: helpSectionName('ru', id) }));
        await evaluate(`document.querySelector('.help-back').click()`);
        await until(`document.documentElement.dataset.section === '${id}' && document.querySelector('.help-view').hidden`);
    }

    // Search context (query, filter, selection, scroll and focus) survives a help round trip.
    await evaluate(`document.querySelector('#primary-navigation button[data-section="search"]').click()`);
    await until(`document.documentElement.dataset.section === 'search' && !document.querySelector('.view-search').hidden && document.querySelectorAll('.view-search tbody tr').length >= 60`);
    await evaluate(`(() => {
        const input = document.querySelector('.view-search .query-field input');
        input.value = 'synthetic'; input.dispatchEvent(new Event('input', { bubbles: true }));
        const box = document.querySelector('.view-search .search-filters input[type="checkbox"][value="chat"]');
        box.checked = true; box.dispatchEvent(new Event('change', { bubbles: true }));
        document.querySelector('.view-search .search-form').requestSubmit();
    })()`);
    await until(`document.querySelectorAll('.view-search tbody tr').length === 60 && document.querySelector('.view-search .object-count').textContent.includes('120')`);
    await wait(150);
    const itemsBeforeHelp = state.itemsRequests.length;
    const savedScroll = await evaluate(`(() => {
        const row = document.querySelector('.view-search tbody tr'); row.setAttribute('data-marker', 'kept');
        const scroller = document.querySelector('.view-search .object-list-scroll');
        scroller.scrollTop = 220;
        document.querySelector('.view-search .query-field input').focus();
        return scroller.scrollTop;
    })()`);
    assert.ok(savedScroll >= 150, 'synthetic search list is scrollable');
    await pressF1();
    await until(`document.documentElement.dataset.section === 'help' && !document.querySelector('.help-view').hidden && document.querySelector('.help-topic-title')?.textContent === ${js(helpContent.ru.topics.search.title)}`);
    const helpOpened = await evaluate(`(() => { const root = document.querySelector('.help-view');
        return { lang: root.lang, dir: root.dir, aria: root.getAttribute('aria-label'), groups: document.querySelectorAll('.help-toc-group').length,
            topics: document.querySelectorAll('.help-toc-item').length, focus: document.activeElement === document.querySelector('.help-article'),
            back: document.querySelector('.help-back').textContent, searchLabel: document.querySelector('.help-search-input').getAttribute('aria-label'),
            placeholder: document.querySelector('.help-search-input').placeholder, status: document.querySelector('.help-search-status').textContent }; })()`);
    assert.deepEqual({ lang: helpOpened.lang, dir: helpOpened.dir, aria: helpOpened.aria, groups: helpOpened.groups, topics: helpOpened.topics,
        focus: helpOpened.focus, back: helpOpened.back, searchLabel: helpOpened.searchLabel, placeholder: helpOpened.placeholder, status: helpOpened.status },
        { lang: 'ru', dir: 'ltr', aria: helpText('ru', 'title'), groups: 5, topics: 20, focus: true,
            back: helpText('ru', 'backTo', { section: helpSectionName('ru', 'search') }), searchLabel: helpText('ru', 'searchLabel'),
            placeholder: helpText('ru', 'searchPlaceholder'), status: '' });
    await pressF1();
    await until(`document.documentElement.dataset.section === 'search' && document.querySelector('.help-view').hidden && document.activeElement === document.querySelector('.view-search .query-field input')`);
    const returned = await evaluate(`(() => { const scroller = document.querySelector('.view-search .object-list-scroll');
        return { query: document.querySelector('.view-search .query-field input').value,
            checked: document.querySelector('.view-search .search-filters input[type="checkbox"][value="chat"]').checked,
            marker: !!document.querySelector('.view-search tbody tr[data-marker="kept"]'), scroll: scroller.scrollTop }; })()`);
    assert.equal(returned.query, 'synthetic');
    assert.equal(returned.checked, true);
    assert.equal(returned.marker, true);
    assert.ok(returned.scroll >= 150, 'search scroll position survives help');
    assert.equal(state.itemsRequests.length, itemsBeforeHelp, 'returning from help does not repeat the completed search');

    // Help search: TOC filtering, highlights, no-results state and clearing.
    await focusSearchHelp();
    const helpSearch = await evaluate(`(() => { const input = document.querySelector('.help-search-input');
        input.value = '280'; input.dispatchEvent(new Event('input', { bubbles: true }));
        return { topics: [...document.querySelectorAll('.help-toc-item')].map(node => node.dataset.topic),
            title: document.querySelector('.help-topic-title')?.textContent, status: document.querySelector('.help-search-status').textContent,
            marked: document.querySelectorAll('.help-article mark').length > 0, clearHidden: document.querySelector('.help-search-clear').hidden }; })()`);
    assert.deepEqual(helpSearch.topics, ['journal']);
    assert.equal(helpSearch.title, helpContent.ru.topics.journal.title);
    assert.equal(helpSearch.status, helpText('ru', 'searchStatus', { count: 1 }));
    assert.equal(helpSearch.marked, true);
    assert.equal(helpSearch.clearHidden, false);
    await evaluate(`(() => { const input = document.querySelector('.help-search-input'); input.value = 'zzzz-not-found';
        input.dispatchEvent(new Event('input', { bubbles: true })); })()`);
    await until(`document.querySelector('.help-toc-empty')?.textContent === ${js(helpText('ru', 'noResultsToc'))}`);
    assert.equal(await evaluate(`document.querySelector('.help-empty h2')?.textContent`), helpText('ru', 'noResultsTitle'));
    assert.equal(await evaluate(`document.querySelector('.help-search-status')?.textContent`), helpText('ru', 'searchNone'));
    await clearHelpSearch();
    assert.equal(await evaluate(`document.querySelector('.help-toc-item[aria-current="true"]')?.dataset.topic`), 'journal');
    // Escape clears a non-empty help query and keeps focus in the field.
    await evaluate(`(() => { const input = document.querySelector('.help-search-input'); input.value = '280';
        input.dispatchEvent(new Event('input', { bubbles: true })); input.focus();
        input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true })); })()`);
    await until(`document.querySelector('.help-search-input').value === '' && document.querySelectorAll('.help-toc-item').length === 20 && document.activeElement === document.querySelector('.help-search-input')`);

    // Previous/next topic navigation and article content.
    await evaluate(`document.querySelector('.help-toc [data-topic="dates"]').click()`);
    await until(`document.querySelector('.help-topic-title')?.textContent === ${js(helpContent.ru.topics.dates.title)}`);
    const article = await evaluate(`(() => ({ position: document.querySelector('.help-position').textContent,
        summary: document.querySelector('.help-lead').textContent, steps: [...document.querySelectorAll('.help-steps li')].map(node => node.textContent),
        note: document.querySelector('.help-note p').textContent, prev: document.querySelector('.help-nav-prev .help-nav-title')?.textContent,
        next: document.querySelector('.help-nav-next .help-nav-title')?.textContent,
        current: document.querySelector('.help-toc-item[aria-current="true"]')?.dataset.topic }))()`);
    assert.equal(article.position, helpText('ru', 'position', { current: 6, total: 20 }));
    assert.equal(article.summary, helpContent.ru.topics.dates.summary);
    assert.deepEqual(article.steps, helpContent.ru.topics.dates.steps);
    assert.equal(article.note, helpContent.ru.topics.dates.note);
    assert.equal(article.prev, helpContent.ru.topics.chats.title);
    assert.equal(article.next, helpContent.ru.topics.zoom.title);
    assert.equal(article.current, 'dates');
    await evaluate(`document.querySelector('.help-nav-next').click()`);
    await until(`document.querySelector('.help-topic-title')?.textContent === ${js(helpContent.ru.topics.zoom.title)}`);
    assert.equal(await evaluate(`document.activeElement === document.querySelector('.help-article')`), true);

    // Every locale has live translated instructions and searches its own text.
    for (const locale of HELP_LOCALES) {
        await evaluate(`document.documentElement.lang = ${js(locale)}`);
        const expectedTitle = helpText(locale, 'title');
        await until(`document.querySelector('.help-view').lang === ${js(locale)} && document.querySelector('.help-header h1').textContent === ${js(expectedTitle)}`);
        const chrome = await evaluate(`(() => { const root = document.querySelector('.help-view');
            return { lang: root.lang, dir: root.dir, title: root.getAttribute('aria-label'), contents: root.querySelector('.help-toc').getAttribute('aria-label'),
                input: root.querySelector('.help-search-input').getAttribute('aria-label'), placeholder: root.querySelector('.help-search-input').placeholder,
                clear: root.querySelector('.help-search-clear').getAttribute('aria-label'), groups: root.querySelectorAll('.help-toc-group').length,
                topics: root.querySelectorAll('.help-toc-item').length, direction: getComputedStyle(root).direction,
                sidebarLeft: root.querySelector('.help-sidebar').getBoundingClientRect().left,
                paneLeft: root.querySelector('.help-article-pane').getBoundingClientRect().left }; })()`);
        assert.equal(chrome.lang, locale);
        assert.equal(chrome.dir, locale === 'ar' ? 'rtl' : 'ltr');
        assert.equal(chrome.title, expectedTitle);
        assert.equal(chrome.contents, helpText(locale, 'contents'));
        assert.equal(chrome.input, helpText(locale, 'searchLabel'));
        assert.equal(chrome.placeholder, helpText(locale, 'searchPlaceholder'));
        assert.equal(chrome.clear, helpText(locale, 'clearSearch'));
        assert.equal(chrome.groups, 5);
        assert.equal(chrome.topics, 20);
        assert.equal(chrome.direction, locale === 'ar' ? 'rtl' : 'ltr');
        if (locale === 'ar') assert.ok(chrome.sidebarLeft > chrome.paneLeft, 'Arabic help sidebar is mirrored to the right');
        else assert.ok(chrome.sidebarLeft < chrome.paneLeft, locale + ' help sidebar is on the left');

        const topic = helpContent[locale].topics.dates;
        await evaluate(`document.querySelector('.help-toc [data-topic="dates"]').click()`);
        await until(`document.querySelector('.help-topic-title')?.textContent === ${js(topic.title)}`);
        const localizedArticle = await evaluate(`(() => ({ summary: document.querySelector('.help-lead').textContent,
            steps: [...document.querySelectorAll('.help-steps li')].map(node => node.textContent), note: document.querySelector('.help-note p').textContent,
            position: document.querySelector('.help-position').textContent, stepsLabel: document.querySelector('.help-steps-title').textContent,
            noteLabel: document.querySelector('.help-note strong').textContent }))()`);
        assert.equal(localizedArticle.summary, topic.summary, locale + ' summary');
        assert.deepEqual(localizedArticle.steps, topic.steps, locale + ' steps');
        assert.equal(localizedArticle.note, topic.note, locale + ' note');
        assert.equal(localizedArticle.position, helpText(locale, 'position', { current: 6, total: 20 }));
        assert.equal(localizedArticle.stepsLabel, helpText(locale, 'steps'));
        assert.equal(localizedArticle.noteLabel, helpText(locale, 'note'));

        const term = uniqueTerm(locale, 'journal');
        await evaluate(`(() => { const input = document.querySelector('.help-search-input'); input.value = ${js(term)};
            input.dispatchEvent(new Event('input', { bubbles: true })); })()`);
        await until(`document.querySelectorAll('.help-toc-item').length === 1 && document.querySelector('.help-toc-item')?.dataset.topic === 'journal' && document.querySelector('.help-topic-title')?.textContent === ${js(helpContent[locale].topics.journal.title)}`);
        assert.equal(await evaluate(`document.querySelector('.help-search-status').textContent`), helpText(locale, 'searchStatus', { count: 1 }));
        assert.equal(await evaluate(`document.querySelectorAll('.help-article mark').length > 0`), true);
        await clearHelpSearch();

        if (locale === 'es') {
            await evaluate(`(() => { const input = document.querySelector('.help-search-input'); input.value = 'creacion';
                input.dispatchEvent(new Event('input', { bubbles: true })); })()`);
            await until(`!!document.querySelector('.help-toc-item[data-topic="dates"]')`);
            assert.equal(await evaluate(`document.querySelector('.help-topic-title')?.textContent`), helpContent.es.topics.dates.title);
            await clearHelpSearch();
        }
    }

    // Unknown languages use the English help and UI.
    await evaluate(`document.documentElement.lang = 'xx-XX'`);
    await until(`document.querySelector('.help-view').lang === 'en' && document.querySelector('.help-header h1').textContent === 'Help'`);
    if (await evaluate(`document.querySelector('.help-topic-title')?.textContent !== ${js(helpContent.en.topics.dates.title)}`)) {
        await evaluate(`document.querySelector('.help-toc [data-topic="dates"]').click()`);
        await until(`document.querySelector('.help-topic-title')?.textContent === ${js(helpContent.en.topics.dates.title)}`);
    }
    assert.equal(await evaluate(`document.querySelector('.help-view').dir`), 'ltr');
    await evaluate(`document.documentElement.lang = 'ru'`);
    await until(`document.querySelector('.help-view').lang === 'ru' && document.querySelector('.help-header h1').textContent === 'Помощь'`);

    // Returning from help restores a Settings category without resetting it.
    await evaluate(`document.querySelector('#primary-navigation button[data-section="settings"]').click()`);
    await until(`document.documentElement.dataset.section === 'settings' && !document.querySelector('.settings-view').hidden`);
    await evaluate(`[...document.querySelectorAll('.settings-categories button')].find(node => node.textContent === 'Оформление').click()`);
    await until(`[...document.querySelectorAll('.settings-categories button')].find(node => node.textContent === 'Оформление').getAttribute('aria-current') === 'true' && [...document.querySelectorAll('.settings-content > section:not([hidden]) h2')].some(node => node.textContent === 'Оформление')`);
    await pressF1();
    await until(`document.documentElement.dataset.section === 'help' && document.querySelector('.help-topic-title')?.textContent === ${js(helpContent.ru.topics.settings.title)}`);
    assert.equal(await evaluate(`document.querySelector('.help-back').textContent`), helpText('ru', 'backTo', { section: helpSectionName('ru', 'settings') }));
    await evaluate(`document.querySelector('.help-back').click()`);
    await until(`document.documentElement.dataset.section === 'settings' && !document.querySelector('.settings-view').hidden && [...document.querySelectorAll('.settings-categories button')].find(node => node.textContent === 'Оформление').getAttribute('aria-current') === 'true'`);
    assert.equal(await evaluate(`[...document.querySelectorAll('.settings-content > section:not([hidden]) h2')].some(node => node.textContent === 'Оформление')`), true);

    // Narrow layout keeps the help usable without horizontal overlap.
    await pressF1();
    await until(`document.documentElement.dataset.section === 'help' && !document.querySelector('.help-view').hidden`);
    await send('Emulation.setDeviceMetricsOverride', { width: 720, height: 900, deviceScaleFactor: 1, mobile: false });
    await wait(250);
    const narrow = await evaluate(`(() => { const root = document.querySelector('.help-view');
        const sidebar = root.querySelector('.help-sidebar').getBoundingClientRect(); const pane = root.querySelector('.help-article-pane').getBoundingClientRect();
        return { stacked: pane.top >= sidebar.bottom - 2, fits: pane.right <= innerWidth + 1 && sidebar.left >= 0 && pane.left >= 0,
            bodyOverflow: document.documentElement.scrollWidth <= innerWidth + 1 }; })()`);
    assert.deepEqual(narrow, { stacked: true, fits: true, bodyOverflow: true });
    await send('Emulation.clearDeviceMetricsOverride');

    assert.equal(errors.length, 0, 'no uncaught browser exceptions: ' + errors.join('; '));
    console.log('ALL HELP UI CHECKS PASSED (' + HELP_LOCALES.length + ' locales)');
} finally {
    if (socket?.readyState === 1) socket.close();
    if (browser.exitCode === null) {
        const exited = new Promise(resolve => browser.once('exit', resolve));
        browser.kill(); await Promise.race([exited, wait(3000)]);
    }
    await new Promise(resolve => server.close(resolve));
    for (let i = 0; i < 5; i++) {
        try { await fs.promises.rm(profile, { recursive: true, force: true }); break; } catch { await wait(250); }
    }
}
