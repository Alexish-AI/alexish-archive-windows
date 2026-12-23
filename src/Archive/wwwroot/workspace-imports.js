import { element as el, textButton, byteText, dateText } from './workspace-components.js';
import { strings as t } from './workspace-strings.js';
import { option } from './workspace-search.js';
import { renderConflictPanel } from './import-conflicts.js';
import { conflictsTabLabel } from './import-conflicts-i18n.js';

import { catalogFor } from './locales/index.js';

// Import/export labels come from the active locale catalog (imports.*).
export const tr = key => catalogFor(document.documentElement.lang || 'ru').imports[key] ?? key;
export const errorText = code => tr(({ account: 'accountError', folder: 'folderError', crc: 'integrity', settings: 'settingsError', readonly: 'readonlyProblem' })[code] || code);
// Only these phases measure bytes actually read from the export. During
// saving/finishing the server may report the whole input as processed, which
// must not look like completed work to the reader.
const measurablePhases = new Set(['checksum', 'checking', 'records']);
const phaseLabel = phase => phase === 'checksum' || phase === 'checking' || phase === 'records' ? tr(phase)
    : phase === 'saving' || phase === 'complete' ? tr('saving')
        : phase === 'preparing' ? tr('preparing') : tr('processing');
const line = (...nodes) => el('div', { class: 'import-line' }, ...nodes);
const note = value => el('p', { class: 'muted' }, value);

export async function importPanel(api, dialog, selected = 'history') {
    const panel = dialog(t.imports);
    const modal = panel.closest('dialog');
    modal.classList.add('import-center');
    const tabs = el('div', { class: 'segmented import-line' });
    const body = el('div', { class: 'import-body' });
    const error = el('p', { class: 'form-error', role: 'alert' });
    panel.append(tabs, error, body);
    let epoch = 0, update, limit = 30, hadBusy = false;
    const run = fn => async () => {
        error.textContent = '';
        try { await fn(); } catch (reason) { error.textContent = reason.message; }
    };
    const button = (key, fn) => textButton(tr(key), run(fn));
    const controls = new Map();
    for (const key of ['history', 'settings', 'conflicts', 'files']) {
        const tab = key === 'conflicts'
            ? textButton(conflictsTabLabel(null), run(() => open(key)))
            : button(key, () => open(key));
        tabs.append(tab);
        controls.set(key, tab);
    }
    const setConflictCount = count => {
        const tab = controls.get('conflicts');
        if (tab) tab.textContent = conflictsTabLabel(count);
    };
    // Read-only counter for the tab; no decision is sent by this request.
    api('/import-conflicts').then(list => { if (Array.isArray(list)) setConflictCount(list.length); }).catch(() => {});
    const page = (rows, item) => {
        body.replaceChildren(...rows.slice(0, limit).map(item));
        if (!rows.length) body.append(note(t.noData));
        if (rows.length > limit) body.append(button('more', () => { limit += 30; page(rows, item); }));
    };
    async function open(key) {
        const tag = ++epoch;
        update = null;
        limit = 30;
        for (const [name, tab] of controls) tab.setAttribute('aria-pressed', String(name === key));
        body.replaceChildren(note(t.loading));
        if (key === 'settings') {
            const state = await api('/import-watch');
            if (tag !== epoch) return;
            update = settingsForm(state, body, api, button, run);
        } else if (key === 'files') {
            const files = await api('/source-files');
            if (tag === epoch) page(files, file => el('section', { class: 'admin-entry' }, el('h3', {}, file.name),
                note([file.source, file.account, byteText(file.size)].join(' · ')),
                el('a', { href: '/api/source-files/' + file.id, download: file.name }, t.download)));
        } else if (key === 'conflicts') {
            const control = await renderConflictPanel(api, body, { onCount: setConflictCount, isCurrent: () => tag === epoch });
            if (tag === epoch) update = control.refresh;
        } else {
            const states = { queued: t.waitingImport, running: t.importContinues, done: t.importDone, failed: t.importFailed };
            update = async () => {
                const jobs = await api('/imports');
                api('/import-conflicts').then(list => { if (tag === epoch && Array.isArray(list)) setConflictCount(list.length); }).catch(() => {});
                if (epoch !== tag || body.contains(document.activeElement)) return;
                const busy = job => ['queued', 'running', 'handling'].includes(job.state);
                const busyNow = jobs.some(busy);
                if (hadBusy && !busyNow) window.dispatchEvent(new CustomEvent('archive-import-finished'));
                hadBusy = busyNow;
                page(jobs.sort((a, b) => Number(busy(b)) - Number(busy(a)) || b.updated_at.localeCompare(a.updated_at)), job => {
                    const p = job.progress || {};
                    const entry = el('section', { class: 'admin-entry' }, el('h3', {}, job.source + ' · ' + job.account),
                        note([job.name, dateText(job.updated_at)].join(' · ')), el('p', {}, p.Repeated && job.state === 'done'
                            ? tr('repeated') : states[job.state] || tr(job.state)));
                    if (job.state === 'running' && measurablePhases.has(p.Phase) && p.InputBytes > 0) entry.append(
                        el('progress', { max: p.InputBytes, value: p.ProcessedBytes || 0 }),
                        note(t.operationProgress(phaseLabel(p.Phase), byteText(p.ProcessedBytes), byteText(p.InputBytes),
                            p.BytesPerSecond > 0 ? byteText(p.BytesPerSecond) : null,
                            p.SecondsRemaining > 0 ? Math.max(1, Math.ceil(p.SecondsRemaining)) : null)));
                    else if (job.state === 'running' && p.Phase) entry.append(note(phaseLabel(p.Phase)));
                    if (p.Chats !== undefined) entry.append(note([t.importChats(p.Chats) + (p.TotalChats ? ' / ' + p.TotalChats : ''),
                        tr('added') + ' ' + (p.Added || 0), tr('updated') + ' ' + (p.Updated || 0),
                        tr('skipped') + ' ' + (p.Skipped || 0), tr('conflicts') + ' ' + (p.Conflicts || 0),
                        p.Extracted ? tr('extracted') + ' ' + p.Extracted : '',
                        p.Unlinked ? tr('unlinked') + ' ' + p.Unlinked : '', p.FilesMissing ? tr('missing') + ' ' + p.FilesMissing : '', p.Action && p.Action !== 'leave' ? tr(p.Action) : ''].filter(Boolean).join(' · ')));
                    if (p.Notice) entry.append(note(tr(p.Notice)));
                    if (job.error) entry.append(el('p', { class: 'preview-error' }, errorText(job.error)));
                    if (['queued','running'].includes(job.state)) entry.append(button('cancel', async () => {
                        await api('/imports/' + job.id + '/cancel', {}); await open(key);
                    }));
                    if (['cancelled','failed','partial'].includes(job.state)) entry.append(textButton(t.retryImport, run(async () => {
                        await api('/imports/' + job.id + '/retry', {}); await open(key);
                    })));
                    if (p.Conflicts) entry.append(button('compare', () => open('conflicts')));
                    return entry;
                });
            };
            await update();
        }
    }
    await run(() => open(selected))();
    if (!modal.open) return;
    let refreshing = false;
    const timer = setInterval(async () => {
        if (refreshing || !update) return;
        refreshing = true;
        try { await update(); } catch (reason) { error.textContent = reason.message; }
        finally { refreshing = false; }
    }, 1400);
    modal.addEventListener('close', () => { epoch++; clearInterval(timer); }, { once: true });
}

function settingsForm(state, body, api, button, run) {
    const config = state.settings;
    const status = el('p', { role: 'status' }), feedback = note(''), problems = el('div');
    const form = el('form');
    const check = (key, value) => {
        const input = el('input', { type: 'checkbox', name: key, checked: value });
        return el('label', { class: 'choice-line' }, input, tr(key));
    };
    const browse = (input, purpose = 'import') => button('browse', async () => {
        const selected = await api('/browse-directory', { purpose, initial: input.value || '' });
        if (selected.path) {
            input.value = selected.path;
            feedback.textContent = tr('pending');
        }
    });
    const folders = el('div', { class: 'import-folders' });
    const add = ({ path = '', account = '', enabled = true } = {}) => {
        const field = el('input', { name: 'path', value: path, required: true, 'aria-label': tr('folder'), placeholder: tr('folder') });
        const row = el('div', { class: 'import-folder' }, check('include', enabled), field, browse(field, 'import'),
            el('input', { name: 'account', value: account, maxlength: 256, 'aria-label': tr('account'), placeholder: tr('auto') }),
            button('remove', () => { row.remove(); feedback.textContent = tr('pending'); }));
        folders.append(row);
    };
    config.folders.forEach(add);
    if (!config.folders.length && state.suggested) add({ path: state.suggested });
    const action = el('select', { name: 'action' }, ...['leave', 'copy', 'move'].map(k => option(k, tr(k))));
    action.value = config.action;
    const destination = el('input', { name: 'destination', value: config.destination || '' });
    const target = line(el('label', {}, tr('destination'), destination), browse(destination, 'import-destination'));
    const changed = () => { target.hidden = action.value === 'leave'; destination.required = !target.hidden; };
    action.onchange = changed; changed();
    const scan = button('check', async () => {
        if (feedback.textContent === tr('pending')) return;
        await api('/import-watch/scan', {});
        feedback.textContent = tr('request');
    });
    const stop = button('stop', () => api('/import-watch/stop', {}));
    form.append(line(check('enable', config.enabled), check('pause', config.paused)),
        note(tr('hint')), folders, line(button('add', () => { add(); feedback.textContent = tr('pending'); })),
        line(el('label', {}, tr('minutes'), el('input', { name: 'minutes', type: 'number', min: 1, max: 1440, required: true, value: config.minutes })),
            check('notify', config.notify)),
        el('label', {}, tr('rule'), action), target, note(tr('safety')),
        line(el('button', { type: 'submit', class: 'primary' }, tr('save')), scan, stop), feedback);
    form.addEventListener('input', () => { feedback.textContent = tr('pending'); });
    form.onsubmit = event => {
        event.preventDefault();
        run(async () => {
            const field = name => form.elements.namedItem(name);
            const items = [...folders.children].map(row => ({
                path: row.querySelector('[name=path]').value.trim(), account: row.querySelector('[name=account]').value.trim(),
                enabled: row.querySelector('[name=include]').checked
            }));
            await api('/import-watch', { folders: items, enabled: field('enable').checked, paused: field('pause').checked,
                minutes: Number(field('minutes').value), notify: field('notify').checked,
                action: action.value, destination: destination.value.trim() }, { method: 'PUT' });
            feedback.textContent = tr('saved');
            paint(await api('/import-watch'));
        })();
    };
    function paint(data) {
        const s = data.settings;
        status.textContent = [tr(!s.enabled ? 'disabled' : s.paused ? 'paused' : 'running'),
            data.running ? data.checking ? t.operationProgress(tr('now') + ' · ' + data.checking,
                byteText(data.checkedBytes), byteText(data.totalBytes), data.speed ? byteText(data.speed) : null,
                data.remaining > 0 ? Math.ceil(data.remaining) : null) : tr('now')
            : data.last ? tr('last') + ' ' + dateText(data.last) : ''].filter(Boolean).join(' · ');
        scan.disabled = data.running || !s.folders.some(folder => folder.enabled);
        stop.hidden = !data.running;
        problems.replaceChildren(...data.problems.map(issue => el('p', { class: 'preview-error' },
            issue.file + ' · ' + errorText(issue.reason))));
    }
    body.replaceChildren(status, form, problems);
    paint(state);
    return async () => paint(await api('/import-watch'));
}
