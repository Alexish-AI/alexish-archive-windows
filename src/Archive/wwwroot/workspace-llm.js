import { element as el, iconButton, textButton } from './workspace-components.js';
import { label, option } from './workspace-search.js';
import { modal } from './workspace-projects.js';
import { strings as t } from './workspace-strings.js';
import { chatCategoryNames } from './chat-categories.js';
import { effectiveLanguage } from './locales/languages.js';

const route = '/workspace/llm';
export const chatClassification = 'classify-chats';
const scheduleTasks = ['projects', 'memory', 'vision'];
const scheduleAllows = (model, task) => model.tasks.includes(task) && (task !== 'vision' || model.types.includes('file'));
export const taskNames = { get search() { return t.withLlm; }, get projects() { return t.llmProjects; }, get memory() { return t.llmMemory; },
    get vision() { return t.llmVision; }, get classify() { return t.wizardMemoryClassify; },
    get [chatClassification]() { return t.wizardChatClassify; } };

function choices(title, entries, active) {
    const controls = entries.map(([value, name]) => {
        const check = el('input', { type: 'checkbox', value });
        check.checked = (active || []).includes(value);
        return [check, el('label', { class: 'choice-line' }, check, name)];
    });
    return {
        node: el('fieldset', { class: 'library-rule-types' }, el('legend', {}, title), ...controls.map(([, field]) => field)),
        values: () => controls.filter(([check]) => check.checked).map(([check]) => check.value)
    };
}

async function editModel(api, existing, changed) {
    const available = await Promise.all([api('/collections'), api('/workspace/facets')]);
    const popup = modal(existing ? t.llmEditModel : t.llmAddModel);
    const { dialog } = popup;
    const fields = {};
    const input = (key, title, attrs = {}) => {
        const control = el('input', { ...attrs, value: existing?.[key] ?? attrs.value ?? '' });
        fields[key] = control;
        return label(title, control);
    };
    const number = (key, title, value, min, max, step = '1') => input(key, title, { type: 'number', min, max, value, step });
    const provider = el('select', {}, option('openai-compatible', 'OpenAI-compatible'), option('anthropic', 'Anthropic'));
    provider.value = existing?.provider || 'openai-compatible';
    const clear = el('input', { type: 'checkbox' });
    const collections = choices(t.llmCollections, available[0].map(item => [item.id, item.name]), existing?.collections);
    const sources = choices(t.llmSources, available[1].sources.map(item => [item, item]), existing?.sources);
    const types = choices(t.llmAllowedData, Object.entries(t.llmTypes), existing?.types);
    const tasks = choices(t.llmTasks, Object.entries(taskNames), existing?.tasks || ['search']);
    const submit = el('button', { type: 'submit', class: 'primary' }, t.save);
    const form = el('form', {},
        input('name', t.llmConnection, { required: true, maxlength: '100', autofocus: true }),
        label('API', provider),
        input('endpoint', t.llmApiBase, { type: 'url', required: true, placeholder: 'http://127.0.0.1:11434/v1' }),
        input('model', t.llmModelId, { required: true }),
        input('apiKey', existing?.hasKey ? t.llmNewKey : t.llmKey, { type: 'password', autocomplete: 'new-password' }),
        existing?.hasKey ? el('label', { class: 'choice-line' }, clear, t.llmClearKey) : null,
        collections.node, sources.node, types.node, tasks.node,
        el('div', { class: 'library-rule-pair' }, number('contextCharacters', t.llmContextChars, 14000, 2000, 60000),
            number('outputTokens', t.llmMaxReply, 500, 64, 2000),
            number('dayTokens', t.llmDayTokens, 100000, 100, 100000000),
            number('monthTokens', t.llmMonthTokens, 1000000, 100, 1000000000),
            number('inputPrice', t.llmInputPrice, '', 0, 100000, 'any'),
            number('outputPrice', t.llmOutputPrice, '', 0, 100000, 'any'),
            number('dayUsd', t.llmDayUsd, '', 0.00001, 100000, 'any'),
            number('monthUsd', t.llmMonthUsd, '', 0.00001, 100000, 'any')),
        el('div', { class: 'dialog-actions' }, textButton(t.cancel, () => dialog.close()), submit));
    form.addEventListener('submit', async event => {
        event.preventDefault();
        if (submit.disabled) return;
        submit.disabled = true;
        try {
            const values = Object.fromEntries(Object.entries(fields).map(([key, control]) =>
                [key, control.type === 'number' ? control.value === '' ? null : control.valueAsNumber : control.value]));
            await api(route + '/models' + (existing ? '/' + existing.id : ''), {
                ...values, provider: provider.value, collections: collections.values(), sources: sources.values(),
                types: types.values(), tasks: tasks.values(), clearKey: clear.checked
            }, { method: existing ? 'PUT' : 'POST' });
            fields.apiKey.value = '';
            dialog.close();
            await changed();
        } catch (reason) { popup.showError(reason); }
        finally { submit.disabled = false; }
    });
    dialog.append(form);
    popup.show();
}

export function createModelSettings({ api, guard, changed }) {
    const list = el('div', { class: 'admin-list' });
    const refresh = guard(async () => {
        const [models, usage] = await Promise.all([api(route + '/models'), api(route + '/usage')]);
        const amounts = new Map(usage.map(item => [item.id, item]));
        list.replaceChildren(...models.map(item => {
            const total = amounts.get(item.id);
            const test = textButton(t.llmTest, guard(async () => {
                if (!confirm(t.llmTestConfirm(item.name))) return;
                test.disabled = true;
                try {
                    await api(route + '/models/' + item.id + '/test', { confirmed: true });
                    changed(t.llmTestSuccess);
                    await refresh();
                } finally { test.disabled = false; }
            }));
            return el('section', { class: 'admin-entry' }, el('h3', {}, item.name), el('p', { class: 'muted' }, item.model + ' · ' + item.endpoint),
                total ? el('p', { class: 'muted' }, [t.llmMonthUsage((total.inputTokens + total.outputTokens).toLocaleString(effectiveLanguage(document.documentElement.lang))),
                    total.estimated ? t.llmEstimateOnly : null, total.usd == null ? null : t.llmCost(total.usd)].filter(Boolean).join(' · ')) : null,
                el('div', { class: 'preview-actions' }, textButton(t.change, guard(() => editModel(api, item, refresh))), test,
                    textButton(t.llmDelete, guard(async () => {
                        if (!confirm(t.llmDeleteConfirm(item.name))) return;
                        await api(route + '/models/' + item.id, undefined, { method: 'DELETE' });
                        await refresh();
                    }))));
        }));
    });
    const node = el('section', { class: 'settings-section', hidden: true },
        el('h2', {}, t.modelsTitle), textButton(t.llmAddModel, guard(() => editModel(api, null, refresh)), 'primary'), list);
    return { node, refresh };
}

export class LlmSearch {
    constructor({ api, guard, render, openChat, filters }) {
        Object.assign(this, { api, guard, render, openChat, filters });
        this.models = [];
        this.transcript = el('div', { class: 'model-transcript', 'aria-live': 'polite' });
        this.model = el('select', { 'aria-label': t.llmSearchModel });
        this.query = el('input', { type: 'search', 'aria-label': t.llmMessage, placeholder: t.llmQuery, maxlength: '1000', required: true });
        this.submit = el('button', { type: 'submit', class: 'primary' }, t.llmRun);
        this.cancel = textButton(t.llmStopQuery, () => this.controller?.abort());
        this.cancel.hidden = true;
        this.newThread = textButton(t.llmNewThread, () => this.reset());
        this.chat = textButton(t.llmOpenThread, guard(() => this.openChat(this.chatId)));
        this.chat.hidden = true;
        this.status = el('p', { role: 'status', class: 'muted' });
        this.form = el('form', { class: 'search-form', hidden: true },
            el('div', { class: 'query-field' }, this.query), this.model, this.submit, this.cancel);
        this.panel = el('div', { class: 'model-dialog' }, el('div', { class: 'preview-actions' }, this.newThread, this.chat),
            this.status, this.transcript);
        this.form.addEventListener('submit', guard(async event => { event.preventDefault(); await this.search(); }));
        this.model.addEventListener('change', () => this.reset());
    }

    async load() {
        const previous = this.model.value;
        this.models = (await this.api(route + '/models')).filter(item => item.tasks.includes('search'));
        this.model.replaceChildren(...this.models.map(item => option(item.id, item.name)));
        if (this.models.some(item => item.id === previous)) this.model.value = previous;
        else if (this.thread) this.reset();
        this.status.textContent = this.models.length ? '' : t.llmConnectSearch;
        this.submit.disabled = !this.models.length;
    }

    reset() {
        this.thread = this.chatId = null;
        this.chat.hidden = true;
        this.transcript.replaceChildren();
        this.render([]);
    }

    async search() {
        const text = this.query.value.trim(), model = this.models.find(item => item.id === this.model.value);
        if (!text || !model || this.controller) return;
        const chosen = (await this.api('/collections')).filter(item => model.collections.includes(item.id)).map(item => item.name);
        const scope = model.sources.join(', ') + ' · ' + model.types.map(key => t.llmTypes[key]).join(', ');
        if (!confirm(t.llmSearchConfirm(model.name, chosen.join(', '), scope, model.contextCharacters))) return;
        const controller = new AbortController();
        this.controller = controller;
        this.submit.disabled = this.model.disabled = this.newThread.disabled = true;
        this.cancel.hidden = false;
        this.status.textContent = t.llmSearching;
        try {
            const result = await this.api(route + '/search', { modelId: model.id, text, thread: this.thread, confirmed: true, reviewStamp: model.reviewStamp,
                filters: this.filters() }, { signal: controller.signal });
            this.thread = result.thread;
            this.chatId = result.chatId;
            this.chat.hidden = false;
            this.query.value = '';
            this.transcript.append(el('section', {}, el('strong', {}, t.userRole), el('p', {}, text)),
                el('section', {}, el('strong', {}, model.name), el('p', {}, result.answer)));
            this.transcript.scrollTop = this.transcript.scrollHeight;
            this.render(result.items);
            this.status.textContent = '';
        } catch (reason) { this.status.textContent = reason.name === 'AbortError' ? t.llmQueryStopped : reason.message; }
        finally {
            this.controller = null;
            this.submit.disabled = this.model.disabled = this.newThread.disabled = false;
            this.cancel.hidden = true;
        }
    }
}

export function createJobControls(api, guard, findings) {
    const list = el('div', { class: 'admin-list' });
    const schedulesList = el('div', { class: 'admin-list' });
    const jobsPanel = el('div', {}, list, el('h3', {}, t.llmSchedule), schedulesList);
    const number = new Intl.NumberFormat(effectiveLanguage(document.documentElement.lang), { maximumFractionDigits: 1 });
    let active = false;
    let refreshing = false;
    let polling;
    const refresh = guard(async () => {
        if (refreshing) return;
        refreshing = true;
        try {
            const [models, jobs, schedules] = await Promise.all([api(route + '/models'), api(route + '/jobs'), api(route + '/schedules')]);
            const names = new Map(models.map(model => [model.id, model.name]));
            list.replaceChildren(...jobs.map(job => {
                const action = (label, action) => textButton(label, guard(async () => {
                    await api(route + '/jobs/' + job.id, { action }, { method: 'PUT' });
                    await refresh();
                }));
                return el('section', { class: 'admin-entry' }, el('h3', {}, taskNames[job.task]),
                    el('p', {}, [names.get(job.modelId), t.llmJobStates[job.state], job.processed + ' / ' + job.total + ' ' +
                        (job.task === chatClassification ? t.wizardChatsUnit : job.task === 'vision' ? t.llmImagesUnit : t.llmParts),
                        job.scheduled ? t.llmScheduled : null].filter(Boolean).join(' · ')),
                    el('progress', { max: Math.max(1, job.total), value: job.processed, 'aria-label': taskNames[job.task] }),
                    job.state === 'running' && job.partsPerMinute > 0 ? el('p', { class: 'muted' },
                        (job.task === chatClassification ? t.wizardChatsRate : job.task === 'vision' ? t.llmImagesRate : t.llmRate)(number.format(job.partsPerMinute)) + ' · ' +
                        t.llmRemaining(number.format(Math.max(1, Math.ceil(job.secondsRemaining / 60))))) : null,
                    job.error ? el('p', { class: 'muted' }, t.taskError(job.error)) : null,
                    el('div', { class: 'preview-actions' },
                        ['queued', 'running'].includes(job.state) ? action(t.wizardPause, 'pause') : null,
                        ['paused', 'failed'].includes(job.state) ? action(t.wizardResume, 'resume') : null,
                        ['queued', 'running', 'paused', 'failed'].includes(job.state) ? action(t.wizardStop, 'stop') : null,
                        job.task === 'vision' && job.processed > 0 ? textButton(t.llmVisionResults, guard(() => findings('vision', job.id))) : null));
            }));
            schedulesList.replaceChildren(...schedules.map(schedule => el('div', { class: 'admin-entry' },
                el('p', {}, [taskNames[schedule.task], names.get(schedule.modelId),
                    t.llmScheduleEvery(schedule.intervalMinutes, schedule.minimumParts, schedule.task === 'vision')].filter(Boolean).join(' · ')),
                el('p', { class: 'muted' }, schedule.enabled ? t.llmScheduleNext(new Date(schedule.nextAt).toLocaleString(effectiveLanguage(document.documentElement.lang))) : t.llmScheduleInactive,
                    schedule.enabled && t.llmScheduleStates[schedule.status] ? ' · ' + t.llmScheduleStates[schedule.status] : ''),
                schedule.enabled ? textButton(t.llmSchedulePause, guard(async () => {
                    await api(route + '/schedules/' + schedule.id, {}, { method: 'DELETE' });
                    await refresh();
                })) : null)));
        } finally { refreshing = false; }
    });
    function setActive(value) {
        if (active === value) return;
        active = value;
        if (value) polling = setInterval(() => {
            if (!document.hidden && !jobsPanel.closest('[hidden]') && !jobsPanel.contains(document.activeElement)) refresh();
        }, 5000);
        else clearInterval(polling);
    }
    async function schedule() {
        const models = (await api(route + '/models')).filter(model => scheduleTasks.some(task => scheduleAllows(model, task)));
        const popup = modal(t.llmSchedule);
        if (!models.length) { popup.dialog.append(el('p', {}, t.llmSchedulePickModel)); popup.show(); return; }
        const picker = el('select', {}, ...models.map(model => option(model.id, model.name)));
        const task = el('select');
        const interval = el('input', { type: 'number', required: true, min: 15, max: 43200, value: 1440 });
        const minimum = el('input', { type: 'number', required: true, min: 1, max: 100000, value: 10 });
        const check = el('input', { type: 'checkbox', required: true });
        const scope = el('p', { class: 'muted' });
        const imageScope = el('p', { class: 'muted', hidden: true }, t.llmVisionScheduleScope);
        const minimumField = label(t.llmScheduleMinimum, minimum);
        const updateTask = () => {
            check.checked = false;
            imageScope.hidden = task.value !== 'vision';
            minimumField.firstElementChild.textContent = imageScope.hidden ? t.llmScheduleMinimum : t.llmScheduleImages;
        };
        const updateScope = () => {
            const model = models.find(item => item.id === picker.value);
            task.replaceChildren(...scheduleTasks.filter(item => scheduleAllows(model, item))
                .map(item => option(item, taskNames[item])));
            scope.textContent = t.llmScheduleScope(model.sources.join(', '), number.format(model.dayTokens), number.format(model.monthTokens));
            updateTask();
        };
        picker.addEventListener('change', updateScope);
        task.addEventListener('change', updateTask);
        updateScope();
        const form = el('form', { class: 'settings-section' }, label(t.llmModel, picker), label(t.llmTask, task),
            label(t.llmScheduleInterval, interval), minimumField, scope, imageScope,
            el('label', { class: 'choice-line' }, check, t.llmScheduleConfirm),
            el('button', { type: 'submit', class: 'primary' }, t.llmScheduleEnable));
        form.addEventListener('submit', guard(async event => {
            event.preventDefault();
            const model = models.find(item => item.id === picker.value);
            try {
                await api(route + '/schedules', { modelId: model.id, task: task.value, intervalMinutes: interval.valueAsNumber,
                    minimumParts: minimum.valueAsNumber, confirmed: check.checked, reviewStamp: model.reviewStamp });
                popup.dialog.close();
                await refresh();
            } catch (reason) { popup.showError(reason); }
        }));
        popup.dialog.append(form);
        popup.show();
    }
    async function queue(task) {
        const models = (await api(route + '/models')).filter(model => model.tasks.includes(task));
        const popup = modal(taskNames[task]);
        if (!models.length) {
            popup.dialog.append(el('p', {}, t.llmAllowTask));
            popup.show();
            return;
        }
        const picker = el('select', {}, ...models.map(model => option(model.id, model.name)));
        const estimate = el('p', { role: 'status' });
        const check = el('input', { type: 'checkbox' });
        const submit = el('button', { type: 'submit', class: 'primary', disabled: true }, t.llmStartAnalysis);
        let current;
        const load = guard(async () => {
            const id = picker.value;
            current = null;
            check.checked = false;
            submit.disabled = true;
            estimate.textContent = t.wizardEstimating;
            try {
                const data = await api(route + '/jobs/estimate', { modelId: id, task }, { signal: popup.signal });
                if (picker.value !== id) return;
                current = data;
                estimate.textContent = data.parts
                    ? t.wizardEstimate(data.parts, data.upperInput + data.upperOutput,
                        data.estimatedUsd == null ? null : Number(data.estimatedUsd.toFixed(5)), data.sources.join(', '), '')
                    : t.llmNoParts;
            } catch (reason) { popup.showError(reason); estimate.textContent = ''; }
        });
        const form = el('form', {}, label(t.llmModel, picker), estimate,
            el('label', { class: 'choice-line' }, check, t.llmSendExcerpts), submit);
        picker.addEventListener('change', load);
        check.addEventListener('change', () => { submit.disabled = !check.checked || !current?.parts; });
        form.addEventListener('submit', guard(async event => {
            event.preventDefault();
            if (!check.checked || !current?.parts || submit.disabled) return;
            submit.disabled = true;
            try {
                await api(route + '/jobs', { modelId: picker.value, task, confirmed: true, reviewStamp: current.reviewStamp });
                popup.dialog.close();
                await refresh();
                onQueued?.();
            } catch (reason) { popup.showError(reason); }
            finally { submit.disabled = !check.checked; }
        }));
        popup.dialog.append(form);
        popup.show();
        await load();
    }
    let onQueued;
    return { list: jobsPanel, refresh, queue, schedule, setActive, afterQueue(callback) { onQueued = callback; } };
}

export async function analyzeImage(api, item) {
    const models = await api(route + '/images/' + item.id + '/models');
    const popup = modal(t.llmVision);
    if (!models.length) { popup.dialog.append(el('p', {}, t.llmVisionUnavailable));popup.show();return; }
    const picker = el('select', {}, ...models.map(model => option(model.id, model.name)));
    const estimate = el('p', { class: 'muted' });
    const endpoint = el('p', { class: 'muted' });
    const result = el('div', { role: 'status' });
    const confirm = el('input', { type: 'checkbox', required: true });
    const submit = el('button', { type: 'submit', class: 'primary' }, t.llmVisionSend);
    const form = el('form', { class: 'settings-section' }, label(t.llmModel, picker), endpoint, estimate,
        el('label', { class: 'choice-line' }, confirm, t.llmVisionConsent), submit, result);
    function update() {
        const model = models.find(entry => entry.id === picker.value);
        endpoint.textContent = model.endpoint + ' · ' + model.model;
        estimate.textContent = t.llmVisionBudget(model.estimatedInput + model.outputTokens, model.estimatedUsd);
        confirm.checked = false;
    }
    update();
    picker.addEventListener('change', update);
    form.addEventListener('submit', async event => {
        event.preventDefault();
        if (!confirm.checked || submit.disabled) return;
        const model = models.find(entry => entry.id === picker.value);
        picker.disabled = submit.disabled = true;
        result.textContent = t.llmVisionWorking;
        popup.error.hidden = true;
        try {
            const data = await api(route + '/images/' + item.id,
                { modelId: model.id, confirmed: true, reviewStamp: model.reviewStamp }, { signal: popup.signal });
            result.replaceChildren(el('p', { class: 'project-description' }, data.description),
                el('p', { class: 'muted' }, t.llmVisionUsage(data.inputTokens, data.outputTokens, data.usd)));
        } catch (reason) { popup.showError(reason);result.textContent = ''; }
        finally { picker.disabled = submit.disabled = confirm.checked = false; }
    });
    popup.dialog.append(form);
    popup.show();
}

export async function showFindings({ api, guard, task, openItem, changed, job, beforeOpen }) {
    const chatTask = task === chatClassification;
    const title = task === 'projects' ? t.llmProjectFindings : task === 'memory' ? t.memoryConflicts :
        task === 'vision' ? t.llmVisionResults : taskNames[task];
    const popup = modal(title, true);
    const content = el('div', { class: 'findings-list' });
    const more = textButton(t.nextPage, guard(() => load(offset + 40)));
    const back = textButton(t.previousPage, guard(() => load(Math.max(0, offset - 40))));
    let offset = 0;
    async function load(page) {
        const rows = await api(route + '/findings/' + task + '?offset=' + page + (job ? '&job=' + job : ''), undefined, { signal: popup.signal });
        if (page > 0 && rows.length === 0) return load(Math.max(0, page - 40));
        offset = page;
        back.disabled = page === 0;
        more.disabled = rows.length < 40;
        popup.error.hidden = true;
        content.replaceChildren(...(rows.length ? rows.map(item => {
            const name = chatTask ? chatCategoryNames.name(item.category) || item.name : item.name;
            const resolve = async apply => {
                if (apply && !confirm(task === 'projects' ? t.llmApplyLinks(item.name) :
                    chatTask ? t.wizardChatCategoryConfirm(name) : t.wizardCategoryConfirm)) return;
                try {
                    await api(route + '/findings/' + item.id, { confirmed: apply }, { method: 'PUT' });
                    if (apply) await changed(chatTask ? t.chatCategorySaved : t.projectSaved);
                    if (!popup.signal.aborted) await load(offset);
                } catch (error) { popup.showError(error); }
            };
            const links = item.items.map(source => textButton(source.name, guard(async () => {
                popup.dialog.close();
                beforeOpen?.();
                await openItem(source);
            })));
            return el('section', { class: 'admin-entry' }, el('h3', {}, name), el('p', { class: 'project-description' }, item.description),
                el('div', { class: 'preview-actions' }, ...links), el('div', { class: 'dialog-actions' },
                    task === 'projects' || task === 'classify' || chatTask ? textButton(t.apply, guard(() => resolve(true)), 'primary') : null,
                    textButton(task === 'projects' ? t.decline : t.markReviewed, guard(() => resolve(false)))));
        }) : [el('p', { class: 'muted' }, t.llmNoFindings)]));
    }
    popup.dialog.append(content, el('div', { class: 'dialog-actions' }, back, more));
    popup.show();
    await load(0).catch(popup.showError);
}
