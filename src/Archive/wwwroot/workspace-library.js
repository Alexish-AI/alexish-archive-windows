import { element as el, glyph, objectKey, textButton } from './workspace-components.js';
import { dateToIso, fileTypes, label, option } from './workspace-search.js';
import { modal, picker } from './workspace-projects.js';
import { strings as t, types } from './workspace-strings.js';
import { sizeUnits } from './workspace-format.js';

const isMaterial = type => type !== 'chat' && type !== 'project';
const itemTypes = Object.keys(types).filter(isMaterial);
const references = items => items.map(({ entity, id }) => ({ entity, id }));
const route = '/workspace/libraries';

function ruleEditor(facets, rule) {
    const typeControls = itemTypes.map(type => {
        const check = el('input', { type: 'checkbox', value: type });
        check.checked = rule.types?.includes(type) || false;
        return [check, el('label', { class: 'choice-line' }, check, types[type][1])];
    });
    const name = el('input', { value: rule.name || '', maxlength: '500' });
    const extension = el('input', { value: rule.extension || '', maxlength: '50', placeholder: 'json' });
    const select = (values, placeholder, chosen) => {
        const control = el('select', {}, option('', placeholder), ...[...new Set([...values, chosen].filter(Boolean))]
            .map(value => option(value, value)));
        control.value = chosen || '';
        return control;
    };
    const source = select(facets.sources, t.allSources, rule.sources?.[0]);
    const model = select(facets.models, t.allModels, rule.models?.[0]);
    const project = el('select', {}, option('', t.allProjects), option('none', t.noProject),
        ...facets.projects.map(item => option(item.id, item.name)));
    project.value = rule.withoutProject ? 'none' : rule.projectId || '';
    const size = value => el('input', { type: 'number', min: '0', step: '1', value: value ?? '' });
    const min = size(rule.minBytes), max = size(rule.maxBytes);
    const formatDate = (value, end) => {
        if (!value) return '';
        const day = new Date(value);
        day.setDate(day.getDate() - (end ? 1 : 0));
        return [day.getFullYear(), String(day.getMonth() + 1).padStart(2, '0'), String(day.getDate()).padStart(2, '0')].join('-');
    };
    const date = (key, end) => el('input', { type: 'date', value: formatDate(rule[key], end) });
    const start = date('addedFrom'), end = date('addedBefore', true);
    const changedFrom = date('changedFrom'), changedTo = date('changedBefore', true);
    const pair = (...fields) => el('div', { class: 'library-rule-pair' }, ...fields);
    const node = el('div', { class: 'library-rules' }, el('h3', {}, t.libraryRules),
        el('fieldset', { class: 'library-rule-types' }, el('legend', {}, t.objectType), ...typeControls.map(([, field]) => field)),
        pair(label(t.searchName, name), label(t.format, extension)), pair(label(t.source, source), label(t.modelFilter, model)),
        label(t.projectFilter, project), pair(label(t.minSize + ' · ' + sizeUnits()[0].label, min), label(t.maxSize + ' · ' + sizeUnits()[0].label, max)),
        pair(label(t.added + ' · ' + t.from, start), label(t.added + ' · ' + t.to, end)),
        pair(label(t.changed + ' · ' + t.from, changedFrom), label(t.changed + ' · ' + t.to, changedTo)));
    return { node, values() {
        return { types: typeControls.filter(([check]) => check.checked).map(([check]) => check.value), name: name.value,
            extension: extension.value, sources: source.value ? [source.value] : [], models: model.value ? [model.value] : [],
            projectId: project.value && project.value !== 'none' ? project.value : null, withoutProject: project.value === 'none',
            minBytes: min.value === '' ? null : Number(min.value), maxBytes: max.value === '' ? null : Number(max.value),
            addedFrom: dateToIso(start.value), addedBefore: dateToIso(end.value, true),
            changedFrom: dateToIso(changedFrom.value), changedBefore: dateToIso(changedTo.value, true) };
    } };
}

export async function chooseLibrary(items, { api, changed }) {
    const libraries = (await api(route)).filter(item => item.kind === 'manual');
    if (!libraries.length) throw Error(t.libraryNoManual);
    const popup = modal(t.libraryLink);
    const list = el('select', {}, ...libraries.map(item => option(item.id, item.name)));
    const submit = el('button', { type: 'submit', class: 'primary' }, t.libraryLink);
    const form = el('form', {}, label(t.libraryName, list), el('div', { class: 'dialog-actions' }, submit));
    form.addEventListener('submit', async event => {
        event.preventDefault();
        if (submit.disabled) return;
        submit.disabled = true;
        try {
            await api(route + '/' + list.value + '/links', { items: references(items), included: true }, { method: 'PUT' });
            popup.dialog.close();
            await changed(t.libraryAdded);
        } catch (reason) { popup.showError(reason); }
        finally { submit.disabled = false; }
    });
    popup.dialog.append(form);
    popup.show();
}

export class LibraryControls {
    constructor({ api, facets, guard, report, view, refresh, changed, columns, preferences, persist }) {
        Object.assign(this, { api, facets, guard, report, view, refresh, changed, columns, preferences, persist });
        this.items = [];
        this.node = el('div', { class: 'category-list library-categories' });
        this.create = textButton(t.libraryNew, () => this.edit(), 'primary');
        this.editButton = textButton(t.libraryEdit, () => this.edit(this.current));
        this.deleteButton = textButton(t.libraryDelete, guard(() => this.remove()));
        this.add = textButton(t.libraryAdd, guard(() => this.pick(true)));
        this.exclude = textButton(t.libraryRemove, guard(() => this.links(this.selected(), false)));
        this.exceptions = textButton(t.libraryExceptions, guard(() => this.pick(false)));
        this.toolbar = el('div', { class: 'library-toolbar' }, this.editButton, this.deleteButton, this.add, this.exclude, this.exceptions);
        this.render();
    }

    selected() { return this.view.list.items.filter(item => this.view.list.selected.has(objectKey(item))); }

    render() {
        const choose = (title, state, icon) => {
            const button = textButton('', this.guard(async () => {
                if (state.library) this.current = state.library;
                else this.current = null;
                this.type = state.type;
                this.view.list.selected.clear();
                this.view.list.active = this.view.list.anchor = null;
                this.render();
                await this.refresh();
            }));
            button.append(icon ? glyph(icon) : '', el('span', {}, title));
            button.title = title;
            button.setAttribute('aria-pressed', String(state.library ? this.current?.id === state.library.id :
                !this.current && (this.type || '') === state.type));
            return button;
        };
        this.node.replaceChildren(choose(t.allLibraryMaterials, { type: '' }),
            ...fileTypes.map(key => choose(types[key][1], { type: key })),
            ...['memory', 'instruction', 'event'].map(key => choose(types[key][1], { type: key })));
        if (this.items.length) this.node.append(el('h3', {}, t.customLibraries),
            ...this.items.map(library => choose(library.name, { library }, library.kind === 'dynamic' ? 'filters' : 'library')));
        this.updateActions();
    }

    updateActions() {
        const kind = this.current?.kind;
        this.editButton.hidden = this.deleteButton.hidden = this.exclude.hidden = !kind;
        this.add.hidden = kind !== 'manual';
        this.exceptions.hidden = kind !== 'dynamic';
        this.exclude.disabled = !this.selected().length;
    }

    async load(preferred) {
        this.items = await this.api(route);
        this.current = this.items.find(item => item.id === (preferred || this.current?.id));
        this.render();
    }

    params() {
        return { libraryId: this.current?.id, types: this.current || !this.type ? [] : [this.type] };
    }

    context(item, selected) {
        if (!this.current) return [];
        return [[t.libraryRemove, this.guard(() => this.links(selected.length ? selected : [item], false))]];
    }

    async links(items, included) {
        if (!this.current || !items.length) return;
        await this.api(route + '/' + this.current.id + '/links', { items: references(items), included }, { method: 'PUT' });
        await this.changed(included ? t.libraryAdded : t.libraryRemoved);
    }

    async pick(adding) {
        const id = this.current.id;
        await picker({
            title: adding ? t.libraryAdd : t.libraryExceptions, id: 'library-picker',
            columns: this.columns, defaults: { visible: ['name', 'type', 'chat'], sort: 'name', desc: false },
            saved: this.preferences['library-picker.list'], persist: this.persist,
            placeholder: t.projectChooseObjects, typeFilter: true, acceptType: isMaterial,
            fetchPage: ({ type, ...params }, signal) => this.api('/workspace/items', { ...params, libraryId: id,
                section: adding ? 'library-picker' : 'library-exceptions', types: type ? [type] : [],
                archive: adding ? 'active' : 'include' }, { signal }),
            actions: [[adding ? t.libraryLink : t.libraryRestore, async items => {
                await this.api(route + '/' + id + '/links', { items: references(items), included: true }, { method: 'PUT' });
                await this.changed(adding ? t.libraryAdded : t.libraryExceptionRestored);
            }, items => items.length > 0, true]]
        });
    }

    edit(library) {
        const popup = modal(library ? t.libraryEdit : t.libraryNew);
        const name = el('input', { value: library?.name || '', maxlength: '160', required: true, autofocus: true });
        const kind = el('select', {}, option('manual', t.libraryManual), option('dynamic', t.libraryDynamic));
        kind.value = library?.kind || 'manual';
        kind.disabled = !!library;
        const rule = ruleEditor(this.facets, library?.rule || {});
        const updateKind = () => { rule.node.hidden = kind.value !== 'dynamic'; };
        kind.addEventListener('change', updateKind);
        updateKind();
        const submit = el('button', { type: 'submit', class: 'primary' }, t.save);
        const form = el('form', {}, label(t.libraryName, name), label(t.libraryKind, kind), rule.node,
            el('div', { class: 'dialog-actions' }, textButton(t.cancel, () => popup.dialog.close()), submit));
        form.addEventListener('submit', async event => {
            event.preventDefault();
            if (submit.disabled) return;
            submit.disabled = true;
            try {
                const { id } = await this.api(route + (library ? '/' + library.id : ''), {
                    name: name.value, kind: kind.value, rule: kind.value === 'dynamic' ? rule.values() : null,
                    expectedVersion: library?.version
                }, { method: library ? 'PUT' : 'POST' });
                popup.dialog.close();
                await this.changed(t.librarySaved, id);
            } catch (reason) { if (popup.dialog.open) popup.showError(reason); else this.report(reason); }
            finally { submit.disabled = false; }
        });
        popup.dialog.append(form);
        popup.show();
    }

    async remove() {
        const library = this.current;
        if (!library || !confirm(t.libraryDeleteConfirm(library.name))) return;
        await this.api(route + '/' + library.id + '?version=' + library.version, undefined, { method: 'DELETE' });
        this.type = '';
        await this.changed(t.libraryDeleted);
    }
}
