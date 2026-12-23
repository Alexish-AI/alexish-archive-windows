const fs = require('node:fs/promises');
const path = require('node:path');
const assert = require('node:assert/strict');
const { chromium } = require('playwright');

// Minimal stored ZIP. Keep all UI fixtures local and independent of real exports.
function packageBytes(files) {
    const records = [], directory = [];
    let offset = 0;
    for (const [path, content] of Object.entries(files)) {
        const name = Buffer.from(path);
        const data = Buffer.from(typeof content === 'string' ? content : JSON.stringify(content));
        const header = Buffer.alloc(30);
        header.writeUInt32LE(0x04034b50);
        header.writeUInt16LE(20, 4);
        header.writeUInt16LE(0x800, 6);
        header.writeUInt32LE(require('node:zlib').crc32(data), 14);
        header.writeUInt32LE(data.length, 18);
        header.writeUInt32LE(data.length, 22);
        header.writeUInt16LE(name.length, 26);
        const central = Buffer.alloc(46);
        central.writeUInt32LE(0x02014b50);
        central.writeUInt16LE(20, 4);
        header.copy(central, 6, 4);
        central.writeUInt32LE(offset, 42);
        records.push(header, name, data);
        directory.push(central, name);
        offset += header.length + name.length + data.length;
    }
    const trailer = Buffer.alloc(22);
    trailer.writeUInt32LE(0x06054b50);
    trailer.writeUInt16LE(directory.length / 2, 8);
    trailer.writeUInt16LE(directory.length / 2, 10);
    trailer.writeUInt32LE(Buffer.concat(directory).length, 12);
    trailer.writeUInt32LE(offset, 16);
    return Buffer.concat([...records, ...directory, trailer]);
}

async function main() {
    const dir = path.resolve(process.argv[2]);
    assert.equal(await fs.readFile(path.join(dir, '.artificial-fixture'), 'utf8'), 'workspace test data\n');
    const shortcut = await fs.readFile(path.join(dir, 'owner-open.url'), 'utf8');
    const boot = new URL(shortcut.split(/\r?\n/).find(line => line.startsWith('URL=')).slice(4));
    assert.equal(boot.hostname, '127.0.0.1');
    const inbox = await fs.mkdtemp(path.join(path.dirname(dir), 'fake-downloads-'));
    const browser = await chromium.launch({ channel: 'msedge' });
    try {
        const page = await browser.newPage({ viewport: { width: 1360, height: 900 } });
        const errors = [], external = [];
        page.on('pageerror', e => errors.push(e.name));
        await page.route('**/*', route => {
            if (new URL(route.request().url()).origin === boot.origin) return route.continue();
            external.push('blocked'); return route.abort();
        });
        await page.goto(boot.href);
        const api = async (route, data) => {
            const response = await page.request.fetch(boot.origin + '/api' + route, {
                method: data ? 'POST' : 'GET', data, headers: { 'X-Archive-UI': '1' }
            });
            assert(response.ok(), route + ' returned ' + response.status());
            return response.json().catch(() => null);
        };
        const button = name => page.getByRole('button', { name, exact: true });
        const center = page.locator('.import-center');
        const click = name => center.getByRole('button', { name, exact: true }).click();
        const sample = (time, text, n=1) => JSON.stringify(Array.from({ length:n }, (_, i) => ({
            id: 'import-ui-' + i, title: 'UI ' + i,
            mapping: { key: { message: { id:'m', author:{role:'user'}, content:{parts:[text]}, update_time:time } } }
        })));
        const wait = async (fn, name) => {
            for (let i=0;i<220;i++) { if (await fn()) return; await page.waitForTimeout(150); }
            throw new Error('timeout '+name);
        };
        await page.getByRole('navigation', { name:'Разделы архива' }).getByRole('button', { name:'Настройки', exact:true }).click();
        await button('Импорт и сбор данных').click();
        await button('Автоимпорт').click();
        const toggle = center.locator('input[name=enable]');
        await toggle.waitFor();
        assert.equal(await toggle.isChecked(), false);
        assert.equal((await api('/import-watch')).settings.folders.length, 0);
        // Replace the suggestion before saving any settings. Never scan a real Downloads folder.
        if (!await center.locator('input[name=path]').count()) await click('Добавить папку');
        assert.equal(await center.locator('input[name=path]').count(), 1);
        await center.locator('input[name=path]').fill(inbox);
        await center.locator('input[name=account]').fill('artificial-ui');
        await toggle.check();
        await center.locator('input[name=notify]').uncheck();
        await fs.writeFile(path.join(inbox, 'renamed.data'), sample(10,'Initial UI'));
        await click('Сохранить настройки');
        await center.getByText('Настройки сохранены').waitFor();
        assert.equal((await api('/import-watch')).settings.folders[0].path, inbox);
        await wait(async () => (await api('/imports')).some(j=>j.state==='done'), 'startup scan');
        await fs.writeFile(path.join(inbox, 'new.data'), sample(20,'Second UI'));
        await wait(async () => (await api('/imports')).some(j=>j.progress.Updated===1), 'watcher');
        console.log('PASS opt-in, startup scan, live file event, updated version');
        await center.locator('input[name=pause]').check();
        await click('Сохранить настройки');
        await wait(async () => (await api('/import-watch')).settings.paused, 'pause');
        await click('Очередь и история');
        await center.getByText('Импорт завершён').first().waitFor();
        const id=(await api('/chats'))[0].id;
        const message=(await api('/chats/'+id)).messages[0].id;
        await api('/messages/'+message+'/edit',{ text:'Local UI', expectedVersion:1 });
        await fs.writeFile(path.join(inbox, 'conflict.data'), sample(30,'<img src=x onerror="window.imported=1">'));
        await click('Автоимпорт');
        await click('Проверить загрузки');
        await wait(async ()=>(await api('/import-conflicts')).length===1,'manual rescan');
        await center.getByRole('button', { name: /^Конфликты импорта/ }).click();
        await click('Открыть сравнение');
        await center.getByText('Local UI',{exact:true}).first().waitFor();
        assert.equal(await center.locator('img,script').count(),0);
        assert.equal((await api('/import-conflicts')).length,1);
        await center.getByRole('textbox').fill('Merged UI');
        await click('Сохранить объединение');
        await center.getByRole('button', { name:'Подтвердить замену', exact:true }).waitFor();
        assert.equal((await api('/import-conflicts')).length,1);
        await click('Подтвердить замену');
        await wait(async ()=>(await api('/import-conflicts')).length===0,'resolve');
        assert.equal((await api('/chats/'+id)).messages[0].text,'Merged UI');
        console.log('PASS paused manual scan, comparison, safe literal rendering, confirmed merge');
        await page.keyboard.press('Escape');
        await button('Импорт выгрузки').click();
        const form=page.locator('#import-form');
        await form.locator('[name=account]').fill('manual-ui');
        await form.locator('input[type=file]').setInputFiles({ name:'manual.json',mimeType:'application/json',buffer:Buffer.from(sample(10,'Bulk',1000)) });
        await form.locator('button[type=submit]').click();
        await click('Отменить импорт');
        await center.getByText('Отменено',{exact:true}).waitFor();
        await click('Повторить импорт');
        await wait(async ()=>(await api('/imports')).some(j=>j.account==='manual-ui'&&j.state==='done'),'retry');
        await page.keyboard.press('Escape');
        const upload = async (source, files) => {
            await button('Импорт выгрузки').click();
            await form.locator('select[name=source]').selectOption(source);
            await form.locator('[name=account]').fill('synthetic');
            await form.locator('input[type=file]').setInputFiles({
                name: 'sample.zip', mimeType: 'application/zip', buffer: packageBytes(files)
            });
            await form.locator('button[type=submit]').click();
            await wait(async () => (await api('/imports')).some(j => j.source === source && j.state === 'done'), source);
            await center.getByText('Импорт завершён').first().waitFor();
            await page.keyboard.press('Escape');
        };
        await upload('DeepSeek', {
            'manifest.json': {export_format_version: 3},
            'chat_session_index.json': [{id:'demo', message_count:1}],
            'chat_sessions/demo.json': {id:'demo', title:'Synthetic', messages:[
                {id:1, role:'USER', fragments:[{type:'REQUEST', content:'Demo'}]}
            ]}
        });
        await upload('Gemini', {
            'Takeout/Мои действия/Приложения Gemini/page.html':
                '<body><div class="outer-cell"><div class="header-cell">Приложения Gemini</div>' +
                '<div class="content-cell">Отправлен запрос&nbsp;Demo<br>1 янв. 2025 г., 10:00:00 CET<br><p>Demo</p></div>' +
                '<div class="content-cell"></div><div class="content-cell mdl-typography--caption">' +
                '<a href="https://gemini.google.com/app/1234567890abcdef">Chat</a></div></div></body>',
            'Takeout/Other/unrelated.txt': 'excluded'
        });
        console.log('PASS DeepSeek and Gemini file selection and upload in owner UI');
        await button('Общие').click();
        await page.getByRole('combobox',{name:'Язык интерфейса', exact:true}).selectOption('en');
        await button('Import and collection').click(); await button('Auto-import').click();
        await center.getByRole('button',{name:'Check downloads'}).waitFor();
        assert.equal(await center.locator('input[name=pause]').isChecked(), true);
        assert.equal(await center.locator('input[name=path]').inputValue(),inbox);
        await center.locator('input[name=enable]').uncheck();
        await click('Save settings');
        await center.getByText('Settings saved').waitFor();
        assert.deepEqual(errors,[]);assert.deepEqual(external,[]);
        console.log('PASS manual upload, cancel, retry, English settings, no external requests');
    } finally { await browser.close(); }
}

main().catch(error => {
    console.error(error.name,String(error.message).split('\n')[0].replace(/https?:\S+/g,'[url]'),error.stack.match(/import-ui\.cjs:\d+/)?.[0]);
    process.exitCode = 1;
});
