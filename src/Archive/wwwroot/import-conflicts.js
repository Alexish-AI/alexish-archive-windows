// Import conflict resolver UI. Decisions are sent only after an explicit
// confirmation, using the expectedVersion returned by the comparison request.
import { element as el, textButton } from './workspace-components.js';
import { conflictText, conflictsTabLabel, conflictLanguage, isRtlLanguage } from './import-conflicts-i18n.js';
import {
    reasonKey, reasonHumanKey, entityKey, changeSummary, validateDecision,
    classifyError, statusKeyFor, errorStatusKey, decisionAllowed, shortLabel
} from './import-conflicts-model.js';

const DRAFT_PREFIX = 'alexish.import-conflict.draft:';
const memoryDrafts = new Map();

function loadDraft(id) {
    try {
        const raw = globalThis.sessionStorage?.getItem(DRAFT_PREFIX + id);
        if (raw) {
            const parsed = JSON.parse(raw);
            if (parsed && typeof parsed.text === 'string' && Number.isInteger(parsed.version)) return parsed;
        }
    } catch { /* storage may be unavailable; use the in-memory copy */ }
    return memoryDrafts.get(id) || null;
}

function saveDraft(id, draft) {
    if (!draft) {
        memoryDrafts.delete(id);
        try { globalThis.sessionStorage?.removeItem(DRAFT_PREFIX + id); } catch { /* ignore */ }
        return;
    }
    memoryDrafts.set(id, draft);
    try { globalThis.sessionStorage?.setItem(DRAFT_PREFIX + id, JSON.stringify(draft)); } catch { /* ignore */ }
}

function toneFor(key) {
    if (key === 'statusPending') return 'pending';
    if (key.startsWith('statusOk')) return 'ok';
    if (key === 'statusAlready') return 'warn';
    return 'error';
}

function focusConfirm(root) {
    const button = root.querySelector('.conflict-confirm-yes');
    if (button) button.focus();
}

export async function renderConflictPanel(api, body, { onCount = () => {}, isCurrent = () => true } = {}) {
    const state = {
        conflicts: [], selected: new Set(), count: null, loading: true, error: false,
        view: 'list', busy: false, progress: null, confirm: null, plan: null, report: [],
        conflict: null, entry: null, loadingDetail: false, detailError: false,
        detailDone: false, detailStatusKey: null, detailStatusTone: null,
        mergeText: '', detailDraftStale: false, mergeEdited: false
    };
    const root = el('section', { class: 'conflict-center' });
    const currentText = (key, values) => conflictText(conflictLanguage(), key, values);

    function resultFor(conflict, key, statusCode) {
        return { id: conflict.id, label: shortLabel(conflict, 80), key, statusCode: statusCode || key, tone: toneFor(key) };
    }
    function rowResult(id) {
        return state.report.find(item => item.id === id) || null;
    }
    async function loadList({ quiet = false } = {}) {
        try {
            const items = await api('/import-conflicts');
            state.conflicts = Array.isArray(items) ? items : [];
            state.count = state.conflicts.length;
            state.loading = false;
            state.error = false;
            const ids = new Set(state.conflicts.map(item => item.id));
            for (const id of [...state.selected]) if (!ids.has(id)) state.selected.delete(id);
            onCount(state.count);
            return true;
        } catch {
            state.loading = false;
            if (!quiet) state.error = true;
            return false;
        }
    }

    function captureMergeText() {
        const area = root.querySelector('.conflict-merge-text');
        if (area && state.entry && state.conflict) {
            state.mergeText = area.value;
            if (state.mergeEdited) {
                saveDraft(state.conflict.id, { text: area.value, version: state.entry.version });
                state.detailDraftStale = false;
            }
        }
    }

    async function refineError(error, id, expectedVersion) {
        const code = classifyError(error?.status, error?.message);
        if (code === 'network' || code === 'failed' || code === 'invalid' || code === 'already') return code;
        if (code === 'staleVersion' || code === 'newerSource') return code;
        // The English server collapses unknown exceptions to a generic 409.
        // A read-only comparison tells us whether the record revision moved.
        try {
            const fresh = await api('/import-conflicts/' + id);
            if (fresh.version !== expectedVersion) return 'staleVersion';
            return code === 'conflict' ? 'conflict' : code;
        } catch (readError) {
            return readError?.status === 404 ? 'already' : code;
        }
    }

    function confirmBlock(t, plan) {
        const titleKey = plan.action === 'keep' ? 'confirmKeepTitle'
            : plan.action === 'accept' ? 'confirmAcceptTitle' : 'confirmMergeTitle';
        const bodyKey = plan.action === 'keep' ? 'confirmKeepBody'
            : plan.action === 'accept' ? 'confirmAcceptBody' : 'confirmMergeBody';
        const yes = textButton(plan.action === 'keep' ? t('confirmApply') : t('confirmOverwrite'), () => {
            if (plan.scope === 'detail') void confirmDetail();
            else void confirmPlan();
        });
        yes.classList.add('conflict-confirm-yes');
        yes.disabled = state.busy;
        const no = textButton(t('confirmCancel'), cancelConfirm);
        no.classList.add('conflict-confirm-no');
        no.disabled = state.busy;
        return el('div', { class: 'conflict-confirm', role: 'alertdialog', tabindex: '-1', 'aria-label': t(titleKey) },
            el('strong', {}, t(titleKey)),
            el('p', {}, t(bodyKey, { n: plan.count })),
            ...(plan.notices || []).map(key => el('p', { class: 'muted' }, t(key))),
            el('div', { class: 'conflict-confirm-actions' }, yes, no));
    }

    function reportBlock(t) {
        if (!state.report.length) return null;
        return el('section', { class: 'conflict-report', 'aria-live': 'polite' },
            el('h4', {}, t('resultTitle')),
            ...state.report.map(item => el('div', {
                class: 'conflict-result is-' + item.tone, 'data-id': item.id, 'data-key': item.key
            }, el('strong', {}, item.label), el('span', { class: 'conflict-result-text' }, t(item.key)))));
    }

    function conflictRow(t, conflict) {
        const result = rowResult(conflict.id);
        const box = el('input', {
            type: 'checkbox', class: 'conflict-select', 'data-id': conflict.id,
            'aria-label': t('selectOne', { label: shortLabel(conflict, 80) })
        });
        box.checked = state.selected.has(conflict.id);
        box.addEventListener('change', () => {
            if (box.checked) state.selected.add(conflict.id);
            else state.selected.delete(conflict.id);
            render();
        });
        const open = textButton(t('actionOpen'), () => { void openDetail(conflict); }, 'conflict-open');
        open.disabled = state.busy;
        const main = el('div', { class: 'conflict-row-main' },
            el('div', { class: 'conflict-row-title' },
                el('strong', {}, [conflict.source, conflict.account].filter(Boolean).join(' · ')),
                el('span', { class: 'conflict-badge' }, t(reasonKey(conflict.reason)))),
            el('p', { class: 'conflict-preview', dir: 'auto' }, conflict.preview || t('emptyText')));
        if (result) main.append(el('p', {
            class: 'conflict-row-status is-' + result.tone, 'data-key': result.key
        }, t(result.key)));
        return el('div', {
            class: 'conflict-row', 'data-id': conflict.id, 'data-reason': conflict.reason || ''
        }, box, main, open);
    }

    function buildList(t) {
        const nodes = [];
        if (state.error) {
            const retry = textButton(t('retry'), () => { void manualReload(); }, 'conflict-retry');
            nodes.push(el('div', { class: 'conflict-error', role: 'alert' },
                el('p', {}, t('loadError')), retry));
        }
        if (state.loading) {
            nodes.push(el('p', { class: 'muted conflict-loading' }, t('loading')));
            return nodes;
        }
        if (state.error) return nodes;
        if (!state.conflicts.length) {
            nodes.push(el('p', { class: 'conflict-empty' }, t('empty')));
            return nodes;
        }
        const allBox = el('input', { type: 'checkbox', class: 'conflict-select-all', 'aria-label': t('selectAll') });
        allBox.checked = state.conflicts.length > 0 && state.selected.size === state.conflicts.length;
        allBox.indeterminate = state.selected.size > 0 && state.selected.size < state.conflicts.length;
        allBox.disabled = state.busy;
        allBox.addEventListener('change', () => {
            if (allBox.checked) state.conflicts.forEach(item => state.selected.add(item.id));
            else state.selected.clear();
            render();
        });
        const clear = textButton(t('clearSelection'), () => { state.selected.clear(); render(); }, 'conflict-clear');
        clear.hidden = state.selected.size === 0;
        clear.disabled = state.busy;
        nodes.push(el('div', { class: 'conflict-toolbar' },
            el('label', { class: 'choice-line' }, allBox, t('selectAll')),
            el('span', { class: 'conflict-selected-count' }, t('selected', { n: state.selected.size })),
            clear));

        const disabled = state.busy || state.selected.size === 0;
        const keep = textButton(t('actionKeep'), () => { void beginBulk('keep'); }, 'conflict-bulk-keep');
        keep.disabled = disabled;
        const accept = textButton(t('actionAccept'), () => { void beginBulk('accept'); }, 'conflict-bulk-accept');
        accept.disabled = disabled;
        const merge = textButton(t('actionMerge'), () => { void beginBulk('merge'); }, 'conflict-bulk-merge');
        merge.disabled = disabled;
        nodes.push(el('div', { class: 'conflict-bulk' }, el('span', { class: 'muted' }, t('bulkHint')), el('div', { class: 'conflict-actions' }, keep, accept, merge)));
        if (state.progress) nodes.push(el('p', { class: 'conflict-progress', role: 'status' }, t(state.progress)));
        if (state.confirm?.scope === 'bulk' && state.plan) nodes.push(confirmBlock(t, state.plan));
        const report = reportBlock(t);
        if (report) nodes.push(report);
        for (const conflict of state.conflicts) nodes.push(conflictRow(t, conflict));
        return nodes;
    }

    function comparePanel(t, label, value, hint, className) {
        const text = value === null || value === undefined || value === '' ? t('emptyText') : String(value);
        return el('section', { class: 'conflict-panel ' + className },
            el('h4', {}, label),
            el('p', { class: 'muted conflict-panel-hint' }, hint),
            el('div', { class: 'conflict-text', dir: 'auto', tabindex: '0', role: 'group', 'aria-label': label }, text));
    }

    function summaryBlock(t, entry) {
        const summary = changeSummary(entry.basis, entry.local, entry.incoming);
        const lines = [t('summaryLengths', { basis: summary.basisLines, local: summary.localLines, incoming: summary.incomingLines })];
        lines.push(summary.sameLocalIncoming ? t('summarySame') : t('summaryDifferent', { n: summary.incomingVsLocal }));
        lines.push(summary.localSameAsBasis ? t('summaryLocalSame') : t('summaryLocalChanged', { n: summary.localVsBasis }));
        lines.push(summary.incomingSameAsBasis ? t('summaryIncomingSame') : t('summaryIncomingChanged', { n: summary.incomingVsBasis }));
        return el('section', { class: 'conflict-summary' }, el('h4', {}, t('summaryTitle')),
            el('ul', {}, ...lines.map(value => el('li', {}, value))));
    }

    function technicalBlock(t, conflict, entry) {
        const pair = (name, value) => [el('dt', {}, name), el('dd', {}, value)];
        const link = el('a', {
            href: '/api/source-files/' + encodeURIComponent(conflict.file), download: '',
            class: 'conflict-download'
        }, t('downloadOriginal'));
        return el('details', { class: 'conflict-technical' },
            el('summary', {}, t('technical')),
            el('dl', { class: 'conflict-technical-list' },
                ...pair(t('technicalId'), String(conflict.id)),
                ...pair(t('technicalEntity'), t(entityKey(conflict.entity)) + ' (' + conflict.entity + ')'),
                ...pair(t('technicalReason'), t(reasonKey(conflict.reason)) + ' (' + conflict.reason + ')'),
                ...pair(t('technicalSource'), [conflict.source, conflict.account].filter(Boolean).join(' · ')),
                ...pair(t('technicalVersion'), String(entry?.version ?? '—')),
                ...pair(t('technicalFile'), link)));
    }

    function buildDetail(t) {
        const nodes = [];
        const conflict = state.conflict;
        const entry = state.entry;
        const label = [conflict?.source, conflict?.account].filter(Boolean).join(' · ');
        nodes.push(el('div', { class: 'conflict-detail-head' },
            el('h3', {}, t('detailTitle')),
            textButton(t(state.detailDone ? 'backToList' : 'defer'), deferDetail, 'conflict-defer')));
        if (conflict) nodes.push(el('p', { class: 'muted conflict-detail-meta' },
            [label, t(reasonKey(conflict.reason))].filter(Boolean).join(' · ')));
        if (state.loadingDetail) {
            nodes.push(el('p', { class: 'muted conflict-loading' }, t('loading')));
            return nodes;
        }
        if (state.detailError) {
            const retry = textButton(t('retry'), () => { if (conflict && !state.busy) void openDetail(conflict); }, 'conflict-detail-retry');
            retry.disabled = state.busy;
            nodes.push(el('div', { class: 'conflict-error', role: 'alert' },
                el('p', {}, t('loadDetailError')), retry));
            return nodes;
        }
        if (conflict) nodes.push(el('p', { class: 'conflict-human' }, t(reasonHumanKey(conflict.reason))));
        if (entry && conflict) {
            if (conflict.entity === 'identity') {
                nodes.push(el('section', { class: 'conflict-panel conflict-identity' },
                    el('h4', {}, t('identityIncoming')),
                    el('div', { class: 'conflict-text', dir: 'auto' }, entry.incoming || t('emptyText'))));
                nodes.push(el('p', { class: 'muted' }, t('keepIdentityNote')));
            } else {
                nodes.push(summaryBlock(t, entry));
                nodes.push(el('div', { class: 'conflict-compare' },
                    comparePanel(t, t('labelBasis'), entry.basis, t('basisHint'), 'conflict-basis'),
                    comparePanel(t, t('labelLocal'), entry.local, t('localHint'), 'conflict-local'),
                    comparePanel(t, t('labelIncoming'), entry.incoming, t('incomingHint'), 'conflict-incoming')));
                if (state.detailDraftStale) nodes.push(el('p', { class: 'conflict-warning', role: 'status' }, t('detailDraftStale')));
                const area = el('textarea', {
                    class: 'conflict-merge-text', dir: 'auto', rows: '6', 'aria-label': t('labelResult'), spellcheck: 'false'
                });
                area.value = state.mergeText;
                area.disabled = state.busy || state.detailDone;
                area.addEventListener('input', () => {
                    state.mergeText = area.value;
                    state.mergeEdited = true;
                    if (state.entry && state.conflict) {
                        saveDraft(state.conflict.id, { text: area.value, version: state.entry.version });
                        state.detailDraftStale = false;
                    }
                });
                nodes.push(el('label', { class: 'conflict-merge-label' }, t('labelResult'), area,
                    el('span', { class: 'muted' }, t('mergeHint'))));
            }
            nodes.push(technicalBlock(t, conflict, entry));
        }
        if (state.detailProgress) nodes.push(el('p', { class: 'conflict-progress', role: 'status' }, t('statusPending')));
        if (state.detailStatusKey) nodes.push(el('p', {
            class: 'conflict-detail-status is-' + (state.detailStatusTone || 'warn'),
            role: state.detailStatusTone === 'error' ? 'alert' : 'status',
            'data-key': state.detailStatusKey
        }, t(state.detailStatusKey)));
        if (state.confirm?.scope === 'detail' && state.plan) nodes.push(confirmBlock(t, state.plan));
        if (entry && conflict && !state.detailDone) {
            const disabled = state.busy;
            const actions = [];
            if (conflict.entity === 'identity') {
                const dismiss = textButton(t('actionDismiss'), () => beginDetail('keep'), 'conflict-detail-keep');
                dismiss.disabled = disabled;
                actions.push(dismiss);
            } else {
                const keep = textButton(t('actionKeep'), () => beginDetail('keep'), 'conflict-detail-keep');
                const accept = textButton(t('actionAccept'), () => beginDetail('accept'), 'conflict-detail-accept');
                const merge = textButton(t('actionMerge'), () => beginDetail('merge'), 'conflict-detail-merge');
                for (const button of [keep, accept, merge]) button.disabled = disabled;
                actions.push(keep, accept, merge);
            }
            nodes.push(el('div', { class: 'conflict-actions conflict-detail-actions' }, ...actions));
        }
        if (state.detailDone && !state.detailStatusKey) nodes.push(el('p', { class: 'conflict-detail-status' }, ''));
        return nodes;
    }

    function render() {
        if (!isCurrent()) return;
        const lang = conflictLanguage();
        const t = (key, values) => conflictText(lang, key, values);
        root.lang = lang;
        root.dir = isRtlLanguage(lang) ? 'rtl' : 'ltr';
        root.dataset.language = lang;
        root.classList.toggle('is-rtl', isRtlLanguage(lang));
        if (state.view === 'detail') {
            root.replaceChildren(...buildDetail(t));
            return;
        }
        const refresh = textButton(t('refresh'), () => { void manualReload(); }, 'conflict-refresh');
        refresh.disabled = state.busy || state.loading;
        const header = el('div', { class: 'conflict-head' },
            el('h3', {}, t('title')),
            el('p', { class: 'conflict-counter', role: 'status', 'aria-live': 'polite' },
                t('unresolved', { n: state.count ?? '…' })),
            refresh);
        root.replaceChildren(header, el('p', { class: 'muted conflict-intro' }, t('intro')), ...buildList(t));
    }

    async function manualReload() {
        if (state.busy) return;
        state.error = false;
        state.loading = state.conflicts.length === 0;
        render();
        await loadList();
        if (isCurrent()) render();
    }

    function cancelConfirm() {
        if (state.busy) return;
        state.confirm = null;
        state.plan = null;
        render();
    }

    async function openDetail(conflict) {
        if (state.busy) return;
        state.view = 'detail';
        state.conflict = conflict;
        state.entry = null;
        state.loadingDetail = true;
        state.detailError = false;
        state.detailDone = false;
        state.detailStatusKey = null;
        state.detailStatusTone = null;
        state.detailDraftStale = false;
        state.confirm = null;
        state.plan = null;
        state.detailProgress = null;
        state.mergeText = '';
        state.mergeEdited = false;
        render();
        try {
            const entry = await api('/import-conflicts/' + conflict.id);
            if (!isCurrent()) return;
            state.entry = entry;
            const draft = loadDraft(conflict.id);
            state.mergeText = draft ? draft.text : (entry.local ?? '');
            state.detailDraftStale = Boolean(draft && draft.version !== entry.version);
            state.mergeEdited = false;
            state.loadingDetail = false;
            render();
        } catch (error) {
            if (!isCurrent()) return;
            state.loadingDetail = false;
            if (error?.status === 404) {
                state.detailDone = true;
                state.detailStatusKey = 'alreadyDetail';
                state.detailStatusTone = 'warn';
                await loadList({ quiet: true });
            } else {
                state.detailError = true;
            }
            if (isCurrent()) render();
        }
    }

    function deferDetail() {
        if (state.busy) return;
        captureMergeText();
        state.view = 'list';
        state.conflict = null;
        state.entry = null;
        state.loadingDetail = false;
        state.detailError = false;
        state.detailDone = false;
        state.detailStatusKey = null;
        state.detailStatusTone = null;
        state.detailDraftStale = false;
        state.detailProgress = null;
        state.confirm = null;
        state.plan = null;
        state.mergeText = '';
        state.mergeEdited = false;
        render();
    }

    function beginDetail(action) {
        if (state.busy || !state.entry || !state.conflict || !decisionAllowed(action, state.conflict)) return;
        if (action === 'merge') {
            captureMergeText();
            const invalid = validateDecision('merge', { kind: state.conflict.entity, text: state.mergeText });
            if (invalid) {
                state.detailStatusKey = 'statusInvalid';
                state.detailStatusTone = 'error';
                state.confirm = null;
                state.plan = null;
                render();
                return;
            }
        }
        state.detailStatusKey = null;
        state.detailStatusTone = null;
        state.plan = { scope: 'detail', action, count: 1, notices: [] };
        state.confirm = { scope: 'detail' };
        render();
        focusConfirm(root);
    }

    async function confirmDetail() {
        const plan = state.plan;
        if (state.busy || !plan || plan.scope !== 'detail' || !state.entry || !state.conflict) return;
        const conflict = state.conflict;
        const entry = state.entry;
        if (plan.action === 'merge') captureMergeText();
        state.confirm = null;
        state.plan = null;
        state.busy = true;
        state.detailProgress = 'pending';
        state.detailStatusKey = null;
        render();
        const decision = plan.action === 'merge'
            ? { action: 'merge', expectedVersion: entry.version, text: state.mergeText }
            : { action: plan.action, expectedVersion: conflict.entity === 'identity' ? 0 : entry.version, text: null };
        try {
            await api('/import-conflicts/' + conflict.id, decision);
            state.busy = false;
            state.detailProgress = null;
            state.detailDone = true;
            state.detailStatusKey = statusKeyFor(plan.action, conflict.entity);
            state.detailStatusTone = 'ok';
            if (plan.action === 'merge') saveDraft(conflict.id, null);
            await loadList({ quiet: true });
            globalThis.dispatchEvent(new CustomEvent('archive-conflicts-changed', { detail: { resolved: 1 } }));
            if (isCurrent()) render();
        } catch (error) {
            const code = await refineError(error, conflict.id, decision.expectedVersion);
            state.busy = false;
            state.detailProgress = null;
            if (code === 'staleVersion' || code === 'conflict') {
                try {
                    const fresh = await api('/import-conflicts/' + conflict.id);
                    if (!isCurrent()) return;
                    state.entry = fresh;
                    state.detailStatusKey = 'staleRefreshed';
                    state.detailStatusTone = 'warn';
                    const draft = loadDraft(conflict.id);
                    state.detailDraftStale = Boolean(draft && draft.version !== fresh.version);
                    // Keep a typed merge draft, but never keep an old implicit
                    // "current text" after the record itself has changed.
                    if (!draft) state.mergeText = fresh.local ?? '';
                    state.mergeEdited = false;
                } catch (readError) {
                    if (readError?.status === 404) {
                        state.entry = null;
                        state.detailDone = true;
                        state.detailStatusKey = 'alreadyDetail';
                        state.detailStatusTone = 'warn';
                        await loadList({ quiet: true });
                    } else {
                        state.detailStatusKey = errorStatusKey(code);
                        state.detailStatusTone = 'error';
                    }
                }
            } else if (code === 'already') {
                state.entry = null;
                state.detailDone = true;
                state.detailStatusKey = 'alreadyDetail';
                state.detailStatusTone = 'warn';
                await loadList({ quiet: true });
            } else {
                state.detailStatusKey = errorStatusKey(code);
                state.detailStatusTone = code === 'invalid' ? 'warn' : 'error';
            }
            if (isCurrent()) render();
        }
    }

    async function beginBulk(action) {
        if (state.busy || state.loading || !state.selected.size) return;
        const targets = state.conflicts.filter(item => state.selected.has(item.id));
        if (!targets.length) return;
        state.busy = true;
        state.confirm = null;
        state.plan = null;
        state.report = [];
        state.progress = 'preparing';
        render();
        const outcomes = [], prepared = [];
        const lang = conflictLanguage();
        for (const conflict of targets) {
            if (conflict.entity === 'identity' && action !== 'keep') {
                outcomes.push(resultFor(conflict, 'statusSkippedIdentity', 'skippedIdentity'));
                continue;
            }
            try {
                const entry = await api('/import-conflicts/' + conflict.id);
                if (action === 'merge') {
                    const draft = loadDraft(conflict.id);
                    if (draft && draft.version !== entry.version) {
                        outcomes.push(resultFor(conflict, 'statusDraftStale', 'draftStale'));
                        continue;
                    }
                }
                prepared.push({ conflict, entry, label: shortLabel(conflict, 80) });
            } catch (error) {
                const code = classifyError(error?.status, error?.message);
                outcomes.push(resultFor(conflict, errorStatusKey(code), code));
            }
        }
        state.busy = false;
        state.progress = null;
        const notices = [];
        if (outcomes.some(item => item.statusCode === 'skippedIdentity')) notices.push('confirmMixed');
        if (outcomes.some(item => item.statusCode === 'draftStale')) notices.push('confirmDraftStale');
        if (!prepared.length) {
            state.report = outcomes;
            state.confirm = null;
            state.plan = null;
            await loadList({ quiet: true });
            state.report = outcomes;
            globalThis.dispatchEvent(new CustomEvent('archive-conflicts-changed', { detail: { resolved: 0 } }));
            if (isCurrent()) render();
            return;
        }
        state.plan = { scope: 'bulk', action, prepared, outcomes, notices, count: prepared.length };
        state.confirm = { scope: 'bulk' };
        render();
        focusConfirm(root);
    }

    async function confirmPlan() {
        const plan = state.plan;
        if (state.busy || !plan || plan.scope !== 'bulk') return;
        state.confirm = null;
        state.plan = null;
        state.busy = true;
        state.progress = 'applying';
        const report = [...plan.outcomes];
        state.report = report;
        render();
        for (const item of plan.prepared) {
            const pending = {
                id: item.conflict.id, label: item.label, key: 'statusPending', statusCode: 'pending', tone: 'pending'
            };
            report.push(pending);
            state.report = report;
            if (isCurrent()) render();
            let decision;
            if (plan.action === 'merge') {
                const draft = loadDraft(item.conflict.id);
                let text;
                if (draft && draft.version === item.entry.version) text = draft.text;
                else if (draft) {
                    Object.assign(pending, { key: 'statusDraftStale', statusCode: 'draftStale', tone: 'error' });
                    continue;
                } else text = item.entry.local ?? '';
                const invalid = validateDecision('merge', { kind: item.conflict.entity, text });
                if (invalid) {
                    Object.assign(pending, { key: 'statusInvalid', statusCode: 'invalid', tone: 'error' });
                    continue;
                }
                decision = { action: 'merge', expectedVersion: item.entry.version, text };
            } else {
                decision = { action: plan.action, expectedVersion: item.conflict.entity === 'identity' ? 0 : item.entry.version, text: null };
            }
            try {
                await api('/import-conflicts/' + item.conflict.id, decision);
                Object.assign(pending, {
                    key: statusKeyFor(plan.action, item.conflict.entity), statusCode: 'ok', tone: 'ok'
                });
                if (plan.action === 'merge') saveDraft(item.conflict.id, null);
            } catch (error) {
                const code = await refineError(error, item.conflict.id, decision.expectedVersion);
                Object.assign(pending, {
                    key: errorStatusKey(code), statusCode: code, tone: code === 'already' ? 'warn' : 'error'
                });
            }
            if (isCurrent()) render();
        }
        state.busy = false;
        state.progress = null;
        await loadList({ quiet: true });
        state.report = report;
        globalThis.dispatchEvent(new CustomEvent('archive-conflicts-changed', {
            detail: { resolved: report.filter(item => item.tone === 'ok').length }
        }));
        if (isCurrent()) render();
    }

    if (!isCurrent()) return { refresh: async () => {} };
    body.replaceChildren(root);
    render();
    await loadList();
    if (!isCurrent()) return { refresh: async () => {} };
    render();
    return {
        refresh: async () => {
            if (!isCurrent() || state.view !== 'list' || state.busy || state.loading || state.confirm || state.progress) return;
            if (root.contains(document.activeElement)) return;
            const ok = await loadList({ quiet: true });
            if (ok && isCurrent()) render();
        }
    };
}

// Button in Settings -> Import and collection. The count is re-read whenever
// the settings section opens, an import finishes, or a conflict is resolved.
export function createConflictEntry(api, onClick) {
    let count = null, busy = false, queued = false;
    const node = textButton(conflictText(null, 'tab'), onClick, 'conflicts-entry');
    function paint() {
        const label = conflictsTabLabel(count, document.documentElement.lang);
        node.textContent = label;
        node.setAttribute('aria-label', label);
        if (count === null) delete node.dataset.count;
        else node.dataset.count = String(count);
    }
    async function refresh() {
        if (busy) { queued = true; return; }
        busy = true;
        try {
            do {
                queued = false;
                try {
                    const items = await api('/import-conflicts');
                    count = Array.isArray(items) ? items.length : 0;
                } catch {
                    count = null;
                }
                paint();
            } while (queued);
        } finally { busy = false; }
    }
    globalThis.addEventListener('archive-conflicts-changed', () => { void refresh(); });
    globalThis.addEventListener('archive-import-finished', () => { void refresh(); });
    refresh();
    return { node, refresh };
}
