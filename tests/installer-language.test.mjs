import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const installer = path.join(root, 'installer');
const script = fs.readFileSync(path.join(installer, 'archive.nsi'), 'utf8');
const languageFiles = {
    es: 'es.nsh', de: 'de.nsh', fr: 'fr.nsh', 'pt-BR': 'pt-BR.nsh',
    'zh-CN': 'zh-CN.nsh', ja: 'ja.nsh', ko: 'ko.nsh', ar: 'ar.nsh'
};
const constantFor = {
    'pt-BR': 'LANG_PORTUGUESEBR', 'zh-CN': 'LANG_SIMPCHINESE', es: 'LANG_SPANISHINTERNATIONAL',
    de: 'LANG_GERMAN', fr: 'LANG_FRENCH', ja: 'LANG_JAPANESE', ko: 'LANG_KOREAN', ar: 'LANG_ARABIC'
};
const muiFor = {
    russian: 'Russian', english: 'English', spanishinternational: 'SpanishInternational', german: 'German',
    french: 'French', portuguesebr: 'PortugueseBR', simpchinese: 'SimpChinese', japanese: 'Japanese',
    korean: 'Korean', arabic: 'Arabic'
};
const names = ['ArchiveName', 'ArchiveSection', 'FinishTitle', 'FinishText', 'FinishRun', 'NeedX64', 'ChooseEmpty',
    'UnexpectedMarker', 'NeedRuntime', 'RuntimeFailed', 'UnsafeUninstall', 'UnownedFolder', 'UninstallMarker', 'Failed', 'Kept'];

function parseLangStrings(text) {
    const found = {};
    for (const line of text.split(/\r?\n/)) {
        const match = /^LangString\s+(\w+)\s+\$\{LANG_([A-Z0-9]+)\}\s+"(.*)"\s*$/.exec(line);
        if (!match) continue;
        const [, name, lang, value] = match;
        found[lang] ??= {};
        assert.equal(found[lang][name], undefined, `duplicate ${name} for LANG_${lang}`);
        found[lang][name] = value;
    }
    return found;
}

test('NSIS registers all ten MUI languages and includes the eight added translation files', () => {
    const mui = [...script.matchAll(/^!insertmacro MUI_LANGUAGE "([^"]+)"/gm)].map(match => match[1]);
    assert.deepEqual(mui, ['Russian', 'English', 'SpanishInternational', 'German', 'French', 'PortugueseBR', 'SimpChinese', 'Japanese', 'Korean', 'Arabic']);
    for (const locale of Object.keys(languageFiles)) {
        assert.match(script, new RegExp(`!include "languages\\\\${languageFiles[locale].replace('.', '\\.')}"`), `include for ${locale}`);
    }
    assert.notDeepEqual([...fs.readFileSync(path.join(installer, 'archive.nsi')).subarray(0, 3)], [0xEF, 0xBB, 0xBF],
        'archive.nsi must not start with a UTF-8 BOM');
});

test('all ten NSIS languages define every custom string with real text', () => {
    const all = parseLangStrings(script);
    for (const locale of Object.keys(languageFiles)) {
        const file = path.join(installer, 'languages', languageFiles[locale]);
        const bytes = fs.readFileSync(file);
        assert.notDeepEqual([...bytes.subarray(0, 3)], [0xEF, 0xBB, 0xBF], `${locale}: NSIS source should be BOM-free`);
        const parsed = parseLangStrings(bytes.toString('utf8'));
        for (const [lang, strings] of Object.entries(parsed)) {
            all[lang] = { ...(all[lang] || {}), ...strings };
        }
    }
    assert.deepEqual(Object.keys(all).sort(), Object.keys(muiFor).map(key => key.toUpperCase()).sort());
    for (const [lang, strings] of Object.entries(all)) {
        assert.deepEqual(Object.keys(strings).sort(), [...names].sort(), `LANG_${lang}: custom string set`);
        for (const [name, value] of Object.entries(strings)) {
            assert.ok(value.trim().length > 0, `LANG_${lang}.${name}: empty`);
            assert.equal(value.includes('\uFFFD'), false, `LANG_${lang}.${name}: replacement character`);
            assert.equal(value.includes('"'), false, `LANG_${lang}.${name}: unescaped quote`);
            if (name === 'ArchiveName') assert.equal(value, 'Alexish Archive');
            else if (lang !== 'RUSSIAN' && lang !== 'ENGLISH') {
                assert.equal(/[\u0400-\u04ff]/.test(value), false, `LANG_${lang}.${name}: Russian leaked`);
                assert.notEqual(value, all.ENGLISH[name], `LANG_${lang}.${name}: English copied instead of translated`);
            }
        }
        const joined = Object.values(strings).join(' ');
        if (lang === 'SIMPCHINESE') assert.match(joined, /[\u4e00-\u9fff]/, 'Simplified Chinese text');
        if (lang === 'JAPANESE') assert.match(joined, /[\u3040-\u30ff]/, 'Japanese kana');
        if (lang === 'KOREAN') assert.match(joined, /[\uac00-\ud7af]/, 'Hangul');
        if (lang === 'ARABIC') assert.match(joined, /[\u0600-\u06ff]/, 'Arabic text');
    }
});

test('/LANG=silent parser accepts every NSIS LCID and defaults unknown explicit values to English', () => {
    const blockStart = script.indexOf('${GetOptions} $CommandLine "/LANG=" $0');
    assert.ok(blockStart > 0);
    const block = script.slice(blockStart, script.indexOf('languageReady:', blockStart));
    const lcids = [...block.matchAll(/StrCmp \$0 (\d+) 0 \+2\s*\r?\n\s*StrCpy \$LANGUAGE (\d+)/g)].map(match => match[1]);
    assert.deepEqual(lcids, ['1033', '1049', '3082', '1031', '1036', '1046', '2052', '1041', '1042', '1025']);
    assert.match(block, /IfErrors languageReady\s*\r?\n\s*StrCpy \$LANGUAGE 1033/, 'explicit unknown /LANG must start from English');
    const native = fs.readFileSync(path.join(root, 'src', 'Archive', 'NativeText.cs'), 'utf8');
    const expected = { '1049': 'ru', '1033': 'en', '3082': 'es', '1031': 'de', '1036': 'fr', '1046': 'pt-BR', '2052': 'zh-CN', '1041': 'ja', '1042': 'ko', '1025': 'ar' };
    for (const [lcid, locale] of Object.entries(expected)) {
        const mapping = new RegExp(`"${lcid}"(?: or "1034")?\\s*=>\\s*"${locale.replace('-', '-')}"`);
        assert.match(native, mapping, `NativeText.InstallerLanguage(${lcid})`);
    }
    assert.match(native, /"3082" or "1034"\s*=>\s*"es"/);
    assert.match(native, /_\s*=>\s*"en"/, 'unknown LCID falls back to English in the application');
});
