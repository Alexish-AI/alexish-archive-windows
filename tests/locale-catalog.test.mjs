// AA-090-locale: unit checks for the local translation catalogs, fallback
// resolution, coverage accounting and dynamic templates. No DOM/network.
import test from 'node:test';
import assert from 'node:assert/strict';
import { LANGUAGES, canonicalLanguage, normalizeSelection, effectiveLanguage, directionFor, resolveLanguage } from '../src/Archive/wwwroot/locales/languages.js';
import { catalogFor, coverageFor, allCoverage, compareCatalogs, mergeCatalog, leafEntries } from '../src/Archive/wwwroot/locales/index.js';
import { strings, sections, setLanguage } from '../src/Archive/wwwroot/workspace-strings.js';

const CODES = ['ru', 'en', 'es', 'de', 'fr', 'pt-BR', 'zh-CN', 'ja', 'ko', 'ar'];

test('ten languages are registered with autonyms and only Arabic is RTL', () => {
    assert.deepEqual(LANGUAGES.map(item => item.code), CODES);
    for (const language of LANGUAGES) {
        assert.ok(language.name && language.name.trim().length > 2, language.code);
        assert.equal(language.dir, language.code === 'ar' ? 'rtl' : 'ltr');
    }
    // Autonyms stay in their own language regardless of the active catalog.
    assert.equal(LANGUAGES.find(item => item.code === 'de').name, 'Deutsch');
    assert.equal(LANGUAGES.find(item => item.code === 'ja').name, '日本語');
    assert.equal(LANGUAGES.find(item => item.code === 'zh-CN').name, '简体中文');
});

test('legacy and BCP-47 spellings normalize to canonical codes', () => {
    const cases = [
        ['ru', 'ru'], ['ru-RU', 'ru'], ['RU_ru', 'ru'], ['en', 'en'], ['en_US', 'en'], ['en-GB', 'en'],
        ['es', 'es'], ['es-419', 'es'], ['de-AT', 'de'], ['fr-CA', 'fr'], ['pt', 'pt-BR'], ['pt-br', 'pt-BR'], ['pt-PT', 'pt-BR'],
        ['zh', 'zh-CN'], ['zh-cn', 'zh-CN'], ['zh_Hans_CN', 'zh-CN'], ['zh-SG', 'zh-CN'], ['ja-JP', 'ja'], ['ko-KR', 'ko'], ['ar-EG', 'ar']
    ];
    for (const [input, expected] of cases) {
        assert.equal(canonicalLanguage(input), expected, input);
        assert.equal(normalizeSelection(input), expected, input);
    }
    for (const unsupported of ['zh-TW', 'zh-Hant', 'nl-NL', 'sv-SE', '', null, 42]) assert.equal(canonicalLanguage(unsupported), null, String(unsupported));
});

test('unknown selections fall back to English while the choice is preserved', () => {
    assert.deepEqual(resolveLanguage('sv-SE'), { selected: 'sv-SE', language: 'en', effective: 'en', direction: 'ltr', supported: false });
    assert.deepEqual(resolveLanguage('zh-TW'), { selected: 'zh-TW', language: 'en', effective: 'en', direction: 'ltr', supported: false });
    assert.equal(normalizeSelection('sv-SE'), 'sv-SE');
    assert.equal(normalizeSelection('  fr-CA  '), 'fr');
    assert.deepEqual(resolveLanguage('ar'), { selected: 'ar', language: 'ar', effective: 'ar', direction: 'rtl', supported: true });
    assert.equal(resolveLanguage(null).effective, 'ru');
    assert.equal(effectiveLanguage('de-DE'), 'de');
    assert.equal(directionFor('ar-SA'), 'rtl');
    assert.equal(directionFor('de'), 'ltr');
});

test('runtime catalog for an unknown code is the English catalog', () => {
    assert.deepEqual(catalogFor('zh-TW'), catalogFor('en'));
    assert.deepEqual(catalogFor('xx-YY'), catalogFor('en'));
    assert.equal(catalogFor('ru-RU').strings.save, 'Сохранить');
    assert.equal(catalogFor('en-US').strings.save, 'Save');
});

test('source catalogs and the contracted German/French catalogs are complete', () => {
    for (const code of ['ru', 'en', 'de', 'fr']) {
        const report = coverageFor(code);
        assert.equal(report.total, 1065, code);
        assert.equal(report.translated, report.total, code + ' translated');
        assert.equal(report.percent, 100);
        assert.deepEqual(report.missing, []);
        assert.deepEqual(report.invalid, []);
        assert.deepEqual(report.extra, []);
    }
});

test('partial locales count missing keys honestly and never count fallback as translated', () => {
    for (const report of allCoverage()) {
        assert.deepEqual(report.invalid, [], report.code + ' invalid leaf types');
        assert.deepEqual(report.extra, [], report.code + ' extra keys');
        assert.equal(report.translated + report.missing.length, report.total, report.code);
        const areas = Object.values(report.areas);
        assert.equal(areas.reduce((sum, area) => sum + area.total, 0), report.total, report.code);
        assert.equal(areas.reduce((sum, area) => sum + area.translated, 0), report.translated, report.code);
    }
    // These six locales are delivered as standalone overlays by another
    // executor and integrated separately. If a catalog is already present it
    // must be complete; an empty stub must honestly report 0 translated.
    for (const code of ['es', 'pt-BR', 'zh-CN', 'ja', 'ko', 'ar']) {
        const report = coverageFor(code);
        assert.ok(report.percent === 0 || report.percent === 100, `${code} is either an empty stub or a complete catalog, got ${report.percent}%`);
    }
});

test('leaf comparison distinguishes identical text, wrong types, missing and extra keys', () => {
    const base = { strings: { a: 'A', b: 'B', fn: x => `x${x}` }, sections: { s: 'S' }, units: ['B'] };
    const report = compareCatalogs(base, { strings: { a: 'A', b: 42 }, sections: { s: 'S' }, units: ['B'], unknown: 'x' });
    assert.equal(report.total, 5);
    assert.equal(report.translated, 3);
    assert.deepEqual(report.missing, ['strings.fn']);
    assert.deepEqual(report.invalid, ['strings.b']);
    assert.deepEqual(report.extra, ['unknown']);
    assert.equal(report.percent, 60);
    assert.equal(report.areas.strings.translated, 1);
    assert.equal(report.areas.strings.total, 3);
    const merged = mergeCatalog(base, { strings: { a: 'A2' }, unknown: 'ignored' });
    assert.equal(merged.strings.a, 'A2');
    assert.equal(merged.strings.b, 'B');
    assert.equal(merged.strings.fn(3), 'x3');
    assert.equal(Object.hasOwn(merged, 'unknown'), false);
    assert.deepEqual([...leafEntries(base).keys()], ['strings.a', 'strings.b', 'strings.fn', 'sections.s', 'units']);
});

test('dynamic templates keep working and receive every argument', () => {
    for (const code of ['ru', 'en', 'de', 'fr']) {
        const s = catalogFor(code).strings;
        assert.match(s.resultsCount(12345), /12[\s\u00a0\u202f.,]?345/);
        assert.match(s.savedChats(7), /7/);
        assert.match(s.sourceCounts({ chats: 11, messages: 222, files: 3 }), /11/);
        assert.match(s.projectShared([{ name: 'SyntheticOne' }]), /SyntheticOne/);
        assert.match(s.llmSearchConfirm('ModelX', 'CollY', 'DataZ', 987), /ModelX[\s\S]*CollY[\s\S]*DataZ[\s\S]*987/);
        assert.match(s.llmDeleteConfirm('NameQ'), /NameQ/);
        assert.match(s.readerZoomReset(125), /125/);
        assert.match(s.newerVersion('9.9.9'), /9\.9\.9/);
        assert.match(s.operationProgress('StageW', 1, 2, 3, 4), /StageW/);
        assert.match(s.wizardEstimate(12, 3456, null, 'SyntheticSource', 'https://example.invalid'), /SyntheticSource/);
        assert.match(s.collapse('PanelP'), /PanelP/);
        assert.equal(typeof s.taskError('raw error'), 'string');
        assert.equal(typeof catalogFor(code).operations.healthMany(3), 'string');
        assert.equal(typeof catalogFor(code).operations.repeatCount(4), 'string');
    }
});

test('German and French entries are explicit translations, not copied Russian', () => {
    for (const code of ['de', 'fr']) {
        const leaves = leafEntries(catalogFor(code).strings);
        const cyrillic = [...leaves].filter(([, value]) => typeof value === 'string' && /[\u0400-\u04ff]/u.test(value)).map(([key]) => key);
        assert.deepEqual(cyrillic, [], code + ' Cyrillic leftovers');
    }
    // A few semantic anchors to catch catalog mix-ups.
    assert.equal(catalogFor('de').sections.settings, 'Einstellungen');
    assert.equal(catalogFor('fr').sections.settings, 'Paramètres');
    assert.equal(catalogFor('de').strings.save, 'Speichern');
    assert.equal(catalogFor('fr').strings.save, 'Enregistrer');
    assert.deepEqual(catalogFor('de').units, ['B', 'KB', 'MB', 'GB', 'TB']);
    assert.deepEqual(catalogFor('fr').units, ['o', 'Ko', 'Mo', 'Go', 'To']);
});

test('legacy form catalog keeps original Russian keys and non-Russian translations', () => {
    const en = catalogFor('en').legacy;
    const ru = catalogFor('ru').legacy;
    for (const key of Object.keys(en)) {
        assert.equal(ru[key], key, 'Russian legacy mapping is identity for: ' + key);
        assert.equal(typeof catalogFor('de').legacy[key], 'string', 'German legacy missing: ' + key);
        assert.equal(typeof catalogFor('fr').legacy[key], 'string', 'French legacy missing: ' + key);
    }
});
