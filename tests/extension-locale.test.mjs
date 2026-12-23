import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { SUPPORTED_LOCALES, resolveLocale, localeDirectory, isRtl, message, localize } from '../extension/locale.mjs';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const extension = path.join(root, 'extension');
const catalogs = path.join(extension, '_locales');
const dirFor = code => code === 'pt-BR' ? 'pt_BR' : code === 'zh-CN' ? 'zh_CN' : code;
const readCatalog = dir => JSON.parse(fs.readFileSync(path.join(catalogs, dir, 'messages.json'), 'utf8'));
const english = readCatalog('en');
const placeholders = value => [...new Set([...value.matchAll(/\$(\d+)/g)].map(match => match[1]))].sort();

test('extension has real catalogs for all ten languages with matching keys and placeholders', () => {
    assert.deepEqual(SUPPORTED_LOCALES, ['ru', 'en', 'es', 'de', 'fr', 'pt-BR', 'zh-CN', 'ja', 'ko', 'ar']);
    assert.equal(Object.keys(english).length, 67);
    for (const locale of SUPPORTED_LOCALES) {
        const dir = dirFor(locale);
        assert.equal(localeDirectory(locale), dir);
        const file = path.join(catalogs, dir, 'messages.json');
        assert.ok(fs.existsSync(file), `${locale}: missing ${dir}/messages.json`);
        const bytes = fs.readFileSync(file);
        assert.notDeepEqual([...bytes.subarray(0, 3)], [0xEF, 0xBB, 0xBF], `${locale}: UTF-8 must be BOM-free`);
        const catalog = readCatalog(dir);
        assert.deepEqual(Object.keys(catalog), Object.keys(english), `${locale}: key set/order differs from English`);
        for (const [key, entry] of Object.entries(catalog)) {
            const value = entry?.message;
            assert.equal(typeof value, 'string', `${locale}.${key}: message must be a string`);
            assert.ok(value.trim().length > 0, `${locale}.${key}: empty message`);
            assert.equal(value.includes('\uFFFD'), false, `${locale}.${key}: replacement character`);
            assert.deepEqual(placeholders(value), placeholders(english[key].message), `${locale}.${key}: placeholders differ`);
            if (locale === 'fr' && key === 'source') continue;
            if (locale !== 'ru' && locale !== 'en') {
                assert.equal(/[\u0400-\u04ff]/.test(value), false, `${locale}.${key}: Russian source leaked`);
                assert.notEqual(value, english[key].message, `${locale}.${key}: English copied instead of translated`);
            }
        }
        const joined = Object.values(catalog).map(entry => entry.message).join(' ');
        if (locale === 'zh-CN') assert.match(joined, /[\u4e00-\u9fff]/, 'zh-CN: no Simplified Chinese text');
        if (locale === 'ja') assert.match(joined, /[\u3040-\u30ff]/, 'ja: no Japanese kana');
        if (locale === 'ko') assert.match(joined, /[\uac00-\ud7af]/, 'ko: no Hangul');
        if (locale === 'ar') assert.match(joined, /[\u0600-\u06ff]/, 'ar: no Arabic text');
        if (locale === 'ru') assert.match(joined, /[\u0400-\u04ff]/, 'ru: no Russian text');
    }
});

test('locale resolution uses canonical application codes and English fallback', () => {
    const cases = {
        'ru': 'ru', 'ru-RU': 'ru', 'en-GB': 'en', 'es-MX': 'es', 'de-AT': 'de', 'fr-CA': 'fr',
        'pt': 'pt-BR', 'pt-BR': 'pt-BR', 'pt_br': 'pt-BR', 'pt-PT': 'en',
        'zh': 'zh-CN', 'zh-CN': 'zh-CN', 'zh_CN': 'zh-CN', 'zh-Hans': 'zh-CN', 'zh-SG': 'zh-CN', 'zh-TW': 'en', 'zh-Hant': 'en',
        'ja-JP': 'ja', 'ko-KR': 'ko', 'ar': 'ar', 'ar-SA': 'ar', 'he': 'en', 'it-IT': 'en', '': 'en', undefined: 'en'
    };
    for (const [input, expected] of Object.entries(cases)) {
        assert.equal(resolveLocale(input), expected, `resolveLocale(${String(input)})`);
        assert.equal(isRtl(input), expected === 'ar', `isRtl(${String(input)})`);
    }
    assert.equal(localeDirectory('pt-BR'), 'pt_BR');
    assert.equal(localeDirectory('zh-CN'), 'zh_CN');
    assert.equal(localeDirectory('zh-TW'), 'en');
});

test('message and localize substitute placeholders and fall back to English', () => {
    assert.equal(message(english, 'savedChats', 12, 30, 'list checked'), 'Chats saved: 12 / 30 (list checked)');
    assert.equal(message(english, 'missingKey'), '');
    const selected = { title: { message: 'Titre' }, savedChats: { message: 'Discussions : $1 / $2 ($3)' } };
    assert.equal(localize(selected, english, 'title'), 'Titre');
    assert.equal(localize(selected, english, 'save'), 'Save connection');
    assert.equal(localize(selected, english, 'savedChats', 1, 2, 'x'), 'Discussions : 1 / 2 (x)');
    assert.equal(localize({}, english, 'networkError'), 'Could not reach the local archive.');
});

test('manifest uses English fallback and every MSG key exists in all catalogs', () => {
    const manifest = JSON.parse(fs.readFileSync(path.join(extension, 'manifest.json'), 'utf8'));
    assert.equal(manifest.default_locale, 'en');
    const referenced = JSON.stringify(manifest).match(/__MSG_([A-Za-z0-9_]+)__/g).map(value => value.slice(6, -2));
    assert.deepEqual([...new Set(referenced)].sort(), ['actionTitle', 'extensionDescription', 'extensionName']);
    for (const locale of SUPPORTED_LOCALES) {
        const catalog = readCatalog(dirFor(locale));
        for (const key of referenced) assert.ok(catalog[key]?.message?.trim(), `${locale}: manifest key ${key} missing`);
    }
});

test('options page applies language direction and localizes unknown worker diagnostics', () => {
    const source = fs.readFileSync(path.join(extension, 'options.js'), 'utf8');
    assert.match(source, /document\.documentElement\.lang = locale/);
    assert.match(source, /document\.documentElement\.dir = dir/);
    assert.match(source, /return t\('fallbackFormat'\)/);
    assert.match(source, /Object\.keys\(russian \|\| \{\}\)/);
    const css = fs.readFileSync(path.join(extension, 'options.css'), 'utf8');
    assert.match(css, /html\[dir=rtl\]/);
    const html = fs.readFileSync(path.join(extension, 'options.html'), 'utf8');
    assert.match(html, /dir="ltr"/);
});
