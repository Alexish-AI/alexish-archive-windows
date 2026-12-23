const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { spawn } = require('node:child_process');
const { setTimeout: delay } = require('node:timers/promises');
const { createHash, randomBytes } = require('node:crypto');

const [sdk, app, pgBin, base] = process.argv.slice(2).map(item => path.resolve(item));
assert.ok(path.basename(base).startsWith('workspace-fixture-'));
const source = path.join(base, 'original');
const target = path.join(base, 'moved');
const badDestination = path.join(base, 'intact-destination');
const children = new Set();
const services = new Set();
let checks = 0;

function pass(message) { checks++; console.log('PASS ' + message); }
async function retry(test, message) {
    for (let attempt = 0; attempt < 120; attempt++) {
        const result = await test();
        if (result) return result;
        await delay(500);
    }
    throw new Error(message);
}
async function open(root) {
    const child = spawn(sdk, [app, '--data', source, '--pg-bin', pgBin, '--headless', '--no-collector', '--no-browser'],
        { windowsHide: true, stdio: 'ignore' });
    const exited = new Promise((resolve, reject) => { child.once('error', reject); child.once('exit', resolve); });
    children.add(child);
    const running = await waitForService(root, child, exited);
    services.add(running);
    return running;
}
async function waitForService(root, child, exited) {
    return retry(async () => {
        if (child.exitCode !== null) throw new Error('Archive exited before opening: ' + child.exitCode);
        try {
            const state = JSON.parse(await fs.readFile(path.join(root, 'instance.json'), 'utf8'));
            if (state.pid !== child.pid) return null;
            const shortcut = await fs.readFile(path.join(root, 'owner-open.url'), 'utf8');
            const owner = new URL(shortcut.match(/^URL=(.+)$/m)[1].trim());
            assert.equal(owner.origin, state.url);
            const login = await fetch(owner.origin + '/api/session', { method: 'POST', headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ token: owner.hash.slice(7) }) });
            if (!login.ok) return null;
            return { url: owner.origin, cookie: login.headers.get('set-cookie').split(';')[0], child, exited };
        } catch { return null; }
    }, 'Archive did not open in the expected folder');
}
function request(service, route, body, method) {
    return fetch(service.url + '/api' + route, {
        method: method || (body === undefined ? 'GET' : 'POST'),
        headers: { Cookie: service.cookie, 'X-Archive-UI': '1', 'Content-Type': 'application/json' },
        body: JSON.stringify(body)
    });
}
async function ok(service, route, body, method) {
    const response = await request(service, route, body, method);
    assert.ok(response.ok, 'Expected successful response at ' + route + ', got ' + response.status);
    return response;
}
const change = '/workspace/storage/location';

async function sftp(service, file, original) {
    const [python, script, pythonModules] = process.argv.slice(6);
    const serverRoot = path.join(base, 'server');
    const localCopies = path.join(base, 'local-copies');
    const metadata = path.join(base, 'server-state.json');
    const credential = randomBytes(22).toString('base64url');
    await fs.mkdir(serverRoot);
    const server = spawn(python, [script, serverRoot, metadata], { windowsHide: true, stdio: 'ignore',
        env: { ...process.env, PYTHONPATH: pythonModules, ALEXISH_FIXTURE_SFTP_PASSWORD: credential } });
    children.add(server);
    try {
        const { port, fingerprint } = await retry(async () => {
            try { return JSON.parse(await fs.readFile(metadata, 'utf8')); } catch { return null; }
        }, 'Fixture SFTP server did not start');
        const setting = '/backups/sftp/settings';
        const connection = { host: '127.0.0.1', port, user: 'fixture', directory: '/copies', fingerprint, password: credential };
        assert.equal((await request(service, setting, connection, 'PUT')).status, 409);
        const { key } = await (await ok(service, '/backups/sftp/key', {})).json();
        assert.equal(Buffer.from(key, 'base64').length, 32);
        await ok(service, '/settings', { backupDirectory: localCopies, backupIntervalHours: 0, backupRetentionDays: 33 });
        await ok(service, setting, connection, 'PUT');
        await ok(service, '/backups/sftp/test', {});
        const visible = await (await ok(service, setting)).json();
        assert.ok(!JSON.stringify(visible).includes(credential) && !JSON.stringify(visible).includes(key));
        pass('SFTP использует закреплённый ключ хоста и скрывает пароль и ключ восстановления');
        const result = await (await ok(service, '/backup', {})).json();
        assert.equal(result.sftpUploaded, true);
        const [copy] = await (await ok(service, '/backups/sftp')).json();
        const remotePath = path.join(serverRoot, 'copies', copy.name);
        const ciphertext = await fs.readFile(path.join(remotePath, 'manifest.json'));
        assert.equal(ciphertext.subarray(0, 8).toString(), 'ALEXBK01');
        assert.ok(!ciphertext.includes(Buffer.from('archive.dump')) && !ciphertext.includes(Buffer.from(key)));
        assert.deepEqual((await fs.readdir(remotePath)).sort(), ['archive.dump', 'blobs', 'manifest.json', 'workspace-ui.json']);
        pass('после проверки на SFTP есть завершённая копия с зашифрованным манифестом и файлами');

        // A renamed directory cannot impersonate another authenticated copy or be expired as this archive's data.
        const foreign = path.join(serverRoot, 'copies', 'archive-20000101-000000-a1a1a1');
        await fs.cp(remotePath, foreign, { recursive: true });
        assert.deepEqual((await (await ok(service, '/backups/sftp')).json()).map(item => item.name), [copy.name]);
        assert.ok(await fs.stat(foreign));
        pass('переименованная копия не проходит аутентификацию и остаётся на сервере');

        const recoveredRoot = path.join(base, 'sftp-restored');
        const recovered = await (await ok(service, '/restore', { sftpBackup: copy.name, targetDirectory: recoveredRoot })).json();
        const uri = new URL(recovered.url);
        const auth = await fetch(uri.origin + '/api/session', { method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ token: uri.hash.slice(7) }) });
        assert.ok(auth.ok);
        const restored = { url: uri.origin, cookie: auth.headers.get('set-cookie').split(';')[0] };
        try { assert.deepEqual(Buffer.from(await (await ok(restored, '/files/' + file)).arrayBuffer()), original); }
        finally { await ok(restored, '/shutdown', {}); }
        assert.ok(!(await fs.readdir(base)).some(name => name.startsWith('.alexish-sftp-')));
        pass('из SFTP восстановлена отдельная база с теми же байтами оригинала');

        const remoteFile = path.join(remotePath, 'blobs', createHash('sha256').update(original).digest('hex'));
        const damaged = await fs.readFile(remoteFile);
        damaged[damaged.length - 1] ^= 1;
        await fs.writeFile(remoteFile, damaged);
        const corruptRoot = path.join(base, 'sftp-corrupted');
        assert.equal((await request(service, '/restore', { sftpBackup: copy.name, targetDirectory: corruptRoot })).status, 503);
        await assert.rejects(fs.stat(corruptRoot), { code: 'ENOENT' });
        assert.ok(!(await fs.readdir(base)).some(name => name.startsWith('.alexish-sftp-')));
        pass('подмена байта на SFTP блокирует восстановление до создания базы');

        const wrongPin = { ...connection, fingerprint: 'SHA256:' + Buffer.alloc(32, 7).toString('base64').replace(/=$/, '') };
        await ok(service, setting, wrongPin, 'PUT');
        assert.equal((await request(service, '/backups/sftp/test', {})).status, 503);
        await ok(service, setting, connection, 'PUT');
        server.kill();
        await new Promise(resolve => { if (server.exitCode !== null || server.signalCode !== null) resolve(); else server.once('exit', resolve); });
        const local = await (await ok(service, '/backup', {})).json();
        assert.equal(local.sftpUploaded, false);
        assert.ok(await fs.stat(path.join(local.path, 'manifest.json')));
        pass('неверный ключ хоста отклоняется, остановка сервера оставляет новую локальную копию');
    } finally { if (server.exitCode === null && server.signalCode === null) server.kill(); }
}

async function main() {
    await fs.mkdir(base, { recursive: false });
    await fs.writeFile(path.join(base, '.artificial-fixture'), 'synthetic local storage test\n');
    await fs.mkdir(target);
    await fs.mkdir(badDestination);
    await fs.writeFile(path.join(badDestination, 'fixture.txt'), 'untouched');
    let active = await open(source);
    await ok(active, '/settings', { backupIntervalHours: 0, backupRetentionDays: 33 });
    const join = await ok(active, '/import/Archive', [{ source: 'Kimi', account: 'synthetic-storage', id: 'synthetic-1', title: 'Storage marker', messages: [{ id: 'm1', role: 'user', text: 'artificial archive' }] }]);
    assert.equal((await join.json()).count, 1);
    const chats = await (await ok(active, '/chats')).json();
    const chat = chats.find(row => row.title === 'Storage marker');
    assert.ok(chat);
    const details = await (await ok(active, '/chats/' + chat.id)).json();
    const message = details.messages[0].id;
    const original = Buffer.from('original fixture attachment');
    const uploaded = await fetch(active.url + '/api/files/' + message + '?external=file&name=fixture.txt&mime=text/plain', {
        method: 'POST', headers: { Cookie: active.cookie, 'X-Archive-UI': '1' }, body: original
    });
    assert.ok(uploaded.ok);
    const file = (await uploaded.json()).id;
    if (process.argv.length > 6) {
        await sftp(active, file, original);
        await ok(active, '/shutdown', {});
        assert.equal(await active.exited, 0);
        console.log(`ALL ${checks} SFTP CHECKS PASSED`);
        return;
    }
    assert.equal((await request(active, change, { destination: target })).status, 400);
    assert.equal((await request(active, change, { confirmed: true, destination: badDestination })).status, 400);
    assert.equal((await request(active, change, { confirmed: true, destination: path.join(source, 'nested') })).status, 400);
    assert.equal(await fs.readFile(path.join(badDestination, 'fixture.txt'), 'utf8'), 'untouched');
    pass('перенос требует подтверждения и оставляет занятые и вложенные папки без изменений');

    const interruptedId = '95e20380-93ec-45a6-a17d-df35aa09c1e1';
    await fs.writeFile(path.join(source, '.archive-storage-status.json'), JSON.stringify({ id: interruptedId, state: 'working' }));
    const cancelled = await (await ok(active, change)).json();
    assert.equal(cancelled.current, source);
    assert.equal(cancelled.status.state, 'interrupted');
    pass('прерванная операция оставляет старую рабочую папку');

    const operation = await (await ok(active, change, { confirmed: true, destination: target })).json();
    const monitor = '/workspace/storage/progress/' + operation.id;
    const progress = await (await ok(active, monitor)).json();
    assert.equal(progress.kind, 'storage-move');
    assert.ok(['preparing', 'stoppingStorage', 'storageInventory', 'copying',
        'checkingStorage', 'verifying', 'switchingStorage'].includes(progress.stage));
    assert.equal((await fetch(active.url + '/api' + monitor)).status, 401);
    assert.equal((await request(active, '/status')).status, 503);
    pass('ход переноса читается владельцем после остановки обычных запросов');
    assert.equal(await active.exited, 23);
    assert.ok(await fs.stat(path.join(source, 'database', 'PG_VERSION')));
    active = await open(target);
    const moved = await (await ok(active, change)).json();
    assert.equal(moved.current, target);
    assert.equal(moved.previous, source);
    assert.equal(moved.status.state, 'completed');
    assert.equal((await (await ok(active, '/status')).json()).backupRetentionDays, 33);
    assert.equal(Buffer.compare(Buffer.from(await (await ok(active, '/files/' + file)).arrayBuffer()), original), 0);
    pass('новая папка открывается с теми же настройками, базой и исходными байтами');

    const addition = await ok(active, '/import/Archive', [{ source: 'Kimi', account: 'synthetic-storage', id: 'synthetic-2', title: 'After move', messages: [{ id: 'm2', role: 'user', text: 'only in new folder' }] }]);
    assert.equal((await addition.json()).count, 1);
    await ok(active, change, { confirmed: true, rollback: true });
    assert.equal(await active.exited, 23);
    active = await open(source);
    const rolledBack = await (await ok(active, change)).json();
    assert.equal(rolledBack.current, source);
    assert.equal(rolledBack.previous, target);
    assert.ok(!(await (await ok(active, '/chats')).json()).some(row => row.title === 'After move'));
    assert.ok(await fs.stat(path.join(target, 'database', 'PG_VERSION')));
    await ok(active, change, { confirmed: true, rollback: true });
    assert.equal(await active.exited, 23);
    active = await open(target);
    assert.ok((await (await ok(active, '/chats')).json()).some(row => row.title === 'After move'));
    pass('откат сохраняет обе версии, повторное переключение возвращает записи после переноса');

    const blobPath = path.join(target, 'blobs', (await fs.readdir(path.join(target, 'blobs'))).find(name => /^[a-f0-9]{64}$/.test(name)));
    await fs.writeFile(blobPath, 'damaged fixture');
    const rejectedFolder = path.join(base, 'corrupt-copy');
    await ok(active, change, { confirmed: true, destination: rejectedFolder });
    assert.equal(await active.exited, 23);
    active = await open(target);
    const rejected = await (await ok(active, change)).json();
    assert.equal(rejected.current, target);
    assert.equal(rejected.status.state, 'failed');
    await assert.rejects(fs.stat(rejectedFolder), { code: 'ENOENT' });
    pass('повреждённые оригиналы блокируют переключение и сохраняют исходную папку');
    await ok(active, '/shutdown', {});
    assert.equal(await active.exited, 0);
    console.log(`ALL ${checks} STORAGE CHECKS PASSED`);
}

main().catch(async error => {
    console.error(error.message, error.stack);
    process.exitCode = 1;
    for (const service of services) {
        if (service.child.exitCode !== null) continue;
        try { await ok(service, '/shutdown', {}); await Promise.race([service.exited, delay(8_000)]); }
        catch { }
    }
    for (const child of children) if (child.exitCode === null) child.kill();
});
