import { element as el, glyph, iconButton, textButton } from './workspace-components.js';
import { strings as t } from './workspace-strings.js';

const keys = t.chatDisplayGroups.flatMap(([, options]) => Object.keys(options));
const sharedDefaults = new Set(['edits', 'date', 'time']);
const initial = mode => Object.fromEntries(keys.map(key => [key, mode === 'technical' || sharedDefaults.has(key)]));
const profiles = ['chatgpt', 'claude', 'gemini', 'grok', 'deepseek', 'kimi', 'perplexity', 'codex'];

export function chatProfile(source, mode) {
    if (mode !== 'original') return mode;
    const name = String(source || '').toLowerCase().trim();
    return profiles.find(profile => name === profile || name.startsWith(profile + ' ')) || 'universal';
}

export class ChatPresentation extends EventTarget {
    constructor(saved, persist) {
        super();
        this.persist = persist;
        this.state = { mode: Object.hasOwn(t.chatModes, saved?.mode) ? saved.mode : 'original' };
        for (const mode of Object.keys(t.chatModes))
            this.state[mode] = Object.fromEntries(keys.map(key => [key, typeof saved?.[mode]?.[key] === 'boolean' ?
                saved[mode][key] : initial(mode)[key]]));
    }

    update(mode, option, value) {
        if (mode) this.state.mode = mode;
        if (option) this.state[this.state.mode][option] = value;
        this.changed();
    }

    changed() {
        this.dispatchEvent(new Event('change'));
        this.persist('chat.presentation', this.state);
    }

    apply(node, source) {
        const { mode } = this.state;
        node.dataset.chatMode = mode;
        node.dataset.chatProfile = chatProfile(source, mode);
        for (const key of keys) node.classList.toggle('show-' + key, this.state[mode][key]);
    }

    menu(signal) {
        const button = iconButton('chevronDown', t.chatDisplay);
        button.setAttribute('aria-haspopup', 'dialog');
        button.setAttribute('aria-expanded', 'false');
        const popup = el('div', { class: 'chat-display-menu', popover: 'auto', role: 'dialog', 'aria-label': t.chatDisplay });
        const section = el('fieldset', {}, el('legend', {}, t.appearance));
        const modeInputs = new Map(), checkboxes = new Map();
        for (const [mode, title] of Object.entries(t.chatModes)) {
            const input = el('input', { type: 'radio', name: 'chat-mode', value: mode });
            input.addEventListener('change', () => { if (input.checked) this.update(mode); });
            modeInputs.set(mode, input);
            section.append(el('label', { class: 'choice-line' }, input, title));
        }
        popup.append(section);
        for (const [title, options] of t.chatDisplayGroups) {
            const controls = el('fieldset', {}, el('legend', {}, title));
            for (const [key, name] of Object.entries(options)) {
                const check = el('input', { type: 'checkbox' });
                check.addEventListener('change', () => this.update(null, key, check.checked));
                checkboxes.set(key, check);
                controls.append(el('label', { class: 'choice-line' }, check, name));
            }
            popup.append(controls);
        }
        popup.append(textButton(t.chatResetDisplay, () => {
            for (const mode of Object.keys(t.chatModes)) this.state[mode] = initial(mode);
            this.update('original');
        }));
        const synchronize = () => {
            const { mode } = this.state;
            modeInputs.get(mode).checked = true;
            for (const [key, check] of checkboxes) check.checked = this.state[mode][key];
        };
        this.addEventListener('change', synchronize, { signal });
        synchronize();
        const place = () => {
            const edge = button.getBoundingClientRect();
            popup.style.setProperty('--display-top', Math.min(edge.bottom + 5, innerHeight - 130) + 'px');
            popup.style.setProperty('--display-right', Math.max(8, innerWidth - edge.right) + 'px');
        };
        button.addEventListener('click', () => {
            if (popup.matches(':popover-open')) popup.hidePopover();
            else {
                place();
                popup.showPopover({ source: button });
                modeInputs.get(this.state.mode)?.focus({ preventScroll: true });
            }
        });
        popup.addEventListener('toggle', () => button.setAttribute('aria-expanded', String(popup.matches(':popover-open'))));
        popup.addEventListener('keydown', event => {
            if (event.key === 'Escape') {
                popup.hidePopover();
                button.focus({ preventScroll: true });
                event.stopPropagation();
            }
        });
        window.addEventListener('resize', () => { if (popup.matches(':popover-open')) place(); }, { signal });
        return el('span', { class: 'chat-display-control' }, button, popup);
    }
}

export function chatAvatar(role) {
    const personal = role === 'user' || role === 'human';
    return el('span', { class: 'chat-avatar', 'data-option': 'avatars', 'aria-hidden': 'true' }, glyph(personal ? 'person' : 'chats'));
}

export class ChatPositions {
    constructor(saved, api, report) {
        this.legacy = saved || {};
        this.api = api;
        this.report = report;
        this.positions = new Map();
        this.writes = new Map();
    }

    async get(chat, signal) {
        if (this.positions.has(chat)) return this.positions.get(chat);
        const stored = await this.api('/workspace/chats/' + chat + '/position', undefined, { signal });
        const position = stored || this.legacy[chat];
        if (position) this.positions.set(chat, position);
        return position;
    }

    update(chat, position, keepalive = false) {
        const previous = this.positions.get(chat);
        if (previous?.id === position.id && previous?.offset === position.offset && previous?.branch === position.branch) return;
        this.positions.set(chat, position);
        const request = (this.writes.get(chat) || Promise.resolve()).catch(() => {}).then(() =>
            this.api('/workspace/chats/' + chat + '/position', position, { method: 'PUT', keepalive }));
        this.writes.set(chat, request);
        request.catch(error => {
            if (this.positions.get(chat) === position) this.positions.delete(chat);
            if (!keepalive) this.report(error);
        }).finally(() => { if (this.writes.get(chat) === request) this.writes.delete(chat); });
    }
}
