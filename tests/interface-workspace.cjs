const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
const { chromium } = require('playwright');
const { seedOffice, valid: officeFixtures } = require('./office-fixtures.cjs');

const marker = 'workspace test data\n';
const demoTitle = 'Путевой журнал · образец оформления';
const longTitle = 'Архив наблюдений · 2 400 сообщений';
const profileSources = ['ChatGPT', 'Claude', 'Gemini', 'Grok', 'DeepSeek', 'Kimi', 'Perplexity', 'Codex', 'Тестовый источник'];
const colors = ['#356493', '#624936', '#263e74', '#3a7069', '#867952'];
const longCount = 2400;
const messageText = index => 'Запись наблюдения ' + index + '. ' +
    (index === 2011 ? 'Поисковый маркер: северная обсерватория. ' : '') +
    'На маршруте сверили расстояние и положение отметок. Запись используется для проверки непрерывной прокрутки.';

async function connect(root) {
    const shortcut = await fs.readFile(path.join(root, 'owner-open.url'), 'utf8');
    const boot = new URL(shortcut.split(/\r?\n/).find(line => line.startsWith('URL=')).slice(4));
    assert.equal(boot.hostname, '127.0.0.1');
    const login = await fetch(boot.origin + '/api/session', { method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ token: boot.hash.slice(7) }) });
    assert.ok(login.ok);
    const cookie = login.headers.get('set-cookie').split(';')[0];
    async function request(route, body, { method, token, guest, origin } = {}) {
        return fetch(boot.origin + '/api' + route, {
            method: method || (body === undefined ? 'GET' : 'POST'),
            headers: { ...(token ? { Authorization: 'Bearer ' + token } : guest ? {} : { Cookie: cookie }),
                'X-Archive-UI': '1', ...(origin ? { Origin: origin } : {}),
                ...(body && !Buffer.isBuffer(body) ? { 'Content-Type': 'application/json' } : {}) },
            body: Buffer.isBuffer(body) ? body : body === undefined ? undefined : JSON.stringify(body)
        });
    }
    async function json(route, body, options) {
        const reply = await request(route, body, options);
        assert.ok(reply.ok, route + ' returned ' + reply.status + (reply.ok ? '' : ': ' + (await reply.text()).slice(0, 900)));
        const content = await reply.text();
        return content && JSON.parse(content);
    }
    return { boot, request, json };
}

async function graphics(browser) {
    const page = await browser.newPage();
    try {
        return await page.evaluate(colors => {
            const canvas = document.createElement('canvas');
            canvas.width = 1200;
            canvas.height = 800;
            const ctx = canvas.getContext('2d');
            return colors.map((color, index) => {
                ctx.fillStyle = '#e6edf2'; ctx.fillRect(0, 0, canvas.width, canvas.height);
                ctx.fillStyle = color; ctx.fillRect(90, 90, 1020, 620);
                ctx.fillStyle = '#fff'; ctx.font = '31px Segoe UI';
                ctx.fillText('Демонстрационная карта ' + (index + 1), 115, 150);
                ctx.strokeStyle = '#fff'; ctx.lineWidth = 3; ctx.beginPath();
                for (let x = 119; x <= 1000; x += 3) {
                    const y = 410 + 105 * Math.sin(x / 190 + index);
                    if (x === 119) ctx.moveTo(x, y); else ctx.lineTo(x, y);
                }
                ctx.stroke();
                return canvas.toDataURL('image/png').split(',')[1];
            });
        }, colors);
    } finally { await page.close(); }
}

async function seed(owner, browser, review) {
    const { json } = owner;
    const collections = await json('/collections');
    const collection = collections.find(item => item.name === 'ChatGPT').id;
    const collector = await json('/profiles', { name: 'Interface QA', kind: 'collector', readCollections: [collection], writeCollection: collection });
    const ingest = (source, id, title, messages, events = []) => json('/collector/ingest/' + collection,
        { source, account: 'synthetic-interface', model: source === 'Тестовый источник' ? null : source + ' · образец',
            id, title, messages, events }, { token: collector.token });
    const upload = (id, name, external, mime, bytes) =>
        json('/collector/files/' + id + '?' + new URLSearchParams({ name, external, mime }), bytes, { token: collector.token });
    const code = [
        '# Маршрут вдоль берега', 'Участок **северный**, покрытие *каменистое*. 🔭',
        '- Точки наблюдения', '  - Вышка', '  - Маяк', '> Проверить видимость перед выходом.',
        '---', '| Участок | Длина | Широкая колонка |', '| --- | --- | --- |',
        '| Берег | 1200 м | Береговаялиния_маркер_очень_длинного_значения |',
        '$a^2+b^2=c^2$', '```javascript', '// Учебный пример',
        'const route = { distance: 1200, sign: "зелёный" };',
        'const widthTest = "' + '1234567890'.repeat(22) + '";',
        'return route;', '```', '[Полная карта](https://example.invalid/map)',
        '![Удалённая картинка](https://example.invalid/track.png)', '<img src=x onerror="window.archiveXss = true">'
    ].join('\n');
    const demoMessages = [
        { id: 'm1', role: 'user', text: 'Нанеси контрольные точки и проверь формулу расстояния. 🗺️', time: '2026-12-01T10:15:00Z' },
        { id: 'm2', role: 'assistant', text: code, time: '2026-12-01T10:16:00Z', raw: {
            metadata: { model_slug: 'demo-model-exact', usage: { prompt_tokens: 120, completion_tokens: 44, cost: 0.0012, currency: 'USD' } },
            content: [{ type: 'text', text: code }, { type: 'thinking', thinking: 'Сохранённая заметка о проверке масштаба.' },
                { type: 'tool_use', name: 'map_lookup', input: { sector: 'north-west' } },
                { type: 'tool_result', content: 'Координата подтверждена.' }, { type: 'artifact', text: '<script>window.archiveXss=true</script>' }]
        } },
        { id: 'm3', role: 'system', text: 'СИСТЕМНЫЙ ОБРАЗЕЦ · проверка формата карты' },
        { id: 'm4', role: 'developer', text: 'ИНСТРУКЦИЯ ОБРАЗЦА · показывать шкалу' },
        { id: 'm5', role: 'assistant', text: 'До схемы.\nПосле схемы.', raw: {
            content: { parts: ['До схемы.', { content_type: 'image_asset_pointer', asset_pointer: 'file-service://map-inline' }, 'После схемы.'] }
        }, attachments: [{ id: 'map-inline', name: 'маршрут.png', mime: 'image/png' },
            { id: 'gone', name: 'недоступная-схема.png', mime: 'image/png' }] },
        { id: 'm6', role: 'tool', text: 'РЕЗУЛЬТАТ ОБРАЗЦА · маршрут проверен' },
        { id: 'm7', role: 'assistant', text: 'У этого сообщения нет исходной даты, точной модели и расхода.' }
    ];
    const demos = new Map();
    for (const [index, source] of profileSources.entries()) {
        const title = index === 0 ? demoTitle : 'Оформление · ' + source;
        const messages = index <= 1 ? demoMessages : demoMessages.slice(0, 2);
        demos.set(source, await ingest(source, 'profile-' + index, title, messages, index === 0 ? [
            { id: 'ev', kind: 'function_call', payload: { type: 'function_call', name: 'compute_distance', arguments: { point: 'pier' } } },
            { id: 'sys', kind: 'test-note', payload: { fixture: 'Служебное событие из файла' } }
        ] : []));
    }
    const demo = demos.get('ChatGPT'), claude = demos.get('Claude');
    const pictures = await graphics(browser);
    const shared = Buffer.from(pictures[0], 'base64');
    const mainImage = (await upload(demo.messages.m5, 'маршрут.png', 'map-inline', 'image/png', shared)).id;
    const duplicate = (await upload(claude.messages.m5, 'маршрут-дубликат.png', 'map-inline', 'image/png', shared)).id;
    const picturesIds = [];
    for (const [index, image] of pictures.slice(1).entries())
        picturesIds.push((await upload(demo.messages.m7, 'карта-' + index + '.png', 'map-extra-' + index, 'image/png', Buffer.from(image, 'base64'))).id);
    const attachment = Buffer.from('Карта участка и координаты контрольной точки.\n'.padEnd(1514, '.'));
    await upload(demo.messages.m7, 'заметки-маршрут.txt', 'text', 'text/plain', attachment);
    const officeFiles = await seedOffice(upload, claude.messages.m7, !review);
    let long, target;
    for (let offset = 0; offset < longCount; offset += 400) {
        long = await ingest('ChatGPT', 'long-stream', longTitle, Array.from({ length: 400 }, (_, local) => {
            const index = offset + local + 1;
            return { id: 'item-' + index, role: index % 2 ? 'user' : 'assistant', text: messageText(index),
                time: new Date(Date.UTC(2026, 10, 4, 8, 0, index)).toISOString() };
        }));
        target ??= long.messages['item-2011'];
    }
    const branch = await ingest('ChatGPT', 'branching', 'Развилки пути', [
        { id: 'root', role: 'user', text: 'В какой стороне находится обсерватория?' },
        { id: 'west', role: 'assistant', text: 'Западная развилка и причал.' },
        { id: 'east', role: 'assistant', text: 'Восточная развилка и маяк.' }
    ], [{ id: 'graph', kind: 'snapshot', payload: { mapping: {
        root: { children: ['west', 'east'], message: { id: 'root', author: { role: 'user' } } },
        west: { parent: 'root', children: [], message: { id: 'west', author: { role: 'assistant' } } },
        east: { parent: 'root', children: [], message: { id: 'east', author: { role: 'assistant' } } }
    } } }]);
    const projects = await json('/workspace/projects/options');
    const name = 'Маршрут и карта';
    const project = projects.find(item => item.name === name) || await json('/workspace/projects', { name, description: 'Подборка для проверки общего просмотра.' });
    await json('/workspace/projects/' + project.id + '/links', { items: [{ entity: 'chat', id: demo.id }, { entity: 'chat', id: claude.id }], included: true }, { method: 'PUT' });
    const archived = demos.get('Codex');
    await json('/chats/' + archived.id + '/hide', {});
    await json('/workspace/preferences/general', { start: 'chats', theme: 'light' }, { method: 'PUT' });
    return { demos, demo, claude, archived, branch, project, long, target, mainImage, duplicate, picturesIds, shared, attachment, officeFiles };
}

async function main() {
    const root = path.resolve(process.argv[2]), output = path.resolve(process.argv[3]);
    const review = process.argv.includes('--review-only');
    assert.equal(path.basename(root), review ? 'workspace-fixture-interfacedemo' : 'workspace-fixture-interfaceqa');
    assert.equal(await fs.readFile(path.join(root, '.artificial-fixture'), 'utf8'), marker);
    await fs.mkdir(output, { recursive: true });
    const owner = await connect(root);
    const { boot, request, json } = owner;
    const checks = [];
    const check = (condition, label) => { assert.ok(condition, label); checks.push(label); console.log('PASS ' + label); };
    const browser = await chromium.launch({ channel: 'msedge' });
    try {
        const fixture = await seed(owner, browser, review);
        const { demo, claude, long, target, mainImage, duplicate, shared, officeFiles } = fixture;
        if (review) {
            const revision = await json('/workspace/messages/' + demo.messages.m2);
            if (!revision.version) await json('/messages/' + demo.messages.m2 + '/edit',
                { text: revision.text.replace('зелёный', 'синий'), expectedVersion: 0 });
            await json('/workspace/chats/' + long.id + '/bookmarks/' + target, { bookmarked: true }, { method: 'PUT' });
            await json('/workspace/preferences/general', { start: 'chats', theme: 'system' }, { method: 'PUT' });
            await fs.writeFile(path.join(root, '.interface-fixture-seeded'), marker);
            console.log('Artificial chat samples ready.');
            return;
        }
        await json('/workspace/preferences/chat.presentation', { mode: 'original' }, { method: 'PUT' });
        await json('/workspace/preferences/chat.positions', {}, { method: 'PUT' });
        await json('/workspace/preferences/search.filterGroups', { types: true }, { method: 'PUT' });
        const legacy = await json('/workspace/chats/' + long.id, {});
        const last = await json('/workspace/chats/' + long.id, { end: true });
        check(legacy.limit === 40 && legacy.total === longCount && last.offset === 2360 && last.messages.length === 40,
            'API ограничивает страницу 40 сообщениями и позиционирует конец длинной беседы');
        const cache = path.join(root, 'thumbnail-cache', 'v1');
        const oldest = path.join(cache, '0'.repeat(64) + '.png');
        if (process.argv.includes('--cold-cache')) {
            await fs.mkdir(cache, { recursive: true });
            for (let index = 0; index <= 66; index++) {
                const file = path.join(cache, index.toString(16).padStart(64, '0') + '.png');
                const handle = await fs.open(file, 'w');
                try { await handle.truncate(1024 * 1024); }
                finally { await handle.close(); }
                const lastUsed = new Date(Date.UTC(2001, 0, index + 1));
                await fs.utimes(file, lastUsed, lastUsed);
            }
        }
        const a = await request('/workspace/thumbnails/' + mainImage);
        const b = await request('/workspace/thumbnails/' + duplicate);
        const original = await request('/files/' + mainImage);
        const png = Buffer.from(await a.arrayBuffer());
        const savedBytes = Buffer.from(await original.arrayBuffer());
        const sha = crypto.createHash('sha256').update(shared).digest('hex');
        check(a.ok && a.headers.get('content-type').includes('image/png') && png.readUInt32BE(16) === 384 &&
            b.ok && Buffer.from(await b.arrayBuffer()).equals(png) && savedBytes.equals(shared) &&
            (await fs.readFile(path.join(root, 'thumbnail-cache', 'v1', sha + '.png'))).equals(png),
            'Идентичные вложения используют один уменьшенный PNG; оригинал побайтово сохранён');
        check((await request('/workspace/thumbnails/' + mainImage, undefined, { guest: true })).status === 401 &&
            (await request('/workspace/thumbnails/aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa')).status === 404,
            'Миниатюры закрыты гостю и не выдаются по отсутствующему UUID');
        if (process.argv.includes('--cold-cache')) {
            const lengths = await Promise.all((await fs.readdir(cache)).filter(file => file.endsWith('.png'))
                .map(async file => (await fs.stat(path.join(cache, file))).size));
            check(lengths.reduce((sum, length) => sum + length, 0) <= 64 * 1024 * 1024 &&
                !await fs.stat(oldest).catch(() => null) && await fs.stat(path.join(cache, '0'.repeat(62) + '42.png')),
                'Холодный кеш соблюдает предел 64 МБ и вытесняет самые давно использованные файлы');
        }

        const page = await browser.newPage({ viewport: { width: 1366, height: 768 }, colorScheme: 'light' });
        page.setDefaultTimeout(7500);
        const errors = [], external = [], originalImages = [];
        page.on('pageerror', reason => errors.push(reason.message));
        page.on('request', request => {
            const url = new URL(request.url());
            if (url.protocol.startsWith('http') && url.origin !== boot.origin) external.push(url.origin);
            if (url.pathname === '/api/files/' + mainImage) originalImages.push(url.pathname);
        });
        const nav = label => page.getByRole('navigation', { name: 'Разделы архива' }).getByRole('button', { name: label, exact: true });
        const chats = page.locator('.view-chats');
        const panel = chats.locator('.workspace-preview');
        const open = async (label, view = chats) => {
            await view.locator('.object-list').getByRole('button', { name: label, exact: true }).click();
            await view.locator('.chat-preview').getByRole('heading', { name: label, exact: true }).waitFor();
        };
        const pickOptions = view => view.getByRole('button', { name: 'Параметры отображения беседы' });
        const configure = () => pickOptions(panel).click();
        const menu = page.getByRole('dialog', { name: 'Параметры отображения беседы' });
        const row = id => panel.locator('[data-message-id="' + id + '"]');
        await page.goto(boot.href);
        await open(demoTitle);
        const context = panel.locator('.chat-preview');
        check(await context.getAttribute('data-chat-mode') === 'original' &&
            await context.getAttribute('data-chat-profile') === 'chatgpt' &&
            !(await row(demo.messages.m3).isVisible()) && !(await row(demo.messages.m4).isVisible()) &&
            await row(demo.messages.m2).locator('.message-actions').evaluate(node => getComputedStyle(node).opacity === '0'),
            'По умолчанию открывается чистая переписка, служебные строки и действия скрыты');
        const answer = row(demo.messages.m2);
        const inMessage = row(demo.messages.m5);
        await inMessage.getByRole('img', { name: 'маршрут.png' }).scrollIntoViewIfNeeded();
        await page.waitForFunction(() => document.querySelector('.chat-image img[alt="маршрут.png"]')?.naturalWidth === 384);
        check(await answer.locator('.katex').count() === 1 && await answer.locator('.table-scroll table').count() === 1 &&
            await answer.locator('pre .syntax-keyword').count() >= 3 && await answer.locator('ul ul').count() === 1 &&
            await inMessage.locator('.message-body > *').evaluateAll(nodes =>
                nodes[0].textContent.includes('До схемы.') && nodes[1].classList.contains('chat-image') && nodes[2].textContent.includes('После схемы.')) &&
            await inMessage.getByText('Оригинал не сохранён · недоступная-схема.png').count() === 1 &&
            external.length === 0 && originalImages.length === 0 && await page.evaluate(() => window.archiveXss === undefined),
            'Markdown, код, вложенные списки и формулы видны; картинка встроена без запроса оригинала и без внешних ресурсов');
        const attachment = inMessage.getByRole('button', { name: /^маршрут.png/ });
        await attachment.scrollIntoViewIfNeeded();
        const before = await panel.evaluate(node => node.scrollTop);
        await attachment.click();
        await panel.getByRole('heading', { name: 'маршрут.png' }).waitFor();
        await panel.getByRole('button', { name: 'Вернуться к чату' }).click();
        check(originalImages.length === 1 && Math.abs(await panel.evaluate(node => node.scrollTop) - before) < 8,
            'Открытие изображения запрашивает оригинал, возврат восстанавливает прокрутку');
        await panel.getByRole('button', { name: 'К началу беседы' }).click();
        await page.waitForFunction(() => document.querySelector('.view-chats .workspace-preview').scrollTop <= 2);
        await page.screenshot({ path: path.join(output, 'chat-original-light.png') });
        await panel.focus();
        await page.keyboard.press('PageDown');
        await page.waitForFunction(() => document.querySelector('.view-chats .workspace-preview').scrollTop > 5);
        await page.keyboard.press('Home');
        await page.waitForFunction(() => document.querySelector('.view-chats .workspace-preview').scrollTop <= 2);
        check(await panel.evaluate(node => {
            const track = getComputedStyle(node, '::-webkit-scrollbar');
            const thumb = getComputedStyle(node, '::-webkit-scrollbar-thumb');
            return parseFloat(track.width) - parseFloat(thumb.borderLeftWidth) - parseFloat(thumb.borderRightWidth) === 4;
        }), 'Клавиатура прокручивает беседу, видимая полоса в Edge имеет ширину 4 пикселя');

        await configure();
        await menu.getByRole('radio', { name: 'Универсальный' }).check();
        check(await context.getAttribute('data-chat-profile') === 'universal', 'Универсальный режим выбирается тем же компонентом');
        await page.keyboard.press('Escape');
        await page.screenshot({ path: path.join(output, 'chat-universal-light.png') });
        await configure();
        await menu.getByRole('checkbox', { name: 'Время сообщения', exact: true }).check();
        await menu.getByRole('checkbox', { name: 'Точная модель', exact: true }).check();
        await menu.getByRole('checkbox', { name: 'Аватары участников', exact: true }).check();
        check(await answer.locator('[data-option=time]').isVisible() && !(await answer.locator('[data-option=date]').isVisible()) &&
            await answer.getByText('demo-model-exact', { exact: true }).isVisible() &&
            await row(demo.messages.m7).locator('time, [data-option=model]').count() === 0 &&
            await row(demo.messages.m7).locator('[data-option=tokens]').count() === 0,
            'Время, модель и аватары включаются независимо, исходное время и расход не подставляются');
        await menu.getByRole('radio', { name: 'Технический' }).check();
        await page.keyboard.press('Escape');
        check(await row(demo.messages.m3).isVisible() && await row(demo.messages.m4).isVisible() &&
            await answer.getByText('Стоимость · 0.0012 USD').isVisible() && await answer.getByText(/Токены ·/).isVisible(),
            'Технический режим показывает исходные служебные строки и сохранённые значения');
        await answer.getByText('Параметры вызова', { exact: true }).click();
        await answer.getByText(/north-west/).waitFor();
        await answer.getByText('Сохранённые рассуждения', { exact: true }).click();
        await answer.getByText(/заметка о проверке масштаба/).waitFor();
        await answer.getByText('Артефакты и структурированные блоки', { exact: true }).click();
        await answer.getByText(/window.archiveXss=true/).waitFor();
        check(await page.evaluate(() => window.archiveXss === undefined) && external.length === 0,
            'Артефакты, параметры вызовов и сохранённые сведения отображаются как безопасные данные');
        await page.screenshot({ path: path.join(output, 'chat-technical.png') });
        await configure();
        await menu.getByRole('checkbox', { name: 'Системные промпты' }).uncheck();
        await menu.getByRole('checkbox', { name: 'Стоимость' }).uncheck();
        await page.keyboard.press('Escape');
        check(!(await row(demo.messages.m3).isVisible()) && await row(demo.messages.m4).isVisible() &&
            !(await answer.getByText('Стоимость · 0.0012 USD').isVisible()) && await answer.getByText(/Токены ·/).isVisible(),
            'Отдельные переключатели отключают только свою группу данных');
        await page.waitForFunction(async () => {
            const data = await (await fetch('/api/workspace/preferences')).json();
            return data['chat.presentation'].mode === 'technical' && data['chat.presentation'].technical.cost === false;
        });
        await page.reload();
        await open(demoTitle);
        check(await context.getAttribute('data-chat-mode') === 'technical' && !(await row(demo.messages.m3).isVisible()),
            'Параметры просмотра сохраняются и загружаются после перезапуска страницы');
        await configure();
        await menu.getByRole('button', { name: 'Сбросить параметры отображения' }).click();
        await page.keyboard.press('Escape');

        for (const source of profileSources.slice(1, -2)) {
            await open('Оформление · ' + source);
            assert.equal(await context.getAttribute('data-chat-profile'), source.toLowerCase());
        }
        await open('Оформление · Тестовый источник');
        check(await context.getAttribute('data-chat-profile') === 'universal', 'Профили источников выбираются локально, неизвестный источник использует общий стиль');
        await open(demoTitle);
        await answer.hover();
        await answer.getByRole('button', { name: 'Править', exact: true }).click();
        const editor = page.getByRole('dialog').getByRole('textbox');
        await editor.fill((await editor.inputValue()).replace('зелёный', 'синий').replace('c^2', 'd^2').replace('1200 м', '1300 м'));
        const saved = page.waitForResponse(response => response.url().endsWith('/messages/' + demo.messages.m2 + '/edit'));
        await page.getByRole('dialog').getByRole('button', { name: 'Сохранить', exact: true }).click();
        assert.ok((await saved).ok());
        await answer.locator('pre .revision-addition').first().waitFor();
        check(await answer.locator('table .revision-addition').count() > 0 &&
            await answer.locator('.katex.revision-addition').count() === 1, 'Дифф изменяет цвет фрагментов в коде, таблице и формуле');
        await answer.hover();
        await answer.getByRole('button', { name: 'Действия с сообщением' }).click();
        await answer.getByRole('button', { name: 'Открыть оригинал и историю правок' }).click();
        await answer.locator('.revision-history').getByText(/const route = .*зелёный/).first().waitFor();
        check((await json('/workspace/messages/' + demo.messages.m2)).original_text.includes('зелёный'),
            'История и исходный текст доступны через действия с сообщением, оригинал неизменён');

        await open(longTitle);
        const end = panel.getByRole('button', { name: 'К концу беседы', exact: true });
        await end.click();
        await panel.getByText(/Запись наблюдения 2400\./).waitFor();
        check(await panel.locator('.chat-message').count() <= 80, 'Переход в конец 2400 сообщений загружает только соседние записи');
        const beginning = panel.getByRole('button', { name: 'К началу беседы', exact: true });
        await beginning.click();
        await panel.getByText(/Запись наблюдения 1\./).waitFor();
        for (let current = 40; current <= 200; current += 40) {
            await panel.evaluate(node => { node.scrollTop = node.scrollHeight; });
            await panel.getByText(new RegExp('Запись наблюдения ' + (current + 1) + '\\.')).waitFor();
        }
        check(await panel.locator('.chat-message').count() <= 200 && await panel.locator('.chat-feed-page').count() === 5 &&
            !(await panel.getByText(/Запись наблюдения 1\./).count()), 'Лента подгружает окна и освобождает дальние сообщения');
        await panel.getByRole('button', { name: 'Найти в беседе', exact: true }).click();
        const localSearch = panel.getByRole('searchbox', { name: 'Найти в беседе' });
        await localSearch.fill('северная обсерватория');
        await localSearch.press('Enter');
        await panel.locator('[data-hit="' + target + '"]').click();
        const hit = row(target);
        await hit.locator('mark').first().waitFor();
        const bookmark = hit.getByRole('button', { name: 'Поставить закладку' });
        if (await bookmark.count()) await bookmark.click();
        await panel.getByRole('button', { name: 'Закрыть панель беседы' }).click();
        await hit.focus();
        await page.waitForFunction(async ids => {
            const response = await fetch('/api/workspace/chats/' + ids.chat + '/position');
            const id = response.status === 200 && (await response.json()).id;
            return id && document.querySelector('.view-chats .chat-preview [data-message-id="' + id + '"]');
        }, { chat: long.id });
        const recent = (await json('/workspace/chats/' + long.id + '/position')).id;
        await page.reload();
        await open(longTitle);
        await panel.locator('[data-message-id="' + recent + '"]').waitFor();
        await panel.getByRole('button', { name: 'Закладки', exact: true }).click();
        await panel.locator('[data-hit="' + target + '"]').click();
        await hit.waitFor();
        check(await hit.getByRole('button', { name: 'Убрать закладку' }).getAttribute('aria-pressed') === 'true',
            'Позиция восстанавливается после перезапуска, поиск по всей беседе и закладки открывают нужное место');

        await open('Развилки пути');
        await panel.getByText('Ветки беседы', { exact: true }).click();
        await panel.getByRole('combobox', { name: 'Ветка беседы' }).selectOption('west');
        await panel.getByText(/Западная развилка/).waitFor();
        await panel.getByText(/Восточная развилка/).waitFor({ state: 'detached' });
        check(!await panel.getByText(/Восточная развилка/).count(), 'Переключение ветки обновляет ленту без отображения соседней ветви');
        await nav('Проекты').click();
        const projects = page.locator('.view-projects');
        await projects.getByRole('button', { name: 'Маршрут и карта', exact: true }).click();
        await projects.getByRole('button', { name: demoTitle, exact: true }).click();
        await projects.locator('.chat-preview[data-chat-profile=chatgpt]').waitFor();
        await nav('Архив').click();
        await open('Оформление · Codex', page.locator('.view-archive'));
        await page.locator('.view-archive .chat-preview[data-chat-profile=codex]').waitFor();
        await nav('Поиск').click();
        const search = page.locator('.view-search');
        await search.getByRole('searchbox', { name: 'Поиск', exact: true }).fill('Путевой журнал');
        await search.getByRole('button', { name: 'Найти', exact: true }).click();
        await open(demoTitle, search);
        check(await search.locator('.chat-preview[data-chat-profile=chatgpt]').isVisible(),
            'Один просмотрщик используется в поиске, чатах, проектах и архиве');
        await search.getByRole('checkbox', { name: 'Чаты', exact: true }).check();
        const typeGroup = search.locator('.filter-group').first();
        const write = page.waitForResponse(response => response.url().endsWith('/api/workspace/preferences/search.filterGroups'));
        await typeGroup.locator('summary').click();
        assert.ok((await write).ok());
        check(await typeGroup.getAttribute('open') === null && await typeGroup.locator('.filter-active').textContent() === '1' &&
            (await json('/workspace/preferences'))['search.filterGroups'].types === false,
            'Свёрнутая группа показывает активное условие и сохраняет состояние');
        const dimensions = await page.evaluate(async () => {
            const gear = document.querySelector('.nav-icon[data-section=settings] svg');
            const outline = gear.querySelector('path').getBBox();
            const hub = gear.querySelector('circle');
            const layout = await import('/workspace-format.js');
            return { width: outline.width, height: outline.height, cx: hub.cx.baseVal.value, cy: hub.cy.baseVal.value,
                localized: [layout.byteText(1024, 'auto', 'ru'), layout.byteText(1024 ** 2, 'auto', 'en'),
                    layout.detailedByteText(1514, 'ru').replace(/\u00a0/g, ' ')] };
        });
        check(Math.abs(dimensions.width - dimensions.height) < 0.1 && dimensions.cx === dimensions.cy &&
            dimensions.localized.join('|') === '1 КБ|1 MB|1,5 КБ (1 514 Б)', 'Шестерёнка симметрична и размеры используют двоичные КБ и МБ на обоих языках');
        await nav('Настройки').click();
        await page.getByRole('button', { name: 'Оформление', exact: true }).click();
        await page.getByRole('combobox', { name: 'Тема', exact: true }).selectOption('dark');
        await nav('Чаты').click();
        await open('Оформление · Claude');
        await page.screenshot({ path: path.join(output, 'chat-claude-dark.png') });
        const office = name => '/workspace/office/' + officeFiles[name];
        const book = await json(office('наблюдения.xlsx'));
        const nextSheet = await json(office('наблюдения.xlsx') + '?section=1');
        const moreRows = await json(office('наблюдения.xlsx') + '?section=0&rowsPage=1');
        check(book.sections.join('|') === 'Наблюдения|Черновик' && book.blocks[0].rows[1].join('|') === '2|Точка А||42' &&
            nextSheet.blocks[0].rows[1].join('|') === '1|Контрольная точка|TRUE' && !JSON.stringify(book).includes('WEBSERVICE'),
            'XLSX сохраняет колонки, порядок листов, общий текст и кешированные значения формул');
        check(book.moreRows && moreRows.rowsPage===1 && moreRows.blocks[0].rows[1][0]==='66',
            'XLSX даёт перейти к строкам за первым экраном листа');
        const slides = await json(office('точки-маршрута.pptx'));
        const nextSlide = await json(office('точки-маршрута.pptx') + '?section=1');
        check(slides.blocks[0].text === 'Первый слайд маршрута' && nextSlide.blocks[0].text === 'Последний слайд маршрута',
            'PPTX показывает текст в порядке презентации');
        check((await request(office('недоступный-документ.docx'))).status === 404 &&
            (await request(office('план-маршрута.docx'), undefined, { guest: true })).status === 401 &&
            (await request(office('наблюдения.xlsx') + '?section=2')).status === 404 &&
            (await json(office('длинный-документ.docx'))).truncated,
            'Предпросмотр закрыт гостю, отклоняет XML с DTD и ограничивает размер выводимого фрагмента');
        check(Buffer.from(await (await request('/files/' + officeFiles['план-маршрута.docx'])).arrayBuffer())
            .equals(officeFixtures['план-маршрута.docx'].bytes), 'Просмотр офисного вложения сохраняет исходные байты');
        const openOffice = async name => {
            await panel.getByRole('button', { name: new RegExp('^' + name) }).click();
            await panel.getByText('Предпросмотр документа', { exact: true }).click();
            return panel.locator('.office-preview');
        };
        const document = await openOffice('план-маршрута.docx');
        await document.getByRole('heading', { name: 'План маршрута' }).waitFor();
        check(await document.getByRole('cell', { name: '42 км' }).isVisible() &&
            await document.locator('u > em > strong').getByText('Текст внешней ссылки',{exact:true}).isVisible() &&
            await document.getByText(/window.officeRan=true/).isVisible() && await document.locator('a, iframe').count() === 0 &&
            await document.getByRole('img',{name:'Встроенное изображение'}).evaluate(img=>img.decode().then(()=>img.naturalWidth===1)) &&
            !(await document.textContent()).includes('null') && await page.evaluate(() => window.officeRan === undefined),
            'В чате DOCX отображает заголовки и таблицы безопасным текстом');
        await page.screenshot({ path: path.join(output, 'office-docx.png') });
        await panel.getByRole('button', { name: 'Вернуться к чату' }).click();
        const workbook = await openOffice('наблюдения.xlsx');
        await workbook.getByRole('combobox', { name: 'Лист книги' }).selectOption('1');
        await workbook.getByRole('cell', { name: 'Контрольная точка' }).waitFor();
        await page.screenshot({ path: path.join(output, 'office-xlsx.png') });
        await panel.getByRole('button', { name: 'Вернуться к чату' }).click();
        const presentation = await openOffice('точки-маршрута.pptx');
        await presentation.getByRole('combobox', { name: 'Слайд презентации' }).selectOption('1');
        await presentation.getByText('Последний слайд маршрута').waitFor();
        await page.screenshot({ path: path.join(output, 'office-pptx.png') });
        await panel.getByRole('button', { name: 'Вернуться к чату' }).click();
        check(!external.length && !errors.length, 'Предпросмотр листов и слайдов переключается в рабочей панели без внешних запросов');
        assert.deepEqual(errors, []);
        assert.deepEqual(external, []);
        if (process.argv.includes('--backup')) {
            await json('/settings', { backupDirectory: path.join(output, 'backups'), backupIntervalHours: 0 });
            try {
                const backup = await json('/backup', {});
                const actualSize = (await fs.stat(path.join(backup.path, 'manifest.json'))).size +
                    (await fs.stat(path.join(backup.path, 'archive.dump'))).size +
                    (await fs.stat(path.join(backup.path, 'settings-portable.json'))).size +
                    (await fs.stat(path.join(backup.path, 'workspace-ui.json'))).size +
                    (await Promise.all((await fs.readdir(path.join(backup.path, 'blobs'))).map(async file =>
                        (await fs.stat(path.join(backup.path, 'blobs', file))).size))).reduce((sum, size) => sum + size, 0);
                const listed = (await json('/backups')).find(entry => entry.path === backup.path);
                check(listed?.size === actualSize, 'Список резервных копий показывает точный объём проверяемой копии');
                const restore = path.join(path.dirname(root), 'workspace-fixture-interfacerestore-' + Date.now().toString(36));
                await json('/restore', { targetDirectory: restore, backupDirectory: backup.path });
                const restored = await connect(restore);
                try {
                    const prefs = await restored.json('/workspace/preferences');
                    const position = await restored.json('/workspace/chats/' + long.id + '/position');
                    check(prefs['chat.presentation'].mode === 'original' && position?.id &&
                        prefs['search.filterGroups'].types === false && !await fs.stat(path.join(backup.path, 'thumbnail-cache')).catch(() => null),
                        'Настройки просмотра, фильтров и позиция входят в восстановление, производный кеш исключён');
                } finally {
                    await fs.writeFile(path.join(restore, '.artificial-fixture'), marker);
                    await restored.json('/shutdown', {});
                }
            } finally { await json('/settings', { backupDirectory: null, backupIntervalHours: 24 }); }
        }

        for (const [width, height] of [[1280,720],[1366,768],[1920,1080],[2560,1440],[3840,2160]])
            for (const scale of [1, 1.25, 1.5, 2]) {
                const viewport = { width: Math.floor(width / scale), height: Math.floor(height / scale) };
                const ctx = await browser.newContext({ viewport, deviceScaleFactor: scale, colorScheme: scale >= 1.5 ? 'dark' : 'light' });
                try {
                    const display = await ctx.newPage();
                    display.setDefaultTimeout(5000);
                    await display.goto(boot.href);
                    await display.locator('.view-chats .object-list').getByRole('button', { name: demoTitle, exact: true }).click();
                    const chat = display.locator('.view-chats .chat-preview');
                    await chat.waitFor();
                    const button = pickOptions(chat);
                    await button.click();
                    const settings = display.getByRole('dialog', { name: 'Параметры отображения беседы' });
                    await settings.getByRole('radio', { name: 'Оригинальный' }).waitFor();
                    const valid = await display.evaluate(() => {
                        const popup = document.querySelector('.chat-display-menu:popover-open').getBoundingClientRect();
                        const view = document.documentElement;
                        return view.scrollWidth <= innerWidth && popup.right <= innerWidth && popup.bottom <= innerHeight &&
                            popup.width > 100 && popup.height > 55;
                    });
                    check(valid, width + '×' + height + ' · ' + (scale * 100) + '%: окно и меню помещаются');
                    if (width === 1280 && scale === 2 || width === 1920 && scale === 1)
                        await display.screenshot({ path: path.join(output, 'interface-' + width + '-' + scale + '.png') });
                    if (width === 1280 && scale === 2) {
                        await display.keyboard.press('Escape');
                        const code = chat.locator('.chat-message pre').first();
                        await code.waitFor();
                        check(await code.evaluate(node => {
                            node.scrollLeft = 120;
                            return node.scrollLeft > 0 && document.documentElement.scrollWidth <= innerWidth;
                        }), 'Длинная строка кода прокручивается внутри блока при 200%');
                    }
                } finally { await ctx.close(); }
            }
    } finally { await browser.close(); }
    await fs.writeFile(path.join(output, 'interface-result.json'), JSON.stringify({ artificialData: true, passed: checks.length, checks }, null, 2));
}

main().catch(error => { console.error(error.stack || error.message); process.exitCode = 1; });
