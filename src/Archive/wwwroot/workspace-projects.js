import { ObjectList, PanelLayout, byteText, dateText, element as el, iconButton, objectKey, textButton } from './workspace-components.js';
import { ObjectPreview } from './workspace-preview.js';
import { label, option } from './workspace-search.js';
import { sections, strings as t, types } from './workspace-strings.js';

const pageSize = 60;
const ref = ({ entity, id }) => ({ entity, id });
const listParams = (list, offset) => ({ offset, limit: pageSize, sort: list.state.sort, descending: list.state.desc });
const combined = values => values?.length ? values.join(', ') : t.unknown;

const projectColumns = () => [
    { id: 'name', label: t.name, width: 162 },
    { id: 'changed', label: t.archiveModified, width: 130, format: (item, state) => dateText(item.archiveModifiedAt ?? item.changed, state.date) },
    { id: 'sourceCreated', label: t.sourceCreated, width: 140, format: (item, state) => dateText(item.sourceCreatedAt, state.date) },
    { id: 'sourceUpdated', label: t.sourceUpdated, width: 140, format: (item, state) => dateText(item.sourceUpdatedAt, state.date) },
    { id: 'exported', label: t.exportedAt, width: 120, format: (item, state) => dateText(item.exportedAt, state.date) },
    { id: 'size', label: t.size, width: 68, format: (item, state) => byteText(item.size, state.bytes) },
    { id: 'model', label: t.projectModel, width: 91, format: item => combined(item.models) },
    { id: 'source', label: t.projectSources, width: 126, format: item => combined(item.sources) },
    { id: 'added', label: t.archiveAdded, width: 130, format: (item, state) => dateText(item.archiveAddedAt ?? item.added, state.date) }
];

function choices(title, values, apply) {
    const summary = el('summary', {}, title);
    const fields = el('div', { class: 'project-filter-values' });
    const boxes = values.map(value => {
        const box = el('input', { type: 'checkbox', value });
        box.addEventListener('change', () => {
            const selected = current();
            summary.textContent = selected.length ? title + ' (' + selected.length + ')' : title;
            apply();
        });
        fields.append(el('label', { class: 'choice-line' }, box, value));
        return box;
    });
    const current = () => boxes.filter(box => box.checked).map(box => box.value);
    return { node: el('details', { class: 'project-filter' }, summary, fields), current };
}

export function modal(title, wide = false) {
    const lifetime = new AbortController();
    const error = el('p', { class: 'form-error', role: 'alert', hidden: true });
    const dialog = el('dialog', { class: 'workspace-dialog' + (wide ? ' project-picker' : ''), 'aria-label': title });
    dialog.append(el('div', { class: 'dialog-heading' }, el('h2', {}, title),
        iconButton('close', t.close, () => dialog.close())), error);
    dialog.addEventListener('close', () => { lifetime.abort(); dialog.remove(); }, { once: true });
    function showError(reason) {
        if (lifetime.signal.aborted || reason.name === 'AbortError') return;
        error.hidden = false;
        error.textContent = reason.message;
    }
    return { dialog, error, signal: lifetime.signal, showError, show() { document.body.append(dialog); dialog.showModal(); } };
}

function editProject(project, api, saved) {
    const popup = modal(project ? t.editProject : t.newProject);
    const name = el('input', { required: true, maxlength: '200', value: project?.name || '', autofocus: true });
    const description = el('textarea', { rows: '6', maxlength: '12000' }, project?.description || '');
    const submit = el('button', { type: 'submit', class: 'primary' }, t.save);
    const form = el('form', {}, label(t.projectName, name), label(t.projectDescription, description),
        el('div', { class: 'dialog-actions' }, textButton(t.cancel, () => popup.dialog.close()), submit));
    name.addEventListener('input', () => name.setCustomValidity(''));
    form.addEventListener('submit', async event => {
        event.preventDefault();
        if (!name.value.trim()) {
            name.setCustomValidity(t.projectNeedName);
            return name.reportValidity();
        }
        submit.disabled = true;
        popup.error.hidden = true;
        try {
            const path = '/workspace/projects' + (project ? '/' + project.id : '');
            const { id } = await api(path, { name: name.value, description: description.value, expectedVersion: project?.version },
                { method: project ? 'PUT' : 'POST' });
            popup.dialog.close();
            await saved(id, project ? t.projectSaved : t.projectCreated);
        } catch (reason) { popup.showError(reason); }
        finally { submit.disabled = false; }
    });
    popup.dialog.append(form);
    popup.show();
}

// Both dialogs use the same paged list controls as the main workspace.
export function picker({ title, id, columns, defaults, saved, persist, placeholder, typeFilter = false,
    acceptType = key => key !== 'project', fetchPage, actions }) {
    const popup = modal(title, true);
    const search = el('input', { type: 'search', 'aria-label': placeholder, placeholder, autocomplete: 'off', maxlength: typeFilter ? '1000' : '200', autofocus: true });
    const filter = typeFilter ? el('select', { 'aria-label': t.objectType }, option('', t.allTypes),
        ...Object.entries(types).filter(([key]) => acceptType(key)).map(([key, names]) => option(key, names[1]))) : null;
    const status = el('span', { class: 'object-count', role: 'status' });
    let request, timer, working = false;
    const selected = () => list.items.filter(item => list.selected.has(objectKey(item)));
    const buttons = actions.map(([text, apply, enabled, primary]) => {
        const button = textButton(text, async () => {
            const items = selected();
            if (working || !enabled(items)) return;
            working = true;
            updateActions();
            popup.error.hidden = true;
            try { await apply(items); popup.dialog.close(); }
            catch (reason) { popup.showError(reason); }
            finally { working = false; updateActions(); }
        }, primary ? 'primary' : undefined);
        return { button, enabled };
    });
    function updateActions() {
        const items = selected();
        for (const { button, enabled } of buttons) button.disabled = working || !enabled(items);
        status.textContent = items.length ? t.projectSelected(items.length) : '';
    }
    async function load(offset = 0) {
        if (popup.signal.aborted) return;
        clearTimeout(timer);
        request?.abort();
        request = new AbortController();
        const signal = AbortSignal.any([popup.signal, request.signal]);
        list.scroll.setAttribute('aria-busy', 'true');
        list.setPage([], 0, 0, pageSize, load);
        updateActions();
        try {
            const result = await fetchPage({ ...listParams(list, offset), text: search.value.trim(), type: filter?.value }, signal);
            if (!signal.aborted) list.setPage(result.items, result.total, offset, pageSize, load);
        } catch (reason) { if (!signal.aborted) popup.showError(reason); }
        finally { if (!signal.aborted) list.scroll.removeAttribute('aria-busy'); }
    }
    const list = new ObjectList({ id, columns, defaults, saved, persist, signal: popup.signal, select: updateActions, sort: () => load() });
    const form = el('form', { class: 'project-picker-controls', role: 'search' }, search, filter,
        el('button', { type: 'submit' }, t.runSearch), list.controls);
    form.addEventListener('submit', event => { event.preventDefault(); load(); });
    search.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(() => load(), 180); });
    filter?.addEventListener('change', () => load());
    popup.signal.addEventListener('abort', () => clearTimeout(timer), { once: true });
    popup.dialog.append(form, list.node, el('div', { class: 'dialog-actions' }, status,
        textButton(t.cancel, () => popup.dialog.close()), ...buttons.map(action => action.button)));
    popup.show();
    return load();
}

export function chooseProject(items, { api, changed, preferences, persist }) {
    const objects = items.map(ref);
    const link = included => async ([project]) => {
        await api('/workspace/projects/' + project.id + '/links', { items: objects, included }, { method: 'PUT' });
        await changed(included ? t.projectLinked : t.projectUnlinked);
    };
    return picker({
        title: objects.length === 1 ? t.chatProjectLinks : t.projectLink, id: 'project-destination',
        columns: projectColumns().filter(column => column.id === 'name' || column.id === 'model').map(column =>
            column.id === 'name' ? { ...column, width: 330, format: item => item.name + (item.linked ? '  ✓' : '') } : column),
        defaults: { visible: ['name', 'model'], sort: 'name', desc: false }, saved: preferences['project-destination.list'], persist,
        placeholder: t.projectSearch, fetchPage: ({ text, ...params }, signal) =>
            api('/workspace/projects/list', { ...params, name: text, object: objects.length === 1 ? objects[0] : null }, { signal }),
        actions: [
            ...(objects.length === 1 ? [[t.projectUnlink, link(false), picked => picked.length === 1 && picked[0].linked]] : []),
            [t.projectLink, link(true), picked => picked.length === 1 && !picked[0].linked, true]
        ]
    });
}

export function createProjectsView({ api, guard, report, persist, preferences, facets, setFocus, itemColumns, notify, changed, goToChat, manageProjects,
    archiveActions, setArchived, findings, presentation, positions, categoryChanged, zoom }) {
    const view = { id: 'projects' };
    const node = el('section', { class: 'workspace-view data-view view-projects', hidden: true, 'aria-label': sections.projects });
    const layout = new PanelLayout(view.id, preferences['projects.layout'], persist);
    layout.onRestoreFocus = () => setFocus(view, false);
    const focus = iconButton('focus', t.focusView, () => setFocus(view, !layout.focused));
    focus.setAttribute('aria-pressed', 'false');
    let current, unassigned = false, projectsOffset = 0, itemsOffset = 0, projectRequest, itemRequest, listLoaded = false;
    let timer;
    const preview = new ObjectPreview(api, report, guard(async (info, item) => {
        notify(info);
        await changed();
        if (item) await openItem(members.items.find(row => objectKey(row) === objectKey(item)));
    }), guard(goToChat), { manageProjects: guard(manageProjects), setArchived: guard(setArchived), presentation, positions, categoryChanged, zoom });
    const edit = textButton(t.editProject, () => editProject(current, api, projectSaved));
    edit.disabled = true;
    const create = textButton(t.newProject, () => editProject(null, api, projectSaved), 'primary');
    const name = el('input', { type: 'search', 'aria-label': t.projectSearch, placeholder: t.findProject, maxlength: '200', autocomplete: 'off' });
    const refreshFilters = guard(() => reloadProjects());
    name.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(refreshFilters, 180); });
    const sources = choices(t.projectSources, facets.sources, refreshFilters);
    const models = choices(t.projectModel, facets.models, refreshFilters);
    const none = textButton(t.noProject, guard(() => selectProject(null, true)), 'project-unassigned');
    none.setAttribute('aria-pressed', 'false');
    const projectCount = el('span', { class: 'object-count', role: 'status' });
    const memberCount = el('span', { class: 'object-count', role: 'status' });
    const projects = new ObjectList({
        id: 'projects', columns: projectColumns(), defaults: { visible: ['name', 'changed', 'size', 'model'], sort: 'changed', desc: true, date: 'date' },
        saved: preferences['projects.list'], persist, select: guard(item => selectProject(item, false, true)),
        sort: guard(() => reloadProjects()), context: (item, items) => [[t.editProject, () => editProject(item, api, projectSaved)],
            ...archiveActions(items.length ? items : [item])]
    });
    const members = new ObjectList({
        id: 'project-items', columns: itemColumns, defaults: { visible: ['name', 'type', 'source'], sort: 'name', desc: false },
        saved: preferences['project-items.list'], persist, select: guard(openItem), sort: guard(() => reloadItems()),
        context: (item, selected) => [
            [t.openPreview, guard(() => openItem(item))],
            ...(unassigned ? [[t.projectLink, guard(() => manageProjects(selected))]] :
                [[t.projectUnlink, guard(() => unlink(selected))]]),
            ...(item.chatId ? [[t.openChat, guard(() => goToChat(item))]] : []),
            ...archiveActions(selected.length ? selected : [item])
        ],
        empty: t.projectSelect
    });
    const selectedMembers = () => members.items.filter(item => members.selected.has(objectKey(item)));
    const add = textButton(t.projectAdd, guard(() => current ? addItems(current) : manageProjects(selectedMembers())));
    add.disabled = true;
    const remove = textButton(t.projectUnlink, guard(() => unlink(selectedMembers())));
    remove.disabled = true;
    const listBody = el('div', { class: 'list-pane' },
        el('div', { class: 'project-filter-bar' }, name, el('div', { class: 'project-filter-row' }, sources.node, models.node), none),
        projects.node);
    const tools = el('div', { class: 'project-member-tools' }, memberCount, members.controls);
    const membersBody = el('div', { class: 'list-pane' }, el('div', { class: 'project-member-actions' }, add, remove), members.node);
    const projectPanel = layout.add('projects', t.projectList, listBody, { side: 'left', width: 405, min: 175, max: 720,
        header: el('div', { class: 'list-pane-header' }, projectCount, projects.controls) });
    const memberPanel = layout.add('members', t.projectItems, membersBody, { side: 'left', width: 406, min: 190, max: 900, header: tools });
    const previewPanel = layout.add('preview', t.preview, preview.node, { focusTarget: true, width: 550 });
    node.append(el('div', { class: 'view-header' }, el('h1', {}, sections.projects),
        el('div', { class: 'view-tools' }, create, edit, textButton(t.suggestions, findings), focus)), layout.node);

    async function projectSaved(id, info) {
        notify(info);
        try { await changed(undefined, id); }
        catch (reason) { report(reason); }
    }

    async function addItems(project) {
        await picker({
            title: t.projectAdd + ' · ' + project.name, id: 'project-picker', columns: itemColumns,
            defaults: { visible: ['name', 'type', 'source'], sort: 'name', desc: false },
            saved: preferences['project-picker.list'], persist, placeholder: t.projectChooseObjects, typeFilter: true,
            fetchPage: ({ type, ...params }, signal) => api('/workspace/items', {
                ...params, types: type ? [type] : [], projectId: project.id, section: 'project-picker'
            }, { signal }),
            actions: [[t.projectLink, async items => {
                await api('/workspace/projects/' + project.id + '/links', { items: items.map(ref), included: true }, { method: 'PUT' });
                await changed(t.projectLinked);
            }, items => items.length > 0, true]]
        });
    }

    async function unlink(items) {
        if (!current || !items.length || !confirm(t.projectUnlinkConfirm(items.length))) return;
        await api('/workspace/projects/' + current.id + '/links', { items: items.map(ref), included: false }, { method: 'PUT' });
        await changed(t.projectUnlinked);
    }

    async function reloadProjects(offset = 0, keepScroll = false) {
        projectRequest?.abort();
        projectRequest = new AbortController();
        const signal = projectRequest.signal;
        projectPanel.box.setAttribute('aria-busy', 'true');
        try {
            const result = await api('/workspace/projects/list', { ...listParams(projects, offset), name: name.value,
                sources: sources.current(), models: models.current() }, { signal });
            if (signal.aborted) return;
            if (offset > 0 && !result.items.length) return await reloadProjects(Math.max(0, offset - pageSize), keepScroll);
            projectsOffset = offset;
            projects.setPage(result.items, result.total, offset, pageSize, guard(reloadProjects), { keepScroll });
            projectCount.textContent = t.listCount(result.total);
            listLoaded = true;
            if (current) current = result.items.find(item => item.id === current.id) || current;
        } finally { if (!signal.aborted) projectPanel.box.removeAttribute('aria-busy'); }
    }

    function markCurrent(project) {
        current = project;
        const key = project && objectKey(project);
        const onPage = key && projects.items.some(item => objectKey(item) === key);
        projects.active = onPage ? key : null;
        projects.selected = onPage ? new Set([key]) : new Set();
        projects.updateSelection();
    }

    async function selectProject(item, without = false, preserveSelection = false) {
        if (preserveSelection) current = item;
        else markCurrent(item);
        unassigned = without;
        none.setAttribute('aria-pressed', String(without));
        edit.disabled = add.disabled = !current;
        add.textContent = without ? t.projectLink : t.projectAdd;
        remove.disabled = true;
        members.empty = current || unassigned ? t.emptyList : t.projectSelect;
        members.selected.clear();
        members.active = members.anchor = null;
        members.setPage([], 0, 0, pageSize, () => {});
        memberCount.textContent = '';
        preview.clear(current || unassigned ? t.selectObject : t.projectSelect);
        await reloadItems();
        if (preview.item || current?.id !== item?.id) return;
        if (current) await preview.open(current);
    }

    async function openItem(item) {
        add.disabled = !current && (!unassigned || !members.selected.size);
        remove.disabled = !current || !members.selected.size;
        if (previewPanel.collapsed && item) layout.setCollapsed(previewPanel, false);
        if (item || current) await preview.open(item || current);
        else preview.clear();
    }

    async function reloadItems(offset = 0, keepScroll = false) {
        itemRequest?.abort();
        if (!current && !unassigned) { memberPanel.box.removeAttribute('aria-busy'); return; }
        itemRequest = new AbortController();
        const signal = itemRequest.signal;
        memberPanel.box.setAttribute('aria-busy', 'true');
        try {
            const result = await api('/workspace/items', { ...listParams(members, offset), section: 'project-items',
                projectId: current?.id, withoutProject: unassigned }, { signal });
            if (signal.aborted) return;
            if (offset > 0 && !result.items.length) return await reloadItems(Math.max(0, offset - pageSize), keepScroll);
            itemsOffset = offset;
            members.setPage(result.items, result.total, offset, pageSize, guard(reloadItems), { keepScroll });
            memberCount.textContent = t.listCount(result.total);
            add.disabled = !current && (!unassigned || !members.selected.size);
            remove.disabled = !current || !members.selected.size;
            if (preview.item && preview.item.entity !== 'project' &&
                !result.items.some(item => objectKey(item) === objectKey(preview.item))) await openItem(null);
        } finally { if (!signal.aborted) memberPanel.box.removeAttribute('aria-busy'); }
    }

    async function open(id) {
        const project = projects.items.find(item => item.id === id) || await api('/workspace/projects/' + id);
        if (memberPanel.collapsed) layout.setCollapsed(memberPanel, false);
        await selectProject(project);
    }

    return Object.assign(view, { node, layout, previewPanel, focus, open,
        async load() { if (!listLoaded) await reloadProjects(); },
        closeMenus() { for (const list of [projects, members]) { list.closeContext(); list.hideMenu(); } },
        async refresh(id) {
            if (id) {
                await reloadProjects();
                await open(id);
            } else {
                if (current && !facets.projects.some(project => project.id === current.id)) await selectProject(null);
                await Promise.all([reloadProjects(projectsOffset, true), reloadItems(itemsOffset, true)]);
                if (preview.item?.entity === 'project' && current) await preview.open(current);
            }
        }
    });
}
