import { dateText, element as el, textButton } from './workspace-components.js';
import { strings as t } from './workspace-strings.js';
import { errorText, tr } from './workspace-imports.js';
import { operationText } from './operations-i18n.js';
import { catalogFor } from './locales/index.js';

const setText = (node, value) => { if (node.textContent !== value) node.textContent = value; };
// A selection may start in one list and end in another (for example an active
// problem and a history entry). Check both endpoints and the whole range before
// touching any node, otherwise a text node at either end could be replaced.
const selectionTouches = node => {
    const selection = window.getSelection();
    if (!selection || selection.isCollapsed || selection.rangeCount === 0) return false;
    if (selection.anchorNode && node.contains(selection.anchorNode)) return true;
    if (selection.focusNode && node.contains(selection.focusNode)) return true;
    for (let index = 0; index < selection.rangeCount; index++) {
        try { if (selection.getRangeAt(index).intersectsNode(node)) return true; } catch { /* detached range */ }
    }
    return false;
};

// Health event keys map to a stable fallback id and a settings route. The
// text itself lives in every locale catalog under journalFallback.<id>, so
// missing translations fall back to English instead of the Russian wording.
const fallbackSpecs = {
    setup: ['setup', 'general'],
    backup: ['backup', 'backup'], 'backup-sftp': ['backupSftp', 'backup'], 'backup-retention': ['backup', 'backup'],
    'backup-integrity': ['backup', 'backup'], 'backup-sftp-retention': ['backupSftp', 'backup'],
    'verify-files': ['verifyFiles', 'storage'], integrity: ['integrity', 'storage'],
    'attachment-coverage': ['attachments', 'storage'], 'agent-lan': ['connection', 'connections'],
    pairing: ['connection', 'connections'], journal: ['journal', 'journal'], request: ['request', 'journal'],
    database: ['database', 'journal'], 'import:queue': ['importQueue', 'imports'], worker: ['worker', 'tasks'],
    codex: ['codex', 'imports'], 'codex-root': ['codex', 'imports'], 'codex-profiles': ['codex', 'imports'],
    'codex-images': ['codex', 'imports'], restore: ['restore', 'backup'], 'storage-move': ['storageMove', 'storage'],
    'model-job': ['modelJob', 'tasks']
};
function fallbackSpec(key) {
    if (fallbackSpecs[key]) return fallbackSpecs[key];
    const prefix = (key || '').split(/[.:-]/)[0];
    if (prefix === 'backup') return ['backup', 'backup'];
    if (prefix === 'import' || key === 'import:queue') return ['import', 'imports'];
    if (prefix === 'source') return ['source', 'imports'];
    if (prefix === 'integrity') return ['integrity', 'storage'];
    if (prefix === 'codex') return ['codex', 'imports'];
    if (prefix === 'model-job') return ['modelJob', 'tasks'];
    return ['generic', 'journal'];
}
const hasCyrillic = text => /[\u0400-\u04ff]/u.test(text || '');

export function createJournal({ api, guard, openImport, openItem, openRoute, preferences, persist }) {
    const labels = operationText();
    const fallbackFor = key => {
        const [id, route] = fallbackSpec(key);
        const fallback = catalogFor(document.documentElement.lang || 'ru').journalFallback;
        const texts = fallback?.[id] || fallback?.generic || ['', ''];
        return [texts[0] || '', texts[1] || '', route];
    };
    // The server stores health cause/action texts in Russian. For the Russian
    // interface keep them as before; for every other language use the
    // localized catalog fallback unless the server sent text in that language.
    const localizedServerText = (value, fallback) =>
        value && (document.documentElement.lang === 'ru' || !hasCyrillic(value)) ? value : fallback;
    const MIN_WIDTH = 280, MAX_WIDTH = 2000, MIN_CONTENT = 320;
    const state = { width: 360, collapsed: false, ...(preferences['settings.journal'] || {}) };
    state.width = Math.max(MIN_WIDTH, Math.min(MAX_WIDTH, Number(state.width) || 360));
    state.collapsed = !!state.collapsed;
    const filter = el('select', { class: 'journal-filter', 'aria-label': labels.journalFilters },
        el('option', { value: 'all' }, labels.filterAll),
        el('option', { value: 'important' }, labels.filterImportant),
        el('option', { value: 'critical' }, labels.filterCritical));
    const activeList = el('div', { class: 'journal-list active-problems' });
    const historyList = el('div', { class: 'journal-list history-list' });
    const activeEmpty = el('p', { class: 'muted' }, labels.noActiveProblems);
    const historyEmpty = el('p', { class: 'muted' }, labels.noHistory);
    const activeTitle = el('h3', {}, labels.activeProblems);
    const historyTitle = el('h3', {}, labels.history);
    const body = el('div', { class: 'journal-body' }, activeTitle, activeEmpty, activeList, historyTitle, historyEmpty, historyList);
    const filterLabel = el('span', { class: 'muted journal-filter-label' }, labels.journalFilters);
    const refreshButton = textButton(labels.refresh, guard(() => load()));
    const copyButton = textButton(labels.copyJournal, guard(async () => { await copyText(); }));
    const saveButton = textButton(labels.saveJournal, guard(async () => { await saveText(); }));
    const controls = el('div', { class: 'journal-controls' }, filterLabel, filter, refreshButton, copyButton, saveButton);
    const collapse = el('button', { type: 'button', class: 'icon-button journal-collapse', 'aria-expanded': 'true' });
    const header = el('div', { class: 'journal-heading' }, el('h2', {}, labels.journal), collapse);
    const resizer = el('div', { class: 'journal-resizer', role: 'separator', 'aria-orientation': 'vertical',
        'aria-label': labels.journalResize, tabindex: '0' });
    const node = el('aside', { class: 'settings-journal', 'aria-label': labels.journal }, resizer, header, controls, body);
    const issueNodes = new Map();
    const historyNodes = new Map();
    let active = [], entries = [], loaded = false, loadedFilter = null;
    let activeSignature = '', historySignature = '';
    let requestSeq = 0, pendingRequest = null, pollTimer = null, renderPending = false;

    const component = key => labels.components[(key || '').split(':')[0]] || t.diagnosticComponents[(key || '').split(':')[0]] || labels.event;
    const isRtl = () => document.documentElement.dir === 'rtl';
    const severity = value => value === 'red' ? 'critical' : value === 'yellow' ? 'important' : value === 'resolved' ? 'resolved' : 'info';
    const severityLabel = value => labels.severity[value] || labels.severity.info;
    const date = value => value ? dateText(value) : '—';
    const stateLabel = value => ({ queued: t.waitingImport, running: t.importContinues, done: t.importDone,
        failed: t.importFailed, partial: t.importPartial, cancelled: tr('cancelled'), handling: tr('handling') })[value] || tr(value || '');
    const importDetail = item => {
        const progress = item.data?.progress || {};
        return [
            item.data?.state ? stateLabel(item.data.state) : '',
            item.data?.automatic === false ? t.journalManual : t.journalAutomatic,
            progress.Chats !== undefined ? t.importChats(progress.Chats) : '',
            progress.Added ? tr('added') + ' ' + progress.Added : '', progress.Updated ? tr('updated') + ' ' + progress.Updated : '',
            progress.Skipped ? tr('skipped') + ' ' + progress.Skipped : '', progress.Conflicts ? tr('conflicts') + ' ' + progress.Conflicts : '',
            progress.FilesMissing ? tr('missing') + ' ' + progress.FilesMissing : '', item.detail ? errorText(item.detail) : ''
        ].filter(Boolean).join(' · ');
    };
    const titleOf = item => {
        if (item.kind === 'health') return severity(item.severity) === 'resolved' ? labels.severity.resolved + ' · ' + component(item.data?.key) : item.title;
        if (item.kind === 'action') return labels.actionNames[item.data?.action] || item.title;
        if (item.kind === 'conflict') return labels.journalKinds.conflict;
        if (item.kind === 'import') return item.title;
        return item.title || labels.event;
    };
    const detailsOf = item => {
        if (item.kind === 'health') return item.severity === 'resolved' ? '' : component(item.data?.key);
        if (item.kind === 'action') return item.data?.action || '';
        if (item.kind === 'conflict') return tr(item.data?.reason || '');
        if (item.kind === 'import') return importDetail(item);
        return item.detail || '';
    };
    const targetOf = item => {
        const action = item.data?.action;
        const entity = ['hide-chat', 'restore-chat', 'rename-chat', 'chat-access'].includes(action) ? 'chat'
            : ['edit-profile', 'profile-access'].includes(action) ? 'memory'
                : action === 'edit-message' ? 'message' : null;
        return entity && item.target ? { id: item.target, entity } : null;
    };
    const settingsRoutes = new Set(['general', 'appearance', 'storage', 'imports', 'backup', 'models', 'connections', 'categories', 'tasks', 'about', 'journal']);
    const routeOf = item => {
        if (item.kind !== 'health') return item.route || null;
        const mapped = fallbackFor(item.data?.key)[2];
        // The key is authoritative for health events, including records saved
        // before settings were split into the ten current sections. Old
        // persisted routes such as "general" or "maintenance" must not send a
        // backup, Codex, SFTP or LAN problem to the wrong page.
        if (mapped !== 'journal') return mapped;
        if (item.route === 'maintenance') return 'tasks';
        return settingsRoutes.has(item.route) ? item.route : mapped;
    };
    const causeOf = item => item.kind === 'health'
        ? localizedServerText(item.cause, fallbackFor(item.data?.key)[0]) : (item.cause || '');
    const actionOf = item => item.kind === 'health'
        ? localizedServerText(item.action, fallbackFor(item.data?.key)[1]) : (item.action || '');
    const line = (label, value) => value ? el('p', { class: 'journal-line' }, el('span', { class: 'muted' }, label + ': '), value) : null;

    function makeIssueNode() {
        const entry = {
            node: el('article', { class: 'journal-entry health-entry' }), signature: '',
            kind: el('span', { class: 'journal-kind' }), badge: el('span', { class: 'journal-severity' }),
            time: el('span', { class: 'journal-time muted' }), count: el('span', { class: 'journal-repeat muted' }),
            title: el('strong', {}), text: el('p', { class: 'journal-description' }),
            cause: el('p', { class: 'journal-line journal-cause' }), action: el('p', { class: 'journal-line journal-action' }),
            original: el('details', { class: 'journal-original' }, el('summary', {}, t.originalRecord)),
            originalText: el('p', { class: 'journal-original-text', dir: 'auto' }),
            go: textButton(labels.goToSection, () => { if (entry.node._route) openRoute(entry.node._route); }, 'journal-go')
        };
        entry.original.append(entry.originalText);
        entry.node.append(el('div', { class: 'journal-meta' }, entry.kind, entry.badge, entry.time, entry.count),
            entry.title, entry.text, entry.cause, entry.action, entry.original, entry.go);
        return entry;
    }
    function applyIssue(entry, issue) {
        entry.node.dataset.journalId = 'issue:' + issue.key;
        entry.node.dataset.key = issue.key;
        const signature = JSON.stringify(issue);
        if (signature === entry.signature) return;
        entry.signature = signature;
        entry.kind.textContent = labels.journalKinds.health;
        entry.badge.textContent = severityLabel(severity(issue.severity));
        entry.badge.className = 'journal-severity ' + severity(issue.severity);
        setText(entry.time, date(issue.lastSeen || issue.since));
        setText(entry.count, issue.count > 1 ? labels.repeatCount(issue.count) : '');
        setText(entry.title, component(issue.key));
        // Standard health events store their description in Russian. Other
        // interface languages show the localized fallback as the main
        // description and keep the server's original wording in a collapsible
        // record, so no diagnostic detail is lost.
        const fallback = fallbackFor(issue.key);
        const foreignDescription = document.documentElement.lang !== 'ru' && hasCyrillic(issue.text);
        const description = foreignDescription ? fallback[0] : (issue.text || '');
        const originalText = foreignDescription ? issue.text : '';
        entry.text.hidden = !description;
        setText(entry.text, description);
        entry.original.hidden = !originalText;
        setText(entry.originalText, originalText);
        const cause = localizedServerText(issue.cause, fallback[0]);
        const showCause = !!cause && !(foreignDescription && cause === description);
        entry.cause.hidden = !showCause;
        setText(entry.cause, showCause ? labels.cause + ': ' + cause : '');
        setText(entry.action, labels.suggestedAction + ': ' + localizedServerText(issue.action, fallback[1]));
        entry.node._route = routeOf({ kind: 'health', route: issue.route, data: { key: issue.key } });
        entry.go.hidden = !entry.node._route;
    }
    function makeHistoryNode() {
        const entry = {
            node: el('article', { class: 'journal-entry history-entry' }), signature: '',
            kind: el('span', { class: 'journal-kind' }), badge: el('span', { class: 'journal-severity' }),
            time: el('span', { class: 'journal-time muted' }), title: el('strong', {}),
            detail: el('p', { class: 'journal-description' }), cause: el('p', { class: 'journal-line' }),
            action: el('p', { class: 'journal-line' }), actions: el('div', { class: 'settings-actions' }),
            openImport: textButton(t.journalOpenImport, () => openImport('history'), 'journal-act'),
            openConflicts: textButton(t.journalOpenConflicts, () => openImport('conflicts'), 'journal-act'),
            openObject: textButton(t.journalOpen, () => { const item = entry.node._item; const target = targetOf(item); if (target) openItem(target); }, 'journal-act'),
            go: textButton(labels.goToSection, () => { if (entry.node._route) openRoute(entry.node._route); }, 'journal-act')
        };
        entry.actions.append(entry.openImport, entry.openConflicts, entry.openObject, entry.go);
        entry.node.append(el('div', { class: 'journal-meta' }, entry.kind, entry.badge, entry.time), entry.title,
            entry.detail, entry.cause, entry.action, entry.actions);
        return entry;
    }
    function applyHistory(entry, item) {
        entry.node.dataset.journalId = 'history:' + item.id;
        const signature = JSON.stringify(item);
        if (signature === entry.signature) return;
        entry.signature = signature;
        entry.node._item = item;
        const level = severity(item.severity);
        setText(entry.kind, labels.journalKinds[item.kind] || item.kind);
        setText(entry.badge, severityLabel(level));
        entry.badge.className = 'journal-severity ' + level;
        setText(entry.time, date(item.time));
        setText(entry.title, titleOf(item));
        const detail = detailsOf(item);
        entry.detail.hidden = !detail;
        setText(entry.detail, detail || '');
        const cause = causeOf(item), action = actionOf(item);
        entry.cause.hidden = !cause; setText(entry.cause, cause ? labels.cause + ': ' + cause : '');
        entry.action.hidden = !action; setText(entry.action, action ? labels.suggestedAction + ': ' + action : '');
        const target = targetOf(item);
        entry.openImport.hidden = item.kind !== 'import';
        entry.openConflicts.hidden = item.kind !== 'conflict';
        entry.openObject.hidden = !target;
        const route = routeOf(item);
        entry.node._route = route;
        entry.go.hidden = !route;
        entry.node.className = 'journal-entry history-entry ' + level;
    }
    function reconcile(container, items, nodes, make, apply, keyOf) {
        let index = 0;
        for (const item of items) {
            const key = keyOf(item);
            let entry = nodes.get(key);
            if (!entry) { entry = make(); nodes.set(key, entry); }
            apply(entry, item);
            const expected = container.children[index] || null;
            if (entry.node.parentNode !== container || entry.node !== expected) container.insertBefore(entry.node, expected);
            index++;
        }
        while (container.children.length > index) container.lastElementChild.remove();
    }

    // Keep the entry the reader is looking at under the same viewport offset.
    // The anchor is identified by its stable key, not by a saved scrollTop:
    // inserting records above it therefore does not move the readable record.
    function captureScrollAnchor() {
        if (body.scrollTop <= 0) return null;
        const bounds = body.getBoundingClientRect();
        const candidates = [];
        for (const entry of body.querySelectorAll('.journal-entry[data-journal-id]')) {
            const rect = entry.getBoundingClientRect();
            if (rect.bottom <= bounds.top + 1 || rect.top >= bounds.bottom) continue;
            candidates.push({ id: entry.dataset.journalId, offset: rect.top - bounds.top });
            if (candidates.length >= 6) break;
        }
        return candidates.length ? candidates : null;
    }
    function restoreScrollAnchor(anchor) {
        if (!anchor) return;
        const top = body.getBoundingClientRect().top;
        const entries = [...body.querySelectorAll('.journal-entry[data-journal-id]')];
        for (const saved of anchor) {
            const entry = entries.find(item => item.dataset.journalId === saved.id);
            if (!entry) continue;
            const delta = entry.getBoundingClientRect().top - top - saved.offset;
            if (Math.abs(delta) >= 0.5) body.scrollTop += delta;
            return;
        }
    }
    // Reordering keyed nodes with insertBefore can blur a focused button in
    // Chromium. Remember the focused control and restore focus to the same
    // keyed node after reconciliation.
    function captureFocus() {
        const current = document.activeElement;
        if (!current || current === document.body || !node.contains(current)) return null;
        const entry = current.closest('.journal-entry');
        const buttons = entry ? [...entry.querySelectorAll('button')] : [];
        return { element: current, journalId: entry?.dataset.journalId || null, buttonIndex: buttons.indexOf(current) };
    }
    function restoreFocus(saved) {
        if (!saved || document.activeElement === saved.element) return;
        if (saved.element.isConnected) { saved.element.focus({ preventScroll: true }); return; }
        if (!saved.journalId || saved.buttonIndex < 0) return;
        const entry = [...body.querySelectorAll('.journal-entry[data-journal-id]')]
            .find(item => item.dataset.journalId === saved.journalId);
        entry?.querySelectorAll('button')[saved.buttonIndex]?.focus({ preventScroll: true });
    }
    function render(force = false) {
        const anchor = captureScrollAnchor();
        const focus = captureFocus();
        try {
            if (selectionTouches(body)) { renderPending = true; return; }
            renderPending = false;
            const activeNow = JSON.stringify(active);
            if ((force || activeNow !== activeSignature) && !selectionTouches(activeList)) {
                activeSignature = activeNow;
                activeEmpty.hidden = active.length > 0;
                const seen = new Set(active.map(issue => issue.key));
                reconcile(activeList, active, issueNodes, makeIssueNode, applyIssue, issue => issue.key);
                for (const key of [...issueNodes.keys()]) if (!seen.has(key)) { issueNodes.get(key).node.remove(); issueNodes.delete(key); }
            }
            const historyNow = JSON.stringify(entries);
            if ((force || historyNow !== historySignature) && !selectionTouches(historyList)) {
                historySignature = historyNow;
                historyEmpty.hidden = entries.length > 0;
                const seen = new Set(entries.map(item => item.id));
                reconcile(historyList, entries, historyNodes, makeHistoryNode, applyHistory, item => item.id);
                for (const key of [...historyNodes.keys()]) if (!seen.has(key)) { historyNodes.get(key).node.remove(); historyNodes.delete(key); }
            }
        } finally {
            restoreScrollAnchor(anchor);
            restoreFocus(focus);
        }
    }
    // Supersede any in-flight request. Only the response matching the latest
    // epoch and the current filter is allowed to replace the visible data.
    function load(force = false) {
        const epoch = ++requestSeq;
        const requestedFilter = filter.value;
        if (pendingRequest && !pendingRequest.done) pendingRequest.controller.abort();
        const controller = new AbortController();
        const request = { epoch, filter: requestedFilter, controller, done: false, promise: null };
        request.promise = (async () => {
            try {
                const data = await api('/workspace/journal?filter=' + encodeURIComponent(requestedFilter) + '&offset=0&limit=100',
                    undefined, { signal: controller.signal });
                if (epoch !== requestSeq || requestedFilter !== filter.value) return false;
                active = data.active || data.health?.issues || [];
                entries = data.entries || [];
                loaded = true;
                loadedFilter = requestedFilter;
                render(force);
                return true;
            } catch (error) {
                if (epoch !== requestSeq || error?.name === 'AbortError') return false;
                throw error;
            } finally { request.done = true; }
        })();
        pendingRequest = request;
        return request.promise;
    }
    function cancelPending() {
        requestSeq++;
        if (pendingRequest && !pendingRequest.done) pendingRequest.controller.abort();
        pendingRequest = null;
    }
    // Copy/save must reflect the filter currently selected in the UI. Wait for
    // the latest request (or start one) until its data is the applied snapshot.
    async function settleCurrent() {
        for (;;) {
            const pending = pendingRequest;
            if (pending && !pending.done && pending.filter === filter.value) { await pending.promise; continue; }
            if (!loaded || loadedFilter !== filter.value) { await load(true); continue; }
            return;
        }
    }
    const plainLine = item => [date(item.time), severityLabel(severity(item.severity)), labels.journalKinds[item.kind] || item.kind,
        titleOf(item), detailsOf(item), causeOf(item) ? labels.cause + ': ' + causeOf(item) : '', actionOf(item) ? labels.suggestedAction + ': ' + actionOf(item) : ''
    ].filter(Boolean).join(' · ');
    const activeText = () => active.map(issue => [date(issue.lastSeen || issue.since), severityLabel(severity(issue.severity)), component(issue.key),
        issue.text, issue.count > 1 ? labels.repeatCount(issue.count) : '', labels.cause + ': ' + localizedServerText(issue.cause, fallbackFor(issue.key)[0]),
        labels.suggestedAction + ': ' + localizedServerText(issue.action, fallbackFor(issue.key)[1])].filter(Boolean).join(' · ')).join('\n');
    const allText = () => [labels.activeProblems, activeText() || labels.noActiveProblems, '', labels.history,
        entries.map(plainLine).join('\n') || labels.noHistory].join('\n');
    async function copyText() {
        await settleCurrent();
        await navigator.clipboard.writeText(allText());
    }
    async function saveText() {
        await settleCurrent();
        const blob = new Blob([allText()], { type: 'text/plain;charset=utf-8' });
        const url = URL.createObjectURL(blob);
        const link = el('a', { href: url, download: 'alexish-journal.txt' });
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    }
    const remember = () => guard(() => persist('settings.journal', { width: state.width, collapsed: state.collapsed }))();
    const maxVisibleWidth = () => {
        const host = node.parentElement;
        if (!host || !host.clientWidth) return MAX_WIDTH;
        const categories = host.querySelector('.settings-categories');
        const reserved = categories ? categories.getBoundingClientRect().width : 0;
        return Math.max(MIN_WIDTH, Math.min(MAX_WIDTH, Math.floor(host.clientWidth - reserved - MIN_CONTENT)));
    };
    let observedHost = null, hostObserver = null;
    function observeHost() {
        const host = node.parentElement;
        if (!host || observedHost === host) return;
        hostObserver?.disconnect();
        observedHost = host;
        if (typeof ResizeObserver === 'function') {
            hostObserver = new ResizeObserver(() => { if (!state.collapsed) applyLayout(); });
            hostObserver.observe(host);
        }
    }
    function applyLayout() {
        observeHost();
        const available = maxVisibleWidth();
        const visible = state.collapsed ? 34 : Math.min(state.width, available);
        node.dataset.collapsed = String(state.collapsed);
        node.style.width = visible + 'px';
        resizer.setAttribute('aria-valuemin', String(MIN_WIDTH));
        resizer.setAttribute('aria-valuemax', String(available));
        resizer.setAttribute('aria-valuenow', String(state.collapsed ? state.width : visible));
        resizer.title = labels.journalResize;
        collapse.textContent = state.collapsed ? (isRtl() ? '›' : '‹') : (isRtl() ? '‹' : '›');
        collapse.setAttribute('aria-expanded', String(!state.collapsed));
        collapse.setAttribute('aria-label', state.collapsed ? labels.journalExpand : labels.journalCollapse);
        collapse.title = collapse.getAttribute('aria-label');
        resizer.hidden = state.collapsed;
        controls.hidden = state.collapsed;
        body.hidden = state.collapsed;
        activeTitle.hidden = state.collapsed;
        historyTitle.hidden = state.collapsed;
    }
    collapse.addEventListener('click', () => {
        state.collapsed = !state.collapsed;
        applyLayout();
        remember();
        if (state.collapsed) { clearTimeout(pollTimer); pollTimer = null; }
        else load().catch(() => {}).finally(() => schedulePoll());
    });
    filter.addEventListener('change', guard(() => load(true)));
    resizer.addEventListener('pointerdown', event => {
        if (!event.isPrimary || event.button !== 0 || state.collapsed) return;
        const startX = event.clientX, startWidth = node.getBoundingClientRect().width;
        const direction = isRtl() ? -1 : 1;
        resizer.setPointerCapture(event.pointerId);
        const move = next => {
            state.width = Math.max(MIN_WIDTH, Math.min(maxVisibleWidth(), Math.round(startWidth + (startX - next.clientX) * direction)));
            applyLayout();
        };
        const up = () => { resizer.removeEventListener('pointermove', move); resizer.removeEventListener('pointerup', up); resizer.removeEventListener('pointercancel', up); remember(); };
        resizer.addEventListener('pointermove', move);
        resizer.addEventListener('pointerup', up);
        resizer.addEventListener('pointercancel', up);
    });
    resizer.addEventListener('keydown', event => {
        if (!['ArrowLeft', 'ArrowRight'].includes(event.key)) return;
        event.preventDefault();
        const available = maxVisibleWidth();
        const base = Math.min(state.width, available);
        const grow = isRtl() ? 'ArrowRight' : 'ArrowLeft';
        state.width = Math.max(MIN_WIDTH, Math.min(available, base + (event.key === grow ? 20 : -20)));
        applyLayout(); remember();
    });
    window.addEventListener('resize', () => { if (!state.collapsed) applyLayout(); });
    applyLayout();
    const panelVisible = () => node.isConnected && node.getClientRects().length > 0;
    function schedulePoll(delay = 10000) {
        clearTimeout(pollTimer);
        pollTimer = null;
        if (document.hidden || state.collapsed) return;
        pollTimer = setTimeout(async () => {
            pollTimer = null;
            if (document.hidden || state.collapsed) return;
            if (panelVisible()) { try { await load(); } catch { /* next poll retries */ } }
            schedulePoll();
        }, delay);
    }
    document.addEventListener('visibilitychange', () => {
        if (document.hidden) { clearTimeout(pollTimer); pollTimer = null; cancelPending(); return; }
        if (state.collapsed) return;
        if (panelVisible()) load().catch(() => {}).finally(() => schedulePoll());
        else schedulePoll();
    });
    document.addEventListener('selectionchange', () => {
        if (renderPending && !selectionTouches(body)) render();
    });
    schedulePoll();
    return { node, applyLayout, refresh: () => load(true), open() {
        state.collapsed = false;
        applyLayout();
        load().catch(() => {}).finally(() => schedulePoll());
        filter.focus({ preventScroll: true });
    } };
}
