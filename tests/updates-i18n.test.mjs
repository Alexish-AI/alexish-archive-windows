// Browser-free checks for the isolated update strings module. The module is
// loaded through a data: URL so no browser, DOM, network or dependency is
// needed; only its language selection, fallback and RTL helper are exercised.
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const source = fs.readFileSync(path.resolve(here, '../src/Archive/wwwroot/updates-i18n.js'), 'utf8');
const moduleUrl = 'data:text/javascript;base64,' + Buffer.from(source).toString('base64');
const i18n = await import(moduleUrl);

const expectedTitles = {
    ru: 'Проверки обновлений',
    en: 'Update checks',
    es: 'Comprobaciones de actualizaciones',
    de: 'Update-Prüfungen',
    fr: 'Vérifications des mises à jour',
    'pt-BR': 'Verificações de atualizações',
    'zh-CN': '更新检查',
    ja: 'アップデートの確認',
    ko: '업데이트 확인',
    ar: 'فحوصات التحديثات'
};

test('all ten requested languages are available and have translated labels', () => {
    assert.deepEqual(i18n.UPDATE_LANGUAGES, ['ru', 'en', 'es', 'de', 'fr', 'pt-BR', 'zh-CN', 'ja', 'ko', 'ar']);
    const english = i18n.updateStrings('en');
    for (const [language, title] of Object.entries(expectedTitles)) {
        const strings = i18n.updateStrings(language);
        assert.equal(strings.updatesTitle, title, language + ' title');
        assert.equal(strings.folderLabel.length > 2, true, language + ' folder label');
        assert.notEqual(strings.checkNow, '', language + ' check label');
        assert.notEqual(strings.networkUnavailable, '', language + ' network limitation');
        assert.equal(strings.networkUnavailable.length > 20, true, language + ' states the network limitation');
        assert.equal(strings.networkEnable.includes('HTTPS'), true, language + ' names HTTPS in the network consent label');
        assert.equal(typeof strings.newerVersion('9.0.0'), 'string');
        assert.equal(strings.newerVersion('9.0.0').includes('9.0.0'), true, language + ' version interpolation');
        assert.equal(strings.noNewerVersion('9.0.0').includes('9.0.0'), true, language + ' current-version interpolation');
        if (language !== 'en') {
            assert.notEqual(strings.updatesTitle, english.updatesTitle, language + ' must not silently use English title');
            assert.notEqual(strings.scheduleHint, english.scheduleHint, language + ' must not silently use English schedule hint');
        }
    }
});

test('English is the fallback for unknown or empty document languages', () => {
    const english = i18n.updateStrings('en');
    for (const language of ['', 'zz', 'zz-ZZ', 'xx-YY', null, undefined]) {
        assert.equal(i18n.updateStrings(language).updatesTitle, english.updatesTitle, String(language));
        assert.equal(i18n.updateStrings(language).newerVersion('1.2.3'), english.newerVersion('1.2.3'));
    }
    assert.equal(i18n.updateLanguage('unknown'), 'en');
});

test('every non-English dictionary translates every key explicitly', () => {
    const english = i18n.updateStrings('en');
    for (const language of i18n.UPDATE_LANGUAGES.filter(code => code !== 'en')) {
        const strings = i18n.updateStrings(language);
        for (const key of Object.keys(english)) {
            const expected = typeof english[key] === 'function' ? english[key]('1.2.3') : english[key];
            const actual = typeof strings[key] === 'function' ? strings[key]('1.2.3') : strings[key];
            assert.notEqual(actual, expected, `${language}.${key} must not silently fall back to English`);
        }
    }
});

test('regional tags map to the requested languages', () => {
    assert.equal(i18n.updateLanguage('ru-RU'), 'ru');
    assert.equal(i18n.updateLanguage('en-US'), 'en');
    assert.equal(i18n.updateLanguage('es-MX'), 'es');
    assert.equal(i18n.updateLanguage('de-AT'), 'de');
    assert.equal(i18n.updateLanguage('fr-CA'), 'fr');
    assert.equal(i18n.updateLanguage('pt-BR'), 'pt-BR');
    assert.equal(i18n.updateLanguage('pt-PT'), 'pt-BR');
    assert.equal(i18n.updateLanguage('zh-CN'), 'zh-CN');
    assert.equal(i18n.updateLanguage('ja-JP'), 'ja');
    assert.equal(i18n.updateLanguage('ko-KR'), 'ko');
    assert.equal(i18n.updateLanguage('ar-EG'), 'ar');
    assert.equal(i18n.updateStrings('es-MX').updatesTitle, expectedTitles.es);
    assert.equal(i18n.updateStrings('ar-EG').updatesTitle, expectedTitles.ar);
});

test('language defaults to document.documentElement.lang', () => {
    const previous = globalThis.document;
    try {
        globalThis.document = { documentElement: { lang: 'de' } };
        assert.equal(i18n.updateLanguage(), 'de');
        assert.equal(i18n.updateStrings().updatesTitle, expectedTitles.de);
        globalThis.document.documentElement.lang = 'ar';
        assert.equal(i18n.updateDirection(), 'rtl');
        globalThis.document.documentElement.lang = 'ru';
        assert.equal(i18n.updateDirection(), 'ltr');
    } finally {
        if (previous === undefined) delete globalThis.document;
        else globalThis.document = previous;
    }
});

test('Arabic is RTL and other languages are LTR', () => {
    assert.equal(i18n.updateDirection('ar'), 'rtl');
    assert.equal(i18n.updateDirection('ar-EG'), 'rtl');
    for (const language of ['ru', 'en', 'es', 'de', 'fr', 'pt-BR', 'zh-CN', 'ja', 'ko']) {
        assert.equal(i18n.updateDirection(language), 'ltr', language);
    }
});

test('Russian result templates keep the existing wording', () => {
    const ru = i18n.updateStrings('ru');
    assert.equal(ru.newerVersion('9.0.0-alpha.12'), 'Найден установщик новой версии 9.0.0-alpha.12.');
    assert.equal(ru.noNewerVersion('0.8.2'), 'Последний установщик в папке — 0.8.2. Текущая версия такая же или новее.');
    assert.equal(ru.noInstallersFound, 'В папке нет установщиков Alexish Archive.');
    assert.equal(ru.checkNoFolder, 'Проверить обновления в папке');
    assert.equal(i18n.updateStrings('en').checkNoFolder, 'Check folder for updates');
    assert.equal(i18n.updateStrings('en').newerVersion('9.0.0'), 'Found an installer for the newer version 9.0.0.');
});

test('the isolated module does not import shared dictionaries or localization engine', () => {
    assert.equal(/^\s*import\s/m.test(source), false);
    assert.equal(source.includes('workspace-strings'), false);
    assert.equal(source.includes('workspace-english'), false);
    const panel = fs.readFileSync(path.resolve(here, '../src/Archive/wwwroot/updates-panel.js'), 'utf8');
    assert.equal(panel.includes("from './updates-i18n.js'"), true);
    assert.equal(panel.includes('workspace-strings'), false);
    assert.equal(panel.includes('workspace-english'), false);
    const settings = fs.readFileSync(path.resolve(here, '../src/Archive/wwwroot/workspace-settings.js'), 'utf8');
    assert.equal(settings.includes("from './updates-panel.js'"), true);
});
