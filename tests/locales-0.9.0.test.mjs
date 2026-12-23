// Browser-free locale infrastructure checks for 0.9.0: all ten catalogs,
// leaf/array/function shapes, dynamic output, formatting, RTL, early setLanguage
// state, switching back and legacy-form reset. Synthetic data only.
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import {
    LANGUAGES, DEFAULT_LANGUAGE, FALLBACK_LANGUAGE, canonicalLanguage, normalizeSelection,
    effectiveLanguage, directionFor, resolveLanguage, languageInfo
} from '../src/Archive/wwwroot/locales/languages.js';
import { mergeCatalog, compareCatalogs, leafEntries, cloneCatalog } from '../src/Archive/wwwroot/locales/merge.js';
import { catalogFor, coverageFor, allCoverage } from '../src/Archive/wwwroot/locales/index.js';

const here = path.dirname(fileURLToPath(import.meta.url));
const codes = ['ru', 'en', 'es', 'de', 'fr', 'pt-BR', 'zh-CN', 'ja', 'ko', 'ar'];
const added = ['es', 'de', 'fr', 'pt-BR', 'zh-CN', 'ja', 'ko', 'ar'];

function skeleton() {
    const storage = new Map();
    const forms = [];
    const documentElement = {
        lang: 'ru', dir: 'ltr', dataset: {},
        setAttribute(name, value) { this[name] = String(value); },
        getAttribute(name) { return this[name] ?? null; }
    };
    const document = {
        documentElement,
        querySelectorAll(selector) { return selector === 'body > dialog' ? forms : []; },
        createTreeWalker(node) {
            let index = -1;
            const texts = node.textNodes;
            return { nextNode() { index++; return index < texts.length ? texts[index] : null; } };
        }
    };
    return { document, documentElement, forms, storage };
}

globalThis.NodeFilter ??= { SHOW_TEXT: 1 };
const fake = skeleton();
globalThis.document = fake.document;
const { setLanguage, currentLanguage, currentCatalog, strings, sections, types, memoryCategories } =
    await import('../src/Archive/wwwroot/workspace-strings.js');
const { byteText, sizeUnits, detailedByteText } = await import('../src/Archive/wwwroot/workspace-format.js');

test('all ten languages resolve canonically; only Arabic is RTL; unknown selection keeps stored value with English fallback', () => {
    assert.deepEqual(LANGUAGES.map(item => item.code), codes);
    assert.deepEqual(LANGUAGES.filter(item => item.dir === 'rtl').map(item => item.code), ['ar']);
    assert.equal(DEFAULT_LANGUAGE, 'ru');
    assert.equal(FALLBACK_LANGUAGE, 'en');
    const cases = {
        'ru': 'ru', 'ru-RU': 'ru', 'en': 'en', 'en_US': 'en', 'en-GB': 'en', 'es-MX': 'es', 'de-AT': 'de',
        'fr-CA': 'fr', 'pt': 'pt-BR', 'pt-BR': 'pt-BR', 'pt_br': 'pt-BR', 'pt-PT': 'pt-BR',
        'zh': 'zh-CN', 'zh-CN': 'zh-CN', 'zh_CN': 'zh-CN', 'zh-Hans': 'zh-CN', 'zh-Hans-CN': 'zh-CN', 'zh-SG': 'zh-CN',
        'zh-TW': null, 'zh-Hant': null, 'ja-JP': 'ja', 'ko-KR': 'ko', 'ar': 'ar', 'ar-SA': 'ar',
        'it': null, 'he': null, '': null, '   ': null
    };
    for (const [input, expected] of Object.entries(cases)) assert.equal(canonicalLanguage(input), expected, input);
    assert.equal(canonicalLanguage(null), null);
    assert.equal(canonicalLanguage(42), null);
    assert.equal(normalizeSelection(' pt '), 'pt-BR');
    assert.equal(normalizeSelection('  xx-YY '), 'xx-YY');
    assert.equal(normalizeSelection(''), 'ru');
    assert.equal(effectiveLanguage('xx-YY'), 'en');
    assert.equal(effectiveLanguage('pt-PT'), 'pt-BR');
    assert.equal(directionFor('ar-SA'), 'rtl');
    assert.equal(directionFor('he'), 'ltr');
    const unknown = resolveLanguage('xx-YY');
    assert.deepEqual(unknown, { selected: 'xx-YY', language: 'en', effective: 'en', direction: 'ltr', supported: false });
    const arabic = resolveLanguage('ar-EG');
    assert.equal(arabic.language, 'ar');
    assert.equal(arabic.direction, 'rtl');
    assert.equal(arabic.supported, true);
    assert.equal(languageInfo('pt-PT').code, 'pt-BR');
    assert.equal(languageInfo('xx-YY'), null);
});

test('merge helpers clone, merge at leaf level and report every missing, invalid and extra entry', () => {
    const base = { a: { x: 'A', fn: value => 'B' + value, list: ['one', 'two'] }, units: ['B', 'KB'] };
    const overlay = { a: { x: 'A2', fn: value => 'C' + value, list: ['uno', 'dos'] } };
    const merged = mergeCatalog(base, overlay);
    assert.equal(merged.a.x, 'A2');
    assert.equal(merged.a.fn('!'), 'C!');
    assert.deepEqual(merged.a.list, ['uno', 'dos']);
    assert.deepEqual(merged.units, ['B', 'KB']);
    const cloned = cloneCatalog(base);
    cloned.a.x = 'changed';
    assert.equal(base.a.x, 'A');
    const report = compareCatalogs(base, { a: { x: 1, list: ['uno'] }, extra: 'x' });
    assert.equal(report.total, 4);
    assert.equal(report.translated, 1);
    assert.deepEqual(report.invalid, ['a.x']);
    assert.deepEqual(report.missing, ['a.fn', 'units']);
    assert.deepEqual(report.extra, ['extra']);
    assert.equal(report.percent, 25);
    assert.equal(leafEntries(base).size, 4);
});

test('every catalog has complete explicit coverage over the 1065 English leaves', () => {
    const reports = allCoverage();
    assert.equal(reports.length, 10);
    for (const language of codes) {
        const report = coverageFor(language);
        assert.equal(report.supported, true, language);
        assert.equal(report.total, 1065, language + ' total');
        assert.equal(report.translated, report.total, language + ' translated');
        assert.equal(report.percent, 100, language + ' percent');
        assert.deepEqual(report.missing, [], language + ' missing');
        assert.deepEqual(report.invalid, [], language + ' invalid');
        assert.deepEqual(report.extra, [], language + ' extra');
        assert.equal(report.source, language === 'ru' || language === 'en');
        assert.equal(leafEntries(catalogFor(language)).size, 1065, language + ' merged leaves');
        const areas = Object.values(report.areas);
        assert.equal(areas.reduce((sum, area) => sum + area.total, 0), 1065);
        assert.ok(areas.every(area => area.translated === area.total && area.missing.length === 0), language + ' areas');
    }
    assert.equal(coverageFor('xx-YY').supported, false);
    assert.equal(coverageFor('xx-YY').total, 0);
    for (const language of ['es', 'de', 'fr', 'pt-BR', 'zh-CN', 'ja', 'ko', 'ar']) {
        const file = path.join(here, '../src/Archive/wwwroot/locales', language + '.js');
        assert.ok(fs.statSync(file).size > 20000, language + ' overlay must be the full catalog, not a stub');
        assert.ok(fs.readFileSync(file, 'utf8').includes('taskErrors'), language + ' carries taskErrors');
    }
    assert.ok(fs.statSync(path.join(here, '../src/Archive/wwwroot/locales/en.js')).size > 20000);
    assert.ok(fs.statSync(path.join(here, '../src/Archive/wwwroot/locales/ru.js')).size > 20000);
});

function parameterNames(fn) {
    const source = fn.toString().trim();
    const single = source.match(/^(?:async\s*)?([A-Za-z_$][\w$]*)\s*=>/);
    if (single) return [single[1]];
    const parenthesized = source.match(/^(?:async\s*)?(?:function\s*)?[^(]*\(([^)]*)\)/);
    let raw;
    if (parenthesized) {
        const inside = parenthesized[1].trim();
        raw = inside.startsWith('{') && inside.endsWith('}')
            ? [inside]
            : inside.split(',').map(item => item.trim()).filter(Boolean);
    }
    else {
        raw = [];
    }
    return raw.map(item => item.startsWith('{') ? { destructured: item.slice(1, -1).split(',').map(key => key.trim().split(/[:=]/)[0].trim()) } : item);
}

function sample(name) {
    if (['items'].includes(name)) return [{ name: 'Alpha' }, { name: 'Beta' }];
    if (name === 'images') return true;
    if (name === 'usd') return 1.25;
    if (name === 'text') return 'Расписание выключено.';
    if (['count', 'total', 'missing', 'damaged', 'chats', 'messages', 'files', 'value', 'seconds', 'n', 'parts', 'tokens',
        'minutes', 'rate', 'day', 'month', 'from', 'to', 'limit', 'done', 'percent'].includes(name)) return 1234;
    if (name === 'date') return '22.12.2026';
    if (name === 'endpoint') return 'http://127.0.0.1:9';
    return 'Synthetic';
}

function callWithSamples(fn, overrides = {}) {
    const params = parameterNames(fn).map(param => {
        if (typeof param === 'object') {
            const object = {};
            for (const key of param.destructured) object[key] = sample(key);
            return object;
        }
        return Object.hasOwn(overrides, param) ? overrides[param] : sample(param);
    });
    return fn(...params);
}

function assertCleanOutput(output, language, key) {
    assert.equal(typeof output, 'string', `${language}:${key} returns a string`);
    assert.ok(output.trim().length > 0, `${language}:${key} is not empty`);
    assert.equal(output.includes('\uFFFD'), false, `${language}:${key} replacement character`);
    assert.equal(/\bundefined\b|\bNaN\b|\[object Object\]/.test(output), false, `${language}:${key} leaked runtime value: ${output}`);
}

function assertLocalizedShape(baseValue, value, language, key, addedLocale) {
    if (Array.isArray(baseValue)) {
        assert.ok(Array.isArray(value), `${language}:${key} array`);
        assert.equal(value.length, baseValue.length, `${language}:${key} array length`);
        baseValue.forEach((item, index) => assertLocalizedShape(item, value[index], language, `${key}[${index}]`, addedLocale));
    } else if (baseValue && typeof baseValue === 'object') {
        assert.ok(value && typeof value === 'object' && !Array.isArray(value), `${language}:${key} object`);
        assert.deepEqual(Object.keys(value), Object.keys(baseValue), `${language}:${key} object keys`);
        for (const child of Object.keys(baseValue)) assertLocalizedShape(baseValue[child], value[child], language, `${key}.${child}`, addedLocale);
    } else if (typeof baseValue === 'string') {
        assert.equal(typeof value, 'string', `${language}:${key} string leaf`);
        assert.ok(value.trim().length > 0, `${language}:${key} empty string leaf`);
        assert.equal(value.includes('\uFFFD'), false, `${language}:${key} replacement character`);
        if (addedLocale) assert.equal(/[\u0400-\u04ff]/.test(value), false, `${language}:${key} Russian leak`);
    } else {
        assert.deepEqual(value, baseValue, `${language}:${key} scalar leaf`);
    }
}

test('every static, array and dynamic leaf keeps its shape and produces localized, non-leaking output', () => {
    const english = catalogFor('en');
    const baseLeaves = leafEntries(english);
    const baseFunctions = [...baseLeaves].filter(([, value]) => typeof value === 'function');
    assert.equal(baseLeaves.size, 1065);
    assert.equal(baseFunctions.length, 53);
    const taskErrorKeys = ['Расписание выключено.', 'Для задачи нужно подтвердить расписание.', 'Сеанс прерван. Можно продолжить.',
        'Для задачи нужно подтвердить область доступа заново.', 'Достигнут лимит модели для этого запроса.',
        'Соединение с API модели не установлено.', 'Подключение модели удалено.',
        'Настройки модели изменились. Останови эту задачу и подтверди новый запуск.'];
    for (const language of codes) {
        const catalog = catalogFor(language);
        const leaves = leafEntries(catalog);
        assert.equal(leaves.size, baseLeaves.size, language);
        for (const [key, baseValue] of baseLeaves) {
            const value = leaves.get(key);
            if (Array.isArray(baseValue)) {
                assertLocalizedShape(baseValue, value, language, key, added.includes(language));
            } else if (typeof baseValue === 'function') {
                assert.equal(typeof value, 'function', `${language}:${key} function`);
                assert.equal(value.length, baseValue.length, `${language}:${key} arity`);
                const outputs = [callWithSamples(value)];
                if (key === 'strings.taskError') outputs.push(value('Un texto no ruso'));
                if (key === 'strings.readerZoomReset') outputs.push(value(100));
                if (key === 'strings.llmScheduleEvery') outputs.push(value(15, 10, false));
                if (key === 'strings.operationProgress') outputs.push(value('sync', 0, 0, 0, 0));
                for (const output of outputs) {
                    assertCleanOutput(output, language, key);
                    if (added.includes(language)) assert.equal(/[\u0400-\u04ff]/.test(output), false, `${language}:${key} Russian leak: ${output}`);
                }
                if (key === 'strings.taskError') {
                    const plain = value('plain non-Russian text');
                    assert.equal(plain, 'plain non-Russian text', `${language}:${key} keeps non-Russian technical text`);
                }
            } else if (typeof baseValue === 'string') {
                assert.equal(typeof value, 'string', `${language}:${key} string`);
                assert.ok(value.trim().length > 0, `${language}:${key} empty`);
                assert.equal(value.includes('\uFFFD'), false, `${language}:${key} replacement character`);
                if (added.includes(language)) assert.equal(/[\u0400-\u04ff]/.test(value), false, `${language}:${key} Russian leak: ${value.slice(0, 80)}`);
                if (key.startsWith('legacy.')) assert.ok(value.length > 0);
            } else {
                assert.deepEqual(value, baseValue, `${language}:${key} scalar`);
            }
        }
        assert.deepEqual(Object.keys(catalog.imports).sort(), Object.keys(english.imports).sort(), language + ' imports keys');
        assert.equal(catalog.operations.healthMany(7).includes('7'), true, language + ' operations formatting');
        if (added.includes(language)) {
            for (const russian of taskErrorKeys) {
                const translated = catalog.strings.taskError(russian);
                assert.equal(/[\u0400-\u04ff]/.test(translated), false, `${language} taskError leaks Russian for ${russian}`);
                assert.notEqual(translated, russian, `${language} taskError kept Russian source`);
                assert.notEqual(translated, english.strings.taskError(russian), `${language} taskError was not translated`);
            }
        }
    }
});

test('localized number and size formatting uses the selected catalog units', () => {
    for (const language of codes) {
        const catalog = catalogFor(language);
        const expected = new Intl.NumberFormat(language, { maximumFractionDigits: 1 }).format(1536 / 1024) + ' ' + catalog.units[1];
        assert.equal(byteText(1536, 'auto', language), expected, language + ' byteText');
        assert.deepEqual(sizeUnits(language).map(item => item.label), catalog.units, language + ' sizeUnits');
        assert.ok(detailedByteText(1536, language).startsWith(expected), language + ' detailedByteText');
        const result = catalog.strings.resultsCount(12345);
        assert.ok(result.includes(new Intl.NumberFormat(language).format(12345)), language + ' resultsCount number format: ' + result);
    }
    assert.notEqual(byteText(1536, 'auto', 'de'), byteText(1536, 'auto', 'en'));
    assert.notEqual(catalogFor('de').strings.resultsCount(12345), catalogFor('en').strings.resultsCount(12345));
    assert.equal(catalogFor('ru').units[1], 'КБ');
    assert.equal(byteText(1536, 'auto', 'pt-PT'), byteText(1536, 'auto', 'pt-BR'));
    assert.equal(byteText(1536, 'auto', 'xx-YY'), byteText(1536, 'auto', 'en'));
});

test('setLanguage keeps module bindings, applies RTL, early-boot defaults and switches back without legacy drift', () => {
    const textNode = { nodeValue: 'Настройки архива' };
    const placeholderNode = {
        attributes: { placeholder: 'Желаемое имя' },
        getAttribute(name) { return this.attributes[name] ?? null; },
        setAttribute(name, value) { this.attributes[name] = String(value); }
    };
    const dialog = { textNodes: [textNode], attributeNodes: [placeholderNode], querySelectorAll() { return this.attributeNodes; } };
    fake.forms.length = 0;
    fake.forms.push(dialog);
    const stringsRef = strings, sectionsRef = sections, typesRef = types, categoriesRef = memoryCategories;
    const ru = setLanguage('ru');
    assert.equal(ru.language, 'ru');
    assert.equal(document.documentElement.lang, 'ru');
    assert.equal(document.documentElement.dir, 'ltr');
    assert.equal(document.documentElement.dataset.locale, 'ru');
    assert.equal(document.documentElement.dataset.language, 'ru');
    assert.equal(sections.settings, catalogFor('ru').sections.settings);
    assert.equal(textNode.nodeValue, 'Настройки архива');
    assert.equal(placeholderNode.getAttribute('placeholder'), 'Желаемое имя');
    assert.equal(currentLanguage().effective, 'ru');
    assert.equal(currentCatalog(), catalogFor('ru'));
    for (const language of codes) {
        const resolved = setLanguage(language);
        assert.equal(resolved.language, language);
        assert.equal(document.documentElement.lang, language);
        assert.equal(document.documentElement.dir, language === 'ar' ? 'rtl' : 'ltr');
        assert.equal(document.documentElement.dataset.locale, language);
        assert.equal(document.documentElement.dataset.language, language);
        assert.equal(strings.language, catalogFor(language).strings.language);
        assert.equal(sections.settings, catalogFor(language).sections.settings);
        assert.equal(types.chat[0], catalogFor(language).types.chat[0]);
        assert.equal(JSON.stringify(memoryCategories), JSON.stringify(catalogFor(language).memoryCategories));
        assert.equal(stringsRef, strings); assert.equal(sectionsRef, sections); assert.equal(typesRef, types); assert.equal(categoriesRef, memoryCategories);
        const expectedLegacy = catalogFor(language).legacy?.['Настройки архива'] ?? 'Настройки архива';
        assert.equal(textNode.nodeValue, expectedLegacy, language + ' legacy text');
        assert.equal(placeholderNode.getAttribute('placeholder'), catalogFor(language).legacy?.['Желаемое имя'] ?? 'Желаемое имя', language + ' legacy placeholder');
    }
    const alias = setLanguage('pt-PT');
    assert.equal(alias.selected, 'pt-BR');
    assert.equal(alias.effective, 'pt-BR');
    assert.equal(document.documentElement.lang, 'pt-BR');
    assert.equal(document.documentElement.dataset.language, 'pt-BR');
    const unknown = setLanguage('xx-YY');
    assert.equal(unknown.selected, 'xx-YY');
    assert.equal(unknown.effective, 'en');
    assert.equal(document.documentElement.lang, 'en');
    assert.equal(document.documentElement.dataset.language, 'xx-YY');
    assert.equal(document.documentElement.dir, 'ltr');
    assert.equal(sections.settings, catalogFor('en').sections.settings);
    setLanguage('ar');
    assert.equal(document.documentElement.dir, 'rtl');
    setLanguage('ru');
    assert.equal(document.documentElement.dir, 'ltr');
    assert.equal(document.documentElement.lang, 'ru');
    assert.equal(textNode.nodeValue, 'Настройки архива');
    assert.equal(placeholderNode.getAttribute('placeholder'), 'Желаемое имя');
    setLanguage('en');
    assert.equal(textNode.nodeValue, catalogFor('en').legacy?.['Настройки архива'] ?? 'Настройки архива');
    setLanguage('');
    assert.equal(document.documentElement.lang, 'ru');
    assert.equal(document.documentElement.dataset.language, 'ru');
});
