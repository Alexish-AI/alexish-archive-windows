const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { spawn } = require('node:child_process');
const { chromium } = require('playwright');

const marker = 'workspace test data\n';
const workspace = '/workspace/items';
const libraries = '/workspace/libraries';
const archive = '/workspace/archive';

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
        const response = await request(route, body, options);
        assert.ok(response.ok, route + ' returned ' + response.status + ': ' + (response.ok ? '' : await response.text()));
        const content = await response.text();
        return content && JSON.parse(content);
    }
    return { boot, request, json };
}

function mcpFile(boot, agent, id) {
    const output = [];
    const app = process.env.ALEXISH_TEST_APP || path.resolve(__dirname, '../src/Archive/bin/Debug/net10.0-windows/Alexish.Archive.dll');
    const executable = app.endsWith('.dll') ? process.env.ALEXISH_TEST_DOTNET || 'dotnet' : app;
    const args = app.endsWith('.dll') ? [app, '--mcp'] : ['--mcp'];
    return new Promise((resolve, reject) => {
        const child = spawn(executable, args, {
            windowsHide: true, env: { ...process.env, ALEXISH_ARCHIVE_URL: boot.origin, ALEXISH_ARCHIVE_TOKEN: agent.token },
            stdio: ['pipe', 'pipe', 'ignore']
        });
        const timeout = setTimeout(() => { child.kill(); reject(Error('MCP request timed out.')); }, 9000);
        child.stdout.on('data', data => output.push(data));
        child.on('error', error => { clearTimeout(timeout); reject(error); });
        child.on('close', code => {
            clearTimeout(timeout);
            try {
                assert.equal(code, 0);
                resolve(JSON.parse(Buffer.concat(output).toString().trim()).result);
            } catch (reason) { reject(reason); }
        });
        child.stdin.end(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/call',
            params: { name: 'archive_file', arguments: { id } } }) + '\n');
    });
}

async function main() {
    const root = path.resolve(process.argv[2]), output = path.resolve(process.argv[3]);
    assert.match(path.basename(root), /^workspace-fixture-local(?:qa|demo)$/);
    assert.equal(await fs.readFile(path.join(root, '.artificial-fixture'), 'utf8'), marker);
    await fs.mkdir(output, { recursive: true });
    const { json, request, boot } = await connect(root);
    const suffix = Date.now().toString(36);
    const checks = [];
    function check(condition, title) {
        assert.ok(condition, title);
        checks.push(title);
        console.log('PASS ' + title);
    }
    const ref = ({ entity, id }) => ({ entity, id });
    const page = (section, filters) => json(workspace, { section, ...filters });
    const contains = async (libraryId, item, section = 'library') =>
        (await page(section, { libraryId, name: item.name, archive: section === 'library-exceptions' ? 'include' : 'active' }))
            .items.some(value => value.id === item.id);
    const link = (route, items, included = true) => json(route + '/links', { items: items.map(ref), included }, { method: 'PUT' });
    const archiveItems = (items, archived) => json(archive, { items: items.map(ref), archived }, { method: 'PUT' });
    const list = await page('chats');
    const atlas = list.items.find(item => item.name === 'Атлас горизонта');
    const png = (await page('library', { name: 'atlas_01.png' })).items[0];
    const inheritedArchive = await page('archive', { name: 'Закрытый тестовый архив' });
    check(atlas?.id && png?.id && inheritedArchive.items[0]?.archivedAt,
        'Миграции сохраняют прежние чаты, файлы и подтверждённую дату архивирования');
    const collection = (await json('/collections')).find(item => item.name === 'ChatGPT').id;
    const collector = await json('/profiles', { name: 'Archive QA', kind: 'collector', readCollections: [collection], writeCollection: collection });
    const agent = await json('/profiles', { name: 'Archive QA agent', kind: 'agent', readCollections: [collection], writeCollection: null });
    const chat = await json('/collector/ingest/' + collection, { source: 'ChatGPT', account: 'library-qa',
        id: 'archive-' + suffix, title: 'Проверка хранилища ' + suffix, model: 'GPT · фикстура',
        messages: [{ id: 'test', role: 'user', text: 'Искусственное обсуждение локального хранилища.' }],
        events: [{ id: 'test', kind: 'localqa-event-' + suffix, payload: { result: 'localmarker' + suffix } }]
    }, { token: collector.token });
    const bytes = Buffer.from('{"measure":12,"unit":"m"}\n');
    const upload = async name => {
        const params = new URLSearchParams({ external: name, name, mime: 'application/json' });
        const saved = await json('/collector/files/' + chat.messages.test + '?' + params, bytes, { token: collector.token });
        return { entity: 'file', id: saved.id, name };
    };
    const first = await upload('measure-first-' + suffix + '.json');
    const manual = (await json(libraries, { name: 'Избранное ' + suffix, kind: 'manual' })).id;
    const dynamic = (await json(libraries, { name: 'Измерения ' + suffix, kind: 'dynamic', rule: {
        models: ['GPT · фикстура'], sources: ['ChatGPT'], extension: '.JSON', types: ['code'], minBytes: 10, maxBytes: 256
    } })).id;
    const firstLibrary = libraries + '/' + manual, dynamicLibrary = libraries + '/' + dynamic;
    await link(firstLibrary, [first]);
    check(await contains(manual, first) && await contains(dynamic, first) &&
        (await page('library', { name: first.name })).items[0].libraries.length >= 2,
        'Один файл входит в ручную и динамическую библиотеки под прежним UUID');
    const later = await upload('measure-later-' + suffix + '.json');
    check(await contains(dynamic, later) && !(await contains(manual, later)), 'Новое вложение появляется в динамической библиотеке автоматически');
    await link(dynamicLibrary, [first], false);
    check(!(await contains(dynamic, first)) && await contains(dynamic, first, 'library-exceptions') && await contains(manual, first),
        'Исключение из правила сохраняется и действует только в выбранной библиотеке');
    await link(dynamicLibrary, [first]);
    check(await contains(dynamic, first) && !(await contains(dynamic, first, 'library-exceptions')), 'Снятие исключения возвращает объект в подборку');
    const project = await json('/workspace/projects', { name: 'Локальные измерения ' + suffix });
    await link('/workspace/projects/' + project.id, [first, { entity: 'chat', id: chat.id }]);
    const projectLibrary = (await json(libraries, { name: 'Файлы проекта ' + suffix, kind: 'dynamic',
        rule: { projectId: project.id, extension: 'json' } })).id;
    check(await contains(projectLibrary, first) && !(await contains(projectLibrary, later)), 'Динамическая библиотека использует фильтр проекта');
    check((await request(libraries, undefined, { token: agent.token })).status === 401 &&
        (await request(firstLibrary + '/links', { items: [ref(first)], included: false },
            { method: 'PUT', origin: 'https://other.invalid' })).status === 403,
        'Ручные связи и правила доступны владельцу; сторонний запрос отклоняется');
    const impacts = await json('/workspace/memberships', [ref(first)]);
    check(impacts.projects.some(name => name.includes(suffix)) && impacts.libraries.some(name => name.includes(suffix)),
        'Предупреждение определяет затронутые проекты и динамические библиотеки');

    const title = 'Предпочтения для измерений ' + suffix;
    const memorySource = { source: 'ChatGPT', account: 'library-qa', id: 'memory-' + suffix, kind: 'preferences',
        text: 'Любимый цвет зелёный. Сохрани этот текст.', raw: { title, provenance: 'Искусственный пример' }, originChat: chat.id };
    await json('/memories', memorySource);
    let memory = (await page('memory', { name: title, memoryCategory: 'preferences' })).items[0];
    check(memory?.id && memory.model === null, 'Тип записи определяет категорию, модель исходного чата не подставляется');
    await json('/workspace/memory/' + memory.id + '/category', { category: 'about' }, { method: 'PUT' });
    await json('/memories', { ...memorySource, text: 'Внешняя версия записи' });
    check((await page('memory', { name: title, memoryCategory: 'about' })).items[0]?.id === memory.id &&
        (await page('memory', { name: title, memoryCategory: 'preferences' })).total === 0,
        'Ручная категория сохраняется при повторном импорте');
    await json('/memories/' + memory.id + '/edit', { text: 'Любимый цвет синий. Сохрани этот текст.', expectedVersion: 0 });
    await json('/memories/' + memory.id + '/access', { allowed: true });
    const raw = await json('/workspace/memory/' + memory.id);
    check(raw.original_text === memorySource.text && raw.edits.length === 1 && raw.variants.length >= 1,
        'Оригинал, ручная версия и внешнее наблюдение доступны независимо');
    const event = (await page('search', { types: ['event'], name: 'localqa-event-' + suffix })).items[0];
    const agentRequest = route => request('/agent' + route, undefined, { token: agent.token });
    assert.ok((await agentRequest('/files/' + first.id)).ok);
    assert.ok((await agentRequest('/records/memory/' + memory.id)).ok);
    assert.ok((await agentRequest('/records/event/' + event.id)).ok);
    await archiveItems([first, memory, event, { entity: 'project', id: project.id }], true);
    check((await agentRequest('/files/' + first.id)).status === 404 &&
        (await agentRequest('/records/memory/' + memory.id)).status === 404 &&
        (await agentRequest('/records/event/' + event.id)).status === 404 &&
        !(await (await agentRequest('/chats/' + chat.id)).json()).messages.flatMap(message => message.attachments).some(file => file.id === first.id) &&
        !(await (await agentRequest('/search?mode=technical_literal&q=localmarker' + suffix)).json()).some(item => item.id === event.id),
        'Архив перекрывает агенту прямые, вложенные и поисковые маршруты');
    check((await mcpFile(boot, agent, first.id)).isError === true, 'MCP сохраняет запрет на архивированный файл');
    check(!(await contains(manual, first)) && (await page('archive', { name: first.name })).items[0]?.id === first.id &&
        (await request('/files/' + first.id)).ok && (await request('/chats/' + chat.id)).ok &&
        !(await json('/workspace/projects/options')).some(item => item.id === project.id),
        'Архивирование проекта и объектов сохраняет оригиналы; чат остаётся активным');
    await archiveItems([first, memory, event, { entity: 'project', id: project.id }], false);
    check(await contains(manual, first) && await contains(projectLibrary, first) && (await agentRequest('/files/' + first.id)).ok,
        'После восстановления возвращаются действующие связи и прежний доступ');
    await json('/collection-pause', { paused: true }, { method: 'PUT' });
    const paused = await request('/collector/ingest/' + collection, { source: 'ChatGPT', account: 'library-qa', id: 'paused-' + suffix },
        { token: collector.token });
    await json('/collection-pause', { paused: false }, { method: 'PUT' });
    check(paused.status === 503 && paused.headers.get('retry-after') === '30' &&
        !(await json('/status')).collectionPaused, 'Пауза сборщика сохраняется, пишет ответ для повтора и снимается владельцем');
    const storage = await json('/workspace/storage');
    const verification = await json('/workspace/storage/verify', {});
    check(storage.stats.database > 0 && storage.stats.shared > 0 && verification.total > 0 && !verification.missing && !verification.damaged,
        'Хранилище показывает физический размер и подтверждает контрольные суммы');
    if (process.argv.includes('--backup')) {
        await json('/workspace/preferences/general', { start: 'search', theme: 'dark', fontSize: 17 }, { method: 'PUT' });
        await link(dynamicLibrary, [first], false);
        const target = path.join(path.dirname(root), 'workspace-fixture-localrestore-' + suffix);
        await json('/settings', { backupDirectory: path.join(output, 'backups'), backupIntervalHours: 0 });
        try {
            const copy = await json('/backup', {});
            const manifest = JSON.parse(await fs.readFile(path.join(copy.path, 'manifest.json'), 'utf8'));
            assert.equal(manifest.workspace.file, 'workspace-ui.json');
            await json('/restore', { targetDirectory: target, backupDirectory: copy.path });
            const clone = await connect(target);
            try {
                const [prefs, list, except, item] = await Promise.all([
                    clone.json('/workspace/preferences'), clone.json(libraries),
                    clone.json(workspace, { section: 'library-exceptions', libraryId: dynamic, name: first.name }),
                    clone.request('/files/' + first.id)
                ]);
                check(prefs.general.fontSize === 17 && list.some(library => library.id === dynamic) && except.items[0]?.id === first.id &&
                    item.ok && !(await fs.readdir(copy.path)).includes('llm-connections.json'),
                    'Восстановление переносит библиотеку, её исключение и оформление; ключи остаются вне копии');
            } finally { assert.ok((await clone.request('/shutdown', undefined, { method: 'POST' })).ok); }
            await fs.writeFile(path.join(target, '.artificial-fixture'), marker);
        } finally {
            await json('/settings', { backupDirectory: null, backupIntervalHours: 24 });
            await link(dynamicLibrary, [first]);
        }
    }

    const browser = await chromium.launch({ channel: 'msedge' });
    try {
        await json('/workspace/preferences/general', { start: 'library', theme: 'light' }, { method: 'PUT' });
        const ui = await browser.newPage({ viewport: { width: 1440, height: 900 }, colorScheme: 'light' });
        ui.setDefaultTimeout(7500);
        const errors = [];
        ui.on('pageerror', reason => errors.push(reason.message));
        const prompts = [];
        ui.on('dialog', dialog => { prompts.push(dialog.message()); dialog.accept(); });
        await ui.goto(boot.href);
        const nav = name => ui.getByRole('navigation', { name: 'Разделы архива' }).getByRole('button', { name, exact: true });
        const library = ui.locator('.view-library');
        const popup = ui.getByRole('dialog');
        await library.getByRole('button', { name: 'Новая библиотека' }).click();
        await popup.getByRole('textbox', { name: 'Название библиотеки' }).fill('Снимки ' + suffix);
        await popup.getByRole('combobox', { name: 'Тип библиотеки' }).selectOption('dynamic');
        await popup.getByRole('checkbox', { name: 'Изображения' }).check();
        await popup.getByRole('button', { name: 'Сохранить', exact: true }).click();
        const image = library.getByRole('button', { name: 'atlas_01.png', exact: true });
        await image.click();
        const preview = library.getByRole('region', { name: 'Просмотр' });
        await preview.getByRole('img', { name: 'atlas_01.png' }).waitFor();
        await ui.screenshot({ path: path.join(output, 'library.png') });
        await library.getByRole('button', { name: 'Исключить из библиотеки', exact: true }).click();
        await image.waitFor({ state: 'detached' });
        await library.getByRole('button', { name: 'Исключения', exact: true }).click();
        await popup.getByRole('button', { name: 'atlas_01.png', exact: true }).click();
        await popup.getByRole('button', { name: 'Вернуть в подборку', exact: true }).click();
        await image.waitFor();
        await library.getByRole('button', { name: 'Миниатюры', exact: true }).click();
        await library.locator('.objects-grid .object-tile').first().waitFor();
        check(await library.locator('.objects-grid .object-tile').count() >= 1, 'Конструктор библиотек, исключения и миниатюры работают в интерфейсе');
        await library.getByRole('button', { name: 'Удалить библиотеку', exact: true }).click();
        await library.getByRole('button', { name: 'Снимки ' + suffix, exact: true }).waitFor({ state: 'detached' });
        await nav('Память').click();
        const memories = ui.locator('.view-memory');
        await memories.getByRole('button', { name: 'Обо мне', exact: true }).click();
        await memories.getByRole('button', { name: title, exact: true }).click();
        const memoryPreview = memories.getByRole('region', { name: 'Просмотр' });
        await memoryPreview.getByText('Искусственный пример', { exact: true }).waitFor();
        check((await memoryPreview.locator('.revision-addition').allTextContents()).join('').includes('сини') &&
            !(await memoryPreview.locator('.revision-addition').allTextContents()).join('').includes('Сохрани'),
            'В памяти синим выделен изменённый фрагмент, происхождение видно рядом');
        await ui.screenshot({ path: path.join(output, 'memory.png') });
        await memoryPreview.getByRole('button', { name: 'Переместить в архив', exact: true }).click();
        await memories.getByRole('button', { name: title, exact: true }).waitFor({ state: 'detached' });
        await nav('Архив').click();
        const offline = ui.locator('.view-archive');
        await offline.getByRole('button', { name: title, exact: true }).click();
        await offline.getByRole('region', { name: 'Просмотр' }).getByRole('button', { name: 'Восстановить', exact: true }).click();
        await offline.getByRole('button', { name: title, exact: true }).waitFor({ state: 'detached' });
        await nav('Память').click();
        await memories.getByRole('button', { name: title, exact: true }).waitFor();
        await ui.setViewportSize({ width: 390, height: 810 });
        check(prompts.some(message => message.includes('Переместить')) && !errors.length &&
            await ui.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'Архив и восстановление работают из интерфейса, узкое окно помещается');
    } finally { await browser.close(); }
    await json('/workspace/preferences/general', { start: 'search', theme: 'system' }, { method: 'PUT' });
    await fs.writeFile(path.join(output, 'local-workspace-result.json'), JSON.stringify({ artificialData: true, passed: checks.length, checks }, null, 2));
}

main().catch(error => { console.error(error.stack || error.message); process.exitCode = 1; });
