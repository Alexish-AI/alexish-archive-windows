import { byteText } from './workspace-format.js';
import { dateText, element as el, textButton } from './workspace-components.js';
import { operationStage, operationText } from './operations-i18n.js';
import { effectiveLanguage } from './locales/languages.js';

const numberFormat = value => Number(value).toLocaleString(effectiveLanguage(document.documentElement.lang),
    { maximumFractionDigits: 1 });
const duration = seconds => {
    if (!Number.isFinite(seconds) || seconds < 0) return '—';
    const total = Math.max(0, Math.round(seconds));
    const h = Math.floor(total / 3600), m = Math.floor(total % 3600 / 60), s = total % 60;
    return h ? `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}` : `${m}:${String(s).padStart(2, '0')}`;
};
const hasValue = value => value !== null && value !== undefined && Number.isFinite(Number(value));
const selecting = node => {
    const selection = window.getSelection();
    return !!selection && !selection.isCollapsed && selection.anchorNode && node.contains(selection.anchorNode);
};
const same = (node, value) => { if (node.textContent !== value) node.textContent = value; };

function quantity(value, unit, d) {
    if (!hasValue(value)) return '—';
    if (unit === 'bytes') return byteText(Number(value));
    return numberFormat(value) + ' ' + (d.states[unit] || d.unitItems);
}

function titleOf(item, d) {
    if (item.kind === 'llm') return d.kinds.llm + (item.subject ? ' · ' + (d.llmTasks[item.subject] || item.subject) : '');
    if (item.kind === 'import' || item.kind === 'import-upload') return d.kinds[item.kind] + (item.subject ? ' · ' + item.subject : '');
    return d.kinds[item.kind] || item.title || item.kind || d.event;
}

function stateLabel(item, d) {
    return d.states[item.state] || item.state || d.event;
}

function stageLabel(item, d) {
    if (item.kind === 'llm') return d.stages[item.stage] || d.states[item.stage] || d.stages.processing;
    return d.stages[item.stage] || d.kinds[item.kind] || item.stage || stateLabel(item, d);
}

// Renders the shared global status strip and the detailed task manager. All
// updates are keyed by operation id and touch text/value nodes in place.
export function createOperationCenter({ api, openJournal }) {
    const footer = el('footer', { id: 'global-status', class: 'global-status', role: 'contentinfo' });
    const healthButton = el('button', { id: 'global-health', class: 'global-health', type: 'button', 'aria-label': '' });
    const healthDot = el('span', { class: 'status-dot', 'aria-hidden': 'true' });
    const healthLabel = el('span', { class: 'global-health-label' });
    healthButton.append(healthDot, healthLabel);
    const summaryButton = el('button', { id: 'global-operation-summary', class: 'global-operation-summary', type: 'button',
        'aria-haspopup': 'dialog', 'aria-controls': 'operations-dialog' });
    const summaryMeter = el('progress', { class: 'global-operation-meter', max: '100', hidden: true });
    const summaryLabel = el('span', { class: 'global-operation-label' });
    summaryButton.append(summaryMeter, summaryLabel);
    footer.append(healthButton, summaryButton);

    const dialog = el('dialog', { id: 'operations-dialog', class: 'operations-dialog', 'aria-labelledby': 'operations-heading' });
    const heading = el('div', { class: 'dialog-heading' }, el('h2', { id: 'operations-heading' }),
        textButton('×', () => dialog.close(), 'operation-close'));
    const activeTitle = el('h3', {});
    const recentTitle = el('h3', {});
    const activeEmpty = el('p', { class: 'muted operation-empty' });
    const recentEmpty = el('p', { class: 'muted operation-empty' });
    const activeList = el('div', { class: 'operation-list', role: 'list' });
    const recentList = el('div', { class: 'operation-list recent', role: 'list' });
    const activeSection = el('section', { class: 'operation-section' }, activeTitle, activeEmpty, activeList);
    const recentSection = el('section', { class: 'operation-section' }, recentTitle, recentEmpty, recentList);
    dialog.append(heading, activeSection, recentSection);

    const cards = new Map();
    let snapshot = { active: [], recent: [] };
    let healthColor = null;
    let healthSignature = '';
    let summarySignature = '';
    let loading = false;
    let timer;
    let openedOnce = false;
    let controller = null;
    let epoch = 0;

    const language = () => effectiveLanguage(document.documentElement.lang);
    const d = () => operationText(language());

    function updateHealth(state) {
        const labels = d();
        if (!state) {
            healthSignature = 'unavailable';
            healthColor = 'unknown';
            healthButton.dataset.health = 'unknown';
            healthButton.title = labels.healthUnavailable;
            same(healthLabel, labels.healthUnavailable);
            return;
        }
        const issues = state.issues || [];
        const color = state.color || (issues.some(issue => issue.severity === 'red') ? 'red' : issues.length ? 'yellow' : 'green');
        const label = color === 'green' ? labels.healthOk : issues.length === 1 ? labels.healthOne : labels.healthMany(issues.length);
        const signature = JSON.stringify([language(), color, issues.length, label]);
        healthColor = color;
        if (signature === healthSignature) return;
        healthSignature = signature;
        healthButton.dataset.health = color;
        healthButton.title = labels.openJournal + (issues.length ? ' · ' + (issues.length === 1 ? labels.healthOne : labels.healthMany(issues.length)) : '');
        same(healthLabel, label);
    }

    function renderSummary() {
        const labels = d();
        const active = snapshot.active || [];
        const signature = JSON.stringify(active.map(item => [item.id, item.state, item.stage, item.done, item.total, item.percent, item.secondsRemaining]));
        if (signature === summarySignature || selecting(summaryButton)) return;
        summarySignature = signature;
        if (!active.length) {
            summaryButton.dataset.state = 'idle';
            summaryMeter.hidden = true;
            same(summaryLabel, labels.noTasks);
            summaryButton.title = labels.tasks;
            return;
        }
        summaryButton.dataset.state = 'active';
        summaryButton.title = labels.tasks;
        const first = active[0];
        if (active.length === 1) {
            const known = hasValue(first.percent);
            summaryMeter.hidden = !known;
            if (known) summaryMeter.value = Math.max(0, Math.min(100, Number(first.percent)));
            else summaryMeter.removeAttribute('value');
            const percent = known ? ' · ' + Math.round(Number(first.percent)) + '%' : '';
            same(summaryLabel, titleOf(first, labels) + ' · ' + stageLabel(first, labels) + percent);
        } else {
            summaryMeter.hidden = true;
            same(summaryLabel, labels.taskMany(active.length) + ' · ' + titleOf(first, labels) + '…');
        }
    }

    function newCard(item) {
        const card = { item, signature: '' };
        card.title = el('strong', { class: 'operation-title' });
        card.state = el('span', { class: 'operation-state' });
        card.meter = el('progress', { class: 'operation-meter', max: '100' });
        const cell = (name) => {
            const value = el('dd', {});
            const block = el('div', { class: 'operation-metric' }, el('dt', {}, name), value);
            return { block, value };
        };
        card.volume = cell('');
        card.speed = cell('');
        card.elapsed = cell('');
        card.remaining = cell('');
        card.finish = cell('');
        card.details = el('dl', { class: 'operation-details' }, card.volume.block, card.speed.block, card.elapsed.block, card.remaining.block, card.finish.block);
        card.error = el('p', { class: 'operation-error', role: 'alert', hidden: true });
        card.cancel = textButton('', () => {}, 'operation-cancel');
        card.cancel.addEventListener('click', async () => {
            const current = card.item;
            if (!current?.cancel || card.cancel.disabled) return;
            card.cancel.disabled = true;
            try {
                await api(current.cancel.path, current.cancel.body, { method: current.cancel.method });
                card.cancel.textContent = d().cancelling;
                await refresh();
            } catch (error) {
                card.cancel.disabled = false;
                card.error.hidden = false;
                card.error.textContent = error.message;
            }
        });
        card.node = el('article', { class: 'operation-card', role: 'listitem', 'data-id': item.id }, card.title, card.state, card.meter, card.details, card.error, card.cancel);
        return card;
    }

    function applyCard(card, item) {
        const signature = JSON.stringify(item);
        if (card.signature === signature) return true;
        if (card.signature && selecting(card.node)) return false;
        card.signature = signature;
        card.item = item;
        const labels = d();
        const stage = stageLabel(item, labels);
        same(card.title, titleOf(item, labels) + ' · ' + stage);
        same(card.state, stateLabel(item, labels));
        card.node.dataset.state = item.state;
        card.node.dataset.kind = item.kind;
        const known = hasValue(item.percent) && Number.isFinite(Number(item.total)) && Number(item.total) > 0;
        if (item.state === 'running' || item.state === 'cancelling') {
            card.meter.hidden = false;
            if (known) card.meter.value = Math.max(0, Math.min(100, Number(item.percent)));
            else card.meter.removeAttribute('value');
        } else {
            card.meter.hidden = !known;
            if (known) card.meter.value = Math.max(0, Math.min(100, Number(item.percent)));
            else card.meter.removeAttribute('value');
        }
        same(card.volume.value, hasValue(item.total) && Number(item.total) > 0
            ? `${quantity(item.done, item.unit, labels)} / ${quantity(item.total, item.unit, labels)} · ${Math.round(Number(item.percent || 0))}%`
            : hasValue(item.done) && Number(item.done) > 0
                ? `${quantity(item.done, item.unit, labels)} · ${labels.indeterminate}`
                : labels.indeterminate);
        same(card.speed.value, hasValue(item.perSecond) && Number(item.perSecond) > 0
            ? quantity(item.perSecond, item.unit, labels) + (labels.perSecond || '/s') : '—');
        same(card.elapsed.value, hasValue(item.elapsedSeconds) ? duration(Number(item.elapsedSeconds)) : '—');
        same(card.remaining.value, hasValue(item.secondsRemaining) && Number(item.secondsRemaining) > 0 ? duration(Number(item.secondsRemaining)) : '—');
        same(card.finish.value, item.estimatedCompletion ? new Date(item.estimatedCompletion).toLocaleTimeString(effectiveLanguage(document.documentElement.lang), { hour: '2-digit', minute: '2-digit', second: '2-digit' }) : '—');
        // labels on the first render change with language; update cheaply only when they differ.
        const names = [labels.volume, labels.speed, labels.elapsed, labels.remaining, labels.finish];
        [card.volume, card.speed, card.elapsed, card.remaining, card.finish].forEach((entry, index) => { const dt = entry.block.querySelector('dt'); if (dt && dt.textContent !== names[index]) dt.textContent = names[index]; });
        if (item.state === 'failed') { card.error.hidden = false; same(card.error, labels.sectionFailed); }
        else if (item.state === 'cancelled') { card.error.hidden = false; same(card.error, labels.sectionCancelled); }
        else { card.error.hidden = true; same(card.error, ''); }
        if (item.state === 'cancelling') {
            card.cancel.hidden = false; card.cancel.disabled = true; card.cancel.textContent = labels.cancelling;
        } else if (item.canCancel && item.cancel) {
            card.cancel.hidden = false; card.cancel.disabled = false; card.cancel.textContent = labels.cancel;
        } else {
            card.cancel.hidden = true; card.cancel.disabled = true;
        }
        return true;
    }

    function reconcile(container, items, retained) {
        items.forEach(item => retained.add(item.id));
        let index = 0;
        for (const item of items) {
            let card = cards.get(item.id);
            if (!card) { card = newCard(item); cards.set(item.id, card); }
            applyCard(card, item);
            const expected = container.children[index] || null;
            if (card.node.parentNode !== container || card.node !== expected) container.insertBefore(card.node, expected);
            index++;
        }
    }

    function renderManager() {
        const labels = d();
        heading.querySelector('h2').textContent = labels.tasksTitle;
        dialog.querySelector('.operation-close').setAttribute('aria-label', labels.close);
        activeTitle.textContent = labels.activeTitle;
        recentTitle.textContent = labels.recentTitle;
        same(activeEmpty, labels.noActive);
        same(recentEmpty, labels.noRecent);
        const active = snapshot.active || [], recent = snapshot.recent || [];
        activeEmpty.hidden = active.length > 0;
        recentEmpty.hidden = recent.length > 0;
        const retained = new Set();
        reconcile(activeList, active, retained);
        reconcile(recentList, recent, retained);
        for (const [id, card] of cards) if (!retained.has(id)) { card.node.remove(); cards.delete(id); }
    }

    async function refresh() {
        if (document.hidden) return;
        if (loading) return;
        loading = true;
        const currentEpoch = ++epoch;
        const currentController = new AbortController();
        controller = currentController;
        try {
            const next = await api('/workspace/operation-feed', undefined, { signal: currentController.signal });
            if (currentEpoch !== epoch || document.hidden) return;
            snapshot = next;
            renderSummary();
            if (dialog.open) renderManager();
        } catch (error) {
            if (currentEpoch !== epoch || error?.name === 'AbortError') return;
            // Keep the last useful snapshot; the header still exposes archive health.
        } finally {
            if (currentEpoch === epoch) {
                loading = false;
                controller = null;
                clearTimeout(timer);
                timer = null;
                // No timer is armed while hidden. Returning to the tab starts
                // exactly one refresh through the visibility listener below.
                if (!document.hidden) timer = setTimeout(refresh, snapshot.active?.length ? 650 : 2000);
            }
        }
    }

    summaryButton.addEventListener('click', () => {
        if (!dialog.open) dialog.showModal();
        renderManager();
        refresh();
    });
    healthButton.addEventListener('click', () => openJournal());
    dialog.addEventListener('close', () => { /* nodes stay until the next refresh */ });
    document.addEventListener('visibilitychange', () => {
        if (document.hidden) {
            clearTimeout(timer);
            timer = null;
            epoch++;
            controller?.abort();
            controller = null;
            loading = false;
            return;
        }
        refresh();
    });

    // Initial labels in the current language.
    const initial = d();
    heading.querySelector('h2').textContent = initial.tasksTitle;
    activeTitle.textContent = initial.activeTitle;
    recentTitle.textContent = initial.recentTitle;
    same(activeEmpty, initial.noActive);
    same(recentEmpty, initial.noRecent);
    healthButton.setAttribute('aria-label', initial.openJournal);
    summaryButton.setAttribute('aria-label', initial.tasks);
    same(summaryLabel, initial.noTasks);
    document.querySelector('.workspace-main')?.append(footer);
    document.body.append(dialog);
    refresh();
    return { node: footer, updateHealth, refresh, open: () => { if (!dialog.open) dialog.showModal(); renderManager(); refresh(); } };
}
