const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');

const marker = 'workspace test data\n';
const projectTitle = 'Атлас горизонта';
const reviewTitle = 'Полевые материалы';
const sharedName = 'контрольная-точка.txt';
const projectsRoute = '/workspace/projects';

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

const objectRef = ({ entity, id }) => ({ entity, id });
const getItems = (owner, projectId, extra) => owner.json('/workspace/items', { section: 'project-items', projectId, ...extra });
const setLinks = (owner, project, items, included = true) => owner.json(projectsRoute + '/' + project + '/links',
    { items: items.map(objectRef), included }, { method: 'PUT' });

async function seed(owner) {
    const { json } = owner;
    const fixture = await json('/workspace/items', { section: 'chats' });
    const atlas = fixture.items.find(item => item.name === projectTitle);
    const route = fixture.items.find(item => item.name === 'Заметки к маршруту');
    assert.ok(atlas && route, 'The fixture from database schema 7 is available.');
    const collections = await json('/collections');
    const sample = Buffer.from('Координаты контрольной точки тестового маршрута.\n');
    const stages = [];
    for (const [source, model, title, external] of [
        ['ChatGPT', 'GPT · пример', 'Лабораторный журнал', 'lab-chat'],
        ['Claude', 'Claude · пример', 'Обсуждение контрольной точки', 'control-chat']
    ]) {
        const collection = collections.find(item => item.name === source).id;
        const collector = await json('/profiles', { name: 'Projects QA ' + source, kind: 'collector', readCollections: [collection], writeCollection: collection });
        const chat = await json('/collector/ingest/' + collection, { source, model, title, account: 'projects-qa', id: external,
            messages: [{ id: 'm', role: 'user', text: 'Уточни положение контрольной точки на тестовой карте.' }] }, { token: collector.token });
        const fileName = source === 'ChatGPT' ? sharedName : 'копия-контрольной-точки.txt';
        const file = await json('/collector/files/' + chat.messages.m + '?' + new URLSearchParams({
            external: 'shared-text', name: fileName, mime: 'text/plain'
        }), sample, { token: collector.token });
        stages.push({ chat: { entity: 'chat', id: chat.id }, file: { entity: 'file', id: file.id } });
    }
    const memoryTitle = 'Инструкция по проверке маршрута';
    await json('/memories', { source: 'Claude', account: 'projects-qa', id: 'routing-instructions', kind: 'instructions',
        text: 'Сверяй масштаб карты и отмечай контрольную точку вручную.', raw: { title: memoryTitle },
        originChat: route.id });
    const memory = (await json('/workspace/items', { section: 'memory', name: memoryTitle })).items[0];
    const image = (await json('/workspace/items', { section: 'library', name: 'atlas_01.png' })).items[0];
    assert.equal(memory.type, 'instruction');
    assert.equal(image.type, 'image');
    const choices = await json(projectsRoute + '/options');
    const create = async (name, description) => choices.find(item => item.name === name)?.id || (await json(projectsRoute, { name, description })).id;
    const atlasId = await create(projectTitle, 'Эскизы горизонта, переписка о маршруте и инструкция по проверке. Материалы из ChatGPT и Claude.');
    const reviewId = await create(reviewTitle, 'Журнал и файл контрольной точки для выезда.');
    const sizeId = await create('Сверка файлов', 'Пример с двумя ссылками на один сохранённый файл.');
    await setLinks(owner, atlasId, [atlas, route, image, memory, stages[0].file]);
    await setLinks(owner, reviewId, [stages[0].chat, stages[0].file, stages[1].chat]);
    await setLinks(owner, sizeId, stages.map(stage => stage.file));
    return { atlas, route, memory, image, atlasId, reviewId, sizeId, stages, sample };
}

async function main() {
    const root = path.resolve(process.argv[2]);
    const output = path.resolve(process.argv[3]);
    const reviewOnly = process.argv.includes('--review-only');
    assert.match(path.basename(root), reviewOnly ? /^workspace-fixture-(projectdemo|localdemo)$/ : /^workspace-fixture-projectreview$/);
    assert.equal(await fs.readFile(path.join(root, '.artificial-fixture'), 'utf8'), marker);
    await fs.mkdir(output, { recursive: true });
    const owner = await connect(root);
    const { boot, request, json } = owner;
    const { atlas, route, image, atlasId, reviewId, sizeId, stages, sample } = await seed(owner);
    const shared = stages[0].file;
    if (reviewOnly) {
        await json('/workspace/preferences/general', { start: 'projects', theme: 'system' }, { method: 'PUT' });
        await fs.writeFile(path.join(root, '.project-fixture-seeded'), marker);
        console.log('Prepared three example projects with shared files, chats and instructions.');
        return;
    }
    const checks = [];
    function check(condition, title) {
        assert.ok(condition, title);
        checks.push(title);
        console.log('PASS ' + title);
    }
    check((await request('/chats/' + atlas.id)).ok && (await request('/files/' + image.id)).ok,
        'Миграция 7 → 8 сохранила чат, прежний UUID и его изображение');
    const projects = await json(projectsRoute + '/list', { sort: 'size' });
    const largest = projects.items.find(item => item.id === atlasId);
    check(largest.sources.join('/') === 'ChatGPT/Claude' && largest.models.join('/') === 'Claude · пример/GPT · пример' &&
        projects.items.every((item, index, list) => index === 0 || list[index - 1].size >= item.size),
        'Список объединяет источники и модели и сортирует проекты по размеру');
    const filter = await json(projectsRoute + '/list', { sources: ['ChatGPT', 'Gemini'], models: ['Claude · пример'] });
    const page = await json(projectsRoute + '/list', { sort: 'name', offset: 1, limit: 1 });
    check(filter.items.some(item => item.id === atlasId) && page.total === projects.total && page.items.length === 1,
        'Фильтры ищут по множеству источников и моделей, список выдаётся страницами');
    check((await json(projectsRoute + '/' + sizeId)).size === sample.length &&
        (await json(projectsRoute + '/' + sizeId)).count === 2, 'Одинаковый файл из двух источников учитывается по SHA-256 один раз');
    const contains = await getItems(owner, atlasId);
    const reviewSize = (await json(projectsRoute + '/' + reviewId)).size;
    await setLinks(owner, reviewId, [shared], false);
    check((await json(projectsRoute + '/' + reviewId)).size === reviewSize &&
        contains.items.some(item => item.id === shared.id &&
            [atlasId, reviewId, sizeId].every(id => item.projects.some(project => project.id === id))),
        'Вложение связанного чата не прибавляет размер повторно, объект принадлежит трём проектам');
    const unassigned = { section: 'project-items', withoutProject: true, name: sharedName };
    await setLinks(owner, atlasId, [shared], false);
    await setLinks(owner, sizeId, [shared], false);
    for (const project of contains.items.find(item => item.id === shared.id).projects) {
        if (![atlasId, reviewId, sizeId].includes(project.id))
            await setLinks(owner, project.id, [shared], false);
    }
    const stillReadable = await request('/files/' + shared.id);
    check((await json('/workspace/items', unassigned)).total === 1 &&
        stillReadable.ok && Buffer.from(await stillReadable.arrayBuffer()).equals(sample),
        'Исключённый из всех проектов файл виден в «Без проекта» и открывается по прежнему UUID');
    await setLinks(owner, atlasId, [shared]);
    await setLinks(owner, reviewId, [shared]);
    await setLinks(owner, sizeId, [shared]);
    await setLinks(owner, reviewId, [image], false);
    const invalid = await request(projectsRoute + '/' + reviewId + '/links', { included: true, items: [
        objectRef(image), { entity: 'memory', id: route.id }
    ] }, { method: 'PUT' });
    check(invalid.status === 404 && !(await getItems(owner, reviewId)).items.some(item => item.id === image.id),
        'Неверная типизированная ссылка откатывает всё изменение');
    const guard = await json('/profiles', { name: 'Projects QA agent', kind: 'agent', readCollections: [], writeCollection: null });
    check((await request(projectsRoute + '/list', {}, { token: guard.token })).status === 401 &&
        (await request(projectsRoute + '/options', undefined, { guest: true })).status === 401 &&
        (await request(projectsRoute + '/' + reviewId + '/links',
            { included: true, items: [objectRef(image)] }, { method: 'PUT', origin: 'https://other.invalid' })).status === 403,
        'Список и связи доступны владельцу; защищены от агента и стороннего сайта');
    const { name, description, version } = await json(projectsRoute + '/' + reviewId);
    const results = await Promise.all(['Тест А', 'Тест Б'].map(value => request(projectsRoute + '/' + reviewId, {
        name, description: value, expectedVersion: version
    }, { method: 'PUT' })));
    check(results.map(result => result.status).sort().join('/') === '200/409', 'При двух одновременных правках описания одна получает конфликт версии');
    await json(projectsRoute + '/' + reviewId, { name, description, expectedVersion: version + 1 }, { method: 'PUT' });
    check((await json('/workspace/items', { projectId: atlasId, text: sharedName })).items.some(item => item.id === shared.id) &&
        (await json('/workspace/items', { types: ['project'], text: 'переписка' })).items.some(item => item.id === atlasId) &&
        (await json('/workspace/items', { projectId: reviewId, name: image.name })).total === 0,
        'Обычный поиск фильтрует объекты по проекту и ищет в описаниях проектов');
    const linkedNames = await json('/workspace/objects/chat/' + atlas.id + '/projects');
    check(linkedNames.includes(projectTitle), 'Перед архивированием беседы доступны названия действующих проектов');
    const backupRoot = path.join(output, 'backups');
    await json('/settings', { backupDirectory: backupRoot });
    const backup = await json('/backup', {});
    await json('/settings', { backupDirectory: null });
    const restoreRoot = path.join(path.dirname(root), 'workspace-fixture-projectrestore-' + Date.now().toString(36));
    try {
        const response = await request('/restore', { targetDirectory: restoreRoot, backupDirectory: backup.path });
        assert.equal(response.status, 200);
        const restored = await connect(restoreRoot);
        try {
            const [restoredProject, restoredMembers, restoredFile] = await Promise.all([
                restored.json(projectsRoute + '/' + sizeId), getItems(restored, reviewId),
                restored.request('/files/' + shared.id)
            ]);
            check(restoredProject.size === sample.length && restoredMembers.items.some(item => item.id === shared.id) &&
                !restoredMembers.items.some(item => item.id === image.id) &&
                Buffer.from(await restoredFile.arrayBuffer()).equals(sample),
                'Восстановление в новый тестовый каталог сохраняет проекты, связи, исключения и файлы');
        } finally { assert.ok((await restored.request('/shutdown', undefined, { method: 'POST' })).ok); }
    } finally { await fs.writeFile(path.join(restoreRoot, '.artificial-fixture'), marker); }

    await json('/workspace/preferences/general', { start: 'projects', theme: 'light' }, { method: 'PUT' });
    const browser = await require('playwright').chromium.launch({ channel: 'msedge' });
    try {
        const page = await browser.newPage({ viewport: { width: 1440, height: 900 }, colorScheme: 'light' });
        page.setDefaultTimeout(7500);
        const errors = [];
        page.on('pageerror', error => errors.push(error.message));
        page.on('dialog', dialog => dialog.accept());
        await page.goto(boot.href);
        const view = page.locator('.view-projects');
        const projectPanel = view.getByRole('region', { name: 'Список проектов' });
        const memberPanel = view.getByRole('region', { name: 'Содержимое проекта' });
        const preview = view.getByRole('region', { name: 'Просмотр' });
        const projectButton = name => projectPanel.getByRole('button', { name, exact: true });
        const itemButton = name => memberPanel.getByRole('button', { name, exact: true });
        await projectButton(projectTitle).click();
        await itemButton('atlas_01.png').click();
        const thumb = preview.getByRole('img', { name: 'atlas_01.png' });
        await thumb.waitFor();
        await page.waitForFunction(() => document.querySelector('.view-projects .image-stage img')?.naturalWidth > 0);
        check(await page.locator('#projects-panel-projects').isVisible() && await thumb.isVisible() && await itemButton(sharedName).isVisible(),
            'Три панели открываются со стартовой вкладки, старое изображение просматривается');
        await page.screenshot({ path: path.join(output, 'projects.png') });
        await projectPanel.getByText('Источники', { exact: true }).click();
        await projectPanel.getByRole('checkbox', { name: 'Claude' }).check();
        await page.waitForFunction(() => !document.querySelector('#projects-panel-projects')?.hasAttribute('aria-busy'));
        check(await projectButton(projectTitle).isVisible(), 'Фильтр Claude сохраняет проект со смешанными источниками в списке');
        await projectPanel.getByRole('checkbox', { name: 'Claude' }).uncheck();
        await projectPanel.getByText('Источники', { exact: true }).click();
        const separator = view.getByRole('separator', { name: 'Изменить ширину: Список проектов', exact: true });
        const widthBefore = (await projectPanel.boundingBox()).width;
        await separator.focus();
        await separator.press('ArrowLeft');
        check((await projectPanel.boundingBox()).width < widthBefore, 'Каждая вспомогательная панель меняет ширину через свой разделитель');
        await view.getByRole('button', { name: 'Свернуть: Список проектов', exact: true }).click();
        await view.getByRole('button', { name: 'Свернуть: Содержимое проекта', exact: true }).click();
        check(!(await projectPanel.isVisible()) && !(await memberPanel.isVisible()) && await thumb.isVisible(),
            'Список проектов и содержимое сворачиваются независимо, просмотр остаётся');
        await view.getByRole('button', { name: 'Развернуть: Содержимое проекта', exact: true }).click();
        await view.getByRole('button', { name: 'Развернуть: Список проектов', exact: true }).click();
        check(await itemButton('atlas_01.png').isVisible() &&
            await itemButton('atlas_01.png').locator('..').locator('..').getAttribute('aria-selected') === 'true',
            'Возврат панелей сохраняет выбранный проект и объект');

        const uiTitle = 'Учебный проект ' + Date.now();
        await view.getByRole('button', { name: 'Новый проект', exact: true }).click();
        const popup = page.getByRole('dialog');
        await popup.getByRole('textbox', { name: 'Название проекта' }).fill(uiTitle);
        await popup.getByRole('textbox', { name: 'Описание' }).fill('Сценарий редактирования.');
        await popup.getByRole('button', { name: 'Сохранить', exact: true }).click();
        await preview.getByRole('heading', { name: uiTitle, exact: true }).waitFor();
        await view.getByRole('button', { name: 'Изменить проект', exact: true }).click();
        await popup.getByRole('textbox', { name: 'Описание' }).fill('Описание после правки.');
        await popup.getByRole('button', { name: 'Сохранить', exact: true }).click();
        await preview.getByText('Описание после правки.').waitFor();
        check(await projectButton(uiTitle).isVisible(), 'Создание и редактирование проекта доступны из вкладки');
        await memberPanel.getByRole('button', { name: 'Добавить объекты', exact: true }).click();
        await popup.getByRole('searchbox').fill('контрольной точки');
        await popup.getByRole('button', { name: sharedName, exact: true }).click();
        await popup.getByRole('button', { name: 'копия-контрольной-точки.txt', exact: true }).click({ modifiers: ['Control'] });
        await popup.getByRole('button', { name: 'Добавить в проект', exact: true }).click();
        await itemButton(sharedName).waitFor();
        const sharedRow = memberPanel.getByRole('row').filter({ has: page.getByRole('button', { name: sharedName, exact: true }) });
        check(await sharedRow.getByRole('img', { name: /В проектах/ }).isVisible(),
            'Выбор нескольких объектов работает, у общего файла есть подсказка о проектах');
        await itemButton(sharedName).click();
        await preview.getByRole('heading', { name: sharedName, exact: true }).waitFor();
        await preview.getByText('Начало файла', { exact: true }).click();
        await preview.getByText(sample.toString().trim(), { exact: true }).waitFor();
        await memberPanel.getByRole('button', { name: 'Исключить из проекта', exact: true }).click();
        await itemButton(sharedName).waitFor({ state: 'detached' });
        check(await itemButton('копия-контрольной-точки.txt').isVisible(), 'Из интерфейса исключается только выбранный объект, остальные связи сохранены');
        const nav = label => page.getByRole('navigation', { name: 'Разделы архива' }).getByRole('button', { name: label, exact: true });
        await nav('Чаты').click();
        const chats = page.locator('.view-chats');
        await chats.getByRole('button', { name: 'Заметки к маршруту', exact: true }).click();
        await chats.getByText('Действия', { exact: true }).click();
        await chats.getByRole('button', { name: 'Связи с проектами', exact: true }).click();
        await popup.getByRole('button', { name: uiTitle, exact: true }).click();
        await popup.getByRole('button', { name: 'Добавить в проект', exact: true }).click();
        await popup.waitFor({ state: 'detached' });
        await nav('Проекты').click();
        await itemButton('Заметки к маршруту').waitFor();
        check(await preview.getByRole('heading', { name: uiTitle, exact: true }).isVisible(), 'Связь добавляется через «Чаты», выбранный проект сохраняется при переключении вкладок');
        await projectButton(projectTitle).click();
        await page.setViewportSize({ width: 390, height: 810 });
        assert.deepEqual(errors, [], 'Ошибки JavaScript во вкладке «Проекты».');
        check(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth),
            'Узкое окно без горизонтальной прокрутки всей страницы и ошибок JavaScript');
    } finally { await browser.close(); }
    await json('/workspace/preferences/general', { start: 'projects', theme: 'system' }, { method: 'PUT' });
    await fs.writeFile(path.join(output, 'projects-result.json'), JSON.stringify({ artificialData: true, passed: checks.length, checks }, null, 2));
}

main().catch(error => { console.error(error.stack || error.message); process.exitCode = 1; });
