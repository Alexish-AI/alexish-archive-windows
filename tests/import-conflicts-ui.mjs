// Headless Chromium regression for the import conflict resolver.
// Serves the real wwwroot modules against a small synthetic HTTP API. It uses
// only artificial records, a disposable browser profile and loopback sockets;
// no PostgreSQL, installed archive, real export or external request is used.
import http from 'node:http';
import net from 'node:net';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawn } from 'node:child_process';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';
import { CONFLICT_LANGUAGES, conflictText, conflictLanguage } from '../src/Archive/wwwroot/import-conflicts-i18n.js';

const here = path.dirname(fileURLToPath(import.meta.url));
const staticRoot = path.resolve(here, '../src/Archive/wwwroot');
const mime = { '.html':'text/html; charset=utf-8', '.js':'text/javascript; charset=utf-8', '.css':'text/css; charset=utf-8',
    '.svg':'image/svg+xml', '.png':'image/png', '.ico':'image/x-icon', '.woff2':'font/woff2' };
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const clone = value => JSON.parse(JSON.stringify(value));
const ids = n => '00000000-0000-0000-0000-' + String(n).padStart(12, '0');
const files = n => '10000000-0000-0000-0000-' + String(n).padStart(12, '0');
const created = '2026-12-22T08:00:00.000Z';
const safeHtml = '<img src=x onerror="window.__conflictInjected=1">Небезопасный заголовок';
const state = {
    requests: [], posts: [], preferences: {},
    staleOnPost: new Set([ids(2), ids(4)]),
    externallyResolvedOnPost: new Set([ids(5)]),
    conflicts: [
        { id:ids(1), entity:'message', reason:'edit', source:'ChatGPT', account:'synthetic', file:files(1),
            basis:'Было: строка 1\nОбщая строка', local:'Моё: изменённая строка\nОбщая строка',
            incoming:'Из выгрузки: новый текст\nОбщая строка', version:4, resolved:null },
        { id:ids(2), entity:'chat', reason:'edit', source:'Claude', account:'synthetic', file:files(2),
            basis:'Старое название', local:'Моё название', incoming:safeHtml, version:2, resolved:null },
        { id:ids(3), entity:'identity', reason:'identity', source:'ChatGPT', account:'synthetic', file:files(3),
            basis:'', local:'', incoming:'Неясная запись: synthetic-label', version:0, resolved:null },
        { id:ids(4), entity:'message', reason:'order', source:'Gemini', account:'synthetic', file:files(4),
            basis:'A', local:'Моя версия 1', incoming:'Версия 2', version:5, resolved:null },
        { id:ids(5), entity:'profile', reason:'archived', source:'DeepSeek', account:'synthetic', file:files(5),
            basis:'Старая память', local:'Моя память', incoming:'Новая память', version:1, resolved:null }
    ]
};
const sendJson = (res, value, status = 200) => {
    if (res.destroyed || res.writableEnded) return;
    res.writeHead(status, { 'content-type':'application/json; charset=utf-8' });
    res.end(JSON.stringify(value));
};
const readBody = async req => { let body = ''; for await (const chunk of req) body += chunk; return body ? JSON.parse(body) : undefined; };
const publicConflict = item => ({
    id:item.id, entity:item.entity, reason:item.reason, created, source:item.source, account:item.account,
    file:item.file, preview:item.incoming.slice(0, 100)
});
const findConflict = id => state.conflicts.find(item => item.id === id);

const server = http.createServer(async (req, res) => {
    try {
        const url = new URL(req.url, 'http://127.0.0.1');
        const p = url.pathname;
        if (p.startsWith('/api/')) state.requests.push({ method:req.method, pathname:p });
        if (p === '/api/workspace/preferences' && req.method === 'GET') return sendJson(res, state.preferences);
        if (p.startsWith('/api/workspace/preferences/') && req.method === 'PUT') { res.writeHead(204); return res.end(); }
        if (p === '/api/workspace/facets') return sendJson(res, { sources:[], models:[], formats:[], projects:[], importStamp:1 });
        if (p === '/api/workspace/projects/options' && req.method === 'GET') return sendJson(res, []);
        if (p === '/api/language') return sendJson(res, { language:'ru' });
        if (p === '/api/status') return sendJson(res, { state:{ color:'green', lastSave:null, issues:[] }, setupComplete:true, codexRoot:'',
            suggestedCodexRoot:null, backupDirectory:'', backupIntervalHours:0, backupRetentionDays:0, collectionPaused:false,
            openOnStartup:false, notifyProblems:true, notifyBackups:true, autostart:false, extensionOrigins:[], version:'test' });
        if (p === '/api/viewer-browsers') return sendJson(res, { selectedId:null, browsers:[] });
        if (p === '/api/workspace/operation-feed') return sendJson(res, { active:[], recent:[], serverTime:new Date().toISOString() });
        if (p === '/api/workspace/journal') return sendJson(res, { active:[], health:{ color:'green', issues:[] }, entries:[] });
        if (p === '/api/workspace/about') return sendJson(res, { version:'test', build:'test', notes:'' });
        if (p === '/api/workspace/items' && req.method === 'POST') return sendJson(res, { items:[], total:0 });
        if (p === '/api/import-conflicts' && req.method === 'GET')
            return sendJson(res, state.conflicts.filter(item => item.resolved === null).map(publicConflict));
        const detail = p.match(/^\/api\/import-conflicts\/([0-9a-f-]+)$/i);
        if (detail && req.method === 'GET') {
            const item = findConflict(detail[1]);
            if (!item || item.resolved !== null) return sendJson(res, { error:'Не найдено.' }, 404);
            return sendJson(res, { basis:item.basis, incoming:item.incoming, local:item.local, version:item.version });
        }
        if (detail && req.method === 'POST') {
            const body = await readBody(req) || {};
            const item = findConflict(detail[1]);
            state.posts.push({ id:detail[1], body:clone(body) });
            if (!item || item.resolved !== null) return sendJson(res, { error:'Конфликт уже обработан.' }, 409);
            if (state.externallyResolvedOnPost.has(item.id)) {
                state.externallyResolvedOnPost.delete(item.id);
                item.resolved = 'external';
                return sendJson(res, { error:'Конфликт уже обработан.' }, 409);
            }
            if (item.entity === 'identity') {
                if (body.action !== 'keep') return sendJson(res, { error:'Проверь идентификатор в оригинале.' }, 400);
                item.resolved = 'keep';
                return sendJson(res, null);
            }
            if (body.expectedVersion !== item.version)
                return sendJson(res, { error:'Запись изменилась. Обнови сравнение.' }, 409);
            if (state.staleOnPost.has(item.id)) {
                state.staleOnPost.delete(item.id);
                item.version += 1;
                item.local = 'Моя версия 1 — уже изменено позже';
                return sendJson(res, { error:'Запись изменилась. Обнови сравнение.' }, 409);
            }
            if (!['keep', 'accept', 'merge'].includes(body.action))
                return sendJson(res, { error:'Неверное решение.' }, 400);
            if (body.action === 'keep') item.resolved = 'keep';
            if (body.action === 'accept') {
                item.local = item.incoming;
                item.version += 1;
                item.resolved = 'accept';
            }
            if (body.action === 'merge') {
                const text = body.text;
                if (typeof text !== 'string' || (item.entity === 'chat' && (text.trim().length === 0 || text.length > 500)))
                    return sendJson(res, { error:'Проверь текст решения.' }, 400);
                item.local = text;
                item.version += 1;
                item.resolved = 'merge';
            }
            return sendJson(res, null);
        }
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
const freePort = async () => {
    const probe = net.createServer();
    await new Promise(resolve => probe.listen(0, '127.0.0.1', resolve));
    const value = probe.address().port;
    await new Promise(resolve => probe.close(resolve));
    return value;
};
const cdpPort = await freePort();
const tempParent = process.env.ALEXISH_TEST_TEMP || os.tmpdir();
await fs.promises.mkdir(tempParent, { recursive:true });
const profile = await fs.promises.mkdtemp(path.join(tempParent, 'alexish-conflicts-ui-'));
const candidates = [process.env.ALEXISH_TEST_BROWSER, 'C:/Program Files/BraveSoftware/Brave-Browser/Application/brave.exe',
    'C:/Program Files/Microsoft/Edge/Application/msedge.exe', 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files/Google/Chrome/Application/chrome.exe'].filter(Boolean);
const browserPath = candidates.find(candidate => fs.existsSync(candidate));
assert.ok(browserPath, 'Set ALEXISH_TEST_BROWSER to an installed Chromium-based browser');
const browser = spawn(browserPath, ['--headless=new', '--disable-gpu', '--no-first-run', '--disable-extensions', '--lang=ru',
    '--remote-debugging-port=' + cdpPort, '--user-data-dir=' + profile, '--window-size=1400,950', 'about:blank'], { stdio:'ignore' });
let socket;
try {
    let target;
    for (let i = 0; i < 160; i++) {
        try { const list = await (await fetch(`http://127.0.0.1:${cdpPort}/json/list`)).json();
            target = list.find(item => item.type === 'page'); if (target) break; } catch {}
        await wait(150);
    }
    assert.ok(target, 'headless browser did not open a debugging target');
    socket = new WebSocket(target.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => { socket.addEventListener('open', resolve, { once:true }); socket.addEventListener('error', reject, { once:true }); });
    let sequence = 0; const pending = new Map(), errors = [], network = [];
    socket.addEventListener('message', event => {
        const message = JSON.parse(typeof event.data === 'string' ? event.data : Buffer.from(event.data).toString());
        if (message.id && pending.has(message.id)) { const item = pending.get(message.id); pending.delete(message.id);
            message.error ? item.reject(new Error(message.error.message)) : item.resolve(message.result); }
        else if (message.method === 'Runtime.exceptionThrown') errors.push(message.params.exceptionDetails.text || 'exception');
        else if (message.method === 'Network.requestWillBeSent') network.push(message.params.request.url);
    });
    const send = (method, params = {}) => new Promise((resolve, reject) => {
        const id = ++sequence; pending.set(id, { resolve, reject }); socket.send(JSON.stringify({ id, method, params }));
    });
    const evaluate = async expression => {
        const result = await send('Runtime.evaluate', { expression, awaitPromise:true, returnByValue:true });
        if (result.exceptionDetails) throw new Error(result.exceptionDetails.text + ': ' + (result.exceptionDetails.exception?.description || ''));
        return result.result.value;
    };
    const until = async (expression, label = expression, ms = 9000) => {
        const started = Date.now();
        while (Date.now() - started < ms) { if (await evaluate(expression)) return; await wait(100); }
        assert.fail('timed out: ' + label);
    };
    const click = selector => evaluate(`document.querySelector(${JSON.stringify(selector)})?.click()`);
    const text = selector => evaluate(`document.querySelector(${JSON.stringify(selector)})?.textContent ?? null`);
    const count = selector => evaluate(`document.querySelectorAll(${JSON.stringify(selector)}).length`);
    const typeInto = (selector, value) => evaluate(`(() => { const field=document.querySelector(${JSON.stringify(selector)});
        if(!field) return false; const setter=Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype,'value').set;
        setter.call(field, ${JSON.stringify(value)}); field.dispatchEvent(new Event('input',{bubbles:true})); return true; })()`);
    const unresolved = () => state.conflicts.filter(item => item.resolved === null);

    await send('Runtime.enable'); await send('Page.enable'); await send('Network.enable');
    await send('Page.navigate', { url:`http://127.0.0.1:${port}/?section=settings` });
    await until(`document.readyState==='complete' && !!document.querySelector('#global-status') && document.querySelectorAll('.settings-categories button').length>0`, 'workspace boot');

    // 1. Settings section exposes a live unresolved counter and opens conflicts explicitly.
    await evaluate(`[...document.querySelectorAll('.settings-categories button')].find(node => node.textContent.trim()==='Импорт и сбор данных').click()`);
    await until(`document.querySelector('.conflicts-entry')?.dataset.count==='5'`, 'settings conflict counter');
    assert.equal(await text('.conflicts-entry'), 'Конфликты импорта: 5');
    assert.equal(state.posts.length, 0, 'opening settings or reading the counter must not apply decisions');
    await click('.conflicts-entry');
    await until(`document.querySelectorAll('.conflict-center .conflict-row').length===5`, 'conflict list');
    assert.equal(await text('.conflict-counter'), 'Нерешённых: 5');
    assert.match(await text('.import-center .segmented'), /Конфликты импорта: 5/);
    assert.equal(await text('.conflict-row[data-id="' + ids(1) + '"] .conflict-badge'), 'Изменена рабочая версия');
    assert.equal(state.posts.length, 0, 'reading the list must not POST a decision');
    assert.equal(await count('.import-center img, .import-center script'), 0, 'preview HTML is rendered as text only');
    assert.equal(await evaluate('window.__conflictInjected ?? null'), null);
    assert.match(await text('.conflict-row[data-id="' + ids(2) + '"] .conflict-preview'), /<img src=x/);
    console.log('PASS unresolved counter, explicit transition from Import and collection, read-only list');

    // 2. Detail comparison is human-readable, literal and does not apply anything.
    await click('.conflict-row[data-id="' + ids(1) + '"] .conflict-select');
    await until(`document.querySelector('.conflict-selected-count')?.textContent==='Выбрано: 1'`, 'selection count');
    await click('.conflict-row[data-id="' + ids(1) + '"] .conflict-open');
    await until(`document.querySelector('.conflict-basis .conflict-text')?.textContent==='Было: строка 1\\nОбщая строка'`, 'detail comparison');
    assert.equal(await text('.conflict-local .conflict-text'), 'Моё: изменённая строка\nОбщая строка');
    assert.equal(await text('.conflict-incoming .conflict-text'), 'Из выгрузки: новый текст\nОбщая строка');
    assert.deepEqual(await evaluate(`[...document.querySelectorAll('.conflict-compare .conflict-panel h4')].map(node=>node.textContent)`), ['Было', 'Моё', 'Из выгрузки']);
    assert.match(await text('.conflict-summary'), /Строк: было — 2, моё — 2, из выгрузки — 2/);
    assert.match(await text('.conflict-summary'), /Моя версия и выгрузка отличаются в 1 строках/);
    assert.ok((await text('.conflict-human')).includes('Ты изменил запись'));
    assert.equal(await evaluate(`document.querySelector('.conflict-technical').open`), false, 'technical details are collapsed by default');
    assert.equal(await count('.conflict-center pre'), 0, 'no raw JSON block by default');
    assert.equal(state.posts.length, 0, 'opening a comparison must not apply anything');
    await click('.conflict-technical summary');
    await until(`document.querySelector('.conflict-technical').open===true`, 'technical details on request');
    assert.match(await text('.conflict-technical-list'), new RegExp(ids(1)));
    assert.match(await text('.conflict-technical-list'), /message/);
    console.log('PASS human before/mine/export comparison, collapsed technical details, literal text');

    // 3. Postpone keeps the draft and selection; nothing is lost or applied.
    await typeInto('.conflict-merge-text', 'Объединённый текст\nОбщая строка');
    const storedDraft = JSON.parse(await evaluate(`sessionStorage.getItem('alexish.import-conflict.draft:${ids(1)}')`));
    assert.deepEqual(storedDraft, { text:'Объединённый текст\nОбщая строка', version:4 });
    await click('.conflict-defer');
    await until(`document.querySelectorAll('.conflict-center .conflict-row').length===5 && !document.querySelector('.conflict-basis')`, 'postponed detail');
    assert.equal(await evaluate(`document.querySelector('.conflict-row[data-id="${ids(1)}"] .conflict-select').checked`), true, 'selection survives postponing');
    assert.equal(state.posts.length, 0, 'postponing applies nothing');
    assert.equal(unresolved().length, 5);
    await click('.conflict-row[data-id="' + ids(1) + '"] .conflict-open');
    await until(`document.querySelector('.conflict-merge-text')?.value==='Объединённый текст\\nОбщая строка'`, 'draft restored after postpone');
    assert.equal(state.posts.length, 0);
    await click('.conflict-defer');
    await until(`!!document.querySelector('.conflict-bulk-merge')`, 'list after second postpone');
    console.log('PASS postpone preserves draft and selection without applying');

    // 4. Bulk merge uses the draft only after explicit confirmation; cancel sends nothing.
    await click('.conflict-bulk-merge');
    await until(`!!document.querySelector('.conflict-confirm')`, 'bulk merge confirmation');
    assert.match(await text('.conflict-confirm'), /Сохранить итоговый текст\?/);
    assert.match(await text('.conflict-confirm'), /Выбрано записей: 1/);
    assert.equal(state.posts.length, 0, 'confirmation is shown before the decision is sent');
    assert.equal(findConflict(ids(1)).resolved, null);
    await click('.conflict-confirm-no');
    await until(`!document.querySelector('.conflict-confirm')`, 'cancel confirmation');
    assert.equal(state.posts.length, 0, 'cancel sends nothing');
    await click('.conflict-bulk-merge');
    await until(`!!document.querySelector('.conflict-confirm-yes')`, 'second merge confirmation');
    await click('.conflict-confirm-yes');
    await until(`document.querySelector('.conflict-result[data-id="${ids(1)}"] .conflict-result-text')?.textContent==='Сохранено: итоговый текст записан.'`, 'merge result');
    assert.equal(state.posts.length, 1);
    assert.deepEqual(state.posts[0], { id:ids(1), body:{ action:'merge', expectedVersion:4, text:'Объединённый текст\nОбщая строка' } });
    assert.equal(findConflict(ids(1)).resolved, 'merge');
    assert.equal(findConflict(ids(1)).local, 'Объединённый текст\nОбщая строка');
    await until(`document.querySelectorAll('.conflict-center .conflict-row').length===4 && document.querySelector('.conflict-counter')?.textContent==='Нерешённых: 4'`, 'list after merge');
    await until(`document.querySelector('.conflicts-entry')?.dataset.count==='4'`, 'settings counter after merge');
    assert.match(await text('.import-center .segmented'), /Конфликты импорта: 4/);
    assert.equal(await evaluate(`document.querySelector('.conflict-result[data-id="${ids(1)}"] .conflict-result-text').textContent`), 'Сохранено: итоговый текст записан.');
    console.log('PASS selected merge, explicit confirmation before overwrite, cancel, per-record status, live counters');

    // 5. Identity conflict: only "keep in original" is accepted and reported.
    await click('.conflict-row[data-id="' + ids(3) + '"] .conflict-select');
    await until(`document.querySelector('.conflict-selected-count')?.textContent==='Выбрано: 1'`, 'identity selected');
    await click('.conflict-bulk-keep');
    await until(`!!document.querySelector('.conflict-confirm')`, 'identity keep confirmation');
    assert.match(await text('.conflict-confirm'), /Оставить мою версию\?/);
    assert.equal(state.posts.length, 1);
    await click('.conflict-confirm-yes');
    await until(`document.querySelector('.conflict-result[data-id="${ids(3)}"] .conflict-result-text')?.textContent==='Сохранено: запись оставлена в оригинале.'`, 'identity result');
    assert.deepEqual(state.posts[1], { id:ids(3), body:{ action:'keep', expectedVersion:0, text:null } });
    assert.equal(findConflict(ids(3)).resolved, 'keep');
    await until(`document.querySelectorAll('.conflict-center .conflict-row').length===3 && document.querySelector('.conflict-counter')?.textContent==='Нерешённых: 3'`, 'list after identity keep');
    console.log('PASS identity record kept in original with its own status');

    // 6. Literal HTML in a chat title, validation before confirmation, then postpone.
    await click('.conflict-row[data-id="' + ids(2) + '"] .conflict-open');
    await until(`document.querySelector('.conflict-incoming .conflict-text')?.textContent?.includes('<img src=x')`, 'safe chat comparison');
    assert.equal(await count('.conflict-center img, .conflict-center script'), 0, 'chat comparison stays literal');
    assert.equal(await evaluate('window.__conflictInjected ?? null'), null);
    assert.equal(await text('.conflict-detail-meta'), 'Claude · synthetic · Изменена рабочая версия');
    await typeInto('.conflict-merge-text', '   ');
    await click('.conflict-detail-merge');
    await until(`document.querySelector('.conflict-detail-status')?.dataset.key==='statusInvalid'`, 'invalid chat title validation');
    assert.equal(await count('.conflict-confirm'), 0, 'invalid title never opens confirmation');
    assert.equal(state.posts.length, 2, 'invalid title sends no request');
    // A concurrent change after the comparison was opened must not overwrite it.
    await click('.conflict-detail-accept');
    await until(`!!document.querySelector('.conflict-confirm-yes')`, 'detail stale confirmation');
    await click('.conflict-confirm-yes');
    await until(`document.querySelector('.conflict-detail-status')?.dataset.key==='staleRefreshed'`, 'detail stale refreshed status');
    assert.match(await text('.conflict-detail-status'), /Запись изменилась после открытия сравнения/);
    assert.equal(await text('.conflict-local .conflict-text'), 'Моя версия 1 — уже изменено позже');
    await until(`document.querySelector('.conflict-warning')?.textContent?.includes('Черновик был сохранён для прежней версии')`, 'stale draft warning');
    assert.equal(findConflict(ids(2)).resolved, null, 'stale detail decision was not applied');
    assert.equal(findConflict(ids(2)).version, 3);
    await wait(1600);
    assert.equal(state.posts.filter(item => item.id === ids(2)).length, 1, 'stale detail decision is not retried automatically');
    await click('.conflict-defer');
    await until(`document.querySelectorAll('.conflict-center .conflict-row').length===3`, 'postponed chat comparison');
    assert.equal(unresolved().length, 3);
    console.log('PASS literal HTML safety, invalid title handling, stale detail refresh without overwrite');

    // 7. Multi-select accept: success, stale version and already handled get individual statuses.
    for (const id of [ids(2), ids(4), ids(5)]) {
        await click(`.conflict-row[data-id="${id}"] .conflict-select`);
        await until(`document.querySelector('.conflict-row[data-id="${id}"] .conflict-select').checked===true`, 'selected ' + id);
    }
    await until(`document.querySelector('.conflict-selected-count')?.textContent==='Выбрано: 3'`, 'three selected');
    await click('.conflict-bulk-accept');
    await until(`!!document.querySelector('.conflict-confirm')`, 'multi accept confirmation');
    assert.match(await text('.conflict-confirm'), /Принять версию из выгрузки\?/);
    assert.match(await text('.conflict-confirm'), /Выбрано записей: 3/);
    assert.equal(state.posts.length, 3, 'multi-select prefetch is read-only');
    await click('.conflict-confirm-yes');
    await until(`document.querySelector('.conflict-result[data-id="${ids(2)}"] .conflict-result-text')?.textContent==='Сохранено: принята версия из выгрузки.'
        && document.querySelector('.conflict-result[data-id="${ids(4)}"] .conflict-result-text')?.textContent?.startsWith('Не применено: запись уже изменилась')
        && document.querySelector('.conflict-result[data-id="${ids(5)}"] .conflict-result-text')?.textContent==='Уже обработано: конфликт решён ранее.'`, 'three individual results');
    assert.equal(state.posts.length, 6, 'one POST per selected record, no silent retry');
    assert.deepEqual(state.posts.filter(item => item.id === ids(2)).map(item => item.body), [
        { action:'accept', expectedVersion:2, text:null },
        { action:'accept', expectedVersion:3, text:null }
    ]);
    assert.deepEqual(state.posts.filter(item => item.id === ids(4)).map(item => item.body), [{ action:'accept', expectedVersion:5, text:null }]);
    assert.deepEqual(state.posts.filter(item => item.id === ids(5)).map(item => item.body), [{ action:'accept', expectedVersion:1, text:null }]);
    assert.equal(findConflict(ids(2)).resolved, 'accept');
    assert.equal(findConflict(ids(2)).local, safeHtml);
    assert.equal(findConflict(ids(4)).resolved, null);
    assert.equal(findConflict(ids(4)).version, 6);
    assert.equal(findConflict(ids(5)).resolved, 'external');
    await until(`document.querySelectorAll('.conflict-center .conflict-row').length===1 && document.querySelector('.conflict-counter')?.textContent==='Нерешённых: 1'`, 'list after mixed batch');
    assert.equal(await count('.conflict-row[data-id="' + ids(4) + '"]'), 1);
    await until(`document.querySelector('.conflicts-entry')?.dataset.count==='1'`, 'settings counter after batch');
    await wait(1600);
    assert.equal(state.posts.filter(item => item.id === ids(4)).length, 1, 'stale version is not retried automatically');
    console.log('PASS multi-select statuses: accepted, stale version, already handled; no automatic retry');

    // 8. Reopen the stale record, confirm from the refreshed version and finish at zero.
    await click('.conflict-row[data-id="' + ids(4) + '"] .conflict-open');
    await until(`document.querySelector('.conflict-local .conflict-text')?.textContent==='Моя версия 1 — уже изменено позже'`, 'refreshed local version');
    await click('.conflict-detail-accept');
    await until(`!!document.querySelector('.conflict-confirm-yes')`, 'detail accept confirmation');
    assert.equal(state.posts.length, 6, 'detail confirmation also precedes POST');
    await click('.conflict-confirm-yes');
    await until(`document.querySelector('.conflict-detail-status')?.dataset.key==='statusOkAccept'`, 'detail accepted status');
    const last = state.posts.at(-1);
    assert.deepEqual(last, { id:ids(4), body:{ action:'accept', expectedVersion:6, text:null } });
    assert.equal(findConflict(ids(4)).resolved, 'accept');
    assert.equal(findConflict(ids(4)).local, 'Версия 2');
    await until(`document.querySelector('.conflicts-entry')?.dataset.count==='0'`, 'zero counter');
    await click('.conflict-defer');
    await until(`document.querySelector('.conflict-empty')?.textContent==='Нерешённых конфликтов нет.' && document.querySelector('.conflict-counter')?.textContent==='Нерешённых: 0'`, 'empty state');
    assert.equal(await text('.conflicts-entry'), 'Конфликты импорта: 0');
    assert.equal(unresolved().length, 0);
    assert.equal(await text('.conflict-row-status'), null);
    console.log('PASS refreshed version applied only after new confirmation; zero unresolved counter');

    // 8b. Version changes must not turn untouched server text into a draft, while
    // a genuinely typed draft survives a stale confirmation and is never retried.
    const lateId = ids(6);
    state.conflicts.push({ id:lateId, entity:'message', reason:'edit', source:'ChatGPT', account:'synthetic',
        file:files(6), basis:'Было', local:'Старый серверный текст', incoming:'Входящий синтетический текст',
        version:7, resolved:null });
    const postsBeforeDraft = state.posts.length;
    await click('.conflict-refresh');
    await until(`document.querySelector('.conflict-counter')?.textContent==='Нерешённых: 1'`, 'late conflict listed');
    await click('.conflict-row[data-id="' + lateId + '"] .conflict-open');
    await until(`document.querySelector('.conflict-merge-text')?.value==='Старый серверный текст'`, 'initial untouched text');
    await click('.conflict-defer');
    await until(`!document.querySelector('.conflict-basis')`, 'back without editing');
    assert.equal(await evaluate(`sessionStorage.getItem('alexish.import-conflict.draft:${lateId}')`), null,
        'untouched old server text is not stored as a draft');
    findConflict(lateId).version = 8;
    findConflict(lateId).local = 'Новый серверный текст после обновления';
    await click('.conflict-row[data-id="' + lateId + '"] .conflict-open');
    await until(`document.querySelector('.conflict-merge-text')?.value==='Новый серверный текст после обновления'`,
        'refreshed server text replaces untouched old text');
    assert.equal(await count('.conflict-warning'), 0, 'untouched text creates no stale draft warning');
    await typeInto('.conflict-merge-text', 'Реально введённый черновик');
    assert.deepEqual(JSON.parse(await evaluate(`sessionStorage.getItem('alexish.import-conflict.draft:${lateId}')`)),
        { text:'Реально введённый черновик', version:8 }, 'typed draft is saved for the viewed version');
    await click('.conflict-defer');
    await until(`!document.querySelector('.conflict-basis')`, 'back with typed draft');
    await click('.conflict-row[data-id="' + lateId + '"] .conflict-open');
    await until(`document.querySelector('.conflict-merge-text')?.value==='Реально введённый черновик'`,
        'typed draft restored after reopening');
    assert.equal(await count('.conflict-warning'), 0, 'matching typed draft is not stale yet');
    // The record changes after the comparison was opened, before confirmation.
    findConflict(lateId).version = 9;
    findConflict(lateId).local = 'Ещё один новый серверный текст';
    await click('.conflict-detail-merge');
    await until(`!!document.querySelector('.conflict-confirm-yes')`, 'typed draft confirmation');
    await click('.conflict-confirm-yes');
    await until(`document.querySelector('.conflict-detail-status')?.dataset.key==='staleRefreshed'`, 'stale merge rejected and refreshed');
    assert.equal(await text('.conflict-local .conflict-text'), 'Ещё один новый серверный текст', 'fresh server text is shown');
    assert.equal(await evaluate(`document.querySelector('.conflict-merge-text')?.value`), 'Реально введённый черновик',
        'typed draft is preserved after 409');
    await until(`document.querySelector('.conflict-warning')?.textContent?.includes('Черновик был сохранён для прежней версии')`,
        'typed draft marked stale after rejected merge');
    assert.deepEqual(JSON.parse(await evaluate(`sessionStorage.getItem('alexish.import-conflict.draft:${lateId}')`)),
        { text:'Реально введённый черновик', version:8 }, 'draft keeps its original version after rejection');
    assert.equal(state.posts.filter(item => item.id === lateId).length, 1, 'only one explicitly confirmed request was sent');
    assert.equal(findConflict(lateId).resolved, null, 'stale typed draft was not applied by the rejected request');
    assert.equal(findConflict(lateId).version, 9);
    assert.equal(findConflict(lateId).local, 'Ещё один новый серверный текст');
    await wait(1600);
    assert.equal(state.posts.filter(item => item.id === lateId).length, 1, 'stale typed draft is not retried automatically');
    assert.equal(state.posts.length, postsBeforeDraft + 1, 'draft scenario sends no other writes');
    await click('.conflict-defer');
    await until(`!document.querySelector('.conflict-basis') && !!document.querySelector('.conflict-refresh')`, 'back to list after draft scenario');
    findConflict(lateId).resolved = 'keep';
    await click('.conflict-refresh');
    await until(`document.querySelector('.conflict-empty') && document.querySelector('.conflict-counter')?.textContent==='Нерешённых: 0'
        && document.querySelector('.conflicts-entry')?.dataset.count==='0'`, 'draft scenario cleanup');
    console.log('PASS untouched text is not a draft; typed draft survives stale 409, stays visible and is not retried');

    // 9. All task-local translations are selected by documentElement.lang, with English fallback and RTL Arabic.
    for (const requested of [...CONFLICT_LANGUAGES, 'xx-YY']) {
        const expected = conflictLanguage(requested);
        await evaluate(`(() => { document.documentElement.lang=${JSON.stringify(requested)}; document.querySelector('.conflict-refresh').click(); })()`);
        await until(`document.querySelector('.conflict-center')?.dataset.language===${JSON.stringify(expected)}
            && document.querySelector('.conflict-center h3')?.textContent===${JSON.stringify(conflictText(expected, 'title'))}
            && document.querySelector('.conflict-empty')?.textContent===${JSON.stringify(conflictText(expected, 'empty'))}`, 'language ' + requested);
        assert.equal(await text('.conflict-center h3'), conflictText(expected, 'title'));
        assert.equal(await text('.conflict-refresh'), conflictText(expected, 'refresh'));
        assert.equal(await text('.conflict-counter'), conflictText(expected, 'unresolved', { n:0 }));
        assert.equal(await evaluate(`document.querySelector('.conflict-center').dir`), expected === 'ar' ? 'rtl' : 'ltr');
        assert.equal(await evaluate(`getComputedStyle(document.querySelector('.conflict-center')).direction`), expected === 'ar' ? 'rtl' : 'ltr');
        assert.equal(await evaluate(`document.querySelector('.conflict-center').lang`), expected);
    }
    console.log('PASS ru,en,es,de,fr,pt-BR,zh-CN,ja,ko,ar + English fallback and RTL');

    assert.deepEqual(errors, [], 'no uncaught browser exceptions');
    assert.ok(network.length > 0);
    assert.ok(network.every(value => value.startsWith(`http://127.0.0.1:${port}/`) || value.startsWith('data:') || value === 'about:blank'),
        'only the loopback synthetic fixture was requested');
    assert.ok(state.requests.every(item => item.pathname.startsWith('/api/')));
    console.log('ALL IMPORT CONFLICT UI CHECKS PASSED');
} finally {
    if (socket?.readyState === 1) socket.close();
    if (browser.exitCode === null) {
        const exited = new Promise(resolve => browser.once('exit', resolve));
        browser.kill();
        await Promise.race([exited, wait(3000)]);
    }
    await new Promise(resolve => server.close(resolve));
    await fs.promises.rm(profile, { recursive:true, force:true }).catch(() => {});
}
