const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require('playwright');

const longTitle = 'Полевой журнал маршрута';
const branchTitle = 'Сравнение двух вариантов';

async function seed(owner) {
    const collection = (await owner.json('/collections')).find(item => item.name === 'ChatGPT').id;
    const collector = await owner.json('/profiles', { name: 'Chat QA', kind: 'collector', readCollections: [collection], writeCollection: collection });
    const ingest = data => owner.json('/collector/ingest/' + collection, { source: 'ChatGPT', account: 'chat-stage-fixture',
        model: 'GPT · пример', ...data }, { key: collector.token });
    const messages = Array.from({ length: 44 }, (_, index) => {
        const n = index + 1;
        const text = n === 43
            ? 'Координаты контрольной точки: C:\\Demo\\Waypoint --north. Цвет метки зелёный, номер 43. Подтверждение маршрута готово.'
            : n === 44 ? 'Сохранённые координаты и итог наблюдений: контрольная точка отмечена.' :
                'Дневник экспедиции, запись ' + n + '. Проверили оборудование и внесли результаты. Следующая остановка по расписанию.';
        return { id: 'm' + n, role: n % 2 ? 'user' : 'assistant', text,
            time: '2026-12-08T08:' + String(index).padStart(2, '0') + ':00Z' };
    });
    const long = await ingest({ id: 'field-log', title: longTitle, messages,
        events: [{ id: 'finished', kind: 'tool', payload: { result: 'Проверка искусственного маршрута завершена.' } }] });
    await owner.json('/collector/files/' + long.messages.m43 + '?external=waypoint&name=waypoint.txt&mime=text%2Fplain',
        Buffer.from('Координаты тестовой остановки. Образец для предпросмотра.'), { key: collector.token });
    const branch = await ingest({ id: 'route-branches', title: branchTitle, messages: [
        { id: 'root', role: 'user', text: 'Общее вступление: сравни два способа измерить маршрут.' },
        { id: 'left', role: 'assistant', text: 'Левая ветка: дальномер дал первый результат.' },
        { id: 'right', role: 'assistant', text: 'Правая ветка: контрольная линейка дала второй результат.' }
    ], events: [{ id: 'tree', kind: 'snapshot', payload: { mapping: {
        root: { children: ['left', 'right'], message: { id: 'root', author: { role: 'user' } } },
        left: { parent: 'root', children: [], message: { id: 'left', author: { role: 'assistant' } } },
        right: { parent: 'root', children: [], message: { id: 'right', author: { role: 'assistant' } } }
    } } }] });
    return { long, branch };
}

async function main() {
    const root = path.resolve(process.argv[2]), output = path.resolve(process.argv[3]);
    assert.match(path.basename(root), /^workspace-fixture-(?:chat(?:qa|review)|projectreview|interfacereg)$/);
    assert.equal(await fs.readFile(path.join(root, '.artificial-fixture'), 'utf8'), 'workspace test data\n');
    await fs.mkdir(output, { recursive: true });
    const shortcut = (await fs.readFile(path.join(root, 'owner-open.url'), 'utf8')).split(/\r?\n/);
    const boot = new URL(shortcut.find(line => line.startsWith('URL=')).slice(4));
    assert.equal(boot.hostname, '127.0.0.1');
    const login = await fetch(boot.origin + '/api/session', { method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ token: boot.hash.slice(7) }) });
    assert.ok(login.ok);
    const cookie = login.headers.get('set-cookie').split(';')[0];
    async function request(route, body, { method, key, guest, origin } = {}) {
        return fetch(boot.origin + '/api' + route, {
            method: method || (body === undefined ? 'GET' : 'POST'),
            headers: { ...(key ? { Authorization: 'Bearer ' + key } : guest ? {} : { Cookie: cookie }),
                'X-Archive-UI': '1', ...(origin ? { Origin: origin } : {}),
                ...(body && !Buffer.isBuffer(body) ? { 'Content-Type': 'application/json' } : {}) },
            body: Buffer.isBuffer(body) ? body : body === undefined ? undefined : JSON.stringify(body)
        });
    }
    async function json(route, body, options) {
        const response = await request(route, body, options);
        assert.ok(response.ok, route + ' returned ' + response.status + ': ' + (response.ok ? '' : await response.text()));
        const data = await response.text();
        return data ? JSON.parse(data) : undefined;
    }
    const contents = await json('/workspace/items', { section: 'chats' });
    assert.ok(contents.items.some(item => item.name === 'Атлас горизонта'), 'The original workspace sample survived the upgrade.');
    const { long, branch } = await seed({ json });
    const url = '/workspace/chats/' + long.id;
    const entry = long.messages.m43, bookmarks = url + '/bookmarks', toggle = bookmarks + '/' + entry;
    if (process.argv.includes('--seed-only')) {
        const original = await json('/workspace/messages/' + entry);
        if (!original.version) await json('/messages/' + entry + '/edit', {
            text: original.text.replace('зелёный', 'синий'), expectedVersion: 0
        });
        await json(toggle, { bookmarked: true }, { method: 'PUT' });
        await json('/workspace/preferences/general', { start: 'chats', theme: 'system' }, { method: 'PUT' });
        await fs.writeFile(path.join(root, '.chat-fixture-seeded'), 'workspace test data\n');
        console.log('Prepared a long artificial chat with a revision, bookmark and attachment.');
        return;
    }
    const checks = [];
    function check(condition, title) {
        assert.ok(condition, title);
        checks.push(title);
        console.log('PASS ' + title);
    }
    check(contents.items.some(item => item.name === 'Атлас горизонта'), 'Миграция 6 → 7 сохранила записи прежней тестовой базы');
    const hits = await json(url + '/find', { text: 'координата' });
    check(hits.total === 2 && hits.items[0].id === entry && hits.items[0].snippet.includes('⟦'),
        'Полнотекстовый запрос учитывает русские формы и возвращает сообщения со всех страниц');
    const paged = await json(url + '/find', { text: 'расписание', offset: 20 });
    check(paged.total === 42 && paged.items.length === 20 && paged.items[0].id === long.messages.m21,
        'Длинная выдача поиска загружается страницами');
    const literal = await json(url + '/find', { text: 'C:\\Demo\\Waypoint', mode: 'literal' });
    check(literal.total === 1 && literal.items[0].id === entry, 'Буквальный поиск находит точный путь');
    const branchUrl = '/workspace/chats/' + branch.id;
    check((await json(branchUrl + '/find', { text: 'дальномер', branch: ['root', 'left'] })).total === 1 &&
        (await json(branchUrl + '/find', { text: 'дальномер', branch: ['root', 'right'] })).total === 0,
        'Поиск ограничивается активной веткой');
    check((await json(url, { at: entry })).offset === 40 &&
        (await request(branchUrl, { at: entry })).status === 404 &&
        (await request(branchUrl, { at: branch.messages.left, branch: ['root', 'right'] })).status === 404,
        'Переход открывает нужную страницу только в своей беседе и ветке');
    const collection = (await json('/collections')).find(item => item.name === 'ChatGPT').id;
    const agent = await json('/profiles', { name: 'Chat QA agent', kind: 'agent', readCollections: [collection], writeCollection: null });
    check((await request(bookmarks, {}, { key: agent.token })).status === 401 &&
        (await request(url + '/find', { text: 'координата' }, { guest: true })).status === 401 &&
        (await request(toggle, { bookmarked: true }, { method: 'PUT', origin: 'https://other.invalid' })).status === 403 &&
        (await request(branchUrl + '/bookmarks/' + entry, { bookmarked: true }, { method: 'PUT' })).status === 404,
        'Закладки закрыты от агентов и стороннего сайта; нельзя пометить сообщение чужой беседы');
    await json(toggle, { bookmarked: false }, { method: 'PUT' });

    const browser = await chromium.launch({ channel: 'msedge' });
    try {
        await json('/workspace/preferences/general', { start: 'search', theme: 'light' }, { method: 'PUT' });
        const page = await browser.newPage({ viewport: { width: 1440, height: 900 }, colorScheme: 'light' });
        const errors = [];
        page.on('pageerror', error => errors.push(error.message));
        await page.goto(boot.href);
        const nav = label => page.getByRole('navigation', { name: 'Разделы архива' }).getByRole('button', { name: label, exact: true });
        const preview = page.locator('.view-chats .workspace-preview');
        const target = preview.locator('[data-message-id="' + entry + '"]');
        const open = async title => {
            await nav('Чаты').click();
            await page.locator('.view-chats .object-list').getByRole('button', { name: title, exact: true }).click();
            await preview.getByRole('heading', { name: title, exact: true }).waitFor();
        };
        await open(longTitle);
        await preview.getByRole('button', { name: 'Найти в беседе', exact: true }).click();
        const input = preview.getByRole('searchbox', { name: 'Найти в беседе' });
        await input.fill('координата');
        await input.press('Enter');
        const hit = preview.locator('[data-hit="' + entry + '"]');
        await hit.getByText('Координаты', { exact: true }).waitFor();
        await page.screenshot({ path: path.join(output, 'chat-find.png') });
        await hit.click();
        await target.locator('mark').filter({ hasText: 'Координаты' }).waitFor();
        check(await target.isVisible() && await target.locator('xpath=..').getAttribute('data-offset') === '40',
            'Клик по результату прокручивает вторую страницу к подсвеченному сообщению');
        await target.getByRole('button', { name: 'Поставить закладку' }).click();
        await target.getByRole('button', { name: 'Убрать закладку' }).waitFor();
        await preview.getByRole('button', { name: 'Закладки', exact: true }).click();
        await preview.locator('[data-hit="' + entry + '"]').waitFor();
        await page.reload();
        await open(longTitle);
        await preview.getByRole('button', { name: 'Закладки', exact: true }).click();
        await preview.locator('[data-hit="' + entry + '"]').click();
        check(await target.getByRole('button', { name: 'Убрать закладку' }).getAttribute('aria-pressed') === 'true',
            'Закладка сохраняется после перезагрузки и открывает сообщение за пределами первой страницы');

        await preview.getByRole('button', { name: 'Закрыть панель беседы' }).click();
        const attach = target.getByRole('button', { name: /^waypoint\.txt/ });
        await attach.scrollIntoViewIfNeeded();
        const position = await preview.evaluate(node => node.scrollTop);
        await attach.click();
        await preview.getByRole('heading', { name: 'waypoint.txt', exact: true }).waitFor();
        await preview.getByRole('button', { name: 'Вернуться к чату' }).click();
        check(await preview.evaluate((node, before) => Math.abs(node.scrollTop - before) < 4, position) &&
            await target.getByRole('button', { name: /^waypoint\.txt/ }).evaluate(node => document.activeElement === node),
            'Вложение открывается в той же области и возвращает прокрутку и фокус');
        const original = await json('/workspace/messages/' + entry);
        const changed = original.original_text.replace('зелёный', 'синий').replace('номер 43', 'номер 143');
        await target.hover();
        await target.getByRole('button', { name: 'Править', exact: true }).click();
        const dialog = page.getByRole('dialog');
        await dialog.getByRole('textbox').fill(changed);
        await dialog.getByRole('button', { name: 'Сохранить', exact: true }).click();
        await preview.getByRole('button', { name: 'Закладки', exact: true }).click();
        await preview.locator('[data-hit="' + entry + '"]').click();
        await target.locator('.revision-addition').first().waitFor();
        const highlighted = await target.locator('.revision-addition').allTextContents();
        check(highlighted.length > 0 && highlighted.join('').includes('сини') && !highlighted.join('').includes('контрольной точки') &&
            await target.locator('.edited-text').evaluate(node => getComputedStyle(node).color !== getComputedStyle(node.querySelector('.revision-addition')).color),
            'Синим выделен изменённый текст, соседние слова сохраняют базовый цвет');
        check(await page.evaluate(async () => {
            const { markRevision } = await import('/chat-revisions.js');
            function formulaBody(text) {
                const body = document.createElement('div');
                body.textContent = text;
                window.renderMathInElement(body, { delimiters: [{ left: '$', right: '$', display: false }] });
                return body;
            }
            const edited = formulaBody('Формула $2+3=5$ готова.');
            markRevision(formulaBody('Формула $2+2=4$ готова.'), edited);
            return edited.querySelector('.katex.revision-addition annotation')?.textContent === '2+3=5' &&
                edited.querySelectorAll('.revision-addition').length === 1;
        }), 'Изменённая формула остаётся формулой и подсвечивается');
        await target.getByRole('button', { name: 'Действия с сообщением', exact: true }).click();
        await target.getByRole('button', { name: 'Открыть оригинал и историю правок', exact: true }).click();
        await target.locator('.revision-history').getByText(original.original_text, { exact: true }).waitFor();
        await page.screenshot({ path: path.join(output, 'chat-bookmark-and-revision.png') });
        const saved = await json('/workspace/messages/' + entry);
        check(saved.original_text === original.original_text && saved.text === changed &&
            (await json(url + '/find', { text: 'зелёный' })).total === 0 &&
            (await json(url + '/find', { text: 'синий' })).total === 1,
            'Поиск учитывает рабочую редакцию, исходный текст и история читаются отдельно');

        await target.getByRole('button', { name: 'Убрать закладку' }).click();
        await preview.getByText('В этой беседе пока нет закладок.', { exact: true }).waitFor();
        check((await json(bookmarks, {})).total === 0, 'Снятие закладки удаляет только отметку');
        await open(branchTitle);
        await preview.getByText('Ветки беседы', { exact: true }).click();
        await preview.getByRole('combobox', { name: 'Ветка беседы' }).selectOption('left');
        await preview.getByText('Левая ветка:', { exact: false }).waitFor();
        await preview.getByRole('button', { name: 'Найти в беседе', exact: true }).click();
        await input.fill('линейка');
        await input.press('Enter');
        await preview.getByText('В этой беседе совпадений нет.', { exact: true }).waitFor();
        check(await preview.getByText('Правая ветка:', { exact: false }).count() === 0 &&
            await preview.locator('.chat-lookup-items').count() === 0, 'В интерфейсе поиск следует выбору ветки');
        await page.setViewportSize({ width: 390, height: 810 });
        check(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth) && !errors.length,
            'Узкая компоновка и отсутствие ошибок JavaScript');
    } finally { await browser.close(); }
    await fs.writeFile(path.join(output, 'chat-workspace-result.json'), JSON.stringify({ passed: checks.length, checks, artificialData: true }, null, 2));
}

main().catch(error => { console.error(error.stack || error.message); process.exitCode = 1; });
