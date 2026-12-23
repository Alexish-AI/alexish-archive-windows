// Headless Chromium regression for 0.8.2: chat date column and headers,
// message date/time visibility and text zoom, project/document zoom, and the
// resizable journal above the old 640 px ceiling. Synthetic API only; uses a
// disposable browser profile and never the installed app or owner settings.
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
const clone = value => JSON.parse(JSON.stringify(value));
const CHAT_A = '11111111-1111-1111-1111-111111111111';
const CHAT_B = '22222222-2222-2222-2222-222222222222';
const PROJECT = '33333333-3333-3333-3333-333333333333';
const FILE = '44444444-4444-4444-4444-444444444444';
const messageId = n => '00000000-0000-0000-0000-' + String(n).padStart(12, '0');
const start = Date.parse('2026-01-21T12:24:04.042Z'), end = Date.parse('2026-01-21T12:30:17.457Z');
const messageTime = i => new Date(Math.round(start + (end - start) * i / 11)).toISOString();
const messages = Array.from({ length: 12 }, (_, index) => {
    const assistant = index % 2 === 1;
    const text = index === 1
        ? 'Короткий ответ с **разметкой**.\n\n> Цитата для проверки масштаба.\n\n```js\nconst synthetic = 1;\n```'
        : (assistant ? 'Синтетический ответ для проверки читаемой реплики и прокрутки.' : 'Синтетический вопрос для проверки читаемой реплики и прокрутки.');
    return { id:messageId(index + 1), external_id:'m' + (index + 1), role:assistant ? 'assistant' : 'user', text, length:text.length,
        version:0, original_preview:null, bookmarked:false, time:messageTime(index), source_time:messageTime(index), received_at:'2026-12-13T23:55:38.949Z',
        parent_id:index ? messageId(index) : null, source_created_at:messageTime(index), source_updated_at:'2026-02-01T10:00:00Z',
        exported_at:'2026-02-02T10:00:00Z', archive_added_at:'2026-12-13T23:55:38.949Z', archive_modified_at:'2026-12-14T00:00:00Z',
        attachments:[], missing:[] };
});
const chat = { id:CHAT_A, title:'Синтетическая беседа', original_title:'Синтетическая беседа', source:'ChatGPT', model:'synthetic', hidden:false,
    model_access:true, category:null, title_version:0, source_created_at:null, source_updated_at:'2026-01-21T12:31:30.237Z', exported_at:null,
    archive_added_at:'2026-12-13T23:55:38.949Z', archive_modified_at:null, linked_message_time:null, event_count:0 };
const chatPage = () => ({ chat, messages, offset:0, total:messages.length, limit:40 });
const project = { id:PROJECT, entity:'project', type:'project', name:'Синтетический проект', description:'Описание синтетического проекта для проверки масштаба.',
    changed:'2026-12-15T10:00:00Z', archiveAddedAt:'2026-12-15T10:00:00Z', sourceCreatedAt:null, sourceUpdatedAt:null, exportedAt:null,
    archiveModifiedAt:null, size:0, count:1, model:null, source:null, archived:false };
const file = { entity:'file', type:'document', id:FILE, name:'Synthetic note.md', source:'Synthetic', model:null, chatId:null, chatName:null,
    archived:false, parentArchived:false, added:'2026-12-15T10:00:00Z', changed:'2026-12-15T10:00:00Z', archiveAddedAt:'2026-12-15T10:00:00Z',
    archiveModifiedAt:null, sourceCreatedAt:'2026-01-21T10:00:00Z', sourceUpdatedAt:null, exportedAt:null, size:60, mime:'text/markdown', format:'md',
    projects:[], libraries:[] };
const chatItem = (id, name, sourceCreatedAt, firstMessageAt, lastMessageAt, archiveAddedAt) => ({ entity:'chat', type:'chat', id, name,
    source:'ChatGPT', model:'synthetic', archived:false, parentArchived:false, added:archiveAddedAt, changed:null,
    sourceCreatedAt, sourceUpdatedAt:'2026-01-21T12:31:30.237Z', exportedAt:null, archiveAddedAt, archiveModifiedAt:null,
    linkedMessageTime:null, lastMessageAt, firstMessageAt, size:null, mime:null, format:null, relevance:null, projects:[], libraries:[] });
const chatItems = [
    chatItem(CHAT_A, 'Синтетическая беседа без исходной даты', null, '2026-01-21T12:24:04.042Z', '2026-01-21T12:30:17.457Z', '2026-12-13T23:55:38.949Z'),
    chatItem(CHAT_B, 'Синтетическая беседа с точной датой', '2026-01-21T10:00:00.000Z', '2026-01-21T11:00:00.000Z', '2026-01-21T12:30:00.000Z', '2026-12-14T01:00:00.000Z')
];
const state = {
    preferences: {
        general: { start:'chats', theme:'dark', fontSize:14 },
        'chats.list': { order:['name','date'], visible:['name','date'], widths:{}, sort:'date', desc:true, date:'short', bytes:'auto',
            chatDate:'lastMessage', chatDateVersion:2, mode:'list' },
        'viewer.zoom': { chat:100, document:100 },
        'settings.journal': { width:640, collapsed:false }
    },
    requests: [], prefPuts: [], itemsBodies: [], rejected: []
};
const sendJson = (res, value, status = 200) => { res.writeHead(status, { 'content-type':'application/json; charset=utf-8' }); res.end(JSON.stringify(value)); };
const readBody = async req => { let body=''; for await (const chunk of req) body += chunk; return body ? JSON.parse(body) : undefined; };
const server = http.createServer(async (req, res) => {
    try {
        const url = new URL(req.url, 'http://127.0.0.1');
        const p = url.pathname;
        if (p.startsWith('/api/')) state.requests.push({ method:req.method, pathname:p, query:url.searchParams.toString(), at:Date.now() });
        if (p === '/api/workspace/preferences' && req.method === 'GET') return sendJson(res, state.preferences);
        if (p.startsWith('/api/workspace/preferences/') && req.method === 'PUT') {
            const body = await readBody(req), key = decodeURIComponent(p.slice('/api/workspace/preferences/'.length));
            if (key === 'viewer.zoom') {
                if (!body || !Number.isInteger(body.chat) || !Number.isInteger(body.document) || body.chat < 70 || body.chat > 200 ||
                    body.document < 70 || body.document > 200) { state.rejected.push(key); return sendJson(res, { error:'Неверный масштаб.' }, 400); }
                state.preferences[key] = { chat:body.chat, document:body.document };
            } else if (key === 'settings.journal') {
                if (!body || !Number.isInteger(body.width) || body.width < 280 || body.width > 2000 || typeof body.collapsed !== 'boolean') {
                    state.rejected.push(key); return sendJson(res, { error:'Неверная ширина журнала.' }, 400);
                }
                state.preferences[key] = { width:body.width, collapsed:body.collapsed };
            } else if (key === 'chat.presentation' || key === 'chats.list') {
                state.preferences[key] = clone(body);
            } else { state.rejected.push(key); return sendJson(res, { error:'Неверные настройки отображения.' }, 400); }
            state.prefPuts.push({ key, value:clone(body) });
            res.writeHead(204); return res.end();
        }
        if (p === '/api/workspace/facets') return sendJson(res, { sources:['ChatGPT'], models:['synthetic'], formats:['md'], projects:[{ id:PROJECT, name:project.name }], importStamp:1 });
        if (p === '/api/workspace/projects/options' && req.method === 'GET') return sendJson(res, [{ id:PROJECT, name:project.name }]);
        if (p === '/api/language') return sendJson(res, { language:'ru' });
        if (p === '/api/status') return sendJson(res, { state:{ color:'green', lastSave:null, issues:[] }, setupComplete:true, codexRoot:'', suggestedCodexRoot:null,
            backupDirectory:'', backupIntervalHours:0, backupRetentionDays:0, collectionPaused:false, openOnStartup:false, notifyProblems:true, notifyBackups:true,
            autostart:false, extensionOrigins:[], version:'test' });
        if (p === '/api/viewer-browsers') return sendJson(res, { selectedId:null, browsers:[] });
        if (p === '/api/workspace/operation-feed') return sendJson(res, { active:[], recent:[], serverTime:new Date().toISOString() });
        if (p === '/api/workspace/journal') return sendJson(res, { active:[], health:{ color:'green', issues:[] }, entries:[] });
        if (p === '/api/workspace/about') return sendJson(res, { version:'test', build:'test', notes:'' });
        if (p === '/api/workspace/items' && req.method === 'POST') {
            const body = await readBody(req) || {};
            state.itemsBodies.push(body);
            if (body.section === 'chats') return sendJson(res, { items:chatItems, total:chatItems.length });
            if (body.section === 'project-items') return sendJson(res, { items:[file], total:1 });
            return sendJson(res, { items:[], total:0 });
        }
        if (p === '/api/workspace/projects/list' && req.method === 'POST') return sendJson(res, { items:[project], total:1 });
        if (p === '/api/workspace/projects/' + PROJECT && req.method === 'GET') return sendJson(res, project);
        if (p === '/api/workspace/projects/' + PROJECT && req.method === 'PUT') return sendJson(res, project);
        if (p === '/api/workspace/projects/' + PROJECT + '/links' && req.method === 'PUT') return sendJson(res, {});
        if (p === '/api/workspace/chats/' + CHAT_A && req.method === 'POST') return sendJson(res, chatPage());
        if (p === '/api/workspace/chats/' + CHAT_B && req.method === 'POST') return sendJson(res, chatPage());
        if (p.startsWith('/api/workspace/chats/') && p.endsWith('/position') && req.method === 'GET') return sendJson(res, null);
        if (p.startsWith('/api/workspace/chats/') && (p.endsWith('/position') || p.endsWith('/bookmarks/x')) && req.method === 'PUT') { res.writeHead(204); return res.end(); }
        if (p === '/api/files/' + FILE && req.method === 'GET') { res.writeHead(200, { 'content-type':'text/markdown; charset=utf-8' }); return res.end('# Synthetic document\n\nText for document zoom.'); }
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
const profile = await fs.promises.mkdtemp(path.join(os.tmpdir(), 'alexish-082-ui-'));
const candidates = [process.env.ALEXISH_TEST_BROWSER, 'C:/Program Files/BraveSoftware/Brave-Browser/Application/brave.exe',
    'C:/Program Files/Microsoft/Edge/Application/msedge.exe', 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files/Google/Chrome/Application/chrome.exe'].filter(Boolean);
const browserPath = candidates.find(candidate => fs.existsSync(candidate));
assert.ok(browserPath, 'Set ALEXISH_TEST_BROWSER to an installed Chromium-based browser');
const cdpPort = 19352;
const browser = spawn(browserPath, ['--headless=new', '--disable-gpu', '--no-first-run', '--disable-extensions', '--lang=ru',
    '--remote-debugging-port=' + cdpPort, '--user-data-dir=' + profile, '--window-size=1400,950', 'about:blank'], { stdio:'ignore' });
let socket;
try {
    let target;
    for (let i = 0; i < 120; i++) {
        try { const list = await (await fetch(`http://127.0.0.1:${cdpPort}/json/list`)).json(); target = list.find(item => item.type === 'page'); if (target) break; } catch {}
        await wait(150);
    }
    assert.ok(target, 'headless browser did not open a debugging target');
    socket = new WebSocket(target.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => { socket.addEventListener('open', resolve, { once:true }); socket.addEventListener('error', reject, { once:true }); });
    let sequence = 0; const pending = new Map(), errors = [];
    socket.addEventListener('message', event => {
        const message = JSON.parse(typeof event.data === 'string' ? event.data : Buffer.from(event.data).toString());
        if (message.id && pending.has(message.id)) { const item = pending.get(message.id); pending.delete(message.id);
            message.error ? item.reject(new Error(message.error.message)) : item.resolve(message.result); }
        else if (message.method === 'Runtime.exceptionThrown') errors.push(message.params.exceptionDetails.text || 'exception');
    });
    const send = (method, params = {}) => new Promise((resolve, reject) => { const id = ++sequence; pending.set(id, { resolve, reject }); socket.send(JSON.stringify({ id, method, params })); });
    const evaluate = async expression => { const result = await send('Runtime.evaluate', { expression, awaitPromise:true, returnByValue:true });
        if (result.exceptionDetails) throw new Error(result.exceptionDetails.text); return result.result.value; };
    const until = async (expression, ms = 7000) => { const started = Date.now(); while (Date.now() - started < ms) { if (await evaluate(expression)) return; await wait(100); } assert.fail('timed out: ' + expression); };
    const navigate = async suffix => { await send('Page.navigate', { url:`http://127.0.0.1:${port}/${suffix}` });
        await until(`document.readyState==='complete' && !!document.querySelector('#global-status')`); };
    const openChat = async (id) => { await until(`document.querySelectorAll('.view-chats .row-name').length>=2`);
        await evaluate(`document.querySelector('.view-chats .row[data-key="${id}"] .row-name, .view-chats tr[data-key="${id}"] .row-name')?.click()
            ?? [...document.querySelectorAll('.view-chats .row-name')].find(node=>node.textContent.includes('${id === CHAT_A ? 'без исходной' : 'с точной'}'))?.click()`);
        await until(`!!document.querySelector('.chat-preview .reader-zoom') && document.querySelectorAll('.chat-message').length>=12`); };

    await send('Runtime.enable'); await send('Page.enable');
    await send('Emulation.setTimezoneOverride', { timezoneId:'Europe/Moscow' });
    await navigate('?section=chats');

    // 1. Default chat list: last-message date and a readable header at the normal width.
    const listDefault = await evaluate(`(() => { const th=document.querySelector('.view-chats th[data-column="date"]'); const sort=th?.querySelector('.column-sort');
        const row=[...document.querySelectorAll('.view-chats tbody tr')].find(node=>node.textContent.includes('без исходной даты'));
        return { headers:[...document.querySelectorAll('.view-chats th .column-sort')].map(n=>n.textContent.trim()),
            width:th?.getBoundingClientRect().width||0, fits:sort ? sort.scrollWidth<=sort.clientWidth+1 : false,
            title:th?.title||'', row:row?.innerText||'', viewport:innerWidth }; })()`);
    assert.ok(listDefault.headers.some(value => value.includes('Последнее сообщение')), 'default header names the last message date');
    assert.ok(listDefault.width >= 190 && listDefault.fits, 'default date column is wide enough for the header without clipping');
    assert.match(listDefault.title, /метке источника/i);
    assert.match(listDefault.row, /21\.01\.2026.*15:30/);
    assert.ok(state.itemsBodies.some(body => body.section === 'chats' && body.sort === 'lastMessage' && body.descending === true),
        'initial chat request sorts by lastMessage descending');

    // 2. Date picker choices, fallback marker and explicit post-update persistence.
    await evaluate(`document.querySelector('.view-chats .list-controls > button').click()`);
    await until(`!document.querySelector('.view-chats .list-popup').hidden`);
    const options = await evaluate(`[...document.querySelectorAll('.view-chats .list-popup select')[0].options].map(o=>({v:o.value,label:o.textContent}))`);
    assert.deepEqual(options.map(item => item.v), ['lastMessage','created','added','changed']);
    assert.deepEqual(options.map(item => item.label), ['Последнее сообщение','Создание беседы','Добавлено в Архив','Изменено в Архиве']);
    const chooseDate = async value => { await evaluate(`(() => { const select=document.querySelector('.view-chats .list-popup select'); select.value='${value}'; select.dispatchEvent(new Event('change',{bubbles:true})); })()`);
        await wait(120); await until(`!document.querySelector('.view-chats .list-popup').hidden`, 1000).catch(()=>{}); };
    await chooseDate('created');
    await until(`document.querySelector('.view-chats th[data-column="date"] .column-sort')?.textContent.includes('Создание беседы')`);
    const createdCells = await evaluate(`(() => { const rows=[...document.querySelectorAll('.view-chats tbody tr')];
        const a=rows.find(row=>row.textContent.includes('без исходной даты')); const b=rows.find(row=>row.textContent.includes('с точной датой'));
        return { fallback:a?.children[1]?.textContent||'', fallbackTitle:a?.children[1]?.title||'', exact:b?.children[1]?.textContent||'', exactTitle:b?.children[1]?.title||'',
            header:document.querySelector('.view-chats th[data-column="date"]')?.title||'' }; })()`);
    assert.match(createdCells.fallback, /^≈ /);
    assert.match(createdCells.fallbackTitle, /исходная дата создания беседы не сохранена/);
    assert.match(createdCells.exact, /21\.01\.2026.*13:00/);
    assert.doesNotMatch(createdCells.exact, /^≈/);
    assert.match(createdCells.header, /Дата создания беседы из источника/);
    assert.ok(state.itemsBodies.some(body => body.section === 'chats' && body.sort === 'created' && body.descending === true));
    assert.equal(state.preferences['chats.list'].chatDate, 'created');
    assert.equal(state.preferences['chats.list'].chatDateVersion, 2);
    for (const [value, label, sort] of [['added','Добавлено в Архив','added'], ['changed','Изменено в Архиве','changed']]) {
        await evaluate(`(() => { const menu=document.querySelector('.view-chats .list-popup'); if(menu.hidden) document.querySelector('.view-chats .list-controls > button').click(); })()`);
        await until(`!document.querySelector('.view-chats .list-popup').hidden`);
        await chooseDate(value);
        await until(`document.querySelector('.view-chats th[data-column="date"] .column-sort')?.textContent.includes('${label}')`);
        assert.ok(state.itemsBodies.some(body => body.section === 'chats' && body.sort === sort && body.descending === true));
    }
    await send('Page.reload'); await until(`document.querySelectorAll('.view-chats .row-name').length>=2`);
    await wait(200);
    const explicitAfterReload = await evaluate(`document.querySelector('.view-chats th[data-column="date"] .column-sort')?.textContent||''`);
    assert.match(explicitAfterReload, /Изменено в Архиве/);
    assert.ok(state.itemsBodies.some(body => body.section === 'chats' && body.sort === 'changed' && body.descending === true));

    // 3. Default message date and time, no per-message technical metadata, then zoom.
    await openChat(CHAT_A);
    const chatView = await evaluate(`(() => { const msg=document.querySelector('[data-message-id="${messageId(12)}"]'); const head=msg?.querySelector('.chat-message-header');
        const dates=[...head.querySelectorAll('time[data-option="date"]')].filter(n=>getComputedStyle(n).display!=='none').map(n=>n.textContent);
        const times=[...head.querySelectorAll('time[data-option="time"]')].filter(n=>getComputedStyle(n).display!=='none').map(n=>n.textContent);
        const meta=[...head.querySelectorAll('[data-option="metadata"]')].map(n=>({text:n.textContent,display:getComputedStyle(n).display}));
        const m2=document.querySelector('[data-message-id="${messageId(2)}"] .text');
        const sample=node=>parseFloat(getComputedStyle(node).fontSize);
        return { dates, times, meta, body:sample(document.querySelector('.chat-message .message-body')), text:sample(m2),
            code:sample(m2.querySelector('pre')), quote:sample(m2.querySelector('blockquote')), list:sample(document.querySelector('.view-chats td')),
            control:document.querySelector('.chat-preview .reader-zoom')?.innerText||'', label:document.querySelector('.chat-preview .reader-zoom')?.getAttribute('aria-label')||'',
            plusLabel:document.querySelector('.chat-preview .reader-zoom-in')?.getAttribute('aria-label')||'' }; })()`);
    assert.ok(chatView.dates.some(text => text.includes('21.01.2026')) && chatView.times.some(text => text.includes('15:30')), 'message date and local Moscow time are visible by default');
    assert.ok(chatView.meta.length > 0 && chatView.meta.every(item => item.display === 'none'), 'import/edit metadata dates are hidden in the normal message header');
    assert.equal(chatView.control.replace(/\s+/g,''), '−100%+');
    assert.equal(chatView.label, 'Масштаб текста'); assert.equal(chatView.plusLabel, 'Увеличить');

    const beforeZoom = chatView;
    // Keep a readable message in place while the text-only zoom changes.
    await evaluate(`(() => { const scroller=document.querySelector('.workspace-preview'); const msg=document.querySelector('[data-message-id="${messageId(7)}"]');
        const sticky=document.querySelector('.chat-sticky').getBoundingClientRect();
        const target=Math.max(scroller.getBoundingClientRect().top+140, sticky.bottom+30);
        scroller.scrollTop += msg.getBoundingClientRect().top - target; })()`);
    await wait(100);
    const anchorId = await evaluate(`(() => { const scroller=document.querySelector('.workspace-preview'); const frame=scroller.getBoundingClientRect();
        const header=scroller.querySelector('.chat-sticky').getBoundingClientRect(); const top=Math.max(frame.top,header.bottom);
        const node=[...scroller.querySelectorAll('.chat-message:not([hidden])')].find(n=>{const b=n.getBoundingClientRect();return b.height&&b.bottom>top&&b.top<frame.bottom;});
        return node?.dataset.messageId; })()`);
    const anchorBefore = await evaluate(`document.querySelector('[data-message-id="${anchorId}"]').getBoundingClientRect().top`);
    await evaluate(`document.querySelector('.chat-preview .reader-zoom-in').click()`); await wait(150);
    const afterPlus = await evaluate(`(() => { const scroller=document.querySelector('.workspace-preview'); const m2=document.querySelector('[data-message-id="${messageId(2)}"] .text');
        const sample=node=>parseFloat(getComputedStyle(node).fontSize);
        return { value:document.querySelector('.chat-preview .reader-zoom-value').textContent.trim(), anchor:document.querySelector('[data-message-id="${anchorId}"]').getBoundingClientRect().top,
            body:sample(document.querySelector('.chat-message .message-body')), text:sample(m2), code:sample(m2.querySelector('pre')), quote:sample(m2.querySelector('blockquote')),
            list:sample(document.querySelector('.view-chats td')), scroll:document.querySelector('.workspace-preview').scrollTop }; })()`);
    assert.equal(afterPlus.value, '110%');
    assert.ok(Math.abs(afterPlus.body - beforeZoom.body*1.1) < 0.2 && Math.abs(afterPlus.text - beforeZoom.text*1.1) < 0.2);
    assert.ok(Math.abs(afterPlus.code - beforeZoom.code*1.1) < 0.2 && Math.abs(afterPlus.quote - beforeZoom.quote*1.1) < 0.2);
    assert.equal(afterPlus.list, beforeZoom.list, 'chat zoom must not change list text size');
    assert.ok(Math.abs(afterPlus.anchor - anchorBefore) <= 2.5, 'readable message stays in place while zoom changes');

    const bounds = await evaluate(`(() => { const plus=document.querySelector('.chat-preview .reader-zoom-in'), minus=document.querySelector('.chat-preview .reader-zoom-out');
        for(let i=0;i<20 && !plus.disabled;i++) plus.click(); const high=document.querySelector('.chat-preview .reader-zoom-value').textContent.trim();
        plus.click(); const stillHigh=document.querySelector('.chat-preview .reader-zoom-value').textContent.trim();
        for(let i=0;i<30 && !minus.disabled;i++) minus.click(); const low=document.querySelector('.chat-preview .reader-zoom-value').textContent.trim();
        minus.click(); const stillLow=document.querySelector('.chat-preview .reader-zoom-value').textContent.trim();
        const reset=document.querySelector('.chat-preview .reader-zoom-value'); const resetLabel=reset.getAttribute('aria-label'); reset.click();
        return { high, stillHigh, low, stillLow, reset:reset.textContent.trim(), resetLabel,
            inline:document.querySelector('.chat-preview').style.getPropertyValue('--reader-zoom') }; })()`);
    assert.deepEqual([bounds.high,bounds.stillHigh,bounds.low,bounds.stillLow,bounds.reset], ['200%','200%','70%','70%','100%']);
    assert.match(bounds.resetLabel, /Сбросить масштаб текста до 100%/); assert.equal(bounds.inline, '');

    // +10 twice → persisted 120%, independent of document zoom, across chats and reload.
    await evaluate(`document.querySelector('.chat-preview .reader-zoom-in').click(); document.querySelector('.chat-preview .reader-zoom-in').click()`);
    await wait(300);
    assert.deepEqual(state.preferences['viewer.zoom'], { chat:120, document:100 });
    await send('Page.reload'); await until(`document.querySelectorAll('.view-chats .row-name').length>=2`);
    await openChat(CHAT_A);
    let result = await evaluate(`({ value:document.querySelector('.chat-preview .reader-zoom-value').textContent.trim(),
        size:parseFloat(getComputedStyle(document.querySelector('.chat-message .message-body')).fontSize) })`);
    assert.equal(result.value, '120%'); assert.ok(Math.abs(result.size - 14*1.2) < 0.2);
    await evaluate(`[...document.querySelectorAll('.view-chats .row-name')].find(node=>node.textContent.includes('с точной датой')).click()`);
    await until(`document.querySelector('.chat-preview .reader-zoom-value')?.textContent.trim()==='120%'`);

    // Narrow preview: all zoom buttons stay visible inside the header/viewport.
    await send('Emulation.setDeviceMetricsOverride', { width:430, height:900, deviceScaleFactor:1, mobile:false }); await wait(250);
    const narrow = await evaluate(`(() => { const preview=document.querySelector('.chat-preview'); const buttons=[...preview.querySelectorAll('.chat-heading button')].filter(b=>!b.hidden&&b.getClientRects().length);
        const rects=buttons.map(b=>b.getBoundingClientRect()); const zoom=preview.querySelector('.reader-zoom').getBoundingClientRect(); const title=preview.querySelector('.chat-heading h3').getBoundingClientRect();
        const overlap=(a,b)=>a.left<b.right-0.5&&a.right>b.left+0.5&&a.top<b.bottom-0.5&&a.bottom>b.top+0.5;
        return { count:buttons.length, zoomWidth:zoom.width, allVisible:rects.every(r=>r.width>0&&r.height>0&&r.left>=-0.5&&r.right<=innerWidth+0.5),
            noTitleOverlap:!overlap(zoom,title), zoomButtons:[...preview.querySelectorAll('.reader-zoom button')].every(b=>b.getClientRects().length&&b.getBoundingClientRect().width>0) }; })()`);
    assert.ok(narrow.count>=6 && narrow.zoomWidth>=80 && narrow.allVisible && narrow.noTitleOverlap && narrow.zoomButtons, 'all narrow-preview zoom controls remain visible without overlapping the title');
    await send('Emulation.setDeviceMetricsOverride', { width:1400, height:950, deviceScaleFactor:1, mobile:false }); await wait(250);
    assert.equal(await evaluate(`document.querySelector('.chat-preview .reader-zoom-value').textContent.trim()`), '120%');

    // 4. Both presentation toggles work independently; an explicit off survives reload.
    const toggle = async label => evaluate(`(() => { const control=document.querySelector('.chat-display-control > button');
        if(!document.querySelector('.chat-display-menu')?.matches(':popover-open')) control.click();
        const row=[...document.querySelectorAll('.chat-display-menu label')].find(node=>node.textContent.includes('${label}')); const input=row?.querySelector('input');
        if(!input) return false; input.click(); return true; })()`);
    assert.ok(await toggle('Дата сообщения')); await wait(250);
    let visible = await evaluate(`(() => { const head=document.querySelector('[data-message-id="${messageId(12)}"] .chat-message-header');
        return { date:[...head.querySelectorAll('[data-option="date"]')].some(n=>getComputedStyle(n).display!=='none'),
            time:[...head.querySelectorAll('[data-option="time"]')].some(n=>getComputedStyle(n).display!=='none') }; })()`);
    assert.deepEqual(visible, { date:false, time:true });
    let savedPresentation = state.preferences['chat.presentation'];
    assert.equal(savedPresentation.mode, 'original'); assert.equal(savedPresentation.original.date, false); assert.equal(savedPresentation.original.time, true);
    await send('Page.reload'); await until(`document.querySelectorAll('.view-chats .row-name').length>=2`); await openChat(CHAT_A);
    visible = await evaluate(`(() => { const head=document.querySelector('[data-message-id="${messageId(12)}"] .chat-message-header');
        return { date:[...head.querySelectorAll('[data-option="date"]')].some(n=>getComputedStyle(n).display!=='none'),
            time:[...head.querySelectorAll('[data-option="time"]')].some(n=>getComputedStyle(n).display!=='none'), zoom:document.querySelector('.chat-preview .reader-zoom-value').textContent.trim() }; })()`);
    assert.deepEqual(visible, { date:false, time:true, zoom:'120%' });
    assert.ok(await toggle('Время сообщения')); await wait(250);
    visible = await evaluate(`(() => { const head=document.querySelector('[data-message-id="${messageId(12)}"] .chat-message-header');
        return { date:[...head.querySelectorAll('[data-option="date"]')].some(n=>getComputedStyle(n).display!=='none'),
            time:[...head.querySelectorAll('[data-option="time"]')].some(n=>getComputedStyle(n).display!=='none') }; })()`);
    assert.deepEqual(visible, { date:false, time:false });
    assert.equal(state.preferences['chat.presentation'].original.time, false);

    // 5. Ordinary document preview in Projects reuses the compact control, --doc-size and separate zoom.
    await send('Emulation.setDeviceMetricsOverride', { width:1400, height:950, deviceScaleFactor:1, mobile:false });
    state.preferences.general.start = 'projects';
    await navigate('?section=projects');
    await until(`!!document.querySelector('.view-projects .row-name')`);
    await evaluate(`document.querySelector('.view-projects .row-name').click()`);
    await until(`!!document.querySelector('.view-projects .view-projects-members .row-name, .view-projects .row-name')`);
    await until(`[...document.querySelectorAll('.view-projects .row-name')].length>=2`);
    await evaluate(`[...document.querySelectorAll('.view-projects .row-name')].find(node=>node.textContent.includes('Synthetic note.md')).click()`);
    await until(`!!document.querySelector('.view-projects .preview-article .reader-zoom')`);
    await evaluate(`[...document.querySelectorAll('.view-projects .preview-article details summary')].find(node=>node.textContent.includes('Начало файла'))?.click()`);
    await until(`!!document.querySelector('.view-projects .preview-article .raw, .view-projects .preview-article .text')`);
    const docBefore = await evaluate(`({ value:document.querySelector('.view-projects .reader-zoom-value').textContent.trim(),
        size:parseFloat(getComputedStyle(document.querySelector('.view-projects .preview-article .raw, .view-projects .preview-article .text')).fontSize) })`);
    assert.equal(docBefore.value, '100%'); assert.ok(Math.abs(docBefore.size - 14) < 0.2);
    await evaluate(`document.querySelector('.view-projects .reader-zoom-in').click()`); await wait(250);
    const docAfter = await evaluate(`({ value:document.querySelector('.view-projects .reader-zoom-value').textContent.trim(),
        size:parseFloat(getComputedStyle(document.querySelector('.view-projects .preview-article .raw, .view-projects .preview-article .text')).fontSize) })`);
    assert.equal(docAfter.value, '110%'); assert.ok(Math.abs(docAfter.size - docBefore.size*1.1) < 0.2);
    assert.deepEqual(state.preferences['viewer.zoom'], { chat:120, document:110 });
    assert.ok(errors.length === 0, 'no uncaught browser exceptions: ' + errors.join('; '));

    // 6. Journal: resize beyond 640, persist, drag, clamp in a narrow window and restore.
    await send('Emulation.setDeviceMetricsOverride', { width:1920, height:1125, deviceScaleFactor:1, mobile:false });
    await navigate('?section=settings');
    await until(`!!document.querySelector('.settings-journal .journal-resizer')`);
    const measure = () => evaluate(`(() => { const panel=document.querySelector('.settings-journal'); const layout=document.querySelector('.settings-layout');
        const categories=layout.querySelector('.settings-categories').getBoundingClientRect(); const content=layout.querySelector('.settings-content').getBoundingClientRect();
        const j=panel.getBoundingClientRect(); const resizer=panel.querySelector('.journal-resizer'); const pseudo=getComputedStyle(resizer,'::after');
        return { width:j.width, style:panel.style.width, layoutWidth:layout.clientWidth, categories:categories.width, content:content.width,
            gapLeft:content.left-categories.right, gapRight:j.left-content.right, fits:j.right<=innerWidth+0.5,
            ariaNow:resizer.getAttribute('aria-valuenow'), ariaMax:resizer.getAttribute('aria-valuemax'), title:resizer.title,
            grip:pseudo.content!=='none'&&parseFloat(pseudo.width)>0 }; })()`);
    let wide = await measure();
    assert.equal(Math.round(wide.width), 640);
    assert.ok(wide.content > 300 && wide.gapRight >= -1 && wide.gapLeft >= -1 && wide.fits);
    await evaluate(`(() => { const resizer=document.querySelector('.settings-journal .journal-resizer');
        for(let i=0;i<20;i++) resizer.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowLeft',bubbles:true})); })()`);
    await wait(350);
    wide = await measure();
    assert.ok(Math.abs(wide.width - 1040) <= 1, 'keyboard grows the journal to 1040 px at 1920 viewport, got '+wide.width);
    assert.equal(state.preferences['settings.journal'].width, 1040);
    assert.ok(wide.content >= 320 && wide.gapRight >= -1 && wide.gapLeft >= -1 && wide.fits && wide.grip && wide.title);

    const dragStart = await evaluate(`(() => { const r=document.querySelector('.settings-journal .journal-resizer').getBoundingClientRect(); return { x:r.left+r.width/2, y:r.top+160 }; })()`);
    await send('Input.dispatchMouseEvent', { type:'mousePressed', x:dragStart.x, y:dragStart.y, button:'left', buttons:1, clickCount:1 });
    await send('Input.dispatchMouseEvent', { type:'mouseMoved', x:dragStart.x-40, y:dragStart.y, button:'left', buttons:1 });
    await send('Input.dispatchMouseEvent', { type:'mouseReleased', x:dragStart.x-40, y:dragStart.y, button:'left', buttons:0, clickCount:1 });
    await wait(350);
    wide = await measure();
    assert.ok(Math.abs(wide.width - 1080) <= 1, 'pointer drag widens the journal from 1040 to about 1080 px, got '+wide.width);
    assert.equal(state.preferences['settings.journal'].width, 1080);

    await send('Page.reload'); await until(`!!document.querySelector('.settings-journal .journal-resizer')`); await wait(200);
    wide = await measure();
    assert.ok(Math.abs(wide.width - 1080) <= 1, 'saved journal width is restored after reload');
    assert.equal(wide.ariaNow, '1080');

    await send('Emulation.setDeviceMetricsOverride', { width:1100, height:900, deviceScaleFactor:1, mobile:false }); await wait(350);
    let narrowJournal = await measure();
    assert.ok(narrowJournal.width < 1080 && narrowJournal.width >= 280, 'narrow window temporarily clamps the displayed journal width');
    assert.ok(narrowJournal.content >= 319 && narrowJournal.gapRight >= -1 && narrowJournal.gapLeft >= -1 && narrowJournal.fits, 'narrow journal keeps navigation/forms usable without overlap');
    assert.equal(state.preferences['settings.journal'].width, 1080, 'temporary narrow clamp does not overwrite the chosen width');
    await send('Emulation.setDeviceMetricsOverride', { width:1920, height:1125, deviceScaleFactor:1, mobile:false }); await wait(350);
    wide = await measure();
    assert.ok(Math.abs(wide.width - 1080) <= 1, 'chosen journal width returns when the window grows again');

    const collapseWidths = await evaluate(`(() => { const panel=document.querySelector('.settings-journal'), button=panel.querySelector('.journal-collapse');
        button.click(); const collapsed=panel.getBoundingClientRect().width; button.click(); const expanded=panel.getBoundingClientRect().width;
        return { collapsed, expanded, filters:[...panel.querySelectorAll('.journal-filter option')].map(o=>o.value) }; })()`);
    await wait(250);
    assert.ok(Math.abs(collapseWidths.collapsed - 34) <= 1 && Math.abs(collapseWidths.expanded - 1080) <= 1);
    assert.deepEqual(collapseWidths.filters, ['all','important','critical']);
    assert.equal(state.preferences['settings.journal'].width, 1080);
    assert.equal(state.preferences['settings.journal'].collapsed, false);
    assert.deepEqual(state.rejected, []);
    assert.ok(errors.length === 0, 'no uncaught browser exceptions: ' + errors.join('; '));
    console.log('ALL 0.8.2 WORKSPACE UI CHECKS PASSED');
} finally {
    if (socket?.readyState === 1) socket.close();
    if (browser.exitCode === null) { const exited = new Promise(resolve => browser.once('exit', resolve)); browser.kill(); await Promise.race([exited, wait(3000)]); }
    await new Promise(resolve => server.close(resolve));
    await fs.promises.rm(profile, { recursive:true, force:true }).catch(() => {});
}
