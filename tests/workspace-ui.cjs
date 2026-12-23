const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
const { chromium } = require('playwright');

async function main() {
    const root = path.resolve(process.argv[2]);
    const output = path.resolve(process.argv[3]);
    const seedOnly = process.argv.includes('--seed-only');
    assert.match(path.basename(root), /^workspace-fixture(?:-[a-z0-9]+)?$/);
    assert.equal(await fs.readFile(path.join(root, '.artificial-fixture'), 'utf8'), 'workspace test data\n');
    await fs.mkdir(output, { recursive: true });

    const shortcut = await fs.readFile(path.join(root, 'owner-open.url'), 'utf8');
    const boot = new URL(shortcut.split(/\r?\n/).find(line => line.startsWith('URL=')).slice(4));
    assert.equal(boot.origin.startsWith('http://127.0.0.1:'), true);
    const checks = [];
    function check(condition, message) {
        assert.ok(condition, message);
        checks.push(message);
        console.log('PASS ' + message);
    }

    let cookie;
    async function request(route, { method = 'GET', body, token, guest, headers = {} } = {}) {
        return fetch(boot.origin + '/api' + route, {
            method, headers: {
                ...(!guest && !token && cookie ? { Cookie: cookie } : {}),
                ...(token ? { Authorization: 'Bearer ' + token } : {}), 'X-Archive-UI': '1',
                ...(body && !Buffer.isBuffer(body) ? { 'Content-Type': 'application/json' } : {}), ...headers
            }, body: body && !Buffer.isBuffer(body) ? JSON.stringify(body) : body
        });
    }
    async function json(route, body, options = {}) {
        const response = await request(route, { body, method: body === undefined ? 'GET' : 'POST', ...options });
        assert.ok(response.ok, route + ' returned ' + response.status + ': ' + (response.ok ? '' : await response.text()));
        const content = await response.text();
        return content ? JSON.parse(content) : undefined;
    }
    const login = await request('/session', { method: 'POST', body: { token: boot.hash.slice(7) }, guest: true });
    assert.ok(login.ok);
    cookie = login.headers.get('set-cookie').split(';')[0];

    const browser = await chromium.launch({ channel: 'msedge' });
    try {
        const page = await browser.newPage({ viewport: { width: 1440, height: 900 }, colorScheme: 'light' });
        const testImages = await page.evaluate(() => {
            const canvas = document.createElement('canvas');
            canvas.width = 560;
            canvas.height = 390;
            const context = canvas.getContext('2d');
            return Array.from({ length: 10 }, (_, index) => {
                context.fillStyle = ['#d3e2e8', '#d2e3e1', '#e7e1d8', '#e5e2e8'][index % 4];
                context.fillRect(0, 0, 560, 390);
                context.fillStyle = ['#395c71', '#537272', '#807060', '#695970'][index % 4];
                context.fillRect(55, 55, 450, 280);
                context.strokeStyle = '#e2e8ea';
                context.lineWidth = 2;
                context.beginPath();
                for (let x = 70; x < 495; x += 2) {
                    const y = 224 + Math.sin(x / 28 + index) * 28 + Math.cos(x / 64) * (8 + index * 2);
                    if (x === 70) context.moveTo(x, y); else context.lineTo(x, y);
                }
                context.stroke();
                context.font = '17px Segoe UI';
                context.fillStyle = '#fff';
                context.fillText('Атлас горизонта', 77, 95);
                context.font = '13px Segoe UI';
                context.fillText('Эскиз ' + String(index + 1).padStart(2, '0') + ' · тестовые данные', 77, 117);
                return canvas.toDataURL('image/png').split(',')[1];
            });
        });
        const collections = await json('/collections');
        const chatgpt = collections.find(item => item.name === 'ChatGPT').id;
        const claude = collections.find(item => item.name === 'Claude').id;
        const collector = await json('/profiles', { name: 'Workspace fixture', kind: 'collector', readCollections: [chatgpt], writeCollection: chatgpt });
        const agent = await json('/profiles', { name: 'Workspace fixture agent', kind: 'agent', readCollections: [chatgpt], writeCollection: null });
        const files = [
            'atlas_01.png', 'atlas_02.png', 'atlas_03.png', 'atlas_04.png', 'atlas_05.png',
            'atlas_06.png', 'atlas_07.png', 'atlas_08.png', 'atlas_09.png', 'atlas_10.png'
        ];
        const chat = await json('/collector/ingest/' + chatgpt, {
            source: 'ChatGPT', account: 'fixture', id: 'atlas-fixture', title: 'Атлас горизонта', model: 'GPT · пример',
            messages: [
                { id: 'm1', role: 'user', text: 'Сохрани эскизы горизонта и исходные референсы. <img src=x onerror="window.stolen=1">', time: '2026-12-01T10:00:00Z' },
                { id: 'm2', role: 'assistant', text: 'Референсы горизонта подготовлены. Путь: C:\\Demo\\atlas --fixture.\n\n| Вариант | Материал |\n| --- | --- |\n| 01 | PNG |\n\n$2+2=4$' },
                { id: 'sys', role: 'tool', text: 'Служебное сообщение синтетической беседы.' }
            ],
            events: [{ id: 'ev', kind: 'tool', payload: { command: 'list atlas_fixture', output: 'Тест горизонта' } }]
        }, { token: collector.token });
        const privateChat = await json('/collector/ingest/' + chatgpt, {
            source: 'ChatGPT', account: 'fixture', id: 'archived-fixture', title: 'Закрытый тестовый архив',
            messages: [{ id: 'hidden', role: 'user', text: 'закрытыймаркер' }]
        }, { token: collector.token });
        await json('/chats/' + privateChat.id + '/hide', {});
        const second = await json('/profiles', { name: 'Workspace fixture Claude', kind: 'collector', readCollections: [claude], writeCollection: claude });
        const document = await json('/collector/ingest/' + claude, {
            source: 'Claude', account: 'fixture', id: 'route-fixture', title: 'Заметки к маршруту',
            model: 'Claude · пример', messages: [{ id: 'route', role: 'user', text: 'Горизонт, маршрут и тестовая памятка.' }]
        }, { token: second.token });
        await json('/memories', { source: 'ChatGPT', account: 'fixture', id: 'memory-fixture', kind: 'preferences',
            text: 'Проект Атлас: используй эскизы горизонта и отмечай дату проверки.', raw: { title: 'Предпочтения для Атласа' }, originChat: chat.id });
        let firstFile;
        for (const [index, name] of files.entries()) {
            const params = new URLSearchParams({ external: 'png-' + index, name, mime: 'image/png' });
            const result = await json('/collector/files/' + chat.messages.m1 + '?' + params, Buffer.from(testImages[index], 'base64'), { token: collector.token });
            if (!firstFile) firstFile = result.id;
        }
        await json('/collector/files/' + document.messages.route + '?external=notes&name=atlas-notes.md&mime=text%2Fmarkdown',
            Buffer.from('# Заметки к Атласу\n\nТестовые материалы по маршруту.'), { token: second.token });
        if (seedOnly) {
            await fs.writeFile(path.join(root, '.fixture-seeded'), 'workspace test data\n');
            console.log('Artificial search and chat samples created.');
            return;
        }
        const objects = parameters => json('/workspace/items', parameters);
        const result = await objects({ text: 'горизонт' });
        check(result.items.some(item => item.entity === 'chat' && item.id === chat.id && item.snippet.includes('⟦')),
            'Поиск по PostgreSQL находит русское словоформенное совпадение');
        const filtered = await objects({ types: ['image'], minBytes: 1000, sources: ['ChatGPT'], extension: 'png', sort: 'name', descending: false, limit: 3 });
        check(filtered.total === files.length && filtered.items.length === 3 && filtered.items[0].name === files[0],
            'Фильтры и сортировка работают без запроса, данные выдаются страницами');
        check((await objects({ mode: 'literal', text: 'C:\\Demo\\atlas', types: ['chat'] })).total === 1,
            'Буквальный поиск путей и кода');
        check((await objects({ text: 'закрытыймаркер' })).total === 0 &&
            (await objects({ text: 'закрытыймаркер', archive: 'only' })).total === 1,
            'Скрытый чат исключён по умолчанию и виден владельцу по явному фильтру');
        check((await request('/workspace/items', { method: 'POST', body: {}, guest: true })).status === 401 &&
            (await request('/workspace/items', { method: 'POST', body: {}, token: agent.token })).status === 401 &&
            (await request('/agent/chats/' + privateChat.id, { token: agent.token })).status === 404,
            'Профиль агента не получает интерфейс владельца или архивированный чат');
        check((await request('/workspace/items', { method: 'POST', body: { sort: 'unknown' } })).status === 400 &&
            (await request('/workspace/items', { method: 'POST', body: { minBytes: 100, maxBytes: 10 } })).status === 400,
            'Параметры запроса проверяются');

        await json('/workspace/preferences/general', { start: 'search', theme: 'system' }, { method: 'PUT' });
        await json('/workspace/preferences/search.layout', {}, { method: 'PUT' });
        await json('/workspace/preferences/search.list', {}, { method: 'PUT' });
        await json('/workspace/preferences/search.presets', { items: [] }, { method: 'PUT' });
        const errors = [];
        page.on('pageerror', error => errors.push(error.message));
        await page.goto(boot.href);
        const nav = label => page.getByRole('navigation', { name: 'Разделы архива' }).getByRole('button', { name: label, exact: true });
        const searchView = page.getByRole('region', { name: 'Поиск', exact: true });
        const searchResults = searchView.locator('.panel-middle');
        const searchInput = searchView.getByRole('searchbox', { name: 'Поиск', exact: true });
        await searchView.getByRole('heading', { name: 'Поиск', exact: true }).waitFor();
        await searchView.getByRole('checkbox', { name: 'Изображения' }).check();
        await searchResults.getByText('Найдено: 10', { exact: true }).waitFor();
        await searchInput.fill('горизонт');
        await searchView.getByRole('button', { name: 'Найти', exact: true }).click();
        await searchResults.getByText('Найдено: 10', { exact: true }).waitFor();
        await searchResults.getByRole('button', { name: files[0], exact: true }).click();
        await searchView.locator('.image-stage img').evaluate(image => image.decode());
        check(await searchResults.boundingBox().then(rect => rect.width > 700) &&
            await searchView.locator('.match-snippet mark').count() > 0,
            'Список занимает основную часть окна, предварительный просмотр показывает совпадение');
        await page.screenshot({ path: path.join(output, 'search-light.png') });
        const firstRow = searchResults.getByRole('button', { name: files[0], exact: true });
        const secondRow = searchResults.getByRole('button', { name: files[1], exact: true });
        await secondRow.click({ modifiers: ['Control'] });
        check(await searchResults.locator('tbody .selected').count() === 2, 'Ctrl добавляет строку к выделению');
        await searchResults.getByRole('button', { name: files[3], exact: true }).click({ modifiers: ['Shift'] });
        check(await searchResults.locator('tbody .selected').count() === 3, 'Shift выделяет непрерывный диапазон');
        await firstRow.click({ button: 'right' });
        await page.locator('.row-context').getByRole('button', { name: 'Открыть в просмотре' }).click();
        await searchView.locator('.image-stage img').evaluate(image => image.decode());
        await searchResults.getByRole('button', { name: files[0], exact: true }).click();
        await page.keyboard.press('ArrowUp');
        check(await searchResults.locator('tbody .selected').getByText(files[1], { exact: true }).count() === 1,
            'Контекстное меню и стрелки работают в таблице');

        await nav('Чаты').click();
        const chats = page.getByRole('region', { name: 'Чаты', exact: true }).first();
        await chats.getByRole('button', { name: 'Атлас горизонта', exact: true }).click();
        await chats.locator('.chat-message').first().waitFor();
        check((await chats.locator('thead th').allTextContents()).join(' ').startsWith('Название Дата') &&
            await chats.locator('.chat-message[data-message-kind=results]').count() === 1 &&
            !(await chats.locator('.chat-message[data-message-kind=results]').isVisible()) &&
            await page.evaluate(() => !window.stolen && !document.querySelector('.chat-message img[src="x"]')),
            'У чатов две колонки, служебные сообщения свёрнуты, HTML безопасен');
        const oldMessage = (await json('/chats/' + chat.id)).messages.find(item => item.external_id === 'm1');
        const revision = 'Рабочая правка ' + (oldMessage.version + 1) + '. Эскизы горизонта и референсы.';
        const message = chats.locator('[data-message-id="' + oldMessage.id + '"]');
        await message.hover();
        await message.getByRole('button', { name: 'Править', exact: true }).click();
        const dialog = page.getByRole('dialog');
        await dialog.getByRole('textbox').fill(revision);
        await dialog.getByRole('button', { name: 'Сохранить', exact: true }).click();
        await chats.locator('.edited-text').getByText(revision).waitFor();
        const edited = await json('/chats/' + chat.id);
        check(edited.messages.find(item => item.external_id === 'm1').original_text.includes('Сохрани эскизы') &&
            edited.messages.find(item => item.external_id === 'm1').version === oldMessage.version + 1,
            'Правка выделена, исходное сообщение и история сохранены');
        await chats.locator('.chat-actions > summary').click();
        await chats.getByRole('checkbox', { name: 'Доступ моделям' }).uncheck();
        await page.waitForFunction(() => {
            const control = document.querySelector('.view-chats .preview-actions input[type=checkbox]');
            return control && !control.disabled;
        });
        check((await request('/agent/files/' + firstFile, { token: agent.token })).status === 404,
            'После выключения доступа закрыт и файл чата');

        await nav('Поиск').click();
        check(await searchInput.inputValue() === 'горизонт' &&
            await searchView.getByRole('checkbox', { name: 'Изображения' }).isChecked(), 'Переключение вкладок сохраняет запрос и фильтры');
        await searchView.getByRole('button', { name: 'Свернуть: Фильтры', exact: true }).click();
        check(await searchView.getByRole('button', { name: 'Развернуть: Фильтры', exact: true }).isVisible(), 'Фильтры сворачиваются независимо');
        await searchView.getByRole('button', { name: 'Развернуть: Фильтры', exact: true }).click();
        const filterResizer = searchView.getByRole('separator', { name: 'Изменить ширину: Фильтры' });
        await filterResizer.focus();
        const before = Number(await filterResizer.getAttribute('aria-valuenow'));
        await filterResizer.press('ArrowRight');
        const keyboardSize = Number(await filterResizer.getAttribute('aria-valuenow'));
        const seam = await filterResizer.boundingBox();
        await page.mouse.move(seam.x + seam.width / 2, seam.y + 75);
        await page.mouse.down();
        await page.mouse.move(seam.x + seam.width / 2 + 20, seam.y + 75, { steps: 4 });
        await page.mouse.up();
        const after = Number(await filterResizer.getAttribute('aria-valuenow'));
        check(keyboardSize > before && after > keyboardSize, 'Ширина панели меняется клавиатурой и перетаскиванием');
        await searchView.getByRole('button', { name: 'Сосредоточенный просмотр (Alt+Shift+F)' }).click();
        check(await searchView.locator('.panel-middle').isHidden() && await nav('Поиск').isVisible(), 'Сосредоточенный просмотр оставляет навигацию и правую область');
        await searchView.getByRole('button', { name: 'Восстановить панели (Alt+Shift+F)' }).click();
        await searchResults.getByRole('button', { name: /^Имя/ }).click();
        await searchResults.locator('th[aria-sort="ascending"]').filter({ hasText: 'Имя' }).waitFor();
        const typeHeader = searchResults.getByRole('columnheader', { name: 'Тип', exact: true });
        const headerWidth = await typeHeader.boundingBox().then(rect => rect.width);
        await typeHeader.getByRole('separator').dblclick();
        check(await typeHeader.boundingBox().then(rect => Math.round(rect.width) !== Math.round(headerWidth)),
            'Двойной щелчок по границе подбирает ширину колонки');
        const from = await typeHeader.getByRole('button').boundingBox();
        const to = await searchResults.getByRole('columnheader', { name: 'Формат', exact: true }).boundingBox();
        await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
        await page.mouse.down();
        await page.mouse.move(to.x + to.width / 2, to.y + to.height / 2, { steps: 6 });
        await page.mouse.up();
        const ordered = await searchResults.locator('thead th').allTextContents();
        check(ordered.indexOf('Формат') < ordered.indexOf('Тип'), 'Колонки переставляются мышью');
        await searchResults.getByRole('button', { name: 'Колонки и форматы' }).click();
        await searchResults.locator('.list-popup').getByRole('checkbox', { name: 'Источник', exact: true }).check();
        await searchResults.getByRole('columnheader', { name: 'Источник' }).waitFor();
        await searchResults.locator('.list-popup').getByRole('checkbox', { name: 'Источник', exact: true }).uncheck();
        await searchView.getByRole('button', { name: 'Миниатюры', exact: true }).click();
        await searchResults.locator('.objects-grid .object-tile').first().waitFor();
        check(await searchResults.locator('.objects-grid .object-tile').count() === files.length, 'Изображения переключаются на миниатюры');
        await searchView.getByRole('button', { name: 'Таблица', exact: true }).click();
        await searchView.getByRole('button', { name: 'Сохранить набор' }).click();
        await page.getByRole('dialog').getByRole('textbox').fill('Эскизы');
        await page.getByRole('dialog').getByRole('button', { name: 'Сохранить', exact: true }).click();
        await searchView.getByRole('combobox', { name: 'Набор поиска' }).getByRole('option', { name: 'Эскизы' }).waitFor({ state: 'attached' });
        await nav('Настройки').click();
        await page.getByRole('button', { name: 'Оформление', exact: true }).click();
        await page.getByRole('combobox', { name: 'Тема', exact: true }).selectOption('dark');
        await page.waitForFunction(() => document.documentElement.dataset.theme === 'dark');
        await nav('Поиск').click();
        await searchResults.getByRole('button', { name: files[0], exact: true }).click();
        await searchView.locator('.image-stage img').evaluate(image => image.decode());
        await searchView.locator('.search-filters').evaluate(node => { node.scrollTop = 0; });
        await page.locator('#notice').waitFor({ state: 'hidden' });
        await page.screenshot({ path: path.join(output, 'search-dark.png') });
        await page.reload();
        await searchResults.getByRole('columnheader').first().waitFor();
        check(await page.locator('html').getAttribute('data-theme') === 'dark' &&
            Number(await filterResizer.getAttribute('aria-valuenow')) === after &&
            await searchView.getByRole('combobox', { name: 'Набор поиска' }).getByRole('option', { name: 'Эскизы' }).count() === 1,
            'Тема, ширина панели, настройки списка и поисковый набор сохраняются на сервере');
        await searchView.getByRole('combobox', { name: 'Набор поиска' }).selectOption('Эскизы');
        await searchResults.getByText('Найдено: 10', { exact: true }).waitFor();
        await page.setViewportSize({ width: 390, height: 820 });
        await page.screenshot({ path: path.join(output, 'search-narrow.png') });
        check(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth) &&
            !errors.length, 'На узком экране нет горизонтального переполнения окна и ошибок JavaScript');
        const report = { passed: checks.length, checks, artificialData: true,
            sha256: crypto.createHash('sha256').update(JSON.stringify(checks)).digest('hex') };
        await fs.writeFile(path.join(output, 'workspace-ui-result.json'), JSON.stringify(report, null, 2));
    } finally { await browser.close(); }
}

main().catch(error => { console.error(error.stack || error.message); process.exitCode = 1; });
