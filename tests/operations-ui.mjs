// Compact browser check for the shared operation strip, the right-side journal
// and the preservation rules. It serves the real wwwroot against a synthetic
// API; no PostgreSQL, installed application or real archive is touched.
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
const iso = offset => new Date(Date.now() + offset).toISOString();
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const state = {
    preferences: {}, calls: [], requests: [], rejectedPreferences: [], journalDelays: {}, abortedJournal: 0,
    facets: { sources:[], models:[], formats:[], projects:[], importStamp:1 },
    projectOptions: [],
    operations: [
        { id:'op-backup', kind:'backup', title:'Резервное копирование', subject:null, stage:'copying', state:'running',
            done:25, total:100, unit:'bytes', percent:25, perSecond:12.5, elapsedSeconds:2, secondsRemaining:6,
            estimatedCompletion:iso(6000), startedAt:iso(0), finishedAt:null, canCancel:true,
            cancel:{ method:'POST', path:'/workspace/operations/op-backup/cancel' }, error:null },
        { id:'op-search', kind:'search', title:'Поиск по архиву', subject:null, stage:'searching', state:'running',
            done:0, total:0, unit:'bytes', percent:null, perSecond:null, elapsedSeconds:3, secondsRemaining:null,
            estimatedCompletion:null, startedAt:iso(0), finishedAt:null, canCancel:true,
            cancel:{ method:'POST', path:'/workspace/operations/op-search/cancel' }, error:null }
    ],
    recent: [],
    issues: [{ key:'backup', severity:'yellow', text:'Не удалось завершить копирование', cause:'Диск недоступен',
        action:'Проверь диск и повтори', count:2, since:iso(-60000), lastSeen:iso(0), route:'general' }],
    entries: [
        { id:'audit:1', kind:'health', time:iso(-120000), severity:'red', title:'Критическое событие', detail:null,
            target:null, data:{ key:'backup' }, cause:'Ошибка копирования', action:'Повтори копирование', route:'general' },
        { id:'audit:2', kind:'health', time:iso(-180000), severity:'yellow', title:'Важное событие', detail:null,
            target:null, data:{ key:'backup-sftp' }, cause:'SFTP недоступен', action:'Проверь SFTP', route:'general' },
        { id:'audit:3', kind:'action', time:iso(-240000), severity:'info', title:'edit-message', detail:null,
            target:null, data:{ action:'edit-message' }, cause:null, action:null, route:null }
    ]
};
const sendJson = (res, value, status = 200) => {
    if (res.destroyed || res.writableEnded) return;
    res.writeHead(status, { 'content-type':'application/json; charset=utf-8' });
    res.end(JSON.stringify(value));
};
// Synthetic server side of the WorkspacePreferences contract used by the UI.
// The real C# validator and disk round-trip are checked separately by
// tests/Integration/WorkspacePreferencesChecks.cs; this mirror must reject the
// same journal violations and unknown keys instead of accepting anything.
const preferenceKeys = new Set([
    'general', 'search.presets', 'search.filterGroups', 'chat.presentation', 'chat.positions', 'chat.categoryNames',
    'search.layout', 'search.list', 'chats.layout', 'chats.list',
    'projects.layout', 'projects.list', 'project-items.list', 'project-picker.list', 'project-destination.list',
    'library.layout', 'library.list', 'library-picker.list', 'memory.layout', 'memory.list',
    'archive.layout', 'archive.list', 'settings.journal'
]);
const validatePreference = (key, value) => {
    if (!preferenceKeys.has(key) || !value || typeof value !== 'object' || Array.isArray(value) ||
        JSON.stringify(value).length > 64 * 1024) return { error: 'Неверные настройки отображения.' };
    if (key === 'settings.journal') {
        if (!Number.isInteger(value.width) || value.width < 280 || value.width > 2000 || typeof value.collapsed !== 'boolean')
            return { error: 'Настройки журнала должны содержать ширину от 280 до 2000 и признак сворачивания.' };
        return { value: { width: value.width, collapsed: value.collapsed } };
    }
    if (key === 'general') {
        const allowed = new Set(['start', 'theme', 'font', 'fontSize', 'density', 'chatFontSize', 'documentFontSize', 'codeFont']);
        return { value: Object.fromEntries(Object.entries(value).filter(([name]) => allowed.has(name))) };
    }
    if (key === 'search.filterGroups') {
        const allowed = new Set(['types', 'format', 'size', 'added', 'changed', 'models', 'sources', 'projects', 'archive', 'presets']);
        return { value: Object.fromEntries(Object.entries(value).filter(([name, flag]) => allowed.has(name) && typeof flag === 'boolean')) };
    }
    return { value };
};
const server = http.createServer(async (req, res) => {
    try {
        const url = new URL(req.url, 'http://127.0.0.1');
        const p = url.pathname;
        if (p.startsWith('/api/')) state.requests.push({ method:req.method, pathname:p, at:Date.now() });
        if (p === '/api/workspace/preferences' && req.method === 'GET') return sendJson(res, state.preferences);
        if (p.startsWith('/api/workspace/preferences/') && req.method === 'PUT') {
            let body = ''; for await (const chunk of req) body += chunk;
            const key = decodeURIComponent(p.slice('/api/workspace/preferences/'.length));
            let value;
            try { value = JSON.parse(body || 'null'); }
            catch { state.rejectedPreferences.push(key); return sendJson(res, { error: 'Неверный JSON.' }, 400); }
            const result = validatePreference(key, value);
            if (result.error) { state.rejectedPreferences.push(key); return sendJson(res, { error: result.error }, 400); }
            state.preferences[key] = result.value;
            res.writeHead(204); return res.end();
        }
        if (p === '/api/workspace/facets') return sendJson(res, state.facets);
        if (p === '/api/workspace/projects/options') return sendJson(res, state.projectOptions);
        if (p === '/api/language') return sendJson(res, { language:'ru' });
        if (p === '/api/status') {
            const color = state.issues.some(i => i.severity === 'red') ? 'red' : state.issues.length ? 'yellow' : 'green';
            return sendJson(res, { state:{ color, lastSave:null, issues:state.issues }, setupComplete:true, codexRoot:'',
                suggestedCodexRoot:null, backupDirectory:'', backupIntervalHours:0, backupRetentionDays:0, collectionPaused:false,
                openOnStartup:false, notifyProblems:true, notifyBackups:true, autostart:false, extensionOrigins:[], version:'test' });
        }
        if (p === '/api/viewer-browsers') return sendJson(res, { selectedId:null, browsers:[] });
        if (p === '/api/workspace/items') return sendJson(res, { items:[], total:0 });
        if (p === '/api/workspace/operation-feed' && req.method === 'GET')
            return sendJson(res, { active:state.operations, recent:state.recent, serverTime:new Date().toISOString() });
        if (p.startsWith('/api/workspace/operations/') && p.endsWith('/cancel') && req.method === 'POST') {
            const id = p.slice('/api/workspace/operations/'.length, -'/cancel'.length);
            state.calls.push('cancel:' + id);
            const op = state.operations.find(item => item.id === id);
            if (op) {
                op.state = 'cancelled'; op.canCancel = false; op.cancel = null; op.finishedAt = iso(0);
                state.operations = state.operations.filter(item => item.id !== id);
                state.recent.unshift(op);
            }
            return sendJson(res, { cancelled:true });
        }
        if (p === '/api/workspace/journal') {
            const f = url.searchParams.get('filter') || 'all';
            res.on('close', () => { if (!res.writableEnded) state.abortedJournal++; });
            const delay = Number(state.journalDelays[f] || 0);
            if (delay) await wait(delay);
            if (res.destroyed || res.writableEnded) return;
            const color = state.issues.some(i => i.severity === 'red') ? 'red' : state.issues.length ? 'yellow' : 'green';
            return sendJson(res, { active:state.issues, health:{ color, issues:state.issues }, entries:state.entries.filter(entry =>
                f === 'all' ? true : f === 'critical' ? entry.severity === 'red' : entry.severity === 'red' || entry.severity === 'yellow') });
        }
        if (p === '/api/workspace/about') return sendJson(res, { version:'test', build:'test', notes:'' });
        if (p.startsWith('/api/')) { state.calls.push(req.method + ':' + p); return sendJson(res, {}); }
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
const profile = await fs.promises.mkdtemp(path.join(os.tmpdir(), 'alexish-operation-ui-'));
const candidates = [process.env.ALEXISH_TEST_BROWSER,
    'C:/Program Files/BraveSoftware/Brave-Browser/Application/brave.exe',
    'C:/Program Files/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files/Google/Chrome/Application/chrome.exe'].filter(Boolean);
const browserPath = candidates.find(candidate => fs.existsSync(candidate));
assert.ok(browserPath, 'Set ALEXISH_TEST_BROWSER to an installed Chromium-based browser');
const cdpPort = 19341;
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
    await new Promise((resolve, reject) => {
        socket.addEventListener('open', resolve, { once:true });
        socket.addEventListener('error', reject, { once:true });
    });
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
        while (Date.now() - started < ms) { if (await evaluate(expression)) return; await wait(120); }
        assert.fail('timed out waiting for: ' + expression);
    };
    const countRequests = pathname => state.requests.filter(item => item.method === 'GET' && item.pathname === pathname).length;
    await send('Runtime.enable'); await send('Page.enable');
    await send('Page.navigate', { url:`http://127.0.0.1:${port}/` });
    await until(`document.readyState==='complete' && !!document.querySelector('#global-status')`);
    await until(`document.querySelector('#global-operation-summary').innerText.includes('Активных задач')`, 5000);
    // Status and the operation feed are separate requests. Wait for the health
    // projection itself before asserting its colour and label; task cards
    // appearing first does not mean /api/status has already rendered.
    await until(`document.querySelector('#global-health')?.dataset.health==='yellow'`, 5000);
    const boot = await evaluate(`({ health:document.querySelector('#global-health').dataset.health, label:document.querySelector('#global-health').innerText,
        summary:document.querySelector('#global-operation-summary').innerText, section:document.documentElement.dataset.section })`);
    assert.equal(boot.health, 'yellow');
    assert.match(boot.label, /1 проблема/);
    assert.match(boot.summary, /Активных задач: 2/);
    assert.equal(boot.section, 'search');
    // The synthetic preferences endpoint enforces the real key allow-list and
    // the journal contract, so a silent UI 400 cannot pass the check below.
    const badPreference = await evaluate(`fetch('/api/workspace/preferences/settings.journal',{method:'PUT',
        headers:{'Content-Type':'application/json','X-Archive-UI':'1'},body:JSON.stringify({width:2001,collapsed:false})}).then(response=>response.status)`);
    const unknownPreference = await evaluate(`fetch('/api/workspace/preferences/not.a.key',{method:'PUT',
        headers:{'Content-Type':'application/json','X-Archive-UI':'1'},body:'{}'}).then(response=>response.status)`);
    assert.equal(badPreference, 400); assert.equal(unknownPreference, 400);
    assert.equal(state.preferences['settings.journal'], undefined);
    assert.deepEqual(state.rejectedPreferences.sort(), ['not.a.key', 'settings.journal']);
    state.rejectedPreferences = [];

    await evaluate(`document.querySelector('#global-operation-summary').click()`);
    await until(`document.querySelector('#operations-dialog').open && document.querySelectorAll('#operations-dialog .operation-card').length===2`);
    const cards = await evaluate(`[...document.querySelectorAll('#operations-dialog .operation-card')].map(card=>({
        id:card.dataset.id, title:card.querySelector('.operation-title').textContent, state:card.querySelector('.operation-state').textContent,
        volume:card.querySelector('.operation-metric dd').textContent, labels:[...card.querySelectorAll('.operation-metric dt')].map(x=>x.textContent),
        meter:!!card.querySelector('progress'), cancel:!card.querySelector('.operation-cancel').hidden }))`);
    assert.equal(cards.length, 2);
    assert.ok(cards.every(card => card.meter && card.cancel && card.labels.length >= 5));
    assert.match(cards.find(card => card.id === 'op-backup').volume, /25.*100.*25/);
    assert.match(cards.find(card => card.id === 'op-search').volume, /не определён/i);

    await evaluate(`document.querySelector('.operation-card[data-id="op-backup"] .operation-cancel').click()`);
    await until(`!document.querySelector('#operations-dialog .operation-list:not(.recent) .operation-card[data-id="op-backup"]')`);
    assert.ok(state.calls.includes('cancel:op-backup'));
    const afterCancel = await evaluate(`({ active:[...document.querySelectorAll('#operations-dialog .operation-list:not(.recent) .operation-card')].map(c=>c.dataset.id),
        recent:[...document.querySelectorAll('#operations-dialog .operation-list.recent .operation-card')].map(c=>({id:c.dataset.id,state:c.dataset.state})) })`);
    assert.deepEqual(afterCancel.active, ['op-search']);
    assert.equal(afterCancel.recent.find(item => item.id === 'op-backup').state, 'cancelled');

    await evaluate(`(() => { const card=document.querySelector('.operation-card[data-id="op-search"]'); const range=document.createRange();
        range.selectNodeContents(card.querySelector('.operation-title')); const selection=getSelection(); selection.removeAllRanges(); selection.addRange(range); })()`);
    const selectedTitle = await evaluate(`document.querySelector('.operation-card[data-id="op-search"] .operation-title').textContent`);
    state.operations[0].done = 40; state.operations[0].total = 100; state.operations[0].percent = 40; state.operations[0].stage = 'uploading';
    await wait(900);
    assert.equal(await evaluate(`document.querySelector('.operation-card[data-id="op-search"] .operation-title').textContent`), selectedTitle);
    assert.equal(await evaluate(`!getSelection().isCollapsed`), true);
    await evaluate(`getSelection().removeAllRanges()`);
    await wait(900);
    assert.match(await evaluate(`document.querySelector('.operation-card[data-id="op-search"] .operation-title').textContent`), /Отправка файла/);

    // Switching the main section keeps the global strip alive and the task active.
    await evaluate(`document.querySelector('#operations-dialog').close(); document.querySelector('#primary-navigation button[data-section="chats"]').click()`);
    await until(`document.documentElement.dataset.section==='chats'`);
    assert.equal(await evaluate(`!!document.querySelector('#global-status') && document.querySelector('#global-status').offsetParent !== null`), true);
    assert.match(await evaluate(`document.querySelector('#global-operation-summary').innerText`), /Активных задач|Отправка файла/);

    state.operations = [];
    state.recent.unshift({ id:'op-done', kind:'integrity', title:'Проверка оригиналов', subject:null, stage:'verifying', state:'completed',
        done:100, total:100, unit:'bytes', percent:100, perSecond:50, elapsedSeconds:2, secondsRemaining:null, estimatedCompletion:null,
        startedAt:iso(-2000), finishedAt:iso(0), canCancel:false, cancel:null, error:null });
    state.recent.unshift({ id:'op-failed', kind:'backup', title:'Резервное копирование', subject:null, stage:'copying', state:'failed',
        done:10, total:100, unit:'bytes', percent:10, perSecond:null, elapsedSeconds:1, secondsRemaining:null, estimatedCompletion:null,
        startedAt:iso(-2000), finishedAt:iso(0), canCancel:false, cancel:null, error:'Операция не завершена.' });
    await wait(1000);
    assert.match(await evaluate(`document.querySelector('#global-operation-summary').innerText`), /Нет активных задач/);
    await evaluate(`document.querySelector('#global-operation-summary').click()`);
    await until(`document.querySelector('#operations-dialog').open && document.querySelectorAll('#operations-dialog .recent .operation-card').length>=2`);
    const recent = await evaluate(`[...document.querySelectorAll('#operations-dialog .operation-list.recent .operation-card')].map(c=>({id:c.dataset.id,state:c.dataset.state,error:c.querySelector('.operation-error')?.innerText||''}))`);
    assert.equal(recent.find(item => item.id === 'op-done').state, 'completed');
    assert.equal(recent.find(item => item.id === 'op-failed').state, 'failed');
    assert.ok(recent.find(item => item.id === 'op-failed').error.length > 0);
    await evaluate(`document.querySelector('#operations-dialog').close()`);

    // A completed import emits one signal; open filters and the project filter
    // refresh without reloading the page or losing the current section.
    state.facets = { sources:['ChatGPT','Claude'], models:['model-imported'], formats:['zip'], projects:[], importStamp:2 };
    state.projectOptions = [{ id:'project-imported', name:'Imported project' }];
    await evaluate(`window.dispatchEvent(new CustomEvent('archive-import-finished'))`);
    await until(`[...document.querySelectorAll('option')].some(option=>option.textContent==='Imported project')`);
    const refreshed = await evaluate(`({ section:document.documentElement.dataset.section,
        texts:[...document.querySelectorAll('option')].map(option=>option.textContent),
        sourceSelects:[...document.querySelectorAll('select')].filter(select=>[...select.options].some(option=>option.value==='Claude')).length })`);
    assert.equal(refreshed.section, 'chats');
    assert.ok(refreshed.texts.includes('Imported project') && refreshed.texts.includes('model-imported') && refreshed.texts.includes('.zip'));
    assert.ok(refreshed.sourceSelects >= 1);

    // The health button opens settings and expands the one right-side journal.
    await evaluate(`document.querySelector('#global-health').click()`);
    await until(`document.documentElement.dataset.section==='settings' && !!document.querySelector('.settings-journal')`);
    await until(`document.querySelectorAll('.settings-journal .active-problems .journal-entry').length===1`);
    const journal = await evaluate(`(() => { const panel=document.querySelector('.settings-journal'); return { active:panel.querySelectorAll('.active-problems .journal-entry').length,
        history:panel.querySelectorAll('.history-list .journal-entry').length, filters:[...panel.querySelectorAll('.journal-filter option')].map(o=>o.value),
        description:panel.querySelector('.active-problems .journal-description').textContent, cause:panel.querySelector('.active-problems .journal-cause')?.textContent||'',
        action:panel.querySelector('.active-problems .journal-action')?.textContent||'' }; })()`);
    assert.equal(journal.active, 1); assert.equal(journal.history, 3);
    assert.deepEqual(journal.filters, ['all', 'important', 'critical']);
    assert.match(journal.description, /Не удалось/); assert.match(journal.cause, /Диск недоступен/); assert.match(journal.action, /Проверь диск/);

    await evaluate(`(() => { const filter=document.querySelector('.settings-journal .journal-filter'); filter.value='critical'; filter.dispatchEvent(new Event('change',{bubbles:true})); })()`);
    await until(`document.querySelectorAll('.settings-journal .history-list .journal-entry').length===1`);
    assert.equal(await evaluate(`document.querySelectorAll('.settings-journal .active-problems .journal-entry').length`), 1);

    const layout = await evaluate(`(() => { const panel=document.querySelector('.settings-journal'); const resizer=panel.querySelector('.journal-resizer');
        const before=panel.style.width; resizer.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowLeft',bubbles:true})); const after=panel.style.width;
        const button=panel.querySelector('.journal-collapse'); button.click(); const collapsed=panel.dataset.collapsed; const bodyHidden=panel.querySelector('.journal-body').hidden;
        button.click(); return { before, after, collapsed, bodyHidden, expanded:panel.dataset.collapsed, bodyVisible:!panel.querySelector('.journal-body').hidden }; })()`);
    assert.notEqual(layout.before, layout.after); assert.equal(layout.collapsed, 'true'); assert.equal(layout.bodyHidden, true);
    assert.equal(layout.expanded, 'false'); assert.equal(layout.bodyVisible, true);
    await wait(300);
    assert.equal(state.preferences['settings.journal']?.collapsed, false);
    assert.deepEqual(state.preferences['settings.journal'], { width:380, collapsed:false });
    assert.deepEqual(state.rejectedPreferences, []);

    // Copy and save use the current active problems and history.
    await evaluate(`(() => { const filter=document.querySelector('.settings-journal .journal-filter'); filter.value='all'; filter.dispatchEvent(new Event('change',{bubbles:true})); })()`);
    await until(`document.querySelectorAll('.settings-journal .history-list .journal-entry').length===3`);
    await evaluate(`window.__copied=''; Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async text=>{window.__copied=text;}}});
        window.__saved=null; window.__clicked=0; const originalCreate=URL.createObjectURL; URL.createObjectURL=blob=>{window.__saved=blob;return 'blob:mock';};
        HTMLAnchorElement.prototype.click=function(){window.__clicked++;};`);
    await evaluate(`[...document.querySelectorAll('.settings-journal .journal-controls button')].find(b=>b.textContent.includes('Скопировать')).click()`);
    await until(`window.__copied.length>0`);
    const copied = await evaluate(`window.__copied`);
    assert.match(copied, /Активные проблемы/); assert.match(copied, /История событий/); assert.match(copied, /Критическое событие/);
    await evaluate(`[...document.querySelectorAll('.settings-journal .journal-controls button')].find(b=>b.textContent.includes('Сохранить')).click()`);
    await until(`window.__clicked===1 && window.__saved instanceof Blob`);
    const saved = await evaluate(`window.__saved.text()`);
    assert.match(saved, /Важное событие/);

    // A selection inside an active problem survives a data refresh and retries when cleared.
    await evaluate(`(() => { const entry=document.querySelector('.settings-journal .active-problems .journal-entry'); const range=document.createRange();
        range.selectNodeContents(entry.querySelector('.journal-description')); const selection=getSelection(); selection.removeAllRanges(); selection.addRange(range); })()`);
    state.issues[0].count = 5; state.issues[0].text = 'Обновлённое описание';
    await evaluate(`(() => { const filter=document.querySelector('.settings-journal .journal-filter'); filter.value='all'; filter.dispatchEvent(new Event('change',{bubbles:true})); })()`);
    await wait(600);
    assert.equal(await evaluate(`!getSelection().isCollapsed`), true);
    const held = await evaluate(`document.querySelector('.settings-journal .active-problems .journal-entry').innerText`);
    assert.match(held, /Не удалось завершить копирование/); assert.doesNotMatch(held, /Обновлённое описание/);
    await evaluate(`getSelection().removeAllRanges(); document.querySelector('.settings-journal .journal-filter').dispatchEvent(new Event('change',{bubbles:true}))`);
    await wait(700);
    const updated = await evaluate(`document.querySelector('.settings-journal .active-problems .journal-entry').innerText`);
    assert.match(updated, /Обновлённое описание/); assert.match(updated, /повторов: 5/);

    // Keyed journal nodes keep focus when an earlier problem disappears.
    state.issues.push({ key:'database', severity:'yellow', text:'Нет связи с базой', cause:'Проверь PostgreSQL',
        action:'Повтори операцию', count:1, since:iso(-1000), lastSeen:iso(0), route:'general' });
    await evaluate(`document.querySelector('.settings-journal .journal-filter').dispatchEvent(new Event('change',{bubbles:true}))`);
    await until(`document.querySelectorAll('.settings-journal .active-problems .journal-entry').length===2`);
    await evaluate(`(() => { const entry=[...document.querySelectorAll('.settings-journal .active-problems .journal-entry')].find(node=>node.dataset.key==='database');
        const button=entry.querySelector('.journal-go'); window.__focusButton=button; button.focus(); })()`);
    assert.equal(await evaluate(`document.activeElement===window.__focusButton`), true);
    state.issues = state.issues.filter(issue => issue.key !== 'backup');
    await evaluate(`document.querySelector('.settings-journal .journal-filter').dispatchEvent(new Event('change',{bubbles:true}))`);
    await until(`document.querySelectorAll('.settings-journal .active-problems .journal-entry').length===1 && document.querySelector('.settings-journal .active-problems .journal-entry').dataset.key==='database'`);
    const focusAfter = await evaluate(`({ same:document.activeElement===window.__focusButton, connected:window.__focusButton.isConnected,
        activeKey:document.activeElement.closest('.journal-entry')?.dataset.key||null, activeIsGo:document.activeElement.classList.contains('journal-go') })`);
    assert.deepEqual(focusAfter, { same:true, connected:true, activeKey:'database', activeIsGo:true });

    // A selection from an active problem to a history title keeps both ends
    // while the history title and the active text change on the server.
    await evaluate(`(() => {
        const activeEntry=document.querySelector('.settings-journal .active-problems .journal-entry');
        const description=activeEntry.querySelector('.journal-description').firstChild;
        const historyEntry=[...document.querySelectorAll('.settings-journal .history-list .journal-entry')].find(node=>node.dataset.journalId==='history:audit:1');
        const title=historyEntry.querySelector('strong').firstChild;
        const range=document.createRange(); range.setStart(description,0); range.setEnd(title,title.length);
        const selection=getSelection(); selection.removeAllRanges(); selection.addRange(range);
        window.__crossSelection={ anchor:selection.anchorNode, focus:selection.focusNode, title, text:selection.toString() };
    })()`);
    state.entries[0].title = 'Обновлённое критическое событие';
    state.issues[0].text = 'Новое описание проблемы';
    await evaluate(`document.querySelector('.settings-journal .journal-filter').dispatchEvent(new Event('change',{bubbles:true}))`);
    await wait(500);
    const crossHeld = await evaluate(`(() => { const saved=window.__crossSelection, selection=getSelection();
        return { collapsed:selection.isCollapsed, anchorSame:selection.anchorNode===saved.anchor, focusSame:selection.focusNode===saved.focus,
            focusConnected:saved.focus.isConnected, text:selection.toString(), oldText:saved.text,
            titleText:saved.title.textContent, activeText:document.querySelector('.settings-journal .active-problems .journal-entry .journal-description').textContent }; })()`);
    assert.equal(crossHeld.collapsed, false);
    assert.equal(crossHeld.anchorSame, true); assert.equal(crossHeld.focusSame, true); assert.equal(crossHeld.focusConnected, true);
    assert.equal(crossHeld.text, crossHeld.oldText);
    assert.equal(crossHeld.titleText, 'Критическое событие');
    assert.equal(crossHeld.activeText, 'Нет связи с базой');
    await evaluate(`getSelection().removeAllRanges()`);
    await until(`[...document.querySelectorAll('.settings-journal .history-list .journal-entry')].find(node=>node.dataset.journalId==='history:audit:1').querySelector('strong').textContent==='Обновлённое критическое событие'`);
    assert.equal(await evaluate(`document.querySelector('.settings-journal .active-problems .journal-entry .journal-description').textContent`), 'Новое описание проблемы');

    // Scroll anchoring follows the readable entry's stable id and offset when
    // a new record is inserted at the top.
    const journalEntries = state.entries;
    state.entries = Array.from({ length:32 }, (_, index) => ({ id:'scroll:' + index, kind:'health',
        time:iso(-(index + 1) * 60000), severity:'info', title:'Строка истории ' + (index + 1), detail:null, target:null,
        data:{ key:'backup' }, cause:null, action:null, route:null }));
    await evaluate(`document.querySelector('.settings-journal .journal-filter').dispatchEvent(new Event('change',{bubbles:true}))`);
    await until(`document.querySelectorAll('.settings-journal .history-list .journal-entry').length===32`);
    const anchorBefore = await evaluate(`(() => { const body=document.querySelector('.settings-journal .journal-body'); body.scrollTop=600;
        const top=body.getBoundingClientRect().top;
        const visible=[...body.querySelectorAll('.journal-entry[data-journal-id]')].map(entry=>({ entry, rect:entry.getBoundingClientRect() }))
            .filter(item=>item.rect.bottom>top+1 && item.rect.top<body.getBoundingClientRect().bottom);
        const chosen=visible.find(item=>item.rect.top>=top-1) || visible[0];
        window.__scrollAnchorNode=chosen.entry;
        return { id:chosen.entry.dataset.journalId, offset:chosen.rect.top-top, scrollTop:body.scrollTop,
            maxScroll:body.scrollHeight-body.clientHeight }; })()`);
    assert.ok(anchorBefore.maxScroll > 700 && anchorBefore.scrollTop > 0);
    state.entries.unshift({ id:'scroll:new', kind:'health', time:iso(0), severity:'info', title:'Новая запись сверху', detail:null, target:null,
        data:{ key:'backup' }, cause:null, action:null, route:null });
    await evaluate(`document.querySelector('.settings-journal .journal-filter').dispatchEvent(new Event('change',{bubbles:true}))`);
    await until(`document.querySelectorAll('.settings-journal .history-list .journal-entry').length===33 && document.querySelector('.settings-journal .history-list .journal-entry').innerText.includes('Новая запись сверху')`);
    const anchorAfter = await evaluate(`(() => { const body=document.querySelector('.settings-journal .journal-body'); const top=body.getBoundingClientRect().top;
        const node=window.__scrollAnchorNode; const rect=node.getBoundingClientRect();
        return { id:node.dataset.journalId, offset:rect.top-top, scrollTop:body.scrollTop, connected:node.isConnected }; })()`);
    assert.equal(anchorAfter.id, anchorBefore.id); assert.equal(anchorAfter.connected, true);
    assert.ok(Math.abs(anchorAfter.offset - anchorBefore.offset) <= 2, `scroll anchor moved: ${anchorBefore.offset} -> ${anchorAfter.offset}`);
    assert.ok(anchorAfter.scrollTop > anchorBefore.scrollTop);
    state.entries = journalEntries;
    await evaluate(`(() => { document.querySelector('.settings-journal .journal-body').scrollTop=0;
        document.querySelector('.settings-journal .journal-filter').dispatchEvent(new Event('change',{bubbles:true})); })()`);
    await until(`document.querySelectorAll('.settings-journal .history-list .journal-entry').length===3`);

    // A stale slow "all" response must not overwrite the newer "critical" filter.
    const selectFilter = value => `(() => { const filter=document.querySelector('.settings-journal .journal-filter'); filter.value='${value}'; filter.dispatchEvent(new Event('change',{bubbles:true})); })()`;
    state.journalDelays = { all:800, critical:0, important:0 };
    state.abortedJournal = 0;
    await evaluate(selectFilter('all'));
    await wait(150);
    await evaluate(selectFilter('critical'));
    await until(`document.querySelectorAll('.settings-journal .history-list .journal-entry').length===1 && document.querySelector('.settings-journal .history-list .journal-entry').innerText.includes('Обновлённое критическое событие')`);
    await wait(950);
    const stale = await evaluate(`({ filter:document.querySelector('.settings-journal .journal-filter').value,
        history:document.querySelectorAll('.settings-journal .history-list .journal-entry').length,
        titles:[...document.querySelectorAll('.settings-journal .history-list .journal-entry strong')].map(node=>node.textContent) })`);
    assert.equal(stale.filter, 'critical'); assert.equal(stale.history, 1);
    assert.deepEqual(stale.titles, ['Обновлённое критическое событие']);
    assert.ok(state.abortedJournal >= 1, 'superseded journal request was aborted');

    // Copy and save wait for the selection of the current filter instead of
    // exporting the snapshot left over from the previous filter.
    state.journalDelays = { all:0, critical:0, important:0 };
    await evaluate(selectFilter('all'));
    await until(`document.querySelectorAll('.settings-journal .history-list .journal-entry').length===3`);
    state.journalDelays = { all:0, critical:500, important:0 };
    await evaluate(`window.__copied=''`);
    await evaluate(selectFilter('critical'));
    await wait(40);
    await evaluate(`[...document.querySelectorAll('.settings-journal .journal-controls button')].find(b=>b.textContent.includes('Скопировать')).click()`);
    await until(`window.__copied.length>0`, 5000);
    const copiedCritical = await evaluate(`window.__copied`);
    assert.match(copiedCritical, /Обновлённое критическое событие/);
    assert.doesNotMatch(copiedCritical, /Важное событие/);
    assert.equal(await evaluate(`document.querySelectorAll('.settings-journal .history-list .journal-entry').length`), 1);
    state.journalDelays = { all:450, critical:0, important:0 };
    await evaluate(`(() => { window.__saved=null; window.__clicked=0; const filter=document.querySelector('.settings-journal .journal-filter');
        filter.value='all'; filter.dispatchEvent(new Event('change',{bubbles:true})); })()`);
    await wait(40);
    await evaluate(`[...document.querySelectorAll('.settings-journal .journal-controls button')].find(b=>b.textContent.includes('Сохранить')).click()`);
    await until(`window.__clicked===1 && window.__saved instanceof Blob`, 5000);
    const savedAll = await evaluate(`window.__saved.text()`);
    assert.match(savedAll, /Обновлённое критическое событие/); assert.match(savedAll, /Важное событие/);
    assert.equal(await evaluate(`document.querySelectorAll('.settings-journal .history-list .journal-entry').length`), 3);
    state.journalDelays = {};

    // Persistent file-integrity episode: an active red verify-files problem,
    // its raised history entry and its resolved history entry must all render
    // with the storage explanation/action and a stable journal identity.
    const beforeVerifyEntries = state.entries;
    const beforeVerifyIssues = state.issues;
    state.entries = [
        { id:'verify:raised', kind:'health', time:iso(-20000), severity:'red',
            title:'Есть отсутствующие или повреждённые сохранённые файлы.', detail:null, target:null,
            data:{ key:'verify-files', count:1, eventKind:'raised' }, cause:'Сохранённый файл отсутствует или не прошёл проверку',
            action:'Восстанови проверенную копию или проверь доступ к хранилищу', route:'storage', count:1, eventKind:'raised' },
        { id:'verify:resolved', kind:'health', time:iso(-10000), severity:'resolved',
            title:'verify-files', detail:null, target:null,
            data:{ key:'verify-files', count:2, eventKind:'resolved' }, cause:'Сохранённый файл отсутствует или не прошёл проверку',
            action:'Восстанови проверенную копию или проверь доступ к хранилищу', route:'storage', count:2, eventKind:'resolved' },
        ...beforeVerifyEntries
    ];
    state.issues = [
        { key:'verify-files', severity:'red', text:'Есть отсутствующие или повреждённые сохранённые файлы.',
            cause:'Сохранённый файл отсутствует или не прошёл проверку',
            action:'Восстанови проверенную копию или проверь доступ к хранилищу', count:2,
            since:iso(-20000), lastSeen:iso(0), route:'storage' },
        ...beforeVerifyIssues
    ];
    await evaluate(selectFilter('all'));
    await until(`document.querySelectorAll('.settings-journal .history-list .journal-entry').length===5 && !!document.querySelector('.settings-journal .active-problems .journal-entry[data-key="verify-files"]')`);
    const verifyDisplay = await evaluate(`(() => {
        const active=document.querySelector('.settings-journal .active-problems .journal-entry[data-key="verify-files"]');
        const history=[...document.querySelectorAll('.settings-journal .history-list .journal-entry')];
        const raised=history.find(node=>node.dataset.journalId==='history:verify:raised');
        const resolved=history.find(node=>node.dataset.journalId==='history:verify:resolved');
        return { activeText:active?.innerText||'', activeBadge:active?.querySelector('.journal-severity')?.textContent||'',
            raisedText:raised?.innerText||'', raisedClass:raised?.className||'',
            resolvedText:resolved?.innerText||'', resolvedTitle:resolved?.querySelector('strong')?.textContent||'' };
    })()`);
    assert.match(verifyDisplay.activeText, /Сверка файлов/);
    assert.match(verifyDisplay.activeText, /повреждённые сохранённые файлы/);
    assert.match(verifyDisplay.activeText, /Сохранённый файл отсутствует/);
    assert.match(verifyDisplay.activeText, /Восстанови проверенную копию/);
    assert.match(verifyDisplay.activeBadge, /Критическое/);
    assert.match(verifyDisplay.raisedText, /Есть отсутствующие или повреждённые сохранённые файлы/);
    assert.match(verifyDisplay.raisedClass, /\bcritical\b/);
    assert.equal(verifyDisplay.resolvedTitle, 'Устранено · Сверка файлов');
    assert.match(verifyDisplay.resolvedText, /Сохранённый файл отсутствует/);
    state.entries = beforeVerifyEntries;
    state.issues = beforeVerifyIssues;
    await evaluate(selectFilter('all'));
    await until(`document.querySelectorAll('.settings-journal .history-list .journal-entry').length===3 && !document.querySelector('.settings-journal .active-problems .journal-entry[data-key="verify-files"]')`);

    // Hidden tab: operation feed, status, facets and journal must not poll.
    // Returning to the tab triggers one refresh of each source.
    state.operations = [{ id:'op-hidden', kind:'backup', title:'Резервное копирование', subject:null, stage:'copying', state:'running',
        done:1, total:10, unit:'bytes', percent:10, perSecond:1, elapsedSeconds:1, secondsRemaining:9,
        estimatedCompletion:iso(9000), startedAt:iso(0), finishedAt:null, canCancel:true,
        cancel:{ method:'POST', path:'/workspace/operations/op-hidden/cancel' }, error:null }];
    await evaluate(`document.querySelector('#global-operation-summary').click()`);
    await until(`document.querySelector('#operations-dialog').open`);
    await evaluate(`document.querySelector('#operations-dialog').close()`);
    await wait(250);
    await evaluate(`Object.defineProperty(document,'hidden',{configurable:true,get:()=>true}); document.dispatchEvent(new Event('visibilitychange'));`);
    await wait(400);
    state.requests = [];
    await wait(13000);
    const hiddenRequests = { feed:countRequests('/api/workspace/operation-feed'), status:countRequests('/api/status'),
        facets:countRequests('/api/workspace/facets'), journal:countRequests('/api/workspace/journal'),
        projects:countRequests('/api/workspace/projects/options') };
    assert.deepEqual(hiddenRequests, { feed:0, status:0, facets:0, journal:0, projects:0 }, 'hidden tab made polling requests');
    await evaluate(`delete document.hidden; document.dispatchEvent(new Event('visibilitychange'));`);
    const wanted = [['feed', '/api/workspace/operation-feed'], ['status', '/api/status'], ['facets', '/api/workspace/facets'], ['journal', '/api/workspace/journal']];
    const visibleStarted = Date.now();
    while (Date.now() - visibleStarted < 4000 && wanted.some(([, pathname]) => countRequests(pathname) < 1)) await wait(30);
    const countsAfterVisible = Object.fromEntries(wanted.map(([name, pathname]) => [name, countRequests(pathname)]));
    assert.deepEqual(countsAfterVisible, { feed:1, status:1, facets:1, journal:1 }, 'return to visible should refresh each source once');
    await wait(220);
    const countsStillOne = Object.fromEntries(wanted.map(([name, pathname]) => [name, countRequests(pathname)]));
    assert.deepEqual(countsStillOne, { feed:1, status:1, facets:1, journal:1 }, 'return to visible must not duplicate refresh');

    // ?section=tasks and the Settings "Текущие задачи" category show the
    // central task section instead of stacking the operation-manager dialog.
    await send('Page.navigate', { url:`http://127.0.0.1:${port}/?section=tasks` });
    await until(`document.readyState==='complete' && !!document.querySelector('.settings-content .settings-section:not([hidden]) h2') && document.querySelector('.settings-content .settings-section:not([hidden]) h2').textContent==='Текущие задачи'`, 8000);
    const sharedTasks = await evaluate(`(() => { const section=document.querySelector('.settings-content .settings-section:not([hidden])');
        return { section:document.documentElement.dataset.section, heading:section?.querySelector('h2')?.textContent,
            dialogOpen:document.querySelector('#operations-dialog')?.open===true }; })()`);
    assert.equal(sharedTasks.section, 'settings'); assert.equal(sharedTasks.heading, 'Текущие задачи'); assert.equal(sharedTasks.dialogOpen, false);
    await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='Общие').click(); })()`);
    await until(`document.querySelector('.settings-content .settings-section:not([hidden]) h2')?.textContent==='Общие'`);
    await evaluate(`(() => { [...document.querySelectorAll('.settings-categories button')].find(button=>button.textContent==='Текущие задачи').click(); })()`);
    await until(`document.querySelector('.settings-content .settings-section:not([hidden]) h2')?.textContent==='Текущие задачи'`);
    assert.equal(await evaluate(`document.querySelector('#operations-dialog')?.open===true`), false);
    assert.deepEqual(errors, []);
    console.log('PASS operation center UI: simultaneous tasks, cancel, completion/failure, section switching, post-import filter refresh, journal filters/copy/save, resize/collapse, selection-preserving refresh, focus, cross-selection, scroll anchoring, stale-response guard, latest-selection export and hidden-tab polling');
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
