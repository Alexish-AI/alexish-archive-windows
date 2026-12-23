// Reproducible HTTP/file regression checks for atomic settings persistence.
// Run against an isolated temporary archive: node tests/settings-atomicity.cjs <dataRoot>
// The root must be disposable: it writes synthetic settings and a viewer-browser fixture.
const fs = require('node:fs');
const path = require('node:path');
const { spawn } = require('node:child_process');
const assert = require('node:assert/strict');

const root = path.resolve(process.argv[2]);
const owner = fs.readFileSync(path.join(root, 'owner-open.url'), 'utf8').split(/\r?\n/)
    .find(line => line.startsWith('URL=')).slice(4).trim();
const boot = new URL(owner);
const base = boot.origin;
const settingsPath = path.join(root, 'settings.json');
const viewerPath = path.join(root, 'viewer-browser.json');
let cookie = '';
let passed = 0;
const check = (value, name) => { assert.ok(value, name); passed++; console.log('PASS ' + name); };
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

async function request(route, body) {
    return fetch(base + route, {
        method: body === undefined ? 'GET' : 'POST',
        headers: { ...(cookie ? { Cookie: cookie } : {}), 'X-Archive-UI': '1',
            ...(body === undefined ? {} : { 'Content-Type': 'application/json' }) },
        body: body === undefined ? undefined : JSON.stringify(body)
    });
}
async function status() { return (await request('/api/status')).json(); }
function readSettings() { return JSON.parse(fs.readFileSync(settingsPath, 'utf8')); }

async function lockViewer() {
    const ps = spawn(path.join(process.env.SystemRoot, 'System32', 'WindowsPowerShell', 'v1.0', 'powershell.exe'),
        ['-NoProfile', '-NonInteractive', '-Command',
            '$s=[IO.File]::Open($env:LOCK_PATH,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read); ' +
            '[Console]::Out.WriteLine("LOCKED"); [Console]::Out.Flush(); [void][Console]::In.ReadLine(); $s.Dispose()'],
        { env: { ...process.env, LOCK_PATH: viewerPath }, stdio: ['pipe', 'pipe', 'pipe'] });
    const result = await new Promise((resolve, reject) => {
        let output = '';
        const timer = setTimeout(() => { ps.kill(); reject(new Error('viewer lock helper did not start')); }, 10000);
        ps.stdout.on('data', chunk => {
            output += chunk.toString();
            if (output.includes('LOCKED')) { clearTimeout(timer); resolve({ ps }); }
        });
        ps.stderr.on('data', chunk => { output += chunk.toString(); });
        ps.once('exit', code => { clearTimeout(timer); reject(new Error('viewer lock helper exited ' + code + ': ' + output)); });
    });
    return {
        async release() {
            try { result.ps.stdin.write('\n'); } catch { }
            await Promise.race([new Promise(resolve => result.ps.once('exit', resolve)), sleep(2500)]);
            try { if (result.ps.exitCode === null) result.ps.kill(); } catch { }
        }
    };
}

async function main() {
    const login = await request('/api/session', { token: boot.hash.slice(7) });
    assert.equal(login.status, 200);
    cookie = login.headers.get('set-cookie').split(';')[0];

    const browserList = await (await request('/api/viewer-browsers')).json();
    assert.ok(browserList.browsers.length > 0, 'A browser is required for atomicity fixture');
    const browserId = browserList.browsers[0].id;
    const initialRevision = readSettings().backupDecisionRevision;

    // Establish a baseline selected browser and a known backup interval.
    let response = await request('/api/settings', { section: 'general', viewerBrowser: browserId, openOnStartup: false });
    check(response.ok, 'исходный выбор браузера сохраняется');
    check(fs.readFileSync(viewerPath, 'utf8') === JSON.stringify(browserId), 'выбранный браузер записан в связанный файл');
    check(readSettings().backupDecisionRevision === initialRevision, 'сохранение «Общих» не меняет ревизию решения о резервном копировании');
    response = await request('/api/settings', { section: 'backup', backupIntervalHours: 50 });
    check(response.ok, 'исходный период резервного копирования сохраняется');
    check(readSettings().backupIntervalHours === 50 && (await status()).backupIntervalHours === 50, 'исходный период виден в файле и API');
    const baselineRevision = readSettings().backupDecisionRevision;
    check(Number.isInteger(baselineRevision) && baselineRevision > 0, 'явное сохранение резервного копирования увеличивает ревизию согласия');

    // A save that does not change the browser must not rewrite the related file.
    let lock = await lockViewer();
    try {
        response = await request('/api/settings', { section: 'general', viewerBrowser: browserId, openOnStartup: true });
        check(response.ok, 'сохранение «Общих» без смены браузера не перезаписывает заблокированный viewer-browser.json');
        check((await status()).openOnStartup === true && readSettings().openOnStartup === true, 'изменение «Общих» применено в памяти и на диске');
        check(fs.readFileSync(viewerPath, 'utf8') === JSON.stringify(browserId), 'связанный файл браузера остался прежним');
    } finally { await lock.release(); }

    // Direction 1: openOnStartup starts disabled; browser change fails while
    // viewer-browser.json is locked; neither memory nor disk may change.
    response = await request('/api/settings', { section: 'general', viewerBrowser: browserId, openOnStartup: false });
    assert.ok(response.ok);
    fs.writeFileSync(viewerPath, JSON.stringify('stale-browser-fixture'));
    let rawSettings = fs.readFileSync(settingsPath, 'utf8');
    let rawViewer = fs.readFileSync(viewerPath, 'utf8');
    lock = await lockViewer();
    try {
        response = await request('/api/settings', { section: 'general', viewerBrowser: browserId, openOnStartup: true });
        check(!response.ok, 'ошибка записи viewer-browser.json возвращает ошибку запроса');
        check((await status()).openOnStartup === false && readSettings().openOnStartup === false, 'при ошибке выключенный флаг остаётся выключенным в памяти и на диске');
        check(fs.readFileSync(settingsPath, 'utf8') === rawSettings, 'settings.json не изменён при отказе связанного файла');
        check(fs.readFileSync(viewerPath, 'utf8') === rawViewer, 'заблокированный viewer-browser.json не изменён');
    } finally { await lock.release(); }

    // Direction 2: starts enabled; a failing change to disabled must keep true.
    response = await request('/api/settings', { section: 'general', viewerBrowser: browserId, openOnStartup: true });
    assert.ok(response.ok);
    fs.writeFileSync(viewerPath, JSON.stringify('stale-browser-fixture'));
    rawSettings = fs.readFileSync(settingsPath, 'utf8');
    rawViewer = fs.readFileSync(viewerPath, 'utf8');
    lock = await lockViewer();
    try {
        response = await request('/api/settings', { section: 'general', viewerBrowser: browserId, openOnStartup: false });
        check(!response.ok, 'повторная ошибка записи viewer-browser.json возвращает ошибку');
        check((await status()).openOnStartup === true && readSettings().openOnStartup === true, 'при ошибке включённый флаг остаётся включённым в памяти и на диске');
        check(fs.readFileSync(settingsPath, 'utf8') === rawSettings, 'settings.json не изменён при обратном отказе');
        check(fs.readFileSync(viewerPath, 'utf8') === rawViewer, 'связанный файл не изменён при обратном отказе');
    } finally { await lock.release(); }

    // Concurrent requests: a broken General save must not cancel a confirmed
    // backup-section save. Repeat with different intervals and both startup
    // flag directions, keeping viewer-browser.json locked throughout each run.
    let lastInterval = 50;
    for (const direction of [{ from: false, to: true }, { from: true, to: false }]) {
        assert.ok((await request('/api/settings', { section: 'general', viewerBrowser: browserId, openOnStartup: direction.from })).ok);
        fs.writeFileSync(viewerPath, JSON.stringify('stale-browser-fixture'));
        lock = await lockViewer();
        try {
            for (let index = 0; index < 12; index++) {
                const interval = 101 + index + (direction.from ? 20 : 0);
                const [general, backup] = await Promise.all([
                    request('/api/settings', { section: 'general', viewerBrowser: browserId, openOnStartup: direction.to }),
                    request('/api/settings', { section: 'backup', backupIntervalHours: interval })
                ]);
                assert.equal(general.ok, false, 'general must fail while viewer file is locked');
                assert.equal(backup.status, 200, 'backup save must remain successful');
                const api = await status();
                assert.equal(api.backupIntervalHours, interval, 'backup interval must survive concurrent failed general save');
                assert.equal(readSettings().backupIntervalHours, interval, 'backup interval must be on disk');
                assert.equal(api.openOnStartup, direction.from, 'failed general change must not be applied');
                lastInterval = interval;
            }
            check(true, `параллельные сохранения: ошибка «Общих» не отменяет 12 успешных сохранений резервного копирования (${direction.from ? 'вкл→выкл' : 'выкл→вкл'})`);
        } finally { await lock.release(); }
    }

    // Two concurrent successful backup saves are serialized; the last durable
    // value is one of the confirmed values and a following save is not stale.
    const [one, two] = await Promise.all([
        request('/api/settings', { section: 'backup', backupIntervalHours: 301 }),
        request('/api/settings', { section: 'backup', backupIntervalHours: 302 })
    ]);
    const afterConcurrent = await status();
    check(one.ok && two.ok && [301, 302].includes(afterConcurrent.backupIntervalHours) &&
        readSettings().backupIntervalHours === afterConcurrent.backupIntervalHours,
        'два одновременных успешных сохранения периода сериализованы и согласованы');
    response = await request('/api/settings', { section: 'backup', backupIntervalHours: 303 });
    check(response.ok && (await status()).backupIntervalHours === 303 && readSettings().backupIntervalHours === 303,
        'последующее сохранение периода не перезаписывается старым состоянием');
    check(readSettings().backupDecisionRevision > baselineRevision, 'ревизия согласия растёт только вместе с сохранением резервного копирования');
    lastInterval = 303;

    // Failed requests must not leave temporary guarded-write files behind.
    const leftovers = fs.readdirSync(root).filter(name => name.includes('.tmp-'));
    check(leftovers.length === 0, 'после отказов и конкурентных запросов нет временных файлов настройки');
    const finalApi = await status();
    check(finalApi.openOnStartup === true && finalApi.backupIntervalHours === lastInterval,
        'итоговое состояние API согласовано после серии отказов');
    const result = { passed, openOnStartup: finalApi.openOnStartup, backupIntervalHours: finalApi.backupIntervalHours,
        viewerRaw: fs.readFileSync(viewerPath, 'utf8') };
    fs.writeFileSync(path.join(path.dirname(root), 'settings-atomicity-result.json'), JSON.stringify(result, null, 2));
    console.log('ALL ' + passed + ' SETTINGS ATOMICITY CHECKS PASSED');
}
main().catch(error => { console.error(error); process.exitCode = 1; });
