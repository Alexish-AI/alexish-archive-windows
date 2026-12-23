import { dateText, element as el, iconButton, textButton } from './workspace-components.js';
import { option } from './workspace-search.js';
import { strings as t } from './workspace-strings.js';

export class ChatLookupPanel {
    constructor({ request, openMessage, members, excerpt, role, guard, signal }) {
        Object.assign(this, { request, openMessage, members, excerpt, role, guard });
        this.mode = null;
        this.offset = 0;
        this.query = '';
        this.match = 'words';
        this.step = 0;
        this.node = el('section', { class: 'chat-lookup', hidden: true });
        this.body = el('div', { class: 'chat-lookup-body' });
        this.header = el('div', { class: 'chat-lookup-heading' });
        this.label = el('strong');
        this.queryInput = el('input', { type: 'search', maxlength: '1000',
            placeholder: t.chatFindPlaceholder, 'aria-label': t.chatFind });
        this.modeInput = el('select', { 'aria-label': t.chatFindType }, option('words', t.words), option('literal', t.literal));
        this.form = el('form', { class: 'chat-lookup-form' }, this.queryInput, this.modeInput,
            el('button', { type: 'submit' }, t.runSearch));
        this.form.addEventListener('submit', this.guard(async event => {
            event.preventDefault();
            this.query = this.queryInput.value.trim();
            this.match = this.modeInput.value;
            await this.load();
        }));
        const close = iconButton('close', t.chatLookupClose, () => this.setMode(null, true));
        this.header.append(this.label, close);
        this.node.append(this.header, this.form, this.body);
        this.findButton = iconButton('search', t.chatFind, this.guard(() => this.setMode(this.mode === 'find' ? null : 'find')));
        this.bookmarkButton = iconButton('bookmark', t.chatBookmarks, this.guard(() => this.setMode(this.mode === 'bookmarks' ? null : 'bookmarks')));
        this.buttons = [this.findButton, this.bookmarkButton];
        this.updateButtons();
        signal.addEventListener('abort', () => this.pending?.abort(), { once: true });
    }

    updateButtons() {
        this.findButton.setAttribute('aria-expanded', String(this.mode === 'find'));
        this.bookmarkButton.setAttribute('aria-expanded', String(this.mode === 'bookmarks'));
    }

    async setMode(mode, restoreFocus = false) {
        const previous = this.mode;
        this.mode = mode;
        this.updateButtons();
        this.node.hidden = mode === null;
        if (!mode) {
            this.pending?.abort();
            if (restoreFocus) (previous === 'find' ? this.findButton : this.bookmarkButton).focus();
            return;
        }
        const finding = mode === 'find';
        this.label.textContent = finding ? t.chatFind : t.chatBookmarks;
        this.form.hidden = !finding;
        if (finding) this.queryInput.focus({ preventScroll: true });
        await this.load();
    }

    async updateForBranch() {
        if (this.mode) await this.load();
    }

    async updateBookmarks() {
        if (this.mode === 'bookmarks') await this.load(this.offset);
    }

    async load(offset = 0) {
        const mode = this.mode;
        if (!mode) return;
        this.pending?.abort();
        const step = ++this.step;
        const controller = new AbortController();
        this.pending = controller;
        this.offset = offset;
        if (mode === 'find' && !this.query) {
            this.body.replaceChildren(el('p', { class: 'muted' }, t.chatFindPrompt));
            return;
        }
        this.body.replaceChildren(el('p', { class: 'muted', role: 'status' }, t.loading));
        try {
            const result = await this.request(mode, {
                text: this.query, mode: this.match, branch: this.members(), offset
            }, controller.signal);
            if (controller.signal.aborted || step !== this.step) return;
            if (offset > 0 && !result.items.length) return await this.load(Math.max(0, offset - result.limit));
            this.body.replaceChildren();
            if (!result.items.length) {
                this.body.append(el('p', { class: 'muted', role: 'status' }, mode === 'find' ? t.chatFindEmpty : t.chatBookmarksEmpty));
                return;
            }
            const previous = iconButton('chevronLeft', t.previousPage, this.guard(() => this.load(Math.max(0, offset - result.limit))));
            const next = iconButton('chevronRight', t.nextPage, this.guard(() => this.load(offset + result.limit)));
            previous.disabled = offset === 0;
            next.disabled = offset + result.limit >= result.total;
            this.body.append(el('div', { class: 'chat-lookup-pager' }, previous,
                el('span', { class: 'muted', role: 'status' }, t.page(offset + 1, offset + result.items.length, result.total)), next));
            const list = el('div', { class: 'chat-lookup-items' });
            for (const item of result.items) {
                const button = textButton('', this.guard(() => this.openMessage(item, mode === 'find')), 'chat-lookup-item');
                button.dataset.hit = item.id;
                button.append(el('strong', {}, this.role(item.role)), el('time', { class: 'muted' }, dateText(item.time)),
                    el('span', { class: 'chat-lookup-excerpt' }, mode === 'find' ? this.excerpt(item.snippet) : item.snippet));
                list.append(button);
            }
            this.body.append(list);
        } catch (error) {
            if (!controller.signal.aborted && step === this.step)
                this.body.replaceChildren(el('p', { class: 'preview-error', role: 'alert' }, error.message));
        }
    }
}
