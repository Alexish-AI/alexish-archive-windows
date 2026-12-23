// Shared, data-source-agnostic controls for the owner workspace.
import { strings as t } from './workspace-strings.js';
import { sizeUnits } from './workspace-format.js';
import { effectiveLanguage } from './locales/languages.js';
export { byteText } from './workspace-format.js';

export function element(tag, attributes = {}, ...children) {
    const node = document.createElement(tag);
    for (const [name, value] of Object.entries(attributes)) {
        if (value === undefined || value === null || value === false) continue;
        if (name === 'class') node.className = value;
        else node.setAttribute(name, value === true ? '' : value);
    }
    node.append(...children.filter(child => child !== null && child !== undefined));
    return node;
}

const icons = {
    search: 'M15.5 15.5 21 21M18 10.5a7.5 7.5 0 1 1-15 0 7.5 7.5 0 0 1 15 0Z',
    chats: 'M8 17.5 4 21v-5A7.5 7.5 0 0 1 3 12V8a4 4 0 0 1 4-4h10a4 4 0 0 1 4 4v5a4 4 0 0 1-4 4H8Z',
    projects: 'M3 7a2 2 0 0 1 2-2h5l2 2h7a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z',
    library: 'M3 4h4v16H3zM10 4h4v16h-4zM16 5l4-1 4 15-4 1Z',
    memory: 'M8 4a3 3 0 0 0-3 3v1a4 4 0 0 0-1 6 4 4 0 0 0 3 5 3 3 0 0 0 5 0V6a3 3 0 0 0-4-2Zm8 0a3 3 0 0 1 3 3v1a4 4 0 0 1 1 6 4 4 0 0 1-3 5 3 3 0 0 1-5 0M5 8h2m10 0h2M4 14h4m8 0h4',
    archive: 'M3 4h18v5H3zM5 9v11h14V9M9 13h6',
    bookmark: 'M6 4h12v17l-6-4-6 4z',
    project: 'M3 7a2 2 0 0 1 2-2h5l2 2h7a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z',
    link: 'M10 13.5a4 4 0 0 0 5.7 0l3.8-3.8a4 4 0 0 0-5.7-5.7L12 5.8m0 12.4-1.8 1.8a4 4 0 0 1-5.7-5.7l3.8-3.8a4 4 0 0 1 5.7 0',
    settings: 'M8.94 4.61 10.2 4.21 10.44 2.12 13.56 2.12 13.8 4.21 15.06 4.61 16.24 5.22 17.88 3.91 20.09 6.12 18.78 7.76 19.39 8.94 19.79 10.2 21.88 10.44 21.88 13.56 19.79 13.8 19.39 15.06 18.78 16.24 20.09 17.88 17.88 20.09 16.24 18.78 15.06 19.39 13.8 19.79 13.56 21.88 10.44 21.88 10.2 19.79 8.94 19.39 7.76 18.78 6.12 20.09 3.91 17.88 5.22 16.24 4.61 15.06 4.21 13.8 2.12 13.56 2.12 10.44 4.21 10.2 4.61 8.94 5.22 7.76 3.91 6.12 6.12 3.91 7.76 5.22Z',
    help: 'M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0ZM9.1 8.5a3 3 0 1 1 4.9 2.4c-1.6 1-2 1.6-2 3.1m0 3h.01',
    collapse: 'M4 4h16v16H4zM9 4v16m7-11-3 3 3 3',
    expand: 'M4 4h16v16H4zM9 4v16m4-11 3 3-3 3',
    focus: 'M8 3H3v5m13-5h5v5M3 16v5h5m8 0h5v-5',
    list: 'M8 6h13M8 12h13M8 18h13M3 6h1m-1 6h1m-1 6h1',
    grid: 'M3 3h7v7H3zM14 3h7v7h-7zM3 14h7v7H3zM14 14h7v7h-7z',
    columns: 'M4 4h16v16H4zM10 4v16m5-16v16',
    chevronLeft: 'm15 6-6 6 6 6',
    chevronRight: 'm9 6 6 6-6 6',
    chevronDown: 'm6 9 6 6 6-6',
    beginning: 'M5 5h14m-12 9 5-5 5 5m-5-5v11',
    ending: 'M5 19h14M7 10l5 5 5-5m-5 5V4',
    more: 'M5 12h.01M12 12h.01M19 12h.01',
    person: 'M12 12a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7Zm-6 7v-1a6 6 0 0 1 12 0v1',
    close: 'M6 6l12 12M18 6 6 18',
    image: 'M3 4h18v16H3zM3 16l5-5 4 4 3-3 6 5m-6-9h.01',
    file: 'M5 3h9l5 5v13H5zM14 3v6h5',
    filters: 'M4 6h16M7 12h10M10 18h4',
    reset: 'M3 10a9 9 0 1 1 2 8M3 4v6h6'
};

// Each glyph is a line drawing for a control. No imagery is needed for navigation.
export function glyph(name) {
    const createSvg = tag => document.createElementNS('http://www.w3.org/2000/svg', tag);
    const svg = createSvg('svg');
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.setAttribute('aria-hidden', 'true');
    svg.setAttribute('fill', 'none');
    svg.setAttribute('stroke', 'currentColor');
    svg.setAttribute('stroke-width', '1.65');
    svg.setAttribute('stroke-linecap', 'round');
    svg.setAttribute('stroke-linejoin', 'round');
    const path = createSvg('path');
    path.setAttribute('d', icons[name] || icons.file);
    if (name === 'settings') {
        // A centered 8-tooth contour and a separate bore retain the silhouette at 18 px.
        const hub = createSvg('circle');
        hub.setAttribute('cx', '12');
        hub.setAttribute('cy', '12');
        hub.setAttribute('r', '3.2');
        svg.append(hub);
    }
    svg.append(path);
    return svg;
}

export function iconButton(icon, label, onClick, className = '') {
    const node = element('button', { type: 'button', class: 'icon-button ' + className, title: label, 'aria-label': label }, glyph(icon));
    if (onClick) node.addEventListener('click', onClick);
    return node;
}

export function textButton(label, onClick, className = '') {
    const node = element('button', { type: 'button', class: className }, label);
    if (onClick) node.addEventListener('click', onClick);
    return node;
}

const clamp = (value, min, max) => Math.round(Math.max(min, Math.min(max, value)));

// Separators retain input focus and support keyboard resizing as well as a pointer.
function bindResize(handle, position, getSize, setSize, commit, axis = 'x') {
    handle.addEventListener('pointerdown', event => {
        if (event.button !== 0 || !event.isPrimary) return;
        const start = axis === 'x' ? event.clientX : event.clientY;
        const size = getSize();
        // In RTL layouts the separator sits on the opposite edge, so the
        // pointer and arrow-key direction for horizontal resizing is mirrored.
        const direction = axis === 'x' && getComputedStyle(handle).direction === 'rtl' ? -1 : 1;
        handle.setPointerCapture(event.pointerId);
        document.documentElement.classList.add('resizing-' + axis);
        const move = next => setSize(size + ((axis === 'x' ? next.clientX : next.clientY) - start) * position * direction);
        const end = () => {
            handle.removeEventListener('pointermove', move);
            document.documentElement.classList.remove('resizing-' + axis);
            commit();
        };
        handle.addEventListener('pointermove', move);
        handle.addEventListener('lostpointercapture', end, { once: true });
        event.preventDefault();
    });
    handle.addEventListener('keydown', event => {
        const keys = axis === 'x' ? ['ArrowLeft', 'ArrowRight'] : ['ArrowUp', 'ArrowDown'];
        const index = keys.indexOf(event.key);
        if (index < 0) return;
        event.preventDefault();
        event.stopPropagation();
        const direction = axis === 'x' && getComputedStyle(handle).direction === 'rtl' ? -1 : 1;
        setSize(getSize() + (index === 0 ? -1 : 1) * 16 * position * direction);
        commit();
    });
}

export class PanelLayout {
    constructor(id, saved, persist) {
        this.id = id;
        this.saved = saved || {};
        this.persist = persist;
        this.regions = [];
        this.folded = element('div', { class: 'folded-panels', hidden: true });
        this.track = element('div', { class: 'panel-track' });
        this.node = element('div', { class: 'panel-layout' }, this.folded, this.track);
        this.focused = false;
        this.active = false;
    }

    add(id, title, body, options = {}) {
        const { side = 'middle', width = 300, min = 180, max = 850, collapsible = true, header: tools,
            collapsed = false, focusTarget = false } = options;
        const label = element('h2', {}, title);
        const heading = element('div', { class: 'panel-header' }, label, tools);
        const box = element('section', { class: 'workspace-panel panel-' + side, id: this.id + '-panel-' + id, 'aria-label': title }, heading, body);
        const saved = this.saved[id] || {};
        const region = { id, title, box, body, width: clamp(Number(saved.width) || width, min, max), min, max,
            collapsed: collapsible && (saved.collapsed ?? collapsed) === true, side, focusTarget: focusTarget || side === 'right' };
        this.regions.push(region);
        if (collapsible) {
            const toggle = iconButton('collapse', t.collapse(title), () => this.setCollapsed(region, true));
            toggle.setAttribute('aria-controls', box.id);
            toggle.setAttribute('aria-expanded', 'true');
            heading.append(toggle);
            region.restore = iconButton('expand', t.expand(title), () => this.setCollapsed(region, false));
            region.restore.setAttribute('aria-controls', box.id);
            region.restore.setAttribute('aria-expanded', 'false');
            region.restore.append(element('span', { class: 'folded-label' }, title));
            this.folded.append(region.restore);
        }
        if (side !== 'middle') {
            region.handle = element('div', { class: 'panel-resizer', role: 'separator', tabindex: '0',
                'aria-controls': box.id, 'aria-orientation': 'vertical', 'aria-label': t.resize(title) });
            bindResize(region.handle, side === 'right' ? -1 : 1, () => box.getBoundingClientRect().width, size => {
                region.width = clamp(size, min, max);
                this.apply();
            }, () => this.save());
            region.handle.addEventListener('dblclick', () => { region.width = width; this.apply(); this.save(); });
        }
        if (region.handle && side === 'right') this.track.append(region.handle);
        this.track.append(box);
        if (region.handle && side === 'left') this.track.append(region.handle);
        this.apply();
        return region;
    }

    setCollapsed(region, value) {
        if (this.focused) this.onRestoreFocus?.();
        region.collapsed = value;
        this.apply();
        this.save();
        if (value) region.restore?.focus();
        else region.box.querySelector('.panel-header button')?.focus();
    }

    addBottom(id, title, body, { height = 220, min = 120, max = 500 } = {}) {
        const saved = this.saved[id] || {};
        const region = { id, height: clamp(Number(saved.height) || height, min, max), min, max, collapsed: saved.collapsed === true };
        const box = element('section', { class: 'panel-bottom', id: this.id + '-panel-' + id, 'aria-label': title });
        region.handle = element('div', { class: 'panel-resizer', role: 'separator', tabindex: '0',
            'aria-orientation': 'horizontal', 'aria-controls': box.id, 'aria-label': t.resize(title) });
        region.toggle = iconButton('collapse', t.collapse(title), () => {
            if (this.focused) this.setFocus(false);
            region.collapsed = !region.collapsed;
            this.apply();
            this.save();
        });
        region.toggle.setAttribute('aria-controls', box.id);
        box.append(element('div', { class: 'panel-header' }, element('h2', {}, title), region.toggle), body);
        Object.assign(region, { box, body, title, side: 'bottom' });
        this.regions.push(region);
        this.node.append(region.handle, box);
        bindResize(region.handle, -1, () => box.getBoundingClientRect().height, size => {
            region.height = clamp(size, min, max);
            this.apply();
        }, () => this.save(), 'y');
        this.apply();
        return region;
    }

    setFocus(value) {
        this.focused = value;
        this.apply();
    }

    setActive(value) {
        this.active = value;
        if (value) this.apply();
    }

    apply() {
        const horizontal = this.regions.filter(region => region.side !== 'bottom');
        const hidden = region => region.collapsed || (this.focused && !region.focusTarget);
        let folded = 0;
        for (const region of this.regions) {
            if (region.side === 'bottom') {
                const closed = hidden(region);
                region.box.style.setProperty('--bottom-size', region.height + 'px');
                region.box.classList.toggle('is-folded', closed);
                region.body.hidden = closed;
                region.handle.hidden = closed;
                region.toggle.setAttribute('aria-expanded', String(!closed));
                const label = closed ? t.expand(region.title) : t.collapse(region.title);
                region.toggle.replaceChildren(glyph(closed ? 'expand' : 'collapse'));
                region.toggle.setAttribute('aria-label', label);
                region.toggle.title = label;
                continue;
            }
            const closed = hidden(region);
            region.box.hidden = closed;
            if (region.restore) {
                region.restore.hidden = !closed;
                if (closed) folded++;
            }
            if (region.handle) {
                region.handle.hidden = closed || horizontal.filter(item => !hidden(item)).length < 2;
                region.handle.setAttribute('aria-valuenow', region.width);
                region.handle.setAttribute('aria-valuemin', region.min);
                region.handle.setAttribute('aria-valuemax', region.max);
            }
            region.box.style.setProperty('--panel-size', region.width + 'px');
        }
        this.folded.hidden = folded === 0;
        const remaining = horizontal.filter(region => !hidden(region));
        remaining.forEach(region => region.box.classList.toggle('fill-panel', remaining.length === 1 ||
            (this.focused && region.focusTarget)));
        this.node.classList.toggle('is-focused', this.focused);
    }

    save() {
        this.persist(this.id + '.layout', Object.fromEntries(this.regions.map(region => [region.id, {
            ...(region.side === 'bottom' ? { height: region.height } : { width: region.width }), collapsed: region.collapsed
        }])));
    }
}

export const objectKey = object => object.entity + ':' + object.id;
const dates = new Map();
function dateFormatter(code, dateOnly) {
    const key = code + (dateOnly ? ':date' : ':dateTime');
    if (!dates.has(key)) dates.set(key, new Intl.DateTimeFormat(code,
        dateOnly ? { dateStyle: 'short' } : { dateStyle: 'short', timeStyle: 'short' }));
    return dates.get(key);
}
export const dateText = (date, format = 'short') => {
    if (!date) return t.unknown;
    const value = new Date(date);
    if (!Number.isFinite(value.valueOf())) return t.unknown;
    if (format === 'iso') return value.toISOString().slice(0, 16).replace('T', ' ');
    const code = effectiveLanguage(document.documentElement?.lang || 'ru');
    return dateFormatter(code, format === 'date').format(value);
};

export class ObjectList {
    constructor({ id, columns, defaults, saved, persist, select, sort, thumbnail, context, empty = t.emptyList, signal }) {
        Object.assign(this, { id, columns, defaults, persist, onSelect: select, onSort: sort, thumbnail, context });
        this.empty = empty;
        this.state = this.normalize(saved || {});
        this.items = [];
        this.selected = new Set();
        this.active = null;
        this.anchor = null;
        this.scroll = element('div', { class: 'object-list-scroll', tabindex: '0', 'aria-label': t.listLabel });
        this.scroll.addEventListener('keydown', event => this.handleKeys(event));
        this.menu = element('div', { class: 'list-popup', hidden: true });
        this.settingsButton = iconButton('columns', t.columns, () => this.toggleMenu());
        this.settingsButton.setAttribute('aria-expanded', 'false');
        this.settingsButton.setAttribute('aria-controls', id + '-columns');
        this.menu.id = id + '-columns';
        this.controls = element('div', { class: 'list-controls' }, this.settingsButton, this.menu);
        this.page = element('div', { class: 'list-pager', hidden: true });
        this.node = element('div', { class: 'object-list' }, this.scroll, this.page);
        this.node.addEventListener('keydown', event => { if (event.key === 'Escape') this.closeContext(); });
        document.addEventListener('click', event => {
            if (!this.controls.contains(event.target)) this.hideMenu();
            if (this.contextMenu && !this.contextMenu.contains(event.target)) this.closeContext();
        }, { signal });
        this.render();
        this.sizeObserver = new ResizeObserver(() => this.sizes?.());
        this.sizeObserver.observe(this.scroll);
    }

    normalize(saved = {}) {
        const ids = this.columns.map(column => column.id);
        const available = values => Array.isArray(values) ? [...new Set(values.filter(id => ids.includes(id)))] : [];
        const order = available(saved.order);
        order.push(...ids.filter(id => !order.includes(id)));
        const visible = this.id !== 'chats' && Array.isArray(saved.visible) ? available(saved.visible) : [...this.defaults.visible];
        if (!visible.includes('name')) visible.unshift('name');
        const widths = Object.fromEntries(ids.filter(id => Number.isFinite(saved.widths?.[id]))
            .map(id => [id, clamp(saved.widths[id], 65, 700)]));
        return {
            order, visible: [...visible], widths,
            sort: ids.includes(saved.sort) || saved.sort === 'relevance' ? saved.sort : this.defaults.sort,
            desc: typeof saved.desc === 'boolean' ? saved.desc : this.defaults.desc,
            date: ['short', 'date', 'iso'].includes(saved.date) ? saved.date : this.defaults.date || 'short',
            bytes: ['auto', 'bytes', 'mib'].includes(saved.bytes) ? saved.bytes : 'auto',
            chatDate: this.id === 'chats'
                ? (['lastMessage', 'created', 'added', 'changed'].includes(saved.chatDate) ? saved.chatDate : 'lastMessage')
                : (saved.chatDate === 'added' ? 'added' : 'changed'),
            ...(this.id === 'chats' ? { chatDateVersion: 2 } : {}),
            mode: saved.mode === 'grid' && this.thumbnail ? 'grid' : 'list'
        };
    }

    setPage(items, total, offset, limit, go, { keepScroll = false } = {}) {
        this.items = items;
        const retained = new Set(items.map(objectKey));
        this.selected = new Set([...this.selected].filter(key => retained.has(key)));
        if (!retained.has(this.active)) this.active = null;
        if (!retained.has(this.anchor)) this.anchor = null;
        this.render(keepScroll);
        this.page.hidden = total <= limit;
        this.page.replaceChildren();
        if (!this.page.hidden) {
            const previous = iconButton('chevronLeft', t.previousPage, () => go(Math.max(0, offset - limit)));
            const next = iconButton('chevronRight', t.nextPage, () => go(offset + limit));
            previous.disabled = offset <= 0;
            next.disabled = offset + limit >= total;
            this.page.append(previous, element('span', {}, t.page(offset + 1, offset + items.length, total)), next);
        }
    }

    setMode(mode) {
        if (!this.thumbnail || !['list', 'grid'].includes(mode)) return;
        this.state.mode = mode;
        this.save();
        this.render();
    }

    value(column, item) {
        return column.format ? column.format(item, this.state) : item[column.id] ?? t.unknown;
    }

    render(keepScroll = true) {
        const top = this.scroll.scrollTop;
        const left = this.scroll.scrollLeft;
        this.scroll.replaceChildren();
        this.closeContext();
        if (this.state.mode === 'grid' && this.thumbnail)
            this.renderGrid();
        else
            this.renderTable();
        if (!this.items.length) this.scroll.append(element('p', { class: 'empty-list' }, this.empty));
        this.updateSelection();
        this.scroll.scrollTop = keepScroll ? top : 0;
        this.scroll.scrollLeft = keepScroll ? left : 0;
    }

    renderTable() {
        const columns = this.state.order.filter(id => this.state.visible.includes(id))
            .map(id => this.columns.find(column => column.id === id));
        const table = element('table', { class: 'objects-table', 'aria-label': t.listLabel });
        const cols = new Map(columns.map(column => [column.id, element('col')]));
        const sizes = () => {
            // Adapt only default widths. Keep manual sizing and horizontal scrolling.
            const manual = columns.some(column => Number.isFinite(this.state.widths[column.id]));
            const widths = columns.map(column => ({ column, width: this.state.widths[column.id] ?? column.width }));
            const available = this.scroll.clientWidth;
            const name = widths.find(entry => entry.column.id === 'name');
            if (!manual && available > 0 && name) {
                const date = this.id === 'chats' && widths.find(entry => entry.column.id === 'date');
                if (date && this.state.date === 'short') {
                    // Reserve space beyond the provider prefix for the conversation title.
                    date.width = Math.min(date.width, Math.max(144, Math.floor(available * 0.42)));
                }
                const others = widths.reduce((sum, entry) => entry === name ? sum : sum + entry.width, 0);
                const remaining = available - others;
                // Short dates already use the proportional width above. Longer
                // date formats keep the full date column too: the name floor
                // yields as much as needed while a narrow list still scrolls.
                const floor = date ? Math.min(112, Math.max(80, remaining)) : 160;
                name.width = Math.min(name.width, Math.max(floor, remaining));
            }
            let total = 0;
            for (const entry of widths) {
                cols.get(entry.column.id).style.width = entry.width + 'px';
                total += entry.width;
            }
            table.style.minWidth = total + 'px';
        };
        this.sizes = sizes;
        sizes();
        table.append(element('colgroup', {}, ...cols.values()));
        const header = element('tr');
        for (const column of columns) {
            const current = this.state.sort === column.id;
            const label = this.columnLabel(column);
            const hint = this.columnHeaderTitle(column);
            const th = element('th', { scope: 'col', 'aria-label': hint ? label + '. ' + hint : label, title: hint,
                'aria-sort': current ? (this.state.desc ? 'descending' : 'ascending') : undefined });
            const sort = textButton(label + (current ? (this.state.desc ? ' ↓' : ' ↑') : ''), () => this.changeSort(column.id), 'column-sort');
            th.dataset.column = column.id;
            this.bindColumnOrder(sort, th, column.id);
            const handle = element('span', { class: 'column-resizer', tabindex: '0', role: 'separator', 'aria-orientation': 'vertical',
                title: t.autosize(label), 'aria-label': t.resize(label) });
            bindResize(handle, 1, () => th.getBoundingClientRect().width, size => {
                this.state.widths[column.id] = clamp(size, 65, 700);
                sizes();
            }, () => this.save());
            handle.addEventListener('dblclick', () => {
                const canvas = document.createElement('canvas').getContext('2d');
                canvas.font = getComputedStyle(table).font;
                this.state.widths[column.id] = clamp(Math.max(canvas.measureText(sort.textContent).width,
                    ...this.items.map(item => canvas.measureText(String(this.value(column, item))).width)) + 36, 80, 650);
                sizes();
                this.save();
            });
            th.append(sort, handle);
            header.append(th);
        }
        const body = element('tbody');
        for (const item of this.items) {
            const row = element('tr');
            for (const column of columns) {
                const value = String(this.value(column, item));
                const title = typeof column.cellTitle === 'function' ? column.cellTitle(item, this.state) : value;
                const td = element('td', { title });
                if (column.id === 'name') {
                    if (item.projects?.length > 1 || item.libraries?.length > 1) {
                        const text = [
                            item.projects?.length > 1 ? t.projectShared(item.projects) : '',
                            item.libraries?.length > 1 ? t.libraryShared(item.libraries) : ''
                        ].filter(Boolean).join('\n');
                        td.append(element('span', { class: 'object-project-link', role: 'img', 'aria-label': text, title: text }, glyph('link')));
                    } else if (this.id !== 'chats') td.append(glyph(item.type === 'image' ? 'image' : item.entity));
                    const select = textButton(value, null, 'row-name');
                    select.tabIndex = -1;
                    td.append(select);
                } else td.textContent = value;
                row.append(td);
            }
            this.bindRow(row, item);
            body.append(row);
        }
        table.append(element('thead', {}, header), body);
        this.scroll.append(table);
    }

    bindColumnOrder(button, header, id) {
        let lastDrag = -Infinity;
        button.addEventListener('click', event => {
            if (performance.now() - lastDrag < 200) event.stopImmediatePropagation();
        }, { capture: true });
        button.addEventListener('pointerdown', event => {
            if (!event.isPrimary || event.button !== 0) return;
            const start = event.clientX;
            let dragging = false;
            let target;
            button.setPointerCapture(event.pointerId);
            const move = next => {
                if (!dragging && Math.abs(next.clientX - start) < 6) return;
                dragging = true;
                target?.classList.remove('column-target');
                const hovered = document.elementFromPoint(next.clientX, next.clientY)?.closest('th');
                target = hovered?.parentElement === header.parentElement && hovered !== header ? hovered : null;
                target?.classList.add('column-target');
            };
            const end = next => {
                button.removeEventListener('pointermove', move);
                button.removeEventListener('pointercancel', end);
                button.removeEventListener('pointerup', end);
                target?.classList.remove('column-target');
                if (!dragging) return;
                lastDrag = performance.now();
                if (next.type !== 'pointerup' || !target) return;
                const order = this.state.order;
                const from = order.indexOf(id);
                const to = order.indexOf(target.dataset.column);
                order.splice(from, 1);
                order.splice(to, 0, id);
                this.save();
                this.render();
            };
            button.addEventListener('pointermove', move);
            button.addEventListener('pointerup', end);
            button.addEventListener('pointercancel', end);
        });
    }

    columnLabel(column) {
        return typeof column.label === 'function' ? column.label(this.state) : column.label;
    }

    columnHeaderTitle(column) {
        return typeof column.headerTitle === 'function' ? column.headerTitle(this.state) : column.headerTitle;
    }

    renderGrid() {
        const grid = element('div', { class: 'objects-grid', 'aria-label': t.thumbnails });
        for (const item of this.items) {
            const node = textButton('', null, 'object-tile');
            node.tabIndex = -1;
            const imageUrl = this.thumbnail(item);
            const visual = element('span', { class: 'tile-visual' }, imageUrl ?
                element('img', { src: imageUrl, alt: '', loading: 'lazy', decoding: 'async' }) : glyph(item.type === 'image' ? 'image' : item.entity));
            const title = [item.name, item.projects?.length > 1 ? t.projectShared(item.projects) : '',
                item.libraries?.length > 1 ? t.libraryShared(item.libraries) : ''].filter(Boolean).join('\n');
            const preview = visual.querySelector('img');
            preview?.addEventListener('error', () => { preview.replaceWith(glyph('image')); }, { once: true });
            node.append(visual, element('span', { class: 'tile-name', title }, item.name));
            this.bindRow(node, item);
            grid.append(node);
        }
        this.scroll.append(grid);
    }

    bindRow(node, item) {
        node.dataset.key = objectKey(item);
        node.addEventListener('click', event => {
            this.scroll.focus({ preventScroll: true });
            this.select(item, event);
        });
        node.addEventListener('contextmenu', event => {
            event.preventDefault();
            if (!this.selected.has(objectKey(item))) this.select(item, {});
            this.showContext(item, event.clientX, event.clientY);
        });
    }

    select(item, { ctrlKey, metaKey, shiftKey }) {
        const key = objectKey(item);
        if (shiftKey && this.anchor) {
            const range = [this.items.findIndex(value => objectKey(value) === this.anchor), this.items.indexOf(item)].sort((a, b) => a - b);
            if (!ctrlKey && !metaKey) this.selected.clear();
            for (const value of this.items.slice(Math.max(0, range[0]), range[1] + 1)) this.selected.add(objectKey(value));
        } else if (ctrlKey || metaKey) {
            if (this.selected.has(key)) this.selected.delete(key);
            else this.selected.add(key);
            this.anchor = key;
        } else {
            this.selected = new Set([key]);
            this.anchor = key;
        }
        this.active = this.selected.has(key) ? key : [...this.selected].at(-1) || null;
        this.updateSelection();
        this.onSelect(this.items.find(value => objectKey(value) === this.active) || null);
    }

    updateSelection() {
        for (const node of this.scroll.querySelectorAll('[data-key]')) {
            const chosen = this.selected.has(node.dataset.key);
            node.classList.toggle('selected', chosen);
            node.classList.toggle('current', this.active === node.dataset.key);
            if (node.tagName === 'BUTTON') node.setAttribute('aria-pressed', String(chosen));
            else node.setAttribute('aria-selected', String(chosen));
        }
    }

    handleKeys(event) {
        if (!this.items.length || event.target.closest('thead')) return;
        const index = this.items.findIndex(item => objectKey(item) === this.active);
        let target = index;
        if (event.key === 'ArrowDown') target = Math.min(this.items.length - 1, index + 1);
        else if (event.key === 'ArrowUp') target = Math.max(0, index - 1);
        else if (event.key === 'Home') target = 0;
        else if (event.key === 'End') target = this.items.length - 1;
        else if (event.key === 'Enter' && index >= 0) this.onSelect(this.items[index]);
        else if ((event.key === 'ContextMenu' || (event.shiftKey && event.key === 'F10')) && index >= 0) {
            const row = [...this.scroll.querySelectorAll('[data-key]')].find(node => node.dataset.key === this.active);
            const rect = row.getBoundingClientRect();
            this.showContext(this.items[index], rect.left + 10, rect.bottom);
        } else if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'a') {
            this.selected = new Set(this.items.map(objectKey));
            this.updateSelection();
            this.onSelect(this.items[index] || this.items[0]);
        } else return;
        event.preventDefault();
        if (target !== index) {
            this.select(this.items[target], event);
            [...this.scroll.querySelectorAll('[data-key]')].find(node => node.dataset.key === this.active)?.scrollIntoView({ block: 'nearest' });
        }
    }

    changeSort(id) {
        this.state.desc = this.state.sort === id ? !this.state.desc : !['name', 'source', 'model', 'chat', 'type', 'format'].includes(id);
        this.state.sort = id;
        this.save();
        this.onSort();
    }

    showContext(item, x, y) {
        this.closeContext();
        if (!this.context) return;
        const menu = element('div', { class: 'row-context' });
        const selected = this.items.filter(object => this.selected.has(objectKey(object)));
        for (const [label, action] of this.context(item, selected)) menu.append(textButton(label, () => {
            this.closeContext();
            action();
        }));
        document.body.append(menu);
        menu.style.left = clamp(x, 4, innerWidth - menu.offsetWidth - 4) + 'px';
        menu.style.top = clamp(y, 4, innerHeight - menu.offsetHeight - 4) + 'px';
        this.contextMenu = menu;
        menu.addEventListener('keydown', event => {
            if (event.key === 'Escape') { this.closeContext(); this.scroll.focus(); }
        });
        menu.querySelector('button')?.focus();
    }

    closeContext() {
        this.contextMenu?.remove();
        this.contextMenu = null;
    }

    hideMenu() {
        this.menu.hidden = true;
        this.settingsButton.setAttribute('aria-expanded', 'false');
    }

    toggleMenu() {
        if (!this.menu.hidden) return this.hideMenu();
        this.populateMenu();
        this.menu.hidden = false;
        this.settingsButton.setAttribute('aria-expanded', 'true');
        this.menu.querySelector('input:not(:disabled), select, button')?.focus();
    }

    populateMenu() {
        const change = () => { this.save(); this.render(); };
        this.menu.replaceChildren(element('strong', {}, t.columns));
        for (const column of this.columns) {
            const check = element('input', { type: 'checkbox', disabled: column.id === 'name' });
            check.checked = this.state.visible.includes(column.id);
            check.addEventListener('change', () => {
                this.state.visible = check.checked ? [...this.state.visible, column.id] : this.state.visible.filter(id => id !== column.id);
                change();
            });
            if (this.id !== 'chats') this.menu.append(element('label', { class: 'choice-line' }, check, this.columnLabel(column)));
        }
        const picker = (key, label, options, after = change) => {
            const control = element('select', {}, ...options.map(([value, name]) => element('option', { value }, name)));
            control.value = this.state[key];
            control.addEventListener('change', () => { this.state[key] = control.value; after(); });
            this.menu.append(element('label', { class: 'column-option' }, label, control));
        };
        if (this.id === 'chats') picker('chatDate', t.chatDate,
            [['lastMessage', t.chatDateLastMessage], ['created', t.chatDateCreated], ['added', t.chatDateAdded], ['changed', t.chatDateChanged]],
            () => { this.save(); this.render(); this.onSort(); });
        picker('date', t.dateFormat, [['short', t.localDateTime], ['date', t.localDate], ['iso', 'ISO (UTC)']]);
        if (this.columns.some(column => column.id === 'size'))
            picker('bytes', t.sizeFormat, [['auto', t.auto], ['bytes', t.bytes], ['mib', sizeUnits()[2].label]]);
        this.menu.append(textButton(t.restoreColumns, () => {
            this.state = this.normalize();
            this.save();
            this.populateMenu();
            this.onSort();
        }, 'restore-columns'));
        this.menu.onkeydown = event => {
            if (event.key === 'Escape') { this.hideMenu(); this.settingsButton.focus(); }
        };
    }

    save() {
        this.persist(this.id + '.list', this.state);
    }
}
