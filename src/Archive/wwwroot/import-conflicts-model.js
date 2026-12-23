// Pure decision/comparison rules for the import conflict resolver. No DOM,
// network or storage access here, so the same rules are checked under Node.

export const CONFLICT_ACTIONS = ['keep', 'accept', 'merge'];

export function reasonKey(reason) {
    return ({ edit: 'reasonEdit', order: 'reasonOrder', identity: 'reasonIdentity', archived: 'reasonArchived' })[reason] || 'reasonUnknown';
}

export function reasonHumanKey(reason) {
    return ({ edit: 'humanEdit', order: 'humanOrder', identity: 'humanIdentity', archived: 'humanArchived' })[reason] || 'humanUnknown';
}

export function entityKey(entity) {
    return ({ chat: 'entityChat', message: 'entityMessage', profile: 'entityProfile', identity: 'entityIdentity' })[entity] || 'entityUnknown';
}

export function textLines(value) {
    if (value === null || value === undefined) return [];
    return String(value).replace(/\r\n?/g, '\n').split('\n');
}

function differingLines(left, right) {
    const count = Math.max(left.length, right.length);
    let changed = 0;
    for (let index = 0; index < count; index++) {
        if ((left[index] ?? null) !== (right[index] ?? null)) changed++;
    }
    return changed;
}

// A compact, human-facing summary rather than a raw text diff. It counts how
// many positions differ from the previous common version and from each other.
export function changeSummary(basis, local, incoming) {
    const b = textLines(basis), l = textLines(local), i = textLines(incoming);
    return {
        basisLines: b.length,
        localLines: l.length,
        incomingLines: i.length,
        localVsBasis: differingLines(b, l),
        incomingVsBasis: differingLines(b, i),
        incomingVsLocal: differingLines(l, i),
        sameLocalIncoming: String(local ?? '') === String(incoming ?? ''),
        localSameAsBasis: String(local ?? '') === String(basis ?? ''),
        incomingSameAsBasis: String(incoming ?? '') === String(basis ?? '')
    };
}

// Mirrors ImportMerge.Resolve's validation before a request is sent.
export function validateDecision(action, { kind, text } = {}) {
    if (!CONFLICT_ACTIONS.includes(action)) return 'invalidAction';
    if (action !== 'merge') return null;
    if (typeof text !== 'string') return 'missingText';
    if (kind === 'chat' && (text.trim().length === 0 || text.length > 500)) return 'invalidTitle';
    return null;
}

export function decisionFor(action, entry, kind, draftText) {
    return {
        action,
        expectedVersion: entry.version,
        text: action === 'merge' ? draftText ?? entry.local ?? '' : null
    };
}

// Maps HTTP failures to local status keys. The Russian server messages are
// precise; the English server intentionally collapses unknown exceptions to a
// generic fallback, so the caller may refine generic conflicts with a fresh
// read-only comparison request.
export function classifyError(status, message) {
    const text = String(message || '').toLowerCase();
    if (!status) return 'network';
    if (status === 404 || /уже обработан|already (?:resolved|handled|processed)/.test(text)) return 'already';
    if (/появилась более новая версия источника|newer (?:source|version of the source)/.test(text)) return 'newerSource';
    if (/запись изменилась|обнови сравнение|record (?:has )?changed|refresh the comparison|comparison is out of date/.test(text)) return 'staleVersion';
    if (status === 400 || /проверь текст|неверное решение|check the (?:selected )?(?:text|values)|invalid|unsupported action/.test(text)) return 'invalid';
    if (status === 409) return 'conflict';
    return 'failed';
}

export function statusKeyFor(action, entity) {
    if (entity === 'identity' || action === 'keep') return entity === 'identity' ? 'statusOkDismiss' : 'statusOkKeep';
    return action === 'accept' ? 'statusOkAccept' : 'statusOkMerge';
}

export function errorStatusKey(code) {
    return ({
        already: 'statusAlready',
        staleVersion: 'statusStaleVersion',
        newerSource: 'statusNewerSource',
        invalid: 'statusInvalid',
        conflict: 'statusConflict',
        network: 'statusNetwork',
        failed: 'statusFailed',
        skippedIdentity: 'statusSkippedIdentity',
        draftStale: 'statusDraftStale',
        invalidTitle: 'statusInvalid'
    })[code] || 'statusFailed';
}

export function decisionAllowed(action, conflict) {
    if (!conflict) return false;
    if (!CONFLICT_ACTIONS.includes(action)) return false;
    return !(conflict.entity === 'identity' && action !== 'keep');
}

export function shortLabel(conflict, limit = 60) {
    const preview = String(conflict?.preview || '').replace(/\s+/g, ' ').trim();
    const clipped = preview.length > limit ? preview.slice(0, limit - 1) + '…' : preview;
    return [conflict?.source, conflict?.account, clipped].filter(Boolean).join(' · ');
}
