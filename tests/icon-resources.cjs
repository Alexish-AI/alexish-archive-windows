// Verify the supplied frames survive embedding and the Win32 shell can load them.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const { spawnSync } = require('node:child_process');

const root = path.resolve(__dirname, '..');
const source = path.join(root, 'src', 'Archive');
const appIcon = path.join(source, 'wwwroot', 'favicon.ico');
const installerIcon = path.join(root, 'installer', 'installer.ico');
const trayIcons = ['light', 'dark'].map(theme => path.join(source, 'Resources', 'Icons', 'tray-' + theme + '.ico'));
const manifest = JSON.parse(fs.readFileSync(path.join(source, 'Resources', 'Icons', '02E', 'manifest.json'), 'utf8'));
const digest = data => crypto.createHash('sha256').update(data).digest('hex');
const widths = buffer => Array.from({ length: buffer.readUInt16LE(4) }, (_, index) => {
    const at = 6 + index * 16;
    const width = buffer[at] || 256;
    const length = buffer.readUInt32LE(at + 8), offset = buffer.readUInt32LE(at + 12);
    assert.equal(buffer[at + 1] || 256, width);
    assert.ok(length && offset + length <= buffer.length);
    return { width, digest: digest(buffer.subarray(offset, offset + length)) };
});

function resources(file) {
    const data = fs.readFileSync(file);
    const pe = data.readUInt32LE(60);
    assert.equal(data.readUInt32LE(pe), 0x4550);
    const optional = pe + 24;
    const directories = optional + (data.readUInt16LE(optional) === 0x20b ? 112 : 96);
    const sections = optional + data.readUInt16LE(pe + 20);
    function at(rva) {
        for (let index = 0; index < data.readUInt16LE(pe + 6); index++) {
            const start = sections + index * 40, address = data.readUInt32LE(start + 12);
            if (rva >= address && rva < address + data.readUInt32LE(start + 16))
                return data.readUInt32LE(start + 20) + rva - address;
        }
        throw Error('Cannot map PE resource RVA.');
    }
    const base = at(data.readUInt32LE(directories + 16));
    function entries(directory) {
        const count = data.readUInt16LE(directory + 12) + data.readUInt16LE(directory + 14);
        return Array.from({ length: count }, (_, index) => {
            const offset = directory + 16 + index * 8;
            return { id: data.readUInt32LE(offset), value: data.readUInt32LE(offset + 4) };
        });
    }
    function type(id) {
        const entry = entries(base).find(item => item.id === id);
        assert.ok(entry, 'PE has no resource of type ' + id);
        return entries(base + (entry.value & 0x7fffffff)).map(item => {
            const language = entries(base + (item.value & 0x7fffffff))[0];
            const details = base + language.value;
            const offset = at(data.readUInt32LE(details)), length = data.readUInt32LE(details + 4);
            return { id: item.id, data: data.subarray(offset, offset + length) };
        });
    }
    const images = new Map(type(3).map(image => [image.id, digest(image.data)]));
    return type(14).map(group => Array.from({ length: group.data.readUInt16LE(4) }, (_, index) => {
        const offset = 6 + index * 14;
        return { width: group.data[offset] || 256, digest: images.get(group.data.readUInt16LE(offset + 12)) };
    }));
}

function nativeTrayCheck() {
    const script = [
        'Add-Type -AssemblyName System.Drawing',
        'foreach ($name in $env:ALEXISH_ICON_FIXTURES.Split("|")) {',
        '  foreach ($size in 16,20,24,32) {',
        '    $icon = [System.Drawing.Icon]::new($name,$size,$size)',
        '    try { if ($icon.Width -ne $size -or $icon.Height -ne $size) { throw "Wrong DPI frame size" } }',
        '    finally { $icon.Dispose() }',
        '  }',
        '}'
    ].join('\n');
    const run = spawnSync('powershell.exe', ['-NoProfile', '-NonInteractive', '-EncodedCommand', Buffer.from(script, 'utf16le').toString('base64')],
        { env: { ...process.env, ALEXISH_ICON_FIXTURES: trayIcons.join('|') }, windowsHide: true, encoding: 'utf8' });
    assert.equal(run.status, 0, run.stderr || run.error?.message);
}

const released = process.argv[2] && path.resolve(process.argv[2]);
assert.ok(released, 'Pass the 02E release folder.');
const options = [
    { file: appIcon, sizes: manifest.ico_sizes.app },
    { file: installerIcon, sizes: manifest.ico_sizes.app },
    ...trayIcons.map(file => ({ file, sizes: manifest.ico_sizes.tray }))
];
for (const { file, sizes } of options) assert.deepEqual(widths(fs.readFileSync(file)).map(frame => frame.width).sort((a, b) => a - b), sizes);
console.log('PASS Сохранены все размеры четырёх исходных ICO.');
assert.deepEqual(fs.readFileSync(appIcon), fs.readFileSync(path.join(released, 'payload', 'wwwroot', 'favicon.ico')));
assert.ok(fs.readFileSync(path.join(released, 'payload', 'wwwroot', 'index.html'), 'utf8').includes('href="/favicon.ico"'));
console.log('PASS Владелец получает исходный favicon 02E из готовой сборки.');
nativeTrayCheck();
console.log('PASS Windows загружает кадры двух вариантов трея для 100%, 125%, 150% и 200%.');
const equalFrames = (actual, expected) => actual.length === expected.length &&
    expected.every(frame => actual.some(candidate => candidate.width === frame.width && candidate.digest === frame.digest));
const app = path.join(released, 'payload', 'Alexish.Archive.exe');
const setupName = fs.readdirSync(released).find(name => /^Alexish-Archive-.*-setup\.exe$/.test(name));
assert.ok(resources(app).some(group => equalFrames(group, widths(fs.readFileSync(appIcon)))));
console.log('PASS В EXE приложения вшиты все исходные кадры 02E.');
if (setupName && !process.argv.includes('--app-only')) {
    const setup = path.join(released, setupName);
    const expected = widths(fs.readFileSync(installerIcon));
    assert.ok(resources(setup).some(group => equalFrames(group, expected)));
    console.log('PASS В EXE установщика вшиты все исходные кадры 02E.');
    if (process.argv[3] && process.argv[3] !== '--app-only') {
        assert.ok(resources(path.resolve(process.argv[3])).some(group => equalFrames(group, expected)));
        console.log('PASS В Uninstall.exe вшиты все исходные кадры 02E.');
    }
}
