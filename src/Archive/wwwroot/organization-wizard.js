import { byteText, dateText, element as el, iconButton, textButton } from './workspace-components.js';
import { modal } from './workspace-projects.js';
import { label, option } from './workspace-search.js';
import { chatClassification, taskNames } from './workspace-llm.js';
import { strings as t, types } from './workspace-strings.js';
import { showOperation } from './operation-progress.js';
import { effectiveLanguage } from './locales/languages.js';

const wizard = '/workspace/organization';
const llm = '/workspace/llm';
const steps = [chatClassification, 'projects', 'classify', 'memory'];
const duplicateCounts = { files: 'fileHashes', chats: 'chatGroups', memory: 'memoryGroups' };

async function showDuplicates(initial, { api, guard, openItem, closeWizard }) {
    const popup = modal(t.wizardDuplicates, true);
    const tabs = el('div', { class: 'project-picker-controls duplicate-tabs', role: 'group', 'aria-label': t.type });
    const rule = el('p', { class: 'muted' });
    const status = el('p', { class: 'muted', role: 'status' });
    const list = el('div', { class: 'findings-list duplicate-list' });
    const actions = el('div', { class: 'dialog-actions' });
    const back = textButton(t.wizardDuplicateBack);
    const buttons = Object.entries(t.wizardDuplicateKinds).map(([kind, name]) => [kind, textButton(name, () => load(kind))]);
    tabs.append(...buttons.map(([, button]) => button));
    popup.dialog.append(tabs, rule, back, status, list, actions);
    popup.show();
    let request;

    function member(item) {
        const name = item.entity === 'source'
            ? el('a', { href: '/api/source-files/' + item.id, download: item.name }, item.name)
            : textButton(item.name, guard(async () => {
                popup.dialog.close();
                closeWizard();
                await openItem(item);
            }), 'duplicate-object');
        const parts = [item.entity === 'source' ? t.wizardDuplicateExport : item.entity === 'file' ? t.attachment : null,
            item.source, item.account, item.chatName, item.added && dateText(item.added),
            item.size == null ? null : byteText(item.size),
            item.archived ? t.archived : item.parentArchived ? t.wizardDuplicateArchivedChat : null];
        return el('li', {}, name, el('div', { class: 'muted' }, parts.filter(Boolean).join(' · ')));
    }

    async function load(kind, offset = 0, signature, groupOffset = 0) {
        request?.abort();
        request = new AbortController();
        const signal = AbortSignal.any([popup.signal, request.signal]);
        for (const [key, button] of buttons) button.setAttribute('aria-pressed', String(kind === key));
        rule.textContent = t.wizardDuplicateRules[kind];
        back.hidden = !signature;
        back.onclick = () => load(kind, groupOffset);
        popup.error.hidden = true;
        status.textContent = t.loading;
        list.replaceChildren();
        actions.replaceChildren();
        const query = new URLSearchParams({ offset });
        if (signature) query.set('group', signature);
        try {
            const { groups, limit, total } = await api(wizard + '/duplicates/' + kind + '?' + query, undefined, { signal });
            if (signal.aborted) return;
            if (offset >= total && offset > 0) return load(kind, Math.max(0, Math.floor((total - 1) / limit) * limit), signature, groupOffset);
            status.textContent = total ? '' : t.wizardDuplicatesEmpty;
            for (const group of groups) {
                const excerpt = group.items[0]?.excerpt;
                list.append(el('section', { class: 'admin-entry' },
                    el('h3', {}, t.wizardDuplicateMembers(group.count)),
                    excerpt ? el('p', { class: 'duplicate-excerpt' }, excerpt) : null,
                    el('ul', {}, ...group.items.map(member)),
                    !signature && group.count > group.items.length
                        ? textButton(t.wizardDuplicateExpand, () => load(kind, 0, group.signature, offset)) : null));
            }
            if (total > limit) {
                const previous = iconButton('chevronLeft', t.previousPage, () => load(kind, offset - limit, signature, groupOffset));
                const next = iconButton('chevronRight', t.nextPage, () => load(kind, offset + limit, signature, groupOffset));
                previous.disabled = offset === 0;
                next.disabled = offset + limit >= total;
                actions.append(previous, el('span', {}, t.page(offset + 1, Math.min(offset + limit, total), total)), next);
            }
        } catch (error) {
            if (signal.aborted) return;
            status.textContent = '';
            popup.showError(error);
        }
    }

    await load(initial);
}

export async function organizeArchive({ api, guard, findings, openItem }) {
    const popup = modal(t.wizardTitle, true);
    const body = el('div', { class: 'settings-section' });
    const status = el('p', { role: 'status' });
    const progress = el('div', { class: 'admin-list' });
    let working = false;
    let current;
    const [initial, models] = await Promise.all([api(wizard), api(llm + '/models')]);
    current = initial;

    async function perform(button, message, operation) {
        if (working) return;
        working = true;
        button.disabled = true;
        status.textContent = message;
        popup.error.hidden = true;
        try {
            const result = await operation();
            if (!result) throw new Error(t.wizardResultMissing);
            current = result;
            render();
        }
        catch (error) { popup.showError(error); }
        finally { working = false; button.disabled = false; status.textContent = ''; }
    }

    function render() {
        const scan = textButton(current.inventory ? t.wizardRescan : t.wizardScan, guard(() =>
            perform(scan, t.wizardScanning, () => showOperation(api, wizard + '/inventory', {}, status, popup.signal))));
        const library = textButton(t.wizardLibrariesCreate, guard(() =>
            perform(library, t.wizardLibrariesCreate, () => api(wizard + '/libraries', {}, { signal: popup.signal }))));
        const integrity = current.integrity;
        const inventory = current.inventory;
        const values = inventory?.counts || {};
        const duplicates = inventory?.duplicates || {};
        const facts = el('dl', { class: 'file-properties' });
        for (const [title, value] of [
            ...Object.entries(t.wizardCounts).map(([field, title]) => [title, values[field]]),
            ...Object.entries(inventory?.types || {}).map(([field, count]) => [types[field]?.[0], count]),
            [t.wizardDuplicateFiles, duplicates.fileHashes], [t.wizardDuplicateChats, duplicates.chatGroups],
            [t.wizardDuplicateMemory, duplicates.memoryGroups], [t.wizardMissing, integrity?.missing], [t.wizardDamaged, integrity?.damaged]
        ]) if (value !== undefined && title) facts.append(el('dt', {}, title), el('dd', {}, Number(value).toLocaleString(effectiveLanguage(document.documentElement.lang))));
        const showMatches = textButton(t.wizardDuplicateOpen, guard(() => showDuplicates(
            Object.keys(duplicateCounts).find(kind => duplicates[duplicateCounts[kind]] > 0) || 'files',
            { api, guard, openItem, closeWizard: () => popup.dialog.close() })));
        body.replaceChildren(el('p', {}, t.wizardIntro), el('section', { class: 'admin-entry' }, el('h3', {}, t.wizardInventory),
            inventory ? facts : null, el('div', { class: 'preview-actions' }, scan, inventory ? showMatches : null)));
        if (inventory) body.append(el('section', { class: 'admin-entry' }, el('h3', {}, t.wizardLibraries),
            current.librariesDone ? el('p', {}, t.wizardLibrariesReady) : library));
        if (current.librariesDone) body.append(progress);
        renderJobs();
    }

    function renderJobs() {
        const cards = steps.map(task => {
            const job = current.jobs?.find(item => item.task === task);
            const section = el('section', { class: 'admin-entry' }, el('h3', {}, taskNames[task]));
            const chatTask = task === chatClassification;
            if (chatTask) section.append(el('p', {}, t.wizardChatClassifyIntro));
            const start = () => textButton(t.wizardChooseModel, guard(() => estimate(task)));
            const review = () => textButton(t.wizardReview, guard(() => findings(task, chatTask ? null : job.id, () => popup.dialog.close())));
            if (!job || job.state === 'stopped') {
                section.append(el('div', { class: 'preview-actions' }, start(), chatTask && job ? review() : null));
                return section;
            }
            const action = (title, state) => textButton(title, guard(async () => {
                await api(llm + '/jobs/' + job.id, { action: state }, { method: 'PUT', signal: popup.signal });
                await reload();
            }));
            const rounded = value => new Intl.NumberFormat(effectiveLanguage(document.documentElement.lang), { maximumFractionDigits: 1 }).format(value);
            section.append(el('p', {}, t.wizardJobStates[job.state] + ' · ' + job.processed + ' / ' + job.total +
                (chatTask ? ' ' + t.wizardChatsUnit : '')),
                el('progress', { max: Math.max(1, job.total), value: job.processed, 'aria-label': taskNames[task] }),
                job.state === 'running' && job.partsPerMinute > 0 ? el('p', { class: 'muted' }, (chatTask ? t.wizardChatsRate : t.llmRate)(rounded(job.partsPerMinute)) + ' · ' +
                    t.llmRemaining(rounded(Math.max(1, Math.ceil(job.secondsRemaining / 60))))) : null,
                job.error ? el('p', {}, t.taskError(job.error)) : null,
                el('div', { class: 'preview-actions' },
                    ['queued', 'running'].includes(job.state) ? action(t.wizardPause, 'pause') : null,
                    ['paused', 'failed'].includes(job.state) ? action(t.wizardResume, 'resume') : null,
                    ['queued', 'running', 'paused', 'failed'].includes(job.state) ? action(t.wizardStop, 'stop') : null,
                    review(), chatTask && job.state === 'complete' ? start() : null));
            return section;
        });
        progress.replaceChildren(...cards);
    }

    async function reload() {
        current = await api(wizard, undefined, { signal: popup.signal });
        renderJobs();
    }

    async function estimate(task) {
        const dialog = modal(taskNames[task]);
        const chatTask = task === chatClassification;
        const available = models.filter(model => model.tasks.includes(task) && (!chatTask || model.types.includes('chat')));
        if (!available.length) { dialog.dialog.append(el('p', {}, t.wizardNoModels));dialog.show();return; }
        const select = el('select', {}, ...available.map(model => option(model.id, model.name)));
        const summary = el('p', { role: 'status' });
        const consent = el('input', { type: 'checkbox', required: true });
        const submit = el('button', { type: 'submit', class: 'primary', disabled: true }, t.wizardStartJob);
        let reviewed;
        async function preview() {
            const id = select.value;
            reviewed = undefined;
            consent.checked = false;
            submit.disabled = true;
            summary.textContent = t.wizardEstimating;
            const data = await api(llm + '/jobs/estimate', { modelId: id, task }, { signal: dialog.signal });
            if (select.value !== id) return;
            reviewed = data;
            const model = available.find(item => item.id === id);
            summary.textContent = chatTask ? t.wizardChatEstimate(data.parts, data.upperInput + data.upperOutput,
                data.estimatedUsd, data.sources.join(', '), model.endpoint) :
                t.wizardEstimate(data.parts, data.upperInput + data.upperOutput, data.estimatedUsd, data.sources.join(', '), model.endpoint);
            submit.disabled = chatTask && data.parts === 0;
        }
        select.addEventListener('change', () => preview().catch(dialog.showError));
        const form = el('form', { class: 'settings-section' }, label(t.llmModel, select), summary,
            chatTask ? el('p', { class: 'muted' }, t.wizardChatScope) : null,
            el('label', { class: 'choice-line' }, consent, t.wizardConsent), submit);
        form.addEventListener('submit', guard(async event => {
            event.preventDefault();
            if (!reviewed || !consent.checked || submit.disabled) return;
            submit.disabled = true;
            try {
                await api(wizard + '/jobs', { modelId: select.value, task, confirmed: true, reviewStamp: reviewed.reviewStamp }, { signal: dialog.signal });
                dialog.dialog.close();
                await reload();
            } catch (reason) { dialog.showError(reason); }
            finally { submit.disabled = false; }
        }));
        dialog.dialog.append(form);
        dialog.show();
        await preview().catch(dialog.showError);
    }

    popup.dialog.append(body, status);
    render();
    popup.show();
    const timer = setInterval(() => {
        if (!working && !document.hidden && document.querySelectorAll('dialog[open]').length === 1 &&
            current.jobs?.some(job => ['queued', 'running'].includes(job.state)) && !progress.contains(document.activeElement))
            reload().catch(popup.showError);
    }, 3500);
    popup.signal.addEventListener('abort', () => clearInterval(timer), { once: true });
}
