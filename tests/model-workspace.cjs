const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const http = require('node:http');
const { chromium } = require('playwright');

const route = '/workspace/llm', marker = 'workspace test data\n';
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

async function main() {
    const root = path.resolve(process.argv[2]), output = path.resolve(process.argv[3]);
    assert.equal(path.basename(root), 'workspace-fixture-localqa');
    assert.equal(await fs.readFile(path.join(root, '.artificial-fixture'), 'utf8'), marker);
    await fs.mkdir(output, { recursive: true });
    const shortcut = await fs.readFile(path.join(root, 'owner-open.url'), 'utf8');
    const boot = new URL(shortcut.split(/\r?\n/).find(line => line.startsWith('URL=')).slice(4));
    assert.equal(boot.hostname, '127.0.0.1');
    const login = await fetch(boot.origin + '/api/session', { method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ token: boot.hash.slice(7) }) });
    assert.ok(login.ok);
    const cookie = login.headers.get('set-cookie').split(';')[0];
    async function request(uri, body, { method, guest } = {}) {
        return fetch(boot.origin + '/api' + uri, { method: method || (body === undefined ? 'GET' : 'POST'),
            headers: { ...(guest ? {} : { Cookie: cookie }), 'X-Archive-UI': '1',
                ...(body === undefined ? {} : { 'Content-Type': 'application/json' }) },
            body: body === undefined ? undefined : JSON.stringify(body) });
    }
    async function json(uri, body, options) {
        const reply = await request(uri, body, options);
        assert.ok(reply.ok, uri + ' returned ' + reply.status + ': ' + (reply.ok ? '' : await reply.text()));
        const text = await reply.text();
        return text ? JSON.parse(text) : undefined;
    }
    const checks = [];
    function check(condition, title) {
        assert.ok(condition, title);
        checks.push(title);
        console.log('PASS ' + title);
    }
    const suffix = Date.now().toString(36);
    const token = 'фикстура-маркер-' + suffix;
    const allowedTitle = 'Разрешённые замеры ' + suffix;
    let pauseOnce, resumeResponse;
    const calls = [];
    const fake = http.createServer(async (req, res) => {
        try {
            const body = [];
            for await (const chunk of req) body.push(chunk);
            const value = JSON.parse(Buffer.concat(body));
            const anthropic = req.url === '/v1/messages';
            const system = anthropic ? value.system : value.messages[0].content;
            const user = value.messages.at(-1).content;
            assert.ok(anthropic || req.url === '/v1/chat/completions');
            calls.push({ system, user, anthropic, authorized: anthropic ? req.headers['x-api-key'] === 'synthetic-key' : req.headers.authorization === 'Bearer synthetic-key' });
            let text = 'OK';
            if (system.includes('формируешь запросы')) text = JSON.stringify([token]);
            if (system.includes('Ответь на вопрос')) {
                const numbered = user.split('\n').find(line => line.includes(allowedTitle) && line.startsWith('['));
                text = JSON.stringify({ answer: 'Найден сохранённый результат измерений.', sources: numbered ? [Number(numbered.match(/^\[(\d+)\]/)[1]), 999] : [] });
            }
            if (system.includes('направление работы')) {
                if (pauseOnce) {
                    pauseOnce();
                    pauseOnce = null;
                    await new Promise(resolve => { resumeResponse = resolve; });
                }
                text = JSON.stringify({ name: 'Проект анализа ' + suffix, description: 'Общие контрольные точки.', items: [1], confidence: 0.9 });
            }
            if (system.includes('Найди реальное'))
                text = JSON.stringify({ name: 'Разные значения ' + suffix, description: 'Сверь дату измерения.', items: [1, 2], confidence: 0.9 });
            if (!res.destroyed) {
                res.setHeader('content-type', 'application/json');
                res.end(JSON.stringify(anthropic ? { content: [{ type: 'text', text }], usage: { input_tokens: 31, output_tokens: 9 } } :
                    { choices: [{ message: { content: text } }], usage: { prompt_tokens: 32, completion_tokens: 10 } }));
            }
        } catch { if (!res.destroyed) res.writeHead(500).end(); }
    });
    await new Promise((resolve, reject) => fake.listen(0, '127.0.0.1', resolve).on('error', reject));
    const endpoint = 'http://127.0.0.1:' + fake.address().port + '/v1';
    const createdIds = [];
    try {
        const groups = await json('/collections');
        const scope = groups.find(item => item.name === 'Локальные').id;
        const otherScope = groups.find(item => item.name === 'Claude').id;
        const modelEdit = { name: 'Имитатор ' + suffix, provider: 'openai-compatible', model: 'test-model', endpoint, apiKey: 'synthetic-key',
            collections: [scope], sources: ['Fixture LLM ' + suffix], types: ['chat', 'memory'], tasks: ['search', 'projects', 'memory'],
            dayTokens: 300000, monthTokens: 1000000, inputPrice: 1, outputPrice: 2, dayUsd: 1 };
        async function createModel(values) {
            const model = await json(route + '/models', values);
            createdIds.push(model.id);
            return model.id;
        }
        const modelId = await createModel(modelEdit);
        const anthropic = await createModel({ ...modelEdit, provider: 'anthropic', name: 'Anthropic fixture' });
        const config = await fs.readFile(path.join(root, 'llm-connections.json'), 'utf8');
        check(!config.includes('synthetic-key') && !(await request(route + '/models', undefined, { guest: true })).ok &&
            !(await json(route + '/models')).some(model => Object.hasOwn(model, 'protectedKey') || Object.hasOwn(model, 'apiKey')),
            'Ключ защищён DPAPI, его нет в списке моделей, гостю список недоступен');
        check((await request(route + '/models/' + modelId + '/test', { confirmed: false })).status === 400 && calls.length === 0,
            'Проверка соединения требует явного запуска');
        await json(route + '/models/' + modelId + '/test', { confirmed: true });
        await json(route + '/models/' + anthropic + '/test', { confirmed: true });
        check(calls.length === 2 && calls.every(call => call.authorized && !call.user.includes(token)) && calls[1].anthropic,
            'Оба адаптера подтверждают подключение отдельным запросом без данных архива');
        const collector = await json('/profiles', { name: 'LLM fixture', kind: 'collector', readCollections: [scope], writeCollection: scope });
        const forbiddenCollector = await json('/profiles', { name: 'LLM alternate fixture', kind: 'collector', readCollections: [otherScope], writeCollection: otherScope });
        const source = modelEdit.sources[0];
        async function ingest(title, tag, access = collector, collection = scope, origin = source) {
            const response = await fetch(boot.origin + '/api/collector/ingest/' + collection, { method: 'POST',
                headers: { Authorization: 'Bearer ' + access.token, 'Content-Type': 'application/json' },
                body: JSON.stringify({ source: origin, account: 'synthetic', id: title, title, model: 'fixture',
                    messages: [{ id: 'm', role: 'user', text: token + ' ' + tag }] }) });
            assert.ok(response.ok);
            return response.json();
        }
        const allowed = await ingest(allowedTitle, 'читаемая выдержка');
        const blocked = await ingest('Недоступная запись ' + suffix, 'SECRET_OBJECT_MARKER');
        const hidden = await ingest('Архивная запись ' + suffix, 'SECRET_ARCHIVE_MARKER');
        await ingest('Чужая коллекция ' + suffix, 'SECRET_COLLECTION_MARKER', forbiddenCollector, otherScope);
        await ingest('Чужой источник ' + suffix, 'SECRET_SOURCE_MARKER', collector, scope, 'synthetic alternate');
        await json('/chats/' + blocked.id + '/access', { allowed: false });
        await json('/chats/' + hidden.id + '/hide', {});
        check((await request(route + '/search', { modelId, text: token, confirmed: false })).status === 400 && calls.length === 2,
            'Поиск требует подтверждения перед отправкой');
        const first = await json(route + '/search', { modelId, text: token, confirmed: true });
        check(first.items.length === 1 && first.items[0].id === allowed.id && calls.length === 4 &&
            calls.slice(2).every(call => !call.user.includes('SECRET_')), 'Поиск передаёт только разрешённые выдержки и согласованные ссылки');
        const second = await json(route + '/search', { modelId, thread: first.thread, text: 'Уточни запрос', confirmed: true });
        const saved = await json('/chats/' + second.chatId);
        check(second.thread === first.thread && first.chatId === second.chatId && saved.messages.length === 4 && !saved.model_access &&
            calls[4].user.includes(token) && !calls[4].user.includes(first.answer), 'Диалог сохранён как чат, уточнение использует предыдущий вопрос');
        const filtered = await json(route + '/search', { modelId, text: token, confirmed: true, filters: { types: ['memory'] } });
        check(filtered.items.length === 0 && filtered.answer.includes('совпадений нет'), 'Фильтр типа действует и при поиске с LLM');
        const seal = (await json(route + '/models')).find(item => item.id === modelId).reviewStamp;
        await json(route + '/models/' + modelId, { ...modelEdit, contextCharacters: 12000 }, { method: 'PUT' });
        const prior = calls.length;
        check((await request(route + '/search', { modelId, text: token, confirmed: true, reviewStamp: seal })).status === 409 &&
            calls.length === prior, 'Изменившиеся после подтверждения настройки блокируют передачу');
        const underBudget = await createModel({ ...modelEdit, name: 'Малый лимит', dayTokens: 100, monthTokens: 100 });
        const before = calls.length;
        check((await request(route + '/search', { modelId: underBudget, text: token, confirmed: true })).status === 409 &&
            calls.length === before, 'Оценка лимита останавливает запрос до обращения к модели');
        const reserved = (await json(route + '/usage')).find(item => item.id === modelId);
        check(reserved.inputTokens > 0 && reserved.outputTokens > 0 && reserved.usd > 0 && !reserved.estimated,
            'При ответе с usage сохраняется заявленный расход токенов и рассчитанная стоимость');

        const projectName = 'Проект анализа ' + suffix;
        const project = await json('/workspace/projects', { name: projectName });
        await json('/workspace/projects/' + project.id + '/links', { included: false, items: [{ entity: 'chat', id: allowed.id }] }, { method: 'PUT' });
        const estimate = await json(route + '/jobs/estimate', { modelId, task: 'projects' });
        assert.ok(estimate.parts > 0 && estimate.upperInput > 0);
        const entered = new Promise(resolve => { pauseOnce = resolve; });
        const job = await json(route + '/jobs', { modelId, task: 'projects', confirmed: true });
        await Promise.race([entered, sleep(9000).then(() => Promise.reject(Error('Model job did not issue request')))]);
        await json(route + '/jobs/' + job.id, { action: 'pause' }, { method: 'PUT' });
        resumeResponse();
        const jobState = async id => (await json(route + '/jobs')).find(item => item.id === id);
        async function completed(id) {
            for (let attempt = 0; attempt < 35; attempt++) {
                const state = await jobState(id);
                if (state.state === 'failed') throw Error(state.error);
                if (state.state === 'complete') return state;
                await sleep(250);
            }
            throw Error('Job did not complete');
        }
        check((await jobState(job.id)).state === 'paused', 'Пауза фиксирует состояние задачи и отменяет запрос в работе');
        await json(route + '/jobs/' + job.id, { action: 'resume' }, { method: 'PUT' });
        const done = await completed(job.id);
        const decisions = (await json(route + '/findings/projects')).filter(item => item.name === projectName);
        assert.ok(decisions.length && done.processed === done.total);
        for (const decision of decisions) await json(route + '/findings/' + decision.id, { confirmed: true }, { method: 'PUT' });
        check((await json('/workspace/items', { section: 'project-items', projectId: project.id })).total === 0 &&
            (await json(route + '/jobs/estimate', { modelId, task: 'projects' })).parts === 0,
            'Обработка продолжается с контрольной позиции; ручное исключение проекта сохраняется');
        for (const [id, value] of [['one', '12'], ['two', '17']]) {
            const title = 'Измерение в одной точке ' + suffix;
            const profileResponse = await fetch(boot.origin + '/api/collector/profile/' + scope, { method: 'POST',
                headers: { Authorization: 'Bearer ' + collector.token, 'Content-Type': 'application/json' },
                body: JSON.stringify({ source, account: 'synthetic', id: id + suffix, kind: 'preferences',
                    text: 'Измерение в одной точке: ' + value, raw: { title } }) });
            assert.ok(profileResponse.ok);
        }
        const memories = (await json('/workspace/items', { section: 'memory', name: 'Измерение в одной точке ' + suffix })).items;
        for (const memory of memories) await json('/memories/' + memory.id + '/access', { allowed: true });
        const memoryJob = await json(route + '/jobs', { modelId, task: 'memory', confirmed: true });
        await completed(memoryJob.id);
        const findings = (await json(route + '/findings/memory')).find(item => item.name.endsWith(suffix));
        check(findings?.items.length === 2 && findings.items.every(item => memories.some(memory => item.id === memory.id)) &&
            (await request(route + '/findings/' + findings.id, { confirmed: true }, { method: 'PUT' })).status === 400,
            'Противоречие содержит ссылки на первоисточники, модель не изменяет память');

        const browser = await chromium.launch({ channel: 'msedge' });
        try {
            await json('/workspace/preferences/general', { start: 'search', theme: 'dark' }, { method: 'PUT' });
            const ui = await browser.newPage({ viewport: { width: 1440, height: 900 }, colorScheme: 'dark' });
            ui.setDefaultTimeout(7500);
            ui.on('dialog', dialog => dialog.accept());
            const errors = [];
            ui.on('pageerror', reason => errors.push(reason.message));
            await ui.goto(boot.href);
            const search = ui.locator('.view-search');
            await search.getByRole('button', { name: 'С LLM', exact: true }).click();
            await search.getByRole('combobox', { name: 'Модель поиска' }).selectOption(modelId);
            await search.getByRole('searchbox', { name: 'Сообщение для LLM' }).fill(token);
            await search.getByRole('button', { name: 'Искать', exact: true }).click();
            await search.getByText('Найден сохранённый результат измерений.', { exact: true }).waitFor();
            await search.getByRole('button', { name: allowedTitle, exact: true }).waitFor();
            await ui.screenshot({ path: path.join(output, 'llm-search-dark.png') });
            await search.getByRole('button', { name: 'Открыть сохранённый диалог' }).click();
            await ui.locator('.view-chats .workspace-preview').getByText('Найден сохранённый результат измерений.', { exact: true }).waitFor();
            check(!errors.length, 'Вопрос в интерфейсе обновляет список и открывает сохранённый диалог в тёмной теме');
        } finally { await browser.close(); }
        await fs.writeFile(path.join(output, 'model-workspace-result.json'), JSON.stringify({ artificialData: true, passed: checks.length, checks }, null, 2));
    } finally {
        resumeResponse?.();
        await Promise.all(createdIds.map(id => request(route + '/models/' + id, undefined, { method: 'DELETE' })));
        fake.closeAllConnections();
        await new Promise(resolve => fake.close(resolve));
    }
}

main().catch(error => { console.error(error.stack || error.message); process.exitCode = 1; });
