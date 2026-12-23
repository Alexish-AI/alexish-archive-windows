import { element as el } from './workspace-components.js';
import { strings as t } from './workspace-strings.js';

const MIN = 70, MAX = 200, STEP = 10, DEFAULT = 100;
const snap = value => {
    const number = Number(value);
    return Number.isFinite(number) ? Math.min(MAX, Math.max(MIN, Math.round(number / STEP) * STEP)) : DEFAULT;
};

// Text-only zoom for reading panes. It changes a CSS multiplier inside the
// preview article and never the page, lists, panels or message header.
export class ReaderZoom {
    constructor(saved, persist) {
        this.values = { chat: snap(saved?.chat), document: snap(saved?.document) };
        this.persist = persist;
        this.listeners = { chat: new Set(), document: new Set() };
    }

    value(kind) { return this.values[kind] ?? DEFAULT; }

    set(kind, value) {
        if (!Object.hasOwn(this.values, kind)) return;
        const next = snap(value);
        if (next === this.values[kind]) return;
        this.values[kind] = next;
        this.persist({ ...this.values });
        for (const listener of [...this.listeners[kind]]) listener(next);
    }

    subscribe(kind, listener) {
        const listeners = this.listeners[kind];
        if (!listeners) return () => {};
        listeners.add(listener);
        return () => listeners.delete(listener);
    }

    apply(kind, node) {
        if (!node) return;
        const value = this.value(kind);
        if (value === DEFAULT) node.style.removeProperty('--reader-zoom');
        else node.style.setProperty('--reader-zoom', String(value / DEFAULT));
        node.dataset.readerZoom = String(value);
    }

    control(kind, signal) {
        const group = el('div', { class: 'reader-zoom', role: 'group', 'aria-label': t.readerZoomLabel });
        const minus = el('button', { type: 'button', class: 'reader-zoom-out' }, '−');
        const reset = el('button', { type: 'button', class: 'reader-zoom-value' });
        const plus = el('button', { type: 'button', class: 'reader-zoom-in' }, '+');
        const update = () => {
            const value = this.value(kind);
            reset.textContent = value + '%';
            minus.disabled = value <= MIN;
            plus.disabled = value >= MAX;
            minus.title = t.zoomOut;
            minus.setAttribute('aria-label', t.zoomOut);
            plus.title = t.zoomIn;
            plus.setAttribute('aria-label', t.zoomIn);
            reset.title = t.readerZoomReset(value);
            reset.setAttribute('aria-label', t.readerZoomReset(value));
            group.dataset.zoom = String(value);
        };
        minus.addEventListener('click', () => this.set(kind, this.value(kind) - STEP));
        plus.addEventListener('click', () => this.set(kind, this.value(kind) + STEP));
        reset.addEventListener('click', () => this.set(kind, DEFAULT));
        const unsubscribe = this.subscribe(kind, update);
        signal?.addEventListener('abort', unsubscribe, { once: true });
        update();
        group.append(minus, reset, plus);
        return group;
    }
}
