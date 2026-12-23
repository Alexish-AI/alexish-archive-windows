// Browser-free checks for the integrated built-in help content and its
// language resolver. The DOM search/navigation scenario remains tests/help-ui.mjs.
import test from 'node:test';
import assert from 'node:assert/strict';
import { helpContent, helpTopicForSection } from '../src/Archive/wwwroot/workspace-help-content.js';
import { HELP_LOCALES, helpLocale, helpText, helpSectionName } from '../src/Archive/wwwroot/workspace-help-i18n.js';
import { canonicalLanguage } from '../src/Archive/wwwroot/locales/languages.js';

const topics = ['start', 'import', 'search', 'chats', 'dates', 'zoom', 'projects', 'library', 'memory', 'missing',
    'archive', 'journal', 'conflicts', 'backup', 'storage', 'settings', 'access', 'llm', 'update', 'diagnostics'];
const codes = ['ru', 'en', 'es', 'de', 'fr', 'pt-BR', 'zh-CN', 'ja', 'ko', 'ar'];

test('help has 20 complete topics in each of the ten canonical languages', () => {
    assert.deepEqual(HELP_LOCALES, codes);
    assert.deepEqual(Object.keys(helpContent), codes);
    for (const language of codes) {
        const data = helpContent[language];
        assert.deepEqual(Object.keys(data.topics), topics, language + ' topic list');
        assert.equal(Object.keys(data.topics).length, 20);
        for (const id of topics) {
            const topic = data.topics[id];
            assert.equal(typeof topic.title, 'string');
            assert.ok(topic.title.trim().length > 0, `${language}:${id} title`);
            assert.ok(topic.summary.trim().length > 0, `${language}:${id} summary`);
            assert.ok(Array.isArray(topic.steps) && topic.steps.length > 0 && topic.steps.every(step => typeof step === 'string' && step.trim()), `${language}:${id} steps`);
            assert.ok(typeof topic.note === 'string' && topic.note.trim().length > 0, `${language}:${id} note`);
            assert.ok(Array.isArray(topic.keywords) && topic.keywords.length > 0, `${language}:${id} keywords`);
            for (const text of [topic.title, topic.summary, topic.note, ...topic.steps, ...topic.keywords]) {
                assert.equal(text.includes('\uFFFD'), false, `${language}:${id} replacement character`);
                assert.equal(/\bundefined\b|\bNaN\b|\[object Object\]/.test(text), false, `${language}:${id} leaked value`);
            }
        }
    }
    for (const language of codes.filter(code => code !== 'ru' && code !== 'en')) {
        assert.notEqual(helpContent[language].topics.update.title, helpContent.en.topics.update.title, language + ' update title');
        assert.notEqual(helpContent[language].topics.conflicts.summary, helpContent.en.topics.conflicts.summary, language + ' conflicts summary');
        assert.equal(/[\u0400-\u04ff]/.test(helpContent[language].topics.update.note), false, language + ' update note Russian leak');
        assert.equal(/[\u0400-\u04ff]/.test(helpContent[language].topics.conflicts.note), false, language + ' conflicts note Russian leak');
    }
});

test('update and conflicts instructions match the 0.9.0 behavior and no longer advertise 0.8.2', () => {
    for (const language of codes) {
        const data = helpContent[language];
        assert.equal(data.topics.update.keywords.includes('0.9.0'), true, language + ' update keyword 0.9.0');
        assert.equal(data.topics.update.keywords.includes('0.8.2'), false, language + ' stale update keyword');
        assert.equal(/0\.8\.2/.test(data.topics.update.note), false, language + ' stale update note');
        assert.equal(/HTTPS/.test(data.topics.update.note), true, language + ' update note names HTTPS');
        assert.equal(/1\D{0,8}720/.test(data.topics.update.note), true, language + ' update note states schedule interval');
        assert.equal(/журнал|journal|diario|Journal|diário|日志|ジャーナル|저널|السجل/i.test(data.topics.update.note), true, language + ' update note mentions journal');
    }
    for (const language of ['ru', 'en']) {
        const note = helpContent[language].topics.conflicts.note;
        assert.match(note, language === 'ru' ? /несколько конфликтов/ : /several conflicts/);
        assert.match(note, language === 'ru' ? /подтверждение/ : /confirmation/);
        assert.match(note, language === 'ru' ? /черновики/ : /merge drafts/);
    }
    assert.equal(helpTopicForSection.settings, 'settings');
    assert.equal(helpTopicForSection.search, 'search');
    assert.equal(helpTopicForSection.help, undefined, 'F1 help is opened from its own section, not mapped as a content trigger');
});

test('help language selection follows the shared canonical resolver and English fallback', () => {
    assert.equal(helpLocale('ru-RU'), 'ru');
    assert.equal(helpLocale('pt'), 'pt-BR');
    assert.equal(helpLocale('pt-PT'), 'pt-BR');
    assert.equal(helpLocale('zh-Hans-CN'), 'zh-CN');
    assert.equal(helpLocale('zh-TW'), 'en');
    assert.equal(helpLocale('es-419'), 'es');
    assert.equal(helpLocale('de-AT'), 'de');
    assert.equal(helpLocale('fr-CA'), 'fr');
    assert.equal(helpLocale('ja-JP'), 'ja');
    assert.equal(helpLocale('ko-KR'), 'ko');
    assert.equal(helpLocale('ar-EG'), 'ar');
    assert.equal(helpLocale('it'), 'en');
    assert.equal(helpLocale(''), 'en');
    assert.equal(helpLocale(null), 'en');
    for (const tag of ['ru-RU', 'en_US', 'pt-br', 'pt-PT', 'zh-Hans', 'zh-TW', 'es-419', 'ar-EG', 'it', 'xx-YY', ''])
        assert.equal(helpLocale(tag), canonicalLanguage(tag) ?? 'en', tag + ' agrees with shared resolver');
});

test('help text helpers substitute values and have English fallback', () => {
    assert.equal(helpText('en', 'searchStatus', { count: 7 }), 'Matching topics: 7');
    assert.equal(helpText('ru', 'openHelp', { section: 'Настройки' }), 'Справка по разделу «Настройки» (F1)');
    assert.equal(helpText('ar', 'searchStatus', { count: 3 }).includes('3'), true);
    assert.equal(helpText('xx', 'searchStatus', { count: 3 }), 'Matching topics: 3');
    assert.equal(helpText('de', 'missingKey'), 'missingKey');
    assert.equal(helpSectionName('en', 'settings'), 'Settings');
    assert.equal(helpSectionName('ar', 'settings'), 'الإعدادات');
    assert.equal(helpSectionName('xx', 'search'), 'Search');
    assert.equal(helpSectionName('en', 'unknown-section'), 'unknown-section');
});
