// No-browser checks for the task-local import conflict strings and rules.
// Synthetic values only; no archive, database, profile or network is used.
import test from 'node:test';
import assert from 'node:assert/strict';
import {
    CONFLICT_LANGUAGES, allConflictKeys, conflictKeys, conflictText, conflictLanguage,
    isRtlLanguage, conflictsTabLabel
} from '../src/Archive/wwwroot/import-conflicts-i18n.js';
import {
    changeSummary, validateDecision, classifyError, statusKeyFor, errorStatusKey,
    decisionAllowed, decisionFor, shortLabel, reasonKey, reasonHumanKey, entityKey, textLines
} from '../src/Archive/wwwroot/import-conflicts-model.js';

const placeholders = value => [...String(value).matchAll(/\{(\w+)\}/g)].map(match => match[1]).sort().join(',');

test('all ten languages expose the complete key set with matching placeholders', () => {
    assert.deepEqual(CONFLICT_LANGUAGES, ['ru', 'en', 'es', 'de', 'fr', 'pt-BR', 'zh-CN', 'ja', 'ko', 'ar']);
    const expected = allConflictKeys();
    assert.ok(expected.length >= 90);
    for (const language of CONFLICT_LANGUAGES) {
        assert.deepEqual(conflictKeys(language), expected, language + ' key set');
        for (const key of expected) {
            const value = conflictText(language, key, { n: 'N', label: 'L', basis: 'B', local: 'M', incoming: 'I' });
            assert.ok(value.trim().length > 0 && value !== key, language + ':' + key + ' must be translated');
            assert.equal(placeholders(value), placeholders(conflictText('en', key, { n: 'N', label: 'L', basis: 'B', local: 'M', incoming: 'I' })),
                language + ':' + key + ' placeholders');
            assert.doesNotMatch(value, /[{}]/, language + ':' + key + ' unresolved placeholder');
        }
    }
});

test('language selection follows documentElement.lang with English fallback and RTL only for Arabic', () => {
    assert.equal(conflictLanguage('ru-RU'), 'ru');
    assert.equal(conflictLanguage('en-US'), 'en');
    assert.equal(conflictLanguage('pt-br'), 'pt-BR');
    assert.equal(conflictLanguage('pt'), 'pt-BR');
    assert.equal(conflictLanguage('zh_CN'), 'zh-CN');
    assert.equal(conflictLanguage('zh'), 'zh-CN');
    assert.equal(conflictLanguage('de-AT'), 'de');
    assert.equal(conflictLanguage('xx-YY'), 'en');
    assert.equal(conflictLanguage(''), 'en');
    assert.equal(isRtlLanguage('ar'), true);
    assert.equal(isRtlLanguage('ar-SA'), true);
    for (const code of ['ru', 'en', 'es', 'de', 'fr', 'pt-BR', 'zh-CN', 'ja', 'ko']) assert.equal(isRtlLanguage(code), false);
    assert.equal(conflictText('xx', 'unresolved', { n: 4 }), 'Unresolved: 4');
    assert.equal(conflictText('de', 'missingKey'), 'missingKey');
    assert.equal(conflictText('ru', 'unresolved', { n: 4 }), 'Нерешённых: 4');
    assert.equal(conflictText('ar', 'tabCount', { n: 2 }), 'تعارضات الاستيراد: 2');
    assert.equal(conflictsTabLabel(null, 'en'), 'Import conflicts');
    assert.equal(conflictsTabLabel(2, 'ru'), 'Конфликты импорта: 2');
});

test('line summary is short, handles CRLF and reports equality', () => {
    assert.deepEqual(textLines(null), []);
    assert.deepEqual(textLines('a\r\nb'), ['a', 'b']);
    const changed = changeSummary('one\ntwo\nthree', 'one\nTWO\nthree', 'one\ntwo\nthree\nfour');
    assert.equal(changed.basisLines, 3);
    assert.equal(changed.localLines, 3);
    assert.equal(changed.incomingLines, 4);
    assert.equal(changed.localVsBasis, 1);
    assert.equal(changed.incomingVsBasis, 1);
    assert.equal(changed.incomingVsLocal, 2);
    assert.equal(changed.sameLocalIncoming, false);
    const same = changeSummary('one', 'one', 'one');
    assert.equal(same.sameLocalIncoming, true);
    assert.equal(same.localSameAsBasis, true);
    assert.equal(same.incomingVsLocal, 0);
});

test('decision validation mirrors the server rules including chat title limits', () => {
    assert.equal(validateDecision('keep', { kind: 'message' }), null);
    assert.equal(validateDecision('accept', { kind: 'chat' }), null);
    assert.equal(validateDecision('merge', { kind: 'message', text: '' }), null);
    assert.equal(validateDecision('merge', { kind: 'chat', text: 'Title' }), null);
    assert.equal(validateDecision('merge', { kind: 'chat', text: 'x'.repeat(500) }), null);
    assert.equal(validateDecision('merge', { kind: 'chat', text: 'x'.repeat(501) }), 'invalidTitle');
    assert.equal(validateDecision('merge', { kind: 'chat', text: '   ' }), 'invalidTitle');
    assert.equal(validateDecision('merge', { kind: 'message', text: null }), 'missingText');
    assert.equal(validateDecision('overwrite', { kind: 'message' }), 'invalidAction');
    const entry = { version: 7, local: 'current' };
    assert.deepEqual(decisionFor('merge', entry, 'message', 'merged'), { action: 'merge', expectedVersion: 7, text: 'merged' });
    assert.deepEqual(decisionFor('merge', entry, 'message'), { action: 'merge', expectedVersion: 7, text: 'current' });
    assert.deepEqual(decisionFor('accept', entry, 'message'), { action: 'accept', expectedVersion: 7, text: null });
});

test('errors are classified conservatively without automatic retries', () => {
    assert.equal(classifyError(0, 'Failed to fetch'), 'network');
    assert.equal(classifyError(404, null), 'already');
    assert.equal(classifyError(409, 'Конфликт уже обработан.'), 'already');
    assert.equal(classifyError(409, 'This conflict was already resolved'), 'already');
    assert.equal(classifyError(409, 'Запись изменилась. Обнови сравнение.'), 'staleVersion');
    assert.equal(classifyError(409, 'The record changed. Refresh the comparison.'), 'staleVersion');
    assert.equal(classifyError(409, 'Появилась более новая версия источника.'), 'newerSource');
    assert.equal(classifyError(409, 'A newer source version arrived'), 'newerSource');
    assert.equal(classifyError(409, 'The archive could not complete this action in its current state.'), 'conflict');
    assert.equal(classifyError(400, 'Проверь текст решения.'), 'invalid');
    assert.equal(classifyError(400, 'Check the selected values and try again.'), 'invalid');
    assert.equal(classifyError(500, 'Internal error'), 'failed');
    assert.equal(errorStatusKey('staleVersion'), 'statusStaleVersion');
    assert.equal(errorStatusKey('already'), 'statusAlready');
    assert.equal(errorStatusKey('network'), 'statusNetwork');
    assert.equal(errorStatusKey('skippedIdentity'), 'statusSkippedIdentity');
    assert.equal(errorStatusKey('draftStale'), 'statusDraftStale');
    assert.equal(errorStatusKey('unknown-code'), 'statusFailed');
});

test('identity records only allow keeping the original; labels and status keys are human', () => {
    const identity = { id: 'c3', entity: 'identity', reason: 'identity' };
    const message = { id: 'c1', entity: 'message', reason: 'edit' };
    assert.equal(decisionAllowed('keep', identity), true);
    assert.equal(decisionAllowed('accept', identity), false);
    assert.equal(decisionAllowed('merge', identity), false);
    assert.equal(decisionAllowed('accept', message), true);
    assert.equal(statusKeyFor('keep', 'identity'), 'statusOkDismiss');
    assert.equal(statusKeyFor('keep', 'message'), 'statusOkKeep');
    assert.equal(statusKeyFor('accept', 'message'), 'statusOkAccept');
    assert.equal(statusKeyFor('merge', 'chat'), 'statusOkMerge');
    assert.equal(reasonKey('edit'), 'reasonEdit');
    assert.equal(reasonKey('unknown'), 'reasonUnknown');
    assert.equal(reasonHumanKey('identity'), 'humanIdentity');
    assert.equal(entityKey('profile'), 'entityProfile');
    assert.equal(entityKey('other'), 'entityUnknown');
    assert.equal(shortLabel({ source: 'ChatGPT', account: 'synthetic', preview: '  a\n b  ' }, 12), 'ChatGPT · synthetic · a b');
    assert.equal(shortLabel({ source: 'ChatGPT', account: 'synthetic', preview: 'x'.repeat(80) }, 12).length, 'ChatGPT · synthetic · '.length + 12);
});
