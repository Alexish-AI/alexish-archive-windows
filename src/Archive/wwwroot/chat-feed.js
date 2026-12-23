import { element as el, iconButton } from './workspace-components.js';
import { strings as t } from './workspace-strings.js';

const retainedPages = 5;
const loadMargin = 140;

export class ChatFeed {
    constructor({ scroller, request, draw, position, branch, report, signal }) {
        Object.assign(this, { scroller, request, draw, position, branch, report, signal });
        this.pages = [];
        this.limit = 40;
        this.total = 0;
        this.sequence = 0;
        this.waiting = false;
        this.attached = false;
        this.message = el('p', { class: 'chat-feed-status muted', role: 'status', hidden: true });
        this.top = el('div', { class: 'chat-feed-edge' });
        this.bottom = el('div', { class: 'chat-feed-edge' });
        this.stream = el('div', { class: 'chat-messages' }, this.top, this.bottom);
        this.first = iconButton('beginning', t.chatBegin, () => this.go({ offset: 0 }));
        this.last = iconButton('ending', t.chatEnd, () => this.go({ end: true }));
        this.scrolled = () => {
            if (!this.stream.isConnected || signal.aborted) return;
            const current = scroller.scrollTop;
            const direction = current < (this.lastScroll ?? current) ? 'before' : 'after';
            this.lastScroll = current;
            clearTimeout(this.timer);
            this.timer = setTimeout(() => this.save(), 240);
            this.loadNearEnd(direction);
        };
        scroller.addEventListener('scroll', this.scrolled, { passive: true, signal });
        scroller.addEventListener('wheel', event => {
            if (!event.deltaY || event.target.closest('pre, .table-scroll, .chat-lookup-items')) return;
            this.loadNearEnd(event.deltaY < 0 ? 'before' : 'after');
        }, { passive: true, signal });
        scroller.addEventListener('keydown', event => {
            if (event.altKey || event.ctrlKey || event.metaKey || event.defaultPrevented ||
                event.target.closest('button, input, select, textarea, a, summary, pre, .table-scroll, .chat-lookup-items')) return;
            if (['PageUp', 'ArrowUp', 'Home'].includes(event.key) || event.key === ' ' && event.shiftKey) this.loadNearEnd('before');
            if (['PageDown', 'ArrowDown', 'End'].includes(event.key) || event.key === ' ' && !event.shiftKey) this.loadNearEnd('after');
        }, { signal });
        document.addEventListener('visibilitychange', () => { if (document.hidden) this.save(); }, { signal });
        window.addEventListener('pagehide', () => this.save(true), { signal });
        signal.addEventListener('abort', () => clearTimeout(this.timer), { once: true });
    }

    nodes() { return this.stream.querySelectorAll('.chat-message:not([hidden])'); }

    anchor() {
        const bounds = this.bounds();
        if (!bounds.height || !this.stream.isConnected || this.scroller.getClientRects().length === 0) return null;
        let next;
        for (const node of this.nodes()) {
            const box = node.getBoundingClientRect();
            if (!box.height) continue;
            if (box.bottom > bounds.top && box.top < bounds.bottom)
                return { node, offset: Math.max(0, bounds.top - box.top), viewportOffset: box.top - bounds.top };
            if (box.top >= bounds.bottom && !next) next = node;
        }
        return next ? { node: next, offset: 0 } : null;
    }

    restore(anchor) {
        if (!anchor?.node?.isConnected) return;
        if (!anchor.node.getBoundingClientRect().height) {
            const nodes = [...this.stream.querySelectorAll('.chat-message')];
            const at = nodes.indexOf(anchor.node);
            const visible = nodes.slice(at + 1).find(node => node.getBoundingClientRect().height) ||
                nodes.slice(0, at).reverse().find(node => node.getBoundingClientRect().height);
            if (visible) this.restore({ node: visible, offset: 0 });
            return;
        }
        const bounds = this.bounds();
        this.scroller.scrollTop += anchor.node.getBoundingClientRect().top - bounds.top -
            (anchor.viewportOffset ?? -anchor.offset);
        this.lastScroll = this.scroller.scrollTop;
    }

    bounds() {
        const frame = this.scroller.getBoundingClientRect();
        const header = this.scroller.querySelector('.chat-sticky')?.getBoundingClientRect();
        return { top: Math.max(frame.top, header?.bottom || frame.top), bottom: frame.bottom, height: frame.height };
    }

    preserve(change) {
        const anchor = this.anchor();
        change();
        this.restore(anchor);
    }

    save(keepalive = false) {
        if (this.waiting || !this.attached) return;
        const anchor = this.anchor();
        if (!anchor) return;
        this.position({ id: anchor.node.dataset.messageId, offset: Math.round(anchor.offset), branch: this.branch() }, keepalive);
    }

    async go(query, hit = null, savedOffset = null) {
        try {
            const target = await this.replace(query, hit, savedOffset);
            if (target) target();
        } catch (reason) { if (reason.name !== 'AbortError') this.report(reason); }
    }

    async replace(query, hit = null, savedOffset = null) {
        const step = ++this.sequence;
        this.waiting = true;
        this.message.hidden = true;
        delete this.message.dataset.failed;
        try {
            const page = await this.request(query);
            if (step !== this.sequence || this.signal.aborted) return;
            this.total = page.total;
            this.limit = page.limit;
            const entry = this.render(page, hit);
            this.pages = [entry];
            this.stream.replaceChildren(this.top, entry.node, this.bottom);
            this.first.disabled = this.last.disabled = !page.total;
            if (!page.total) entry.node.append(el('p', { class: 'muted' }, t.noSavedMessages));
            const target = query.at ? this.stream.querySelector('[data-message-id="' + query.at + '"]') : null;
            if (hit && target) target.classList.add('jumped-message');
            this.updateEdges();
            const reveal = () => {
                if (!this.stream.isConnected || step !== this.sequence) return;
                this.attached = true;
                if (target?.getBoundingClientRect().height) {
                    if (savedOffset !== null) this.restore({ node: target, offset: Math.min(savedOffset, Math.max(0, target.offsetHeight - 1)) });
                    else {
                        this.center(target);
                        target.focus({ preventScroll: true });
                    }
                } else this.scroller.scrollTop = query.end ? this.scroller.scrollHeight : 0;
                this.lastScroll = this.scroller.scrollTop;
                this.save();
                if (this.scroller.scrollHeight <= this.scroller.clientHeight + loadMargin)
                    this.loadNearEnd(query.end ? 'before' : 'after');
            };
            reveal.chat = page.chat;
            return reveal;
        } finally { if (step === this.sequence) this.waiting = false; }
    }

    center(node) {
        const box = node.getBoundingClientRect();
        const frame = this.scroller.getBoundingClientRect();
        this.scroller.scrollTop += box.top - frame.top -
            Math.max(12, Math.min(115, (this.scroller.clientHeight - box.height) / 2));
    }

    render(page, hit) {
        const node = el('div', { class: 'chat-feed-page', 'data-offset': page.offset },
            ...page.messages.map(message => this.draw(message, page.chat, hit?.id === message.id ? hit : null)));
        return { node, offset: page.offset, end: page.offset + page.messages.length };
    }

    updateEdges() {
        this.top.hidden = !this.pages[0]?.offset;
        this.bottom.hidden = (this.pages.at(-1)?.end ?? this.total) >= this.total;
    }

    loadNearEnd(direction) {
        if (this.waiting || !this.attached || !this.pages.length || this.message.dataset.failed) return;
        const frame = this.scroller.getBoundingClientRect();
        if (!frame.height) return;
        if (direction !== 'before' && !this.bottom.hidden && this.bottom.getBoundingClientRect().top <= frame.bottom + loadMargin &&
            this.bottom.getBoundingClientRect().top >= frame.top - loadMargin) this.more('after');
        else if (direction !== 'after' && !this.top.hidden && this.top.getBoundingClientRect().bottom >= frame.top - loadMargin &&
            this.top.getBoundingClientRect().top <= frame.bottom + loadMargin) this.more('before');
    }

    async more(direction) {
        if (this.waiting || !this.pages.length) return;
        const after = direction === 'after';
        const offset = after ? this.pages.at(-1).end : Math.max(0, this.pages[0].offset - this.limit);
        if (after && offset >= this.total || !after && this.pages[0].offset === 0) return;
        const step = this.sequence;
        this.waiting = true;
        try {
            const result = await this.request({ offset });
            if (step !== this.sequence || this.signal.aborted) return;
            this.total = result.total;
            if (!result.messages.length) { this.updateEdges(); return; }
            this.preserve(() => {
                const page = this.render(result);
                if (after) {
                    this.bottom.before(page.node);
                    this.pages.push(page);
                } else {
                    this.top.after(page.node);
                    this.pages.unshift(page);
                }
                if (this.pages.length > retainedPages) {
                    const remove = after ? this.pages[0] : this.pages.at(-1);
                    if (remove.node.contains(document.activeElement)) this.scroller.focus({ preventScroll: true });
                    remove.node.remove();
                    if (after) this.pages.shift(); else this.pages.pop();
                }
                this.updateEdges();
            });
        } catch (reason) {
            if (step !== this.sequence || reason.name === 'AbortError') return;
            this.message.hidden = false;
            this.message.dataset.failed = 'true';
            const retry = el('button', { type: 'button' }, t.retry);
            retry.addEventListener('click', () => {
                this.message.hidden = true;
                delete this.message.dataset.failed;
                this.more(direction);
            });
            this.message.replaceChildren(reason.message, ' ', retry);
        } finally {
            if (step === this.sequence) this.waiting = false;
        }
    }
}
