import { element as el, iconButton, textButton } from './workspace-components.js';
import { sections, strings as t, types } from './workspace-strings.js';
import { sizeUnits } from './workspace-format.js';
import { effectiveLanguage } from './locales/languages.js';

export const fileTypes = ['image', 'document', 'video', 'audio', 'code', 'file'];
export const option = (value, label) => el('option', { value }, label);
export const label = (name, control) => el('label', { class: 'field' }, el('span', {}, name), control);

function range(name, start, end) {
    return el('div', { class: 'filter-range', role: 'group', 'aria-label': name },
        label(t.from, start), label(t.to, end));
}

export function dateToIso(date, end = false) {
    if (!date) return null;
    const [year, month, day] = date.split('-').map(Number);
    return new Date(year, month - 1, day + (end ? 1 : 0)).toISOString();
}

// The filter retains its DOM state when another section is active. Only explicitly named sets are persisted.
export class SearchControls {
    constructor(facets, saved, persist, search, guard, groupState = {}) {
        this.facet = facets;
        this.persist = persist;
        this.search = search;
        this.guard = guard;
        this.sets = Array.isArray(saved?.items) ? saved.items.filter(item => typeof item.name === 'string' && item.fields).slice(0, 20) : [];
        this.query = el('input', { type: 'search', placeholder: t.searchPlaceholder, 'aria-label': sections.search, maxlength: '1000', autocomplete: 'off' });
        this.mode = el('select', { 'aria-label': t.matchMode }, option('words', t.words), option('literal', t.literal));
        const clear = iconButton('close', t.clear, this.guard(async () => {
            this.query.value = '';
            this.query.focus();
            await this.search();
        }));
        const submit = el('button', { type: 'submit', class: 'primary' }, t.runSearch);
        this.form = el('form', { class: 'search-form', role: 'search' }, el('div', { class: 'query-field' },
            this.query, clear), this.mode, submit);
        this.form.addEventListener('submit', this.guard(async event => { event.preventDefault(); await this.search(); }));
        this.mode.addEventListener('change', this.guard(() => this.search()));

        this.checks = new Map(Object.entries(types).map(([id, names]) => [
            id, el('input', { type: 'checkbox', value: id, 'aria-label': names[1] })
        ]));
        this.controls = {
            name: el('input', { type: 'search', maxlength: '500', 'aria-label': t.searchName }),
            extension: el('select', { 'aria-label': t.format }),
            min: el('input', { type: 'number', min: '0', step: 'any', inputmode: 'decimal', 'aria-label': t.minSize }),
            max: el('input', { type: 'number', min: '0', step: 'any', inputmode: 'decimal', 'aria-label': t.maxSize }),
            unit: el('select', { 'aria-label': t.sizeUnits }, ...sizeUnits().map(unit => option(String(unit.bytes), unit.label))),
            addedFrom: el('input', { type: 'date', 'aria-label': t.added + ' · ' + t.from }),
            addedTo: el('input', { type: 'date', 'aria-label': t.added + ' · ' + t.to }),
            changedFrom: el('input', { type: 'date', 'aria-label': t.changed + ' · ' + t.from }),
            changedTo: el('input', { type: 'date', 'aria-label': t.changed + ' · ' + t.to }),
            model: el('select', { 'aria-label': t.modelFilter }),
            source: el('select', { 'aria-label': t.source, multiple: true, size: 4 }),
            project: el('select', { 'aria-label': t.projectFilter }),
            archive: el('select', { 'aria-label': t.archiveFilter }, option('active', t.activeOnly),
                option('include', t.includeArchived), option('only', t.onlyArchived))
        };
        this.controls.unit.value = '1048576';
        this.setFacets(facets);
        const { name, extension, min, max, unit, addedFrom, addedTo, changedFrom, changedTo, model, source, project, archive } = this.controls;
        const reset = textButton(t.resetFilters, this.guard(async () => {
            this.restore({}, false);
            await this.search();
        }), 'reset-filters');
        this.presets = el('select', { 'aria-label': t.presets });
        this.deletePreset = iconButton('close', t.removePreset, this.guard(async () => {
            this.sets = this.sets.filter(item => item.name !== this.presets.value);
            await this.persist('search.presets', { items: this.sets });
            this.renderPresets();
        }));
        this.presets.addEventListener('change', this.guard(async () => {
            const set = this.sets.find(item => item.name === this.presets.value);
            this.deletePreset.disabled = !set;
            if (set) { this.restore(set.fields); await this.search(); }
        }));
        this.renderPresets();
        const save = textButton(t.savePreset, this.guard(() => this.namePreset()));
        this.groups = new Map();
        const group = (id, title, active, ...children) => {
            const summary = el('summary', {}, el('span', {}, title));
            const badge = el('span', { class: 'filter-active', hidden: true });
            summary.append(badge);
            const node = el('details', { class: 'filter-group', open: groupState[id] ?? true }, summary,
                el('div', { class: 'filter-fields' }, ...children));
            // Trust user activations only. Restoring a saved disclosure state does not write it back.
            summary.addEventListener('click', this.guard(() => this.persist('search.filterGroups',
                Object.fromEntries([...this.groups].map(([key, value]) => [key, key === id ? !node.open : value.node.open])))));
            this.groups.set(id, { node, badge, active });
            return node;
        };
        this.panel = el('div', { class: 'search-filters' },
            group('types', t.objectType, () => [...this.checks.values()].filter(check => check.checked).length,
                ...[...this.checks].map(([id, input]) => el('label', { class: 'choice-line' }, input, types[id][1]))),
            group('format', t.format, () => Number(!!extension.value) + Number(!!name.value.trim()), extension, label(t.searchName, name)),
            group('size', t.size, () => Number(min.value !== '') + Number(max.value !== ''),
                el('div', { class: 'size-range' }, range(t.size, min, max), label(t.sizeUnits, unit))),
            group('added', t.added, () => Number(!!addedFrom.value) + Number(!!addedTo.value), range(t.added, addedFrom, addedTo)),
            group('changed', t.changed, () => Number(!!changedFrom.value) + Number(!!changedTo.value), range(t.changed, changedFrom, changedTo)),
            group('models', t.modelFilter, () => !!model.value, model),
            group('sources', t.source, () => source.selectedOptions.length, source),
            group('projects', t.projectFilter, () => !!project.value, project),
            group('archive', t.archiveFilter, () => archive.value !== 'active', archive),
            group('presets', t.presets, () => !!this.presets.value,
                el('div', { class: 'preset-row' }, this.presets, this.deletePreset), save), reset);
        this.panel.addEventListener('input', () => this.updateGroups());
        this.panel.addEventListener('change', this.guard(async event => {
            if (event.target === this.presets) return;
            this.presets.value = '';
            this.deletePreset.disabled = true;
            this.updateGroups();
            await this.search();
        }));
    }

    updateGroups() {
        for (const { badge, active } of this.groups?.values() || []) {
            const count = Number(active());
            badge.hidden = count === 0;
            badge.textContent = String(count);
            badge.setAttribute('aria-label', t.activeFilters + ' ' + count);
        }
    }

    setFacets(facets) {
        for (const [key, values, placeholder] of [
            ['extension', facets.formats, t.allFormats], ['model', facets.models, t.allModels], ['source', facets.sources, t.allSources]
        ]) {
            const control = this.controls[key];
            const previous = key === 'source' ? new Set([...control.selectedOptions].map(item => item.value)) : control.value;
            control.replaceChildren(option('', placeholder), ...(values || []).map(value => option(value, key === 'extension' ? '.' + value : value)));
            if (key === 'source') {
                control.size = Math.max(2, Math.min(6, (values || []).length || 2));
                for (const item of control.options) item.selected = previous.has(item.value) && item.value !== '';
            } else if ([...control.options].some(item => item.value === previous)) control.value = previous;
        }
        this.setProjects(facets.projects);
    }

    setProjects(projects = []) {
        const control = this.controls.project;
        const previous = control.value;
        control.replaceChildren(option('', t.allProjects), option('none', t.noProject),
            ...projects.map(project => option(project.id, project.name)));
        if ([...control.options].some(item => item.value === previous)) control.value = previous;
        this.updateGroups();
    }

    fields() {
        const values = {
            ...Object.fromEntries(Object.entries(this.controls).map(([name, control]) => [name, control.value])),
            text: this.query.value, mode: this.mode.value,
            types: [...this.checks].filter(([, check]) => check.checked).map(([id]) => id)
        };
        values.source = [...this.controls.source.selectedOptions].map(item => item.value).filter(Boolean);
        return values;
    }

    parameters() {
        const values = this.fields();
        const bytes = value => value === '' ? null : Math.round(Number(value) * Number(values.unit));
        return {
            text: values.text, mode: values.mode, types: values.types, name: values.name, extension: values.extension,
            minBytes: bytes(values.min), maxBytes: bytes(values.max),
            addedFrom: dateToIso(values.addedFrom), addedBefore: dateToIso(values.addedTo, true),
            changedFrom: dateToIso(values.changedFrom), changedBefore: dateToIso(values.changedTo, true),
            sources: values.source || [], models: values.model ? [values.model] : [], archive: values.archive,
            projectId: values.project && values.project !== 'none' ? values.project : null, withoutProject: values.project === 'none'
        };
    }

    restore(fields, query = true) {
        if (query) {
            this.query.value = fields.text || '';
            this.mode.value = fields.mode === 'literal' ? 'literal' : 'words';
        } else {
            this.presets.value = '';
            this.deletePreset.disabled = true;
        }
        for (const [name, control] of Object.entries(this.controls)) {
            if (name === 'source') {
                const chosen = new Set((Array.isArray(fields.source) ? fields.source : fields.source ? [fields.source] : []).filter(Boolean));
                for (const item of control.options) item.selected = chosen.has(item.value);
                continue;
            }
            const fallback = name === 'archive' ? 'active' : name === 'unit' ? '1048576' : '';
            control.value = fields[name] ?? fallback;
            if (control.tagName === 'SELECT' && control.selectedIndex < 0) control.value = fallback;
        }
        for (const [id, check] of this.checks) check.checked = fields.types?.includes(id) || false;
        this.updateGroups();
    }

    renderPresets(current = '') {
        this.presets.replaceChildren(option('', t.noPreset), ...this.sets.map(item => option(item.name, item.name)));
        this.presets.value = current;
        this.deletePreset.disabled = !current;
        this.updateGroups();
    }

    namePreset() {
        const dialog = el('dialog', { class: 'workspace-dialog' });
        const input = el('input', { type: 'text', maxlength: '50', required: true, 'aria-label': t.presetName });
        const save = el('button', { type: 'submit', class: 'primary' }, t.save);
        const form = el('form', {}, el('h2', {}, t.presetName), input,
            el('div', { class: 'dialog-actions' }, textButton(t.cancel, () => dialog.close()), save));
        form.addEventListener('submit', this.guard(async event => {
            event.preventDefault();
            const name = input.value.trim();
            if (!name) return input.focus();
            if (!this.sets.some(item => item.name === name) && this.sets.length >= 20)
                throw Error(t.presetLimit);
            const next = [...this.sets.filter(item => item.name !== name), { name, fields: this.fields() }].sort((a, b) => a.name.localeCompare(b.name, effectiveLanguage(document.documentElement.lang)));
            save.disabled = true;
            try {
                await this.persist('search.presets', { items: next });
                this.sets = next;
                this.renderPresets(name);
                dialog.close();
            } finally { save.disabled = false; }
        }));
        dialog.append(form);
        dialog.addEventListener('close', () => dialog.remove(), { once: true });
        document.body.append(dialog);
        dialog.showModal();
    }
}
