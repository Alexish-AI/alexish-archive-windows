import { ObjectList, PanelLayout, byteText, dateText, element as el, iconButton, objectKey, textButton } from './workspace-components.js';
import { ObjectPreview, thumbnailUrl } from './workspace-preview.js';
import { ChatPositions, ChatPresentation } from './chat-presentation.js';
import { chooseProject, createProjectsView } from './workspace-projects.js';
import { chooseLibrary, LibraryControls } from './workspace-library.js';
import { chatClassification, LlmSearch, showFindings } from './workspace-llm.js';
import { SearchControls, option } from './workspace-search.js';
import { createSettings } from './workspace-settings.js';
import { memoryCategories, sections, setLanguage, strings as t, types } from './workspace-strings.js';
import { chatCategoryNames, chatCategoryPreference } from './chat-categories.js';
import { createOperationCenter } from './operation-center.js';
import { ReaderZoom } from './reader-zoom.js';
import { effectiveLanguage } from './locales/languages.js';
import { createHelpView, helpTrigger } from './workspace-help.js';

const $ = selector => document.querySelector(selector);
const pageSize = 60;
const views = new Map();
const navigation = new Map();
let active;
let hideNotice;
let preferences = {};
let helpOrigin = null;
let helpOriginFocus = null;
let facets;
let chatPresentation, chatPositions, readerZoom;
let operationCenter;
let statusTimer = null;
let statusRequest = null;
let statusEpoch = 0;
const general = { start: 'search', theme: 'system' };
const sectionOrder = ['search', 'chats', 'projects', 'library', 'memory', 'archive', 'settings', 'help'];

async function api(path, body, { method, signal, keepalive } = {}) {
    const response = await fetch('/api' + path, {
        method: method || (body === undefined ? 'GET' : 'POST'), signal, keepalive,
        headers: { 'X-Archive-UI': '1', ...(body === undefined ? {} : { 'Content-Type': 'application/json' }) },
        body: body === undefined ? undefined : JSON.stringify(body)
    });
    if (response.status === 499) {
        const error = new Error(t.operationCancelled);
        error.name = 'AbortError';
        throw error;
    }
    if (!response.ok) {
        const reason = await response.json().catch(() => null);
        const error = Error(reason?.error || t.error + ' ' + response.status);
        error.status = response.status;
        throw error;
    }
    return response.status === 204 ? undefined : response.json().catch(() => null);
}

function sourceChoices(values, onChange) {
    const summary = el('summary', {}, t.source);
    const fields = el('div', { class: 'project-filter-values' });
    const boxes = [];
    const node = el('details', { class: 'project-filter source-filter', 'aria-label': t.source }, summary, fields);
    const current = () => boxes.filter(box => box.checked).map(box => box.value);
    const updateSummary = () => { const count = current().length; summary.textContent = count ? t.source + ' (' + count + ')' : t.source; };
    const render = (next, selected = []) => {
        boxes.length = 0;
        const chosen = new Set(selected);
        fields.replaceChildren(...next.map(value => {
            const box = el('input', { type: 'checkbox', value });
            box.checked = chosen.has(value);
            boxes.push(box);
            return el('label', { class: 'choice-line' }, box, value);
        }));
        updateSummary();
    };
    node.addEventListener('change', event => {
        if (event.target instanceof HTMLInputElement && event.target.type === 'checkbox') { updateSummary(); onChange(); }
    });
    render(values);
    return { node, values: current, replace(next) { const selected = current(); render(next, selected.filter(value => next.includes(value))); } };
}

function notice(message, error = false) {
    const bar = $('#notice');
    clearTimeout(hideNotice);
    bar.textContent = message;
    bar.classList.toggle('is-error', error);
    bar.hidden = false;
    if (!error) hideNotice = setTimeout(() => { bar.hidden = true; }, 3500);
}

const report = error => notice(error.message, true);
const guard = callback => async (...args) => {
    try { return await callback(...args); }
    catch (error) { if (error.name !== 'AbortError') report(error); }
};

const writes = new Map();
function persist(key, value, keepalive = false) {
    const copy = JSON.parse(JSON.stringify(value));
    const request = (writes.get(key) || Promise.resolve()).catch(() => {}).then(async () => {
        await api('/workspace/preferences/' + encodeURIComponent(key), copy, { method: 'PUT', keepalive });
        preferences[key] = copy;
    });
    writes.set(key, request);
    request.finally(() => { if (writes.get(key) === request) writes.delete(key); }).catch(() => {});
    return request;
}

const saveLayout = (key, value, keepalive) => persist(key, value, keepalive).catch(report);
function theme() {
    const root = document.documentElement;
    root.dataset.theme = ['light', 'dark'].includes(general.theme) ? general.theme : 'system';
    const font = ['Segoe UI', 'Arial', 'Verdana'].includes(general.font) ? general.font : 'Segoe UI';
    const code = ['Consolas', 'Cascadia Mono', 'Courier New'].includes(general.codeFont) ? general.codeFont : 'Consolas';
    const size = (value, fallback) => (Number.isFinite(value) && value >= 11 && value <= 22 ? value : fallback) + 'px';
    root.style.setProperty('--ui-font', font);
    root.style.setProperty('--ui-size', size(general.fontSize, 14));
    root.style.setProperty('--chat-size', size(general.chatFontSize, 14));
    root.style.setProperty('--doc-size', size(general.documentFontSize, 14));
    root.style.setProperty('--code-font', code);
    root.style.setProperty('--row-size', (({ dense: 24, normal: 28, spacious: 34 })[general.density] || 28) + 'px');
    root.dataset.density = ['dense', 'normal', 'spacious'].includes(general.density) ? general.density : 'normal';
}

async function projectsChanged(message, id) {
    if (message) notice(message);
    const options = await api('/workspace/projects/options');
    facets.projects = options;
    for (const view of views.values()) {
        view.search?.setProjects(options);
        if (view.list) view.stale = true;
    }
    await views.get('projects')?.refresh(id);
    if (active?.list) await refresh(active, active.offset, true);
}

const manageProjects = items => chooseProject(items, { api, changed: projectsChanged, preferences, persist: saveLayout });
async function librariesChanged(message, id) {
    if (message) notice(message);
    const library = views.get('library');
    await library?.library.load(id);
    for (const view of views.values()) if (view.list) view.stale = true;
    if (active?.list) await refresh(active, id ? 0 : active.offset, !id);
    await views.get('projects')?.refresh();
}
async function goToProject(item) {
    if (item.archived) return;
    const view = await activate('projects');
    await view.open(item.id);
}
async function openWorkspaceItem(item, section = item.archived ? 'archive' : ({ chat: 'chats', memory: 'memory' })[item.entity] || 'search') {
    const view = await activate(section);
    if (view.previewPanel.collapsed) view.layout.setCollapsed(view.previewPanel, false);
    await view.preview.open(item);
}
async function openFindingItem(item) {
    let details = item;
    if (item.entity === 'file') {
        const response = await api('/workspace/items', { name: item.name, limit: 100 });
        details = response.items.find(result => objectKey(result) === objectKey(item)) || item;
    }
    await openWorkspaceItem(details, item.entity === 'memory' ? 'memory' : 'search');
}
const findings = (task, job, beforeOpen) => showFindings({ api, guard, task, job, beforeOpen,
    openItem: task === chatClassification ? openWorkspaceItem : openFindingItem,
    changed: task === chatClassification ? chatCategoryChanged : projectsChanged });
async function chatCategoryChanged() {
    notice(t.chatCategorySaved);
    const chats = views.get('chats');
    if (!chats) return;
    chats.stale = true;
    if (active === chats && chats.chatCategory.value) {
        await refresh(chats, chats.offset, true);
    } else if (active !== chats) {
        chats.preview.clear();
    }
}

const columns = {
    name: ['name', 'name', 265], type: ['type', 'type', 110, item => types[item.type]?.[0] || item.type],
    format: ['format', 'format', 86, item => item.format ? item.format.toUpperCase() : t.unknown],
    added: ['added', 'added', 132, (item, state) => dateText(item.archiveAddedAt || item.added, state.date)],
    changed: ['changed', 'changed', 160, (item, state) => dateText(item.archiveModifiedAt || item.changed, state.date)],
    sourceCreated: ['sourceCreated', 'sourceCreated', 150, (item, state) => dateText(item.sourceCreatedAt, state.date)],
    sourceUpdated: ['sourceUpdated', 'sourceUpdated', 150, (item, state) => dateText(item.sourceUpdatedAt, state.date)],
    exported: ['exported', 'exportedAt', 132, (item, state) => dateText(item.exportedAt, state.date)],
    archiveAdded: ['archiveAdded', 'archiveAdded', 150, (item, state) => dateText(item.archiveAddedAt || item.added, state.date)],
    archiveModified: ['archiveModified', 'archiveModified', 150, (item, state) => dateText(item.archiveModifiedAt || item.changed, state.date)],
    linkedMessage: ['linkedMessage', 'linkedMessageTime', 150, (item, state) => dateText(item.linkedMessageTime, state.date)],
    archivedAt: ['archivedAt', 'archiveDate', 155, (item, state) => dateText(item.archivedAt, state.date)],
    date: ['date', 'date', 118, (item, state) => dateText(state.chatDate === 'added' ? (item.archiveAddedAt || item.added) : (item.archiveModifiedAt || item.changed), state.date)],
    size: ['size', 'size', 88, (item, state) => byteText(item.size, state.bytes)],
    source: ['source', 'source', 115], model: ['model', 'model', 128], chat: ['chat', 'originalChat', 170, item => item.chatName || t.unknown],
    project: ['project', 'projectLinks', 155, item => item.projects?.length ? item.projects.map(project => project.name).join(', ') : t.unknown],
    relevance: ['relevance', 'relevance', 118, item => item.relevance === null ? t.unknown : Number(item.relevance).toLocaleString(effectiveLanguage(document.documentElement.lang), { maximumFractionDigits: 3 })]
};
const available = {
    search: ['name', 'type', 'format', 'added', 'changed', 'sourceCreated', 'sourceUpdated', 'exported', 'archiveAdded', 'archiveModified', 'linkedMessage', 'size', 'source', 'model', 'project', 'chat', 'relevance'],
    chats: ['name', 'date', 'sourceCreated', 'sourceUpdated', 'exported', 'archiveAdded', 'archiveModified'],
    library: ['name', 'format', 'type', 'added', 'changed', 'sourceCreated', 'sourceUpdated', 'exported', 'archiveAdded', 'archiveModified', 'linkedMessage', 'size', 'source', 'model', 'chat'],
    memory: ['name', 'source', 'model', 'added', 'changed', 'sourceCreated', 'sourceUpdated', 'exported', 'archiveAdded', 'archiveModified', 'size'],
    archive: ['name', 'type', 'archivedAt', 'added', 'changed', 'sourceCreated', 'sourceUpdated', 'exported', 'archiveAdded', 'archiveModified', 'size', 'source', 'model']
};
const defaultVisible = {
    search: ['name', 'type', 'format', 'added', 'changed', 'size'],
    chats: ['name', 'date'],
    library: ['name', 'added', 'size', 'chat'],
    memory: ['name', 'source', 'changed', 'archiveAdded', 'sourceCreated', 'sourceUpdated', 'size'],
    archive: ['name', 'type', 'archivedAt', 'source']
};

function cell(name, section) {
    if (section === 'chats' && name === 'date') return {
        id: 'date', label: state => chatDateLabel(state.chatDate), width: 200,
        format: chatDateText, headerTitle: state => chatDateHint(state.chatDate), cellTitle: chatDateTitle
    };
    const [id, label, width, format] = columns[name];
    if (section === 'chats' && id === 'name')
        return { id, label: t.chatName, width, format: item => [item.source, item.name].filter(Boolean).join(' · ') };
    return { id, label: id === 'name' && section === 'chats' ? t.chatName : t[label], width, format };
}

function chatDateLabel(choice) {
    return t[({
        lastMessage: 'chatDateLastMessage', created: 'chatDateCreated',
        added: 'chatDateAdded', changed: 'chatDateChanged'
    })[choice] || 'chatDateLastMessage'];
}

function chatDateHint(choice) {
    return t[({
        lastMessage: 'chatDateLastMessageHint', created: 'chatDateCreatedHint',
        added: 'chatDateAddedHint', changed: 'chatDateChangedHint'
    })[choice] || 'chatDateLastMessageHint'];
}

function chatDateChoice(item, state) {
    if (state.chatDate === 'lastMessage') return { at: item.lastMessageAt, hint: t.chatDateLastMessageHint };
    if (state.chatDate === 'created') {
        if (item.sourceCreatedAt) return { at: item.sourceCreatedAt, hint: t.chatDateCreatedHint };
        return { at: item.firstMessageAt, hint: t.firstMessageDateFallback, inferred: true };
    }
    if (state.chatDate === 'added')
        return { at: item.archiveAddedAt || item.added, hint: t.chatDateAddedHint };
    return { at: item.archiveModifiedAt || item.changed, hint: t.chatDateChangedHint };
}

function chatDateText(item, state) {
    const choice = chatDateChoice(item, state);
    const text = dateText(choice.at, state.date);
    return choice.inferred && choice.at ? '≈ ' + text : text;
}

function chatDateTitle(item, state) {
    const choice = chatDateChoice(item, state);
    return choice.at ? choice.hint + ' · ' + dateText(choice.at, state.date) : t.unknown;
}

function setFocus(view, value) {
    if (!view?.layout) return;
    if (value) {
        view.focusPreviousPreview = view.previewPanel.collapsed;
        view.previewPanel.collapsed = false;
    } else if (view.focusPreviousPreview !== undefined) {
        view.previewPanel.collapsed = view.focusPreviousPreview;
        view.focusPreviousPreview = undefined;
    }
    view.layout.setFocus(value);
    view.focus.setAttribute('aria-pressed', String(value));
    view.focus.setAttribute('aria-label', value ? t.endFocusView : t.focusView);
    view.focus.title = value ? t.endFocusView : t.focusView;
}

function openPreview(view, item) {
    if (!item) return view.preview.clear();
    return view.preview.open(item, view.query);
}

async function setArchived(items, archived, removed = false) {
    if (!items.length) return;
    const objects = items.map(({ entity, id }) => ({ entity, id }));
    if (archived) {
        const { projects, libraries } = await api('/workspace/memberships', objects);
        const message = [removed ? t.removeImportConfirm : t.archiveSelectionConfirm,
            projects.length ? t.projectLinks + ' · ' + projects.join(', ') : '',
            libraries.length ? t.library + ' · ' + libraries.join(', ') : ''].filter(Boolean).join('\n\n');
        if (!confirm(message)) return;
    }
    await api('/workspace/archive', { items: objects, archived, removed }, { method: 'PUT' });
    await projectsChanged(archived ? t.archiveDone : t.archiveRestored);
}

function archiveActions(items) {
    const archive = items.filter(item => !item.archived), restore = items.filter(item => item.archived);
    return [
        ...(archive.length ? [[t.archiveSelection, guard(() => setArchived(archive, true))]] : []),
        ...(archive.length && archive.every(item => ['chat','memory','file'].includes(item.entity))
            ? [[t.removeImport, guard(() => setArchived(archive, true, true))]] : []),
        ...(restore.length ? [[t.archiveRestore, guard(() => setArchived(restore, false))]] : [])
    ];
}

function contextActions(view, item, selected) {
    const names = selected.length ? selected : [item];
    const actions = [
        [t.openPreview, guard(async () => {
            if (view.previewPanel.collapsed) view.layout.setCollapsed(view.previewPanel, false);
            await openPreview(view, item);
        })],
        [names.length > 1 ? t.copyNames : t.copyName, guard(() => navigator.clipboard.writeText(names.map(value => value.name).join('\n')))]
    ];
    if (item.chatId) actions.push([t.openChat, guard(() => goToChat(item))]);
    if (item.entity === 'project' && !item.archived) actions.push([t.openProject, guard(() => goToProject(item))]);
    const objects = names.filter(value => value.entity !== 'project');
    if (objects.length) actions.push([objects.length === 1 ? t.chatProjectLinks : t.projectLink, guard(() => manageProjects(objects))]);
    const materials = objects.filter(value => value.entity !== 'chat');
    if (materials.length) actions.push([t.libraryLink, guard(() => chooseLibrary(materials, { api, changed: librariesChanged }))]);
    actions.push(...(view.library?.context(item, selected) || []));
    actions.push(...archiveActions(names));
    return actions;
}

function buildView(id) {
    const view = { id, offset: 0 };
    const node = el('section', { class: 'workspace-view data-view view-' + id, 'aria-label': sections[id], hidden: true });
    const header = el('div', { class: 'view-header' });
    const title = el('h1', {}, sections[id]);
    const trailing = el('div', { class: 'view-tools' });
    const focus = iconButton('focus', t.focusView, () => setFocus(view, !view.layout.focused));
    focus.setAttribute('aria-pressed', 'false');
    trailing.append(focus);
    header.append(title, trailing);
    const count = el('span', { class: 'object-count', role: 'status' });
    const toolbar = el('div', { class: 'list-inline-tools' });
    const list = new ObjectList({
        id, columns: available[id].map(name => cell(name, id)), saved: preferences[id + '.list'], persist: saveLayout,
        defaults: { visible: defaultVisible[id], sort: id === 'search' ? 'relevance' : id === 'chats' ? 'date' : id === 'archive' ? 'archivedAt' : 'added', desc: true },
        select: guard(item => { view.library?.updateActions(); return openPreview(view, item); }), sort: guard(() => refresh(view)),
        thumbnail: ['search', 'library'].includes(id) ? thumbnailUrl : null,
        context: (item, selection) => contextActions(view, item, selection)
    });
    toolbar.append(list.controls);
    const preview = new ObjectPreview(api, report, guard(async (info, item) => {
        notice(info);
        view.preview.clear();
        await refresh(view, view.offset, true);
        if (item) {
            const current = view.list.items.find(value => objectKey(value) === objectKey(item));
            if (current) await openPreview(view, { ...current, matchId: item.matchId });
        }
        for (const other of views.values()) if (other !== view && other.list) other.stale = true;
    }), guard(goToChat), { openProject: guard(goToProject), manageProjects: guard(manageProjects), setArchived: guard(setArchived),
        presentation: chatPresentation, positions: chatPositions, categoryChanged: chatCategoryChanged, zoom: readerZoom });
    const layout = new PanelLayout(id, preferences[id + '.layout'], saveLayout);
    layout.onRestoreFocus = () => setFocus(view, false);
    Object.assign(view, { node, list, layout, preview, focus, count });
    node.append(header);

    if (id === 'search') {
        const mode = el('div', { class: 'search-modes', role: 'group', 'aria-label': t.searchMode });
        const ordinary = textButton(t.ordinary, guard(() => switchMode(false)));
        const llm = textButton(t.withLlm, guard(() => switchMode(true)));
        ordinary.setAttribute('aria-pressed', 'true');
        llm.setAttribute('aria-pressed', 'false');
        mode.append(ordinary, llm);
        title.after(mode);
        view.search = new SearchControls(facets, preferences['search.presets'], persist, () => refresh(view), guard, preferences['search.filterGroups']);
        view.stopSearch = textButton(t.cancelSearch, () => {
            if (!view.request) return;
            view.request.abort();
            view.list.setPage([], 0, 0, pageSize, () => {});
            view.preview.clear();
            view.count.textContent = t.searchCancelled;
            view.search.query.focus();
        });
        view.stopSearch.hidden = true;
        view.search.form.append(view.stopSearch);
        node.append(view.search.form);
        layout.add('filters', t.filters, view.search.panel, { side: 'left', width: 218, min: 168, max: 365 });
        view.llm = new LlmSearch({ api, guard, openChat: id => goToChat({ entity: 'chat', chatId: id }),
            filters: () => {
                const current = view.search.parameters();
                return current.types.length || current.sources.length || current.models.length || current.projectId || current.withoutProject ||
                    current.name || current.extension || current.minBytes !== null || current.maxBytes !== null || current.addedFrom ||
                    current.addedBefore || current.changedFrom || current.changedBefore ? current : null;
            }, render: items => {
            view.modelResults = items;
            if (!view.llmMode) return;
            view.query = {};
            view.count.textContent = t.resultsCount(items.length);
            view.list.setPage(orderModelResults(view, items), items.length, 0, pageSize, () => {});
            view.preview.clear();
        } });
        const dialog = layout.addBottom('model-dialog', t.llmDialog, view.llm.panel, { height: 224 });
        dialog.box.classList.add('model-dialog-region');
        dialog.handle.classList.add('model-dialog-handle');
        node.append(view.llm.form);
        function state(current) {
            view.llmMode = current;
            node.classList.toggle('llm-mode', current);
            view.search.form.hidden = current;
            view.llm.form.hidden = !current;
            ordinary.setAttribute('aria-pressed', String(!current));
            llm.setAttribute('aria-pressed', String(current));
        }
        async function switchMode(current) {
            if (!!view.llmMode === current) return;
            if (current) {
                view.request?.abort();
                view.ordinaryState = { offset: view.offset, selected: [...view.list.selected], active: view.list.active,
                    item: view.preview.item, scroll: view.list.scroll.scrollTop };
                state(true);
                layout.apply();
                await view.llm.load();
                view.llm.render(view.modelResults || []);
            } else {
                const saved = view.ordinaryState;
                state(false);
                layout.apply();
                view.list.selected = new Set(saved.selected);
                view.list.active = saved.active;
                await refresh(view, saved.offset, true);
                view.list.scroll.scrollTop = saved.scroll;
                if (saved.item) await openPreview(view, saved.item);
            }
        }
    }
    if (id === 'library') {
        view.library = new LibraryControls({ api, facets, guard, report, view, refresh: () => refresh(view),
            changed: librariesChanged, columns: available.library.map(key => cell(key, id)), preferences, persist: saveLayout });
        view.load = async () => { if (!view.loaded) await view.library.load(); };
        trailing.prepend(view.library.create);
        layout.add('categories', t.categories, view.library.node, { side: 'left', width: 205, min: 155, max: 365 });
    }
    if (['chats', 'memory', 'library', 'archive'].includes(id)) {
        const source = sourceChoices(facets.sources, guard(() => refresh(view)));
        view.source = source;
        toolbar.prepend(source.node);
        if (id === 'library') trailing.prepend(textButton(t.unlinkedFiles, guard(() => unlinkedFiles(source.values()))));
    }
    if (id === 'chats' || id === 'memory') {
        const model = el('select', { class: 'model-filter', 'aria-label': t.modelFilter },
            option('', t.allModels), ...facets.models.map(value => option(value, value)));
        model.addEventListener('change', guard(() => refresh(view)));
        view.model = model;
        toolbar.prepend(model);
    }
    if (id === 'chats') {
        const category = el('select', { 'aria-label': t.chatCategory }, option('', t.allChatCategories),
            ...chatCategoryNames.entries().map(([key, name]) => option(key, name)), option('uncategorized', t.chatUncategorized));
        chatCategoryNames.addEventListener('change', () => {
            for (const entry of category.options)
                if (Object.hasOwn(chatCategoryNames.defaults, entry.value)) entry.textContent = chatCategoryNames.name(entry.value);
        });
        category.addEventListener('change', guard(() => refresh(view)));
        view.chatCategory = category;
        toolbar.prepend(category);
    }
    if (id === 'memory') {
        const categories = el('div', { class: 'category-list' });
        for (const [category, label] of [['', t.memoryAll], ...Object.entries(memoryCategories), ['uncategorized', t.memoryUncategorized]]) {
            const button = textButton(label, guard(async () => {
                view.memoryCategory = category;
                for (const entry of categories.children) entry.setAttribute('aria-pressed', String(entry === button));
                await refresh(view);
            }));
            button.setAttribute('aria-pressed', String(!category));
            categories.append(button);
        }
        categories.append(textButton(t.memoryConflicts, guard(() => findings('memory'))));
        layout.add('categories', t.categories, categories, { side: 'left', width: 184, min: 145, max: 345 });
    }
    if (id === 'archive') {
        const filter = el('select', { 'aria-label': t.objectType }, option('', t.allTypes),
            ...Object.entries(types).map(([key, names]) => option(key, names[1])));
        filter.addEventListener('change', guard(() => refresh(view)));
        view.type = filter;
        toolbar.prepend(filter);
    }
    if (list.thumbnail) {
        const modes = new Map();
        for (const [mode, label] of [['list', t.rows], ['grid', t.thumbnails]]) {
            const button = iconButton(mode, label, () => {
                list.setMode(mode);
                for (const [value, control] of modes) control.setAttribute('aria-pressed', String(value === mode));
            });
            button.setAttribute('aria-pressed', String(mode === list.state.mode));
            modes.set(mode, button);
        }
        trailing.prepend(el('div', { class: 'segmented', role: 'group', 'aria-label': t.previewModes }, ...modes.values()));
    }
    const filters = view.source ? el('div', { class: 'workspace-source-filters' },
        view.model, view.chatCategory) : null;
    const listBox = el('div', { class: 'list-pane' }, filters, view.library?.toolbar, list.node);
    const listLabel = id === 'search' ? t.results : t.listLabel;
    const listHeader = el('div', { class: 'list-pane-header' }, count, toolbar);
    view.resultsPanel = layout.add('list', listLabel, listBox, { header: listHeader });
    view.previewPanel = layout.add('preview', t.preview, preview.node, {
        side: 'right', width: id === 'chats' ? 770 : 370, min: 220, max: 1250
    });
    node.append(layout.node);
    return view;
}

async function goToChat(item) {
    const parentArchived = item.parentArchived || item.entity === 'chat' && item.archived;
    const target = await activate(parentArchived ? 'archive' : 'chats');
    const matchId = item.entity === 'file' ? item.matchId : null;
    const chat = { entity: 'chat', type: 'chat', id: item.chatId, name: item.chatName, source: item.source,
        model: item.model, archived: !!parentArchived, matchId };
    const entry = target.list.items.find(value => objectKey(value) === objectKey(chat));
    if (entry) {
        target.list.selected = new Set([objectKey(entry)]);
        target.list.active = objectKey(entry);
        target.list.updateSelection();
    }
    if (target.previewPanel.collapsed) target.layout.setCollapsed(target.previewPanel, false);
    await target.preview.open(chat);
}

async function refresh(view, offset = 0, keepScroll = false) {
    if (view.llmMode) {
        const items = view.modelResults || [];
        view.list.setPage(orderModelResults(view, items), items.length, 0, pageSize, () => {}, { keepScroll });
        return;
    }
    const pending = view.request;
    pending?.abort();
    const controller = view.request = new AbortController();
    const { signal } = controller;
    view.offset = offset;
    const params = {
        ...(view.search ? view.search.parameters() : {}),
        ...(view.library?.params() || {}),
        ...(view.memoryCategory ? { memoryCategory: view.memoryCategory } : {}),
        ...(view.chatCategory?.value ? { chatCategory: view.chatCategory.value } : {}),
        ...(view.type?.value ? { types: [view.type.value] } : {}),
        ...(view.source?.values().length ? { sources: view.source.values() } : {}),
        ...(view.model?.value ? { models: [view.model.value] } : {}),
        section: view.id, offset, limit: pageSize, descending: view.list.state.desc,
        sort: view.list.state.sort === 'date' ? view.list.state.chatDate : view.list.state.sort
    };
    view.query = params;
    view.resultsPanel.box.setAttribute('aria-busy', 'true');
    view.count.textContent = view.stopSearch ? t.searching : t.loading;
    if (view.stopSearch) view.stopSearch.hidden = false;
    if (!keepScroll) view.preview.clear();
    try {
        // Start immediately when idle. Coalesce successive changes during a
        // running request before handing another query to PostgreSQL.
        if (view.stopSearch && pending) {
            await new Promise(resolve => setTimeout(resolve, 160));
            if (signal.aborted) return;
        }
        const result = await api('/workspace/items', params, { signal });
        if (signal.aborted) return;
        if (offset > 0 && !result.items.length) return await refresh(view, Math.max(0, offset - pageSize));
        view.count.textContent = view.id === 'search' ? t.resultsCount(result.total) : t.listCount(result.total);
        view.list.setPage(result.items, result.total, offset, pageSize, guard(page => refresh(view, page)), { keepScroll });
        view.library?.updateActions();
        if (!result.items.length && view.id === 'search') {
            const empty = view.list.scroll.querySelector('.empty-list');
            // Use the submitted filters. The user may already be editing the next query.
            const filtered = params.text?.trim() || params.name?.trim() || params.extension ||
                params.types?.length || params.sources?.length || params.models?.length ||
                params.minBytes != null || params.maxBytes != null ||
                params.addedFrom || params.addedBefore || params.changedFrom || params.changedBefore ||
                params.projectId || params.withoutProject || params.archive !== 'active';
            if (filtered) {
                empty.append(el('span', { class: 'muted' }, t.noMatch));
            } else {
                const openImports = textButton(t.importSettings, guard(async () => {
                    const settings = await activate('settings');
                    if (active === settings) await settings.openCategory('imports');
                }), 'empty-search-import');
                empty.append(el('span', {}, openImports));
            }
        }
        if (view.preview.item && !result.items.some(item => objectKey(item) === objectKey(view.preview.item))) view.preview.clear();
        view.stale = false;
        view.loaded = true;
    } catch (error) {
        if (signal.aborted || error.name === 'AbortError') {
            view.count.textContent = t.operationCancelled;
            view.list.setPage([], 0, 0, () => {});
            return;
        }
        view.count.textContent = error.message;
        view.list.setPage([], 0, 0, pageSize, () => {});
        throw error;
    } finally {
        if (view.request === controller) {
            view.request = null;
            view.resultsPanel.box.removeAttribute('aria-busy');
            if (view.stopSearch) view.stopSearch.hidden = true;
        }
    }
}

function orderModelResults(view, items) {
    const key = view.list.state.sort;
    if (key === 'relevance') return view.list.state.desc ? items : [...items].reverse();
    const direction = view.list.state.desc ? -1 : 1;
    return [...items].sort((a, b) => direction * String(a[key] ?? '').localeCompare(String(b[key] ?? ''), effectiveLanguage(document.documentElement.lang), { numeric: true }));
}

function attachHelpTrigger(view, id) {
    const host = view.node.querySelector('.view-header') || view.node.querySelector('.settings-banner');
    if (!host) return;
    view.helpTrigger = helpTrigger(id, guard(() => activate('help')));
    host.append(view.helpTrigger);
}

async function returnFromHelp() {
    const target = helpOrigin && navigation.has(helpOrigin) ? helpOrigin : 'search';
    const focus = helpOriginFocus;
    helpOriginFocus = null;
    await activate(target);
    const node = focus?.isConnected && !focus.closest('[hidden]') ? focus : views.get(target)?.helpTrigger;
    node?.focus?.({ preventScroll: true });
}

async function activate(id) {
    if (!sectionOrder.includes(id)) id = 'search';
    const enteringHelp = id === 'help' && active?.id !== 'help';
    if (enteringHelp && active) {
        helpOrigin = active.id;
        helpOriginFocus = document.activeElement instanceof HTMLElement && document.activeElement !== document.body
            ? document.activeElement : null;
    }
    let view = views.get(id);
    if (!view) {
        if (available[id]) view = buildView(id);
        if (id === 'projects') view = createProjectsView({
            api, guard, report, persist: saveLayout, preferences, facets, setFocus,
            itemColumns: available.search.filter(key => key !== 'relevance').map(key => cell(key, id)),
            notify: notice, changed: projectsChanged, goToChat, manageProjects, archiveActions, setArchived,
            presentation: chatPresentation, positions: chatPositions, categoryChanged: chatCategoryChanged, zoom: readerZoom,
            findings: guard(() => findings('projects'))
        });
        if (id === 'help') view = createHelpView({ onReturn: guard(returnFromHelp) });
        views.set(id, view);
        $('#workspace-views').append(view.node);
    }
    if (id !== 'help' && !view.helpTrigger) attachHelpTrigger(view, id);
    if (active && active !== view) {
        if (active.stopSearch && active.request) {
            active.request.abort();
            active.stale = true;
        }
        active.preview?.chatView?.save();
        active.node.hidden = true;
        active.layout?.setActive(false);
        active.list?.closeContext();
        active.list?.hideMenu();
        active.closeMenus?.();
    }
    active = view;
    document.documentElement.dataset.section = id;
    view.node.hidden = false;
    view.layout?.setActive(true);
    for (const [key, link] of navigation) link.setAttribute('aria-current', key === id ? 'page' : 'false');
    if (view.load) await view.load();
    if (enteringHelp) view.openFor(helpOrigin);
    if (view.list && (!view.loaded || view.stale)) {
        await refresh(view, view.offset, true);
    }
    return view;
}

async function refreshFilters(signal) {
    const next = await api('/workspace/facets', undefined, { signal });
    const changed = next.importStamp !== facets.importStamp;
    const filtersChanged = ['sources', 'models', 'formats'].some(key =>
        JSON.stringify(facets[key]) !== JSON.stringify(next[key]));
    for (const [key, field, label] of [['sources', 'source', t.allSources], ['models', 'model', t.allModels]]) {
        if (JSON.stringify(facets[key]) === JSON.stringify(next[key])) continue;
        for (const view of views.values()) {
            const select = view[field];
            if (field === 'source' && select?.replace) { select.replace(next[key]); continue; }
            if (!(select instanceof HTMLSelectElement)) continue;
            const selected = select.value;
            select.replaceChildren(option('', label), ...next[key].map(value => option(value, value)));
            select.value = next[key].includes(selected) ? selected : '';
        }
    }
    Object.assign(facets, next);
    if (!changed && !filtersChanged) return;
    if (changed) facets.projects = await api('/workspace/projects/options', undefined, { signal });
    views.get('search')?.search?.setFacets(facets);
    for (const view of views.values()) if (view.list) view.stale = true;
    if (changed && active?.list && ['chats', 'library', 'memory', 'projects', 'archive'].includes(active.id) &&
        !active.preview.item && active.offset === 0)
        await refresh(active, 0, true);
}

async function unlinkedFiles(sources) {
    const wanted = Array.isArray(sources) ? sources : sources ? [sources] : [];
    const files = await api('/workspace/unlinked');
    const find = el('input', { type: 'search', placeholder: t.unlinkedSearch });
    const results = el('div', { class: 'unlinked-list' });
    const dlg = el('dialog', { class: 'unlinked-files' });
    const more = textButton(t.showMore, () => render(false));
    const count = el('span', { role: 'status' });
    dlg.append(el('div', { class: 'dialog-heading' },
        el('h2', {}, t.unlinkedTitle),
        textButton('×', () => dlg.close())), find, count, results, more);
    let shown = 0;
    function render(reset) {
        if (reset) { results.replaceChildren(); shown = 0; }
        const term = find.value.trim().toLowerCase();
        const matches = files.filter(f => (!wanted.length || wanted.includes(f.source)) &&
            (f.source + ' ' + f.name).toLowerCase().includes(term));
        for (const f of matches.slice(shown, shown + 24)) {
            const url = '/api/source-files/' + f.id;
            const link = el('a', { href: url, download: f.name }, f.source + ' · ' + f.name + ' · ' + byteText(f.size));
            const picture = ['image/jpeg', 'image/png', 'image/webp', 'image/gif'].includes(f.mime)
                ? el('img', { loading: 'lazy', src: url, alt: f.name }) : null;
            results.append(el('div', {}, picture, link));
            shown++;
        }
        count.textContent = ' ' + shown + ' / ' + matches.length;
        more.hidden = shown >= matches.length;
    }
    find.addEventListener('input', () => render(true));
    dlg.addEventListener('close', () => dlg.remove(), { once: true });
    document.body.append(dlg);
    render(true);
    dlg.showModal();
}

async function status() {
    // Status and facet polling is only for a visible tab. A refresh already in
    // flight is shared by duplicate callers and aborted when the tab is hidden.
    if (document.hidden) return;
    if (statusRequest) return statusRequest.promise;
    const controller = new AbortController();
    const epoch = ++statusEpoch;
    const request = { controller, promise: null };
    request.promise = (async () => {
        try {
            const data = await api('/status', undefined, { signal: controller.signal });
            await refreshFilters(controller.signal);
            if (epoch !== statusEpoch) return;
            const { color, issues } = data.state;
            const settings = navigation.get('settings');
            settings.dataset.health = color;
            settings.title = sections.settings + ' · ' + (color === 'red' ? t.critical : color === 'yellow' ? t.problem : t.healthy);
            operationCenter?.updateHealth(data.state);
            const box = $('#status-content');
            let current = box.querySelector(':scope > .health-current');
            if (!current) {
                current = el('div', { class: 'health-current' });
                box.replaceChildren(current, historyDisclosure());
            }
            const signature = JSON.stringify([document.documentElement.lang, data.version, issues.map(issue => [issue.severity, issue.text]),
                data.state.lastSave || null]);
            const selection = window.getSelection();
            // Polling must not destroy text the owner is selecting. A later poll
            // updates the block after the selection is cleared or moved elsewhere.
            if (current.dataset.signature === signature ||
                selection && !selection.isCollapsed && selection.anchorNode && current.contains(selection.anchorNode)) return;
            current.dataset.signature = signature;
            current.replaceChildren(el('p', {}, t.version + ' ' + data.version));
            for (const issue of issues) current.append(el('p', { class: 'health-issue ' + issue.severity }, issue.text));
            if (!issues.length) current.append(el('p', {}, t.healthyArchive));
            if (data.state.lastSave) current.append(el('p', { class: 'muted' }, t.lastSave + ' · ' + dateText(data.state.lastSave)));
        } catch (error) {
            if (epoch !== statusEpoch || error?.name === 'AbortError') return;
            throw error;
        } finally {
            if (statusRequest === request) statusRequest = null;
        }
    })();
    statusRequest = request;
    return request.promise;
}

function scheduleStatusPoll() {
    clearTimeout(statusTimer);
    statusTimer = null;
    if (document.hidden) return;
    statusTimer = setTimeout(refreshStatusTick, 12000);
}
async function refreshStatusTick() {
    statusTimer = null;
    if (document.hidden) return;
    try { await status(); }
    catch (error) {
        if (error?.name !== 'AbortError' && !document.hidden) {
            navigation.get('settings').dataset.health = 'red';
            operationCenter?.updateHealth(null);
        }
    }
    if (!document.hidden) scheduleStatusPoll();
}
document.addEventListener('visibilitychange', () => {
    if (document.hidden) {
        clearTimeout(statusTimer);
        statusTimer = null;
        statusEpoch++;
        statusRequest?.controller.abort();
        statusRequest = null;
        return;
    }
    refreshStatusTick();
});

function historyDisclosure() {
    const history = el('ol');
    const empty = el('p', { class: 'muted', hidden: true }, t.noData);
    let entries = [];
    let loaded = false;
    const load = guard(async () => {
        entries = await api('/workspace/diagnostics/history');
        history.replaceChildren(...entries.map(entry => el('li', {}, [dateText(entry.time),
            entry.severity === 'red' ? t.critical : t.problem, t.diagnosticComponents[entry.key] || t.archive].join(' · '))));
        empty.hidden = entries.length > 0;
        loaded = true;
    });
    const text = () => entries.map(entry => [dateText(entry.time),
        entry.severity === 'red' ? t.critical : t.problem, t.diagnosticComponents[entry.key] || t.archive].join(' · ')).join('\n');
    const copy = textButton(t.copy, guard(async () => {
        if (!loaded) await load();
        await navigator.clipboard.writeText(text());
    }));
    const save = textButton(t.journalSave, guard(async () => {
        if (!loaded) await load();
        const blob = new Blob([text()], { type: 'text/plain;charset=utf-8' });
        const url = URL.createObjectURL(blob);
        const link = el('a', { href: url, download: 'alexish-session-log.txt' });
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    }));
    const disclosure = el('details', { class: 'diagnostics-history' }, el('summary', {}, t.sessionLog),
        textButton(t.refresh, load), copy, save, history, empty);
    disclosure.addEventListener('toggle', () => { if (disclosure.open) load(); });
    return disclosure;
}

function makeNavigation() {
    const main = $('#primary-navigation');
    main.setAttribute('aria-label', t.navigation);
    const utility = el('div', { class: 'utility-navigation' });
    for (const id of sectionOrder) {
        const button = iconButton(id, sections[id], guard(() => activate(id)), 'nav-icon');
        button.dataset.section = id;
        navigation.set(id, button);
        (id === 'settings' || id === 'help' ? utility : main).append(button);
    }
    main.append(utility);
}

document.addEventListener('keydown', event => {
    if (event.key === 'F1') {
        event.preventDefault();
        if (event.repeat || document.querySelector('dialog[open]')) return;
        if (active?.id === 'help') guard(returnFromHelp)();
        else guard(() => activate('help'))();
        return;
    }
    if (event.altKey && event.shiftKey && event.code === 'KeyF' && active?.layout) {
        event.preventDefault();
        setFocus(active, !active.layout.focused);
    }
    if (event.key === 'Escape' && active?.layout?.focused && !document.querySelector('dialog[open]'))
        setFocus(active, false);
});

async function boot() {
    const hash = new URLSearchParams(location.hash.slice(1));
    const token = hash.get('token');
    if (token) {
        history.replaceState(null, '', location.pathname + location.search);
        await api('/session', { token });
    }
    const [savedPreferences, archiveFacets, projects, locale] = await Promise.all([
        api('/workspace/preferences'), api('/workspace/facets'), api('/workspace/projects/options'), api('/language')
    ]);
    setLanguage(locale.language ?? locale.effective ?? 'ru');
    preferences = savedPreferences;
    readerZoom = new ReaderZoom(preferences['viewer.zoom'], value => saveLayout('viewer.zoom', value));
    chatCategoryNames.useLanguage(locale.language);
    chatCategoryNames.replace(preferences[chatCategoryPreference]);
    chatPresentation = new ChatPresentation(preferences['chat.presentation'], saveLayout);
    chatPositions = new ChatPositions(preferences['chat.positions'], api, report);
    facets = { ...archiveFacets, projects };
    const saved = preferences.general || {};
    if (['search', 'chats', 'projects', 'library', 'memory', 'archive'].includes(saved.start)) general.start = saved.start;
    if (['light', 'dark', 'system'].includes(saved.theme)) general.theme = saved.theme;
    theme();
    makeNavigation();
    for (const key of ['font', 'fontSize', 'density', 'chatFontSize', 'documentFontSize', 'codeFont'])
        if (Object.hasOwn(saved, key)) general[key] = saved[key];
    theme();
    const settings = createSettings({ api, guard, persist, preferences, general, theme, status, changed: notice, findings, openItem: openWorkspaceItem,
        openTasks: () => operationCenter?.open() });
    views.set('settings', { id: 'settings', ...settings });
    settings.node.hidden = true;
    $('#workspace-views').append(settings.node);
    operationCenter = createOperationCenter({ api, openJournal: async () => { await activate('settings'); settings.openJournal(); } });
    window.addEventListener('archive-import-finished', () => {
        status().catch(() => {});
    });
    const requested = new URLSearchParams(location.search).get('section');
    await Promise.all([activate(['settings', 'tasks'].includes(requested) ? 'settings' : requested === 'search' ? 'search' : general.start), status()]);
    if (requested === 'tasks') await settings.openCategory('tasks');
    scheduleStatusPoll();
}

boot().catch(error => notice(t.openFromTray + ' ' + error.message, true));
