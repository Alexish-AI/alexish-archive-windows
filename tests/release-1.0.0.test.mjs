// Release metadata checks for the 1.0.0 public-release tree. No browser, app,
// installer, database or external request is used.
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const bytes = file => fs.readFileSync(path.join(root, file));
const parseVersion = value => String(value).split('.').map(Number);
const newer = (left, right) => {
    const a = parseVersion(left), b = parseVersion(right);
    for (let index = 0; index < 3; index++) if (a[index] !== b[index]) return a[index] > b[index];
    return false;
};

test('application version is 1.0.0 and schema migrations remain at 36', () => {
    const project = read('src/Archive/Archive.csproj');
    assert.match(project, /<Version>1\.0\.0<\/Version>/);
    assert.equal(/<Version>0\.9\.1<\/Version>/.test(project), false);
    const migrations = fs.readdirSync(path.join(root, 'src/Archive')).filter(name => /^Migration\d+\.sql$/.test(name));
    assert.equal(migrations.includes('Migration37.sql'), false, 'no schema migration beyond 36');
    const highest = Math.max(...migrations.map(name => Number(name.match(/^Migration(\d+)\.sql$/)[1])));
    assert.equal(highest, 36);
    const schema = read('src/Archive/PostgresRuntime.cs');
    assert.match(schema, /CurrentSchema\s*=\s*36\b/, 'runtime schema constant stays 36');
});

test('package references are reproducible, no temporary HintPath, no developer path in symbols', () => {
    const project = read('src/Archive/Archive.csproj');
    assert.match(project, /<PackageReference Include="Npgsql" Version="10\.0\.3" \/>/);
    assert.match(project, /<PackageReference Include="SSH\.NET" Version="2026\.0\.1" \/>/);
    assert.equal(project.includes('build\\aa090-'), false);
    assert.equal(project.includes('HintPath'), false);
    assert.match(project, /<Deterministic>true<\/Deterministic>/);
    assert.match(project, /<PathMap>[^<]*=\/_\/<\/PathMap>/, 'release symbols map the checkout root to a portable name');
    const integration = read('tests/Integration/Integration.csproj');
    assert.equal(/[A-Za-z]:\\|HintPath|PackageReference/.test(integration), false,
        'integration project keeps only its project reference and embedded SQL resource');
});

test('extension version remains 0.2.3 for the 1.0.0 kit', () => {
    const manifest = JSON.parse(read('extension/manifest.json'));
    assert.equal(manifest.version, '0.2.3');
    assert.equal(newer(manifest.version, '0.2.2'), true);
    assert.equal(/^\d+\.\d+\.\d+$/.test(manifest.version), true);
    assert.equal(manifest.default_locale, 'en');
    assert.equal(manifest.manifest_version, 3);
    const extensionPackage = read('scripts/build.ps1');
    assert.match(extensionPackage, /Copy-Item -LiteralPath \(Join-Path \$project 'extension'\) -Destination \$payload -Recurse -Force/);
    for (const dir of ['ru', 'en', 'es', 'de', 'fr', 'pt_BR', 'zh_CN', 'ja', 'ko', 'ar'])
        assert.ok(fs.existsSync(path.join(root, 'extension/_locales', dir, 'messages.json')), `extension locale ${dir}`);
});

test('installer version is read from the project and NSIS has ten localized languages', () => {
    const build = read('scripts/build.ps1');
    assert.match(build, /Archive\.csproj[\s\S]*PropertyGroup\/Version|\$project 'src\/Archive\/Archive\.csproj'/);
    assert.match(build, /ARCHIVE_VERSION=\$windowsVersion/);
    assert.match(build, /ARCHIVE_RELEASE=\$releaseName/);
    const nsi = read('installer/archive.nsi');
    assert.equal((nsi.match(/^\s*!insertmacro MUI_LANGUAGE /gm) || []).length, 10, 'ten NSIS MUI languages');
    for (const code of ['ar', 'de', 'es', 'fr', 'ja', 'ko', 'pt-BR', 'zh-CN'])
        assert.ok(fs.existsSync(path.join(root, 'installer/languages', code + '.nsh')), `installer language file ${code}`);
    assert.ok(nsi.includes('!include "languages\\ar.nsh"'));
    assert.ok(nsi.includes('!insertmacro MUI_LANGUAGE "Arabic"'));
});

test('standard web content includes all locale overlays and help/conflict modules', () => {
    const project = read('src/Archive/Archive.csproj');
    assert.match(project, /<Content Update="wwwroot\/\*\*" CopyToOutputDirectory="PreserveNewest" \/>/);
    for (const file of ['index.html', 'workspace.js', 'workspace-settings.js', 'workspace-help.js', 'workspace-help-i18n.js',
        'import-conflicts.js', 'updates-panel.js', 'updates-i18n.js', 'locales/index.js', 'locales/languages.js', 'locales/merge.js',
        'locales/ru.js', 'locales/en.js', 'locales/es.js', 'locales/de.js', 'locales/fr.js', 'locales/pt-BR.js',
        'locales/zh-CN.js', 'locales/ja.js', 'locales/ko.js', 'locales/ar.js'])
        assert.ok(fs.existsSync(path.join(root, 'src/Archive/wwwroot', file)), `wwwroot/${file}`);
    assert.match(read('src/Archive/Archive.csproj'), /EmbeddedResource Include="Localization\/native\.pt-BR\.json" LogicalName="Alexish\.Archive\.Localization\.native\.pt-BR\.json" WithCulture="false"/);
});

test('1.0.0 public payload contains exactly the English README and two README screenshots', () => {
    const build = read('scripts/build.ps1');
    for (const name of ['README.en.md', 'docs/showcase/chats-ru.png', 'docs/showcase/chats-en.png']) {
        assert.ok(build.includes(`'${name}'`), `build.ps1 lists ${name}`);
        assert.ok(fs.existsSync(path.join(root, name)), name);
    }
    assert.match(build, /if\(-not \(Test-Path -LiteralPath \$sourcePublic -PathType Leaf\)\)\{throw "Missing public release file: \$relativePublic"\}/);
    assert.match(build, /Copy-Item -LiteralPath \(Join-Path \$project 'LICENSE'\),\(Join-Path \$project 'README\.md'\),\(Join-Path \$project 'README\.en\.md'\),\(Join-Path \$project 'RELEASE-NOTES\.md'\),\(Join-Path \$project 'THIRD-PARTY-NOTICES\.md'\) -Destination \$payload -Force/);
    assert.match(build, /Copy-Item -LiteralPath \(Join-Path \$project 'docs\/showcase\/chats-ru\.png'\),\(Join-Path \$project 'docs\/showcase\/chats-en\.png'\) -Destination \$showcaseTarget -Force/);
    assert.equal(/Copy-Item[^\n]*docs\/screenshots/.test(build), false, 'internal screenshots are not copied to the payload');
    for (const image of ['docs/showcase/chats-ru.png', 'docs/showcase/chats-en.png']) {
        const data = bytes(image);
        assert.ok(data.length > 5000, image);
        assert.deepEqual([...data.subarray(0, 8)], [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a], image);
    }
    assert.ok(read('README.md').includes('docs/showcase/chats-ru.png'));
    assert.ok(read('README.en.md').includes('docs/showcase/chats-en.png'));
});

test('earlier fixes and their reproducible regressions stay part of the snapshot', () => {
    const conflicts = read('src/Archive/wwwroot/import-conflicts.js');
    assert.match(conflicts, /mergeEdited/);
    assert.match(conflicts, /queued = true/);
    const journal = read('src/Archive/wwwroot/workspace-journal.js');
    assert.match(journal, /catalogFor\(document\.documentElement\.lang \|\| 'ru'\)\.journalFallback/);
    assert.match(read('src/Archive/wwwroot/workspace.css'), /html\[dir="rtl"\] \.settings-categories button/);
    assert.match(read('src/Archive/wwwroot/workspace.css'), /text-align: right/);
    for (const name of ['scripts/locale-coverage.mjs', 'tests/locale-catalog.test.mjs', 'tests/locale-ui.mjs',
        'tests/import-conflicts-ui.mjs', 'tests/help-ui.mjs'])
        assert.ok(fs.existsSync(path.join(root, name)), name);
    const conflictUi = read('tests/import-conflicts-ui.mjs');
    assert.match(conflictUi, /untouched old server text is not stored as a draft/);
    assert.match(conflictUi, /typed draft is preserved after 409/);
    assert.match(conflictUi, /stale typed draft is not retried automatically/);
    assert.match(read('tests/locale-ui.mjs'), /journalFallback/);
    // 1.0.0: first-run empty search, localized settings banner, journal
    // original-record disclosure and adaptive default column widths.
    const workspace = read('src/Archive/wwwroot/workspace.js');
    assert.match(workspace, /empty-search-import/);
    assert.match(workspace, /settings\.openCategory\('imports'\)/);
    assert.match(workspace, /params\.text\?\.trim\(\)/);
    const settingsUi = read('src/Archive/wwwroot/workspace-settings.js');
    assert.match(settingsUi, /el\('h1', \{\}, sections\.settings\)/);
    assert.equal(/t\.settings\b/.test(settingsUi), false, 'settings banner and navigation use sections.settings');
    assert.equal(/t\.settings\b/.test(workspace), false, 'workspace navigation labels use sections.settings');
    const journalUi = read('src/Archive/wwwroot/workspace-journal.js');
    assert.match(journalUi, /journal-original-text/);
    assert.match(journalUi, /el\('summary', \{\}, t\.originalRecord\)/);
    assert.match(journalUi, /dir: 'auto'/);
    const components = read('src/Archive/wwwroot/workspace-components.js');
    assert.match(components, /ResizeObserver\(\(\) => this\.sizes\?\.\(\)\)/);
    assert.match(components, /Adapt only default widths/);
    assert.match(components, /Math\.min\(date\.width, Math\.max\(144, Math\.floor\(available \* 0\.42\)\)\)/);
    assert.ok(fs.existsSync(path.join(root, 'tests/visual-1.0.0-ui.mjs')), 'headless visual regression');
    assert.match(read('README.md'), /^\*\*1\.0\.0 ·/m);
    assert.match(read('README.en.md'), /^\*\*1\.0\.0 ·/m);
    assert.match(read('RELEASE-NOTES.md'), /^# Alexish Archive 1\.0\.0/m);
    assert.match(read('RELEASE-NOTES.md'), /^# Alexish Archive 0\.9\.1/m);
    assert.match(read('RELEASE-NOTES.md'), /^# Alexish Archive 0\.9\.0/m);
});
