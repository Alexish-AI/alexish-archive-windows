import { byteText, dateText, element as el, glyph, iconButton, textButton } from './workspace-components.js';
import { memoryCategories, strings as t, types } from './workspace-strings.js';
import { buildChat } from './chat-view.js';
import { markRevision } from './chat-revisions.js';
import { detailedByteText } from './workspace-format.js';
import { highlightCode } from './code-highlight.js';
import { denialChoices } from './agent-denials.js';
import { archiveTicketButton } from './archive-ticket.js';
import { pdfPreview } from './pdf-preview.js';
import { analyzeImage } from './workspace-llm.js';

const imageTypes = new Set(['image/png', 'image/jpeg', 'image/gif', 'image/webp']);
const mediaTypes = new Set(['audio/wav', 'audio/mpeg', 'audio/mp4', 'audio/ogg', 'video/mp4', 'video/webm']);
const officeFormats = new Set(['docx', 'xlsx', 'pptx']);
export const supportsImage = item => imageTypes.has(item.mime);
// Only known dates are shown; an absent date is not replaced with another object's date.
function dateProperties(pairs) {
    const nodes = [];
    for (const [label, value] of pairs) if (value) nodes.push(el('dt', {}, label), el('dd', {}, dateText(value, 'short')));
    return nodes;
}
export const thumbnailUrl = item => item.entity === 'file' && supportsImage(item) ? '/api/workspace/thumbnails/' + item.id : null;

const markdown = window.markdownit({ html: false, linkify: false, breaks: true, typographer: false });
markdown.renderer.rules.image = (tokens, index) => markdown.utils.escapeHtml('[' + types.image[0] + ': ' + (tokens[index].content || t.attachment) + ']');
const mathOptions = {
    delimiters: [
        { left: '$$', right: '$$', display: true },
        { left: '\\[', right: '\\]', display: true },
        { left: '\\(', right: '\\)', display: false },
        { left: '$', right: '$', display: false }
    ],
    throwOnError: false, trust: false, maxExpand: 1000, maxSize: 20
};

// Reserved characters in an original snippet are escaped before adding markers.
// Decode only after splitting. Even a match containing HTML stays a text node.
function snippetText(value) {
    return value.replace(/\u2063([\[\]\u2063])/gu, (_, code) => code === '[' ? '⟦' : code === ']' ? '⟧' : code);
}

function marks(value) {
    const fragment = document.createDocumentFragment();
    for (const [index, part] of String(value).split(/⟦(.*?)⟧/gs).entries())
        fragment.append(index % 2 ? el('mark', {}, snippetText(part)) : document.createTextNode(snippetText(part)));
    return fragment;
}

function markExact(container, term, caseSensitive = true) {
    if (!term) return;
    const escaped = term.replace(/[.*+?^\${}()|[\]\\]/g, '\\$&');
    const walker = document.createTreeWalker(container, NodeFilter.SHOW_TEXT, {
        acceptNode: node => node.parentElement.closest('button, mark, .katex') ? NodeFilter.FILTER_REJECT : NodeFilter.FILTER_ACCEPT
    });
    const nodes = [];
    while (walker.nextNode()) nodes.push(walker.currentNode);
    for (const node of nodes) {
        const marked = document.createDocumentFragment();
        // Search via match offsets so a case-insensitive match keeps the original casing in the rendered chat.
        const matches = [...node.data.matchAll(new RegExp(escaped, caseSensitive ? 'gu' : 'giu'))];
        if (!matches.length) continue;
        let at = 0;
        for (const match of matches) {
            marked.append(node.data.slice(at, match.index), el('mark', {}, match[0]));
            at = match.index + match[0].length;
        }
        marked.append(node.data.slice(at));
        node.replaceWith(marked);
    }
}

function safeMarkdown(value) {
    return DOMPurify.sanitize(markdown.render(value || ''), {
        USE_PROFILES: { html: true },
        FORBID_TAGS: ['style', 'iframe', 'object', 'embed', 'form', 'input', 'button'],
        FORBID_ATTR: ['style']
    });
}

function safeLink(target) {
    try { return ['http:', 'https:', 'mailto:'].includes(new URL(target).protocol); }
    catch { return false; }
}

function renderMarkdown(value, { edited, before, match, exact, insensitive = false } = {}) {
    const compared = edited && typeof before === 'string';
    const body = el('div', { class: 'text' + (edited ? ' edited-text' : '') + (compared ? ' compared-revision' : '') });
    body.innerHTML = safeMarkdown(value);
    highlightCode(body);
    window.renderMathInElement?.(body, mathOptions);
    if (compared) {
        const original = el('div');
        original.innerHTML = safeMarkdown(before);
        window.renderMathInElement?.(original, mathOptions);
        markRevision(original, body);
    }
    for (const link of body.querySelectorAll('a')) {
        if (!safeLink(link.getAttribute('href'))) { link.removeAttribute('href'); continue; }
        link.target = '_blank';
        link.rel = 'noopener noreferrer';
    }
    for (const table of body.querySelectorAll('table')) {
        const scroll = el('div', { class: 'table-scroll', tabindex: '0', 'aria-label': t.rows });
        table.replaceWith(scroll);
        scroll.append(table);
    }
    if (match) {
        const selected = [...match.matchAll(/⟦(.*?)⟧/gs)].map(result => snippetText(result[1])).filter(Boolean);
        const tokens = [...new Set(selected)];
        for (const token of tokens.slice(0, 40)) markExact(body, token, !insensitive);
    } else markExact(body, exact);
    for (const pre of body.querySelectorAll('pre')) {
        const code = pre.textContent;
        pre.append(textButton(t.copy, () => navigator.clipboard.writeText(code), 'copy-code'));
    }
    return body;
}

function rawBlock(value) {
    return el('pre', { class: 'raw' }, typeof value === 'string' ? value : JSON.stringify(value, null, 2));
}

function details(label, loader, report) {
    const box = el('details', {}, el('summary', {}, label));
    let loading = false;
    let done = false;
    box.addEventListener('toggle', async () => {
        if (!box.open || loading || done) return;
        loading = true;
        const progress = el('p', { class: 'muted' }, t.loading);
        box.append(progress);
        try {
            const result = await loader();
            if (result) box.append(result);
            done = true;
        } catch (error) {
            if (error.name !== 'AbortError') report(error);
        } finally {
            loading = false;
            progress.remove();
        }
    });
    return box;
}

function download(id, name) {
    return el('a', { href: '/api/files/' + id, download: name, class: 'inline-link' }, t.download);
}

function metadata(item) {
    return [item.format?.toUpperCase(), item.size === undefined || item.size === null ? null : byteText(item.size),
        item.source, item.model, item.archived ? t.archived : null].filter(Boolean).join(' · ');
}

function header(title, meta, ...actions) {
    return el('div', { class: 'preview-header' }, el('div', { class: 'preview-heading' },
        el('h3', { title }, title), meta ? el('p', { class: 'muted' }, meta) : null),
    actions.some(Boolean) ? el('div', { class: 'preview-actions' }, ...actions) : null);
}

function accessToggle(allowed, change, disabled = false) {
    const control = el('input', { type: 'checkbox' });
    control.checked = allowed;
    control.disabled = disabled;
    control.addEventListener('change', async () => {
        control.disabled = true;
        const value = control.checked;
        try { if (await change(value) === false) control.checked = !value; }
        finally { control.disabled = false; }
    });
    return el('label', { class: 'choice-line' }, control, t.modelAccess);
}

function imageViewer(url, name) {
    const image = el('img', { src: url, alt: name, decoding: 'async' });
    const stage = el('div', { class: 'image-stage' }, image);
    const size = el('span', { class: 'muted' }, '—');
    let zoom = null;
    let rotation = 0;
    const update = () => {
        if (zoom === null && rotation % 180) {
            const fit = Math.min(1, Math.max(100, stage.clientWidth - 16) / image.naturalHeight,
                Math.max(100, Math.min(450, stage.clientHeight) - 16) / image.naturalWidth);
            image.style.width = Math.max(1, Math.round(image.naturalWidth * fit)) + 'px';
            image.style.maxWidth = 'none';
            image.style.maxHeight = 'none';
            const rotatedHeight = image.naturalWidth * fit;
            image.style.marginBlock = Math.max(0, (rotatedHeight - image.naturalHeight * fit) / 2) + 'px';
        } else {
            image.style.width = zoom === null ? '' : Math.max(1, image.naturalWidth * zoom) + 'px';
            image.style.maxWidth = zoom === null ? '' : 'none';
            image.style.maxHeight = zoom === null ? '' : 'none';
            image.style.marginBlock = '';
        }
        image.style.transform = 'rotate(' + rotation + 'deg)';
        size.textContent = Math.round((zoom ?? fitScale()) * 100) + '%';
    };
    const fitScale = () => (image.clientWidth || image.naturalWidth) / (image.naturalWidth || 1);
    const fit = textButton(t.fit, () => { zoom = null; update(); });
    const original = textButton('100%', () => { zoom = 1; update(); });
    const minus = textButton('−', () => { zoom = Math.max(0.1, (zoom ?? fitScale()) / 1.25); update(); });
    const plus = textButton('+', () => { zoom = Math.min(8, (zoom ?? fitScale()) * 1.25); update(); });
    const rotate = iconButton('reset', t.rotate, () => { rotation = (rotation + 90) % 360; update(); });
    const toolbar = el('div', { class: 'preview-actions image-controls' }, minus, size, plus, fit, original, rotate);
    minus.setAttribute('aria-label', t.zoomOut);
    plus.setAttribute('aria-label', t.zoomIn);
    for (const control of [minus, plus, fit, original, rotate]) control.disabled = !image.complete || !image.naturalWidth;
    const loaded = () => {
        for (const control of [minus, plus, fit, original, rotate]) control.disabled = false;
        update();
    };
    image.addEventListener('load', loaded);
    if (image.complete && image.naturalWidth) loaded();
    image.addEventListener('error', () => stage.replaceChildren(el('p', { class: 'muted' }, t.imageUnavailable)));
    return el('div', { class: 'image-view' }, stage, toolbar);
}

function safeText(item) {
    return item.type === 'code' || /^(text\/|application\/(json|xml))/.test(item.mime || '') ||
        /^(txt|md|markdown|csv|tsv|log)$/.test(item.format || '');
}

// Read a bounded prefix. Do not retain a large attachment just to show a preview.
async function filePrefix(url, signal) {
    const response = await fetch(url, { signal });
    if (!response.ok) throw Error(t.missingFile);
    const decoder = new TextDecoder();
    const reader = response.body.getReader();
    let remaining = 128 * 1024;
    let value = '';
    try {
        while (remaining > 0) {
            const result = await reader.read();
            if (result.done) return { text: value + decoder.decode(), limit: false };
            const bytes = result.value.subarray(0, remaining);
            value += decoder.decode(bytes, { stream: true });
            remaining -= bytes.byteLength;
        }
        return { text: value + decoder.decode(), limit: true };
    } finally { await reader.cancel().catch(() => {}); }
}

async function officePreview(id, signal) {
    const body = el('div', { class: 'office-preview text' });
    const content = el('div', { 'aria-live': 'polite' });
    const choice = el('select', { 'aria-label': t.officeSection });
    let rowsPage = 0;
    const previous = textButton(t.previousPage, () => render(Number(choice.value), rowsPage - 1).catch(() => {}));
    const next = textButton(t.nextPage, () => render(Number(choice.value), rowsPage + 1).catch(() => {}));
    const paging = el('div', { class: 'preview-actions', hidden: true }, previous, next);
    const render = async (section = 0, page = 0) => {
        choice.disabled = true;
        paging.hidden = true;
        content.setAttribute('aria-busy', 'true');
        content.replaceChildren(el('p', { class: 'muted' }, t.loading));
        try {
            const response = await fetch('/api/workspace/office/' + id + '?section=' + section + '&rowsPage=' + page, { signal });
            if (!response.ok) {
                content.replaceChildren(el('p', { class: 'muted' }, t.previewUnavailable));
                return;
            }
            const result = await response.json();
            const sheet = result.format === 'xlsx';
            const word = result.format === 'docx';
            choice.setAttribute('aria-label', sheet ? t.officeSheet : word ? t.officeSection : t.officeSlide);
            if (!choice.options.length) result.sections.forEach((name, index) =>
                choice.add(new Option(sheet ? name : (word ? t.officeSection : t.officeSlide) + ' ' + (index + 1), String(index))));
            choice.value = String(result.index);
            choice.hidden = choice.options.length < 2;
            rowsPage = result.rowsPage;
            previous.disabled = !rowsPage;
            next.disabled = !result.moreRows;
            paging.hidden = !rowsPage && !result.moreRows;
            const blocks = result.blocks.map(block => {
                if (block.type === 'image' && block.image) {
                    const png = Uint8Array.from(atob(block.image), letter => letter.charCodeAt(0));
                    const url = URL.createObjectURL(new Blob([png], { type: 'image/png' }));
                    const picture = el('img', { class: 'office-image', src: url, alt: t.officeImage });
                    for (const event of ['load', 'error']) picture.addEventListener(event, () => URL.revokeObjectURL(url), { once: true });
                    signal.addEventListener('abort', () => URL.revokeObjectURL(url), { once: true });
                    return picture;
                }
                if (!block.rows) return el(block.type === 'heading' ? 'h4' : 'p', {}, ...(block.runs?.map(run => {
                    let value = run.text;
                    if (run.bold) value = el('strong', {}, value);
                    if (run.italic) value = el('em', {}, value);
                    if (run.underline) value = el('u', {}, value);
                    return value;
                }) || [block.text]));
                const grid = block.type === 'grid';
                const row = (cells, heading = false) => el('tr', {}, ...cells.map((value, index) =>
                    heading ? el('th', { scope: 'col' }, value) : grid && index === 0 ? el('th', { scope: 'row' }, value) : el('td', {}, value)));
                const first = grid ? el('thead', {}, row(block.rows[0], true)) : null;
                return el('div', { class: 'office-table', tabindex: '0', 'aria-label': t.officeTable },
                    el('table', {}, first, el('tbody', {}, ...block.rows.slice(grid ? 1 : 0).map(cells => row(cells)))));
            });
            if (!blocks.length) blocks.push(el('p', { class: 'muted' }, t.officeEmpty));
            if (result.truncated) blocks.push(el('p', { class: 'muted' }, t.officeTruncated));
            content.replaceChildren(...blocks);
        } catch (error) {
            if (error.name === 'AbortError') throw error;
            content.replaceChildren(el('p', { class: 'muted' }, t.officeFailed));
        } finally {
            choice.disabled = false;
            content.removeAttribute('aria-busy');
        }
    };
    choice.hidden = true;
    choice.addEventListener('change', () => render(Number(choice.value)).catch(() => {}));
    body.append(choice, content, paging);
    await render();
    return body;
}

export class ObjectPreview {
    constructor(api, report, refresh, goToChat, { openProject, manageProjects, setArchived, presentation, positions, categoryChanged, zoom } = {}) {
        Object.assign(this, { api, report, refresh, goToChat, openProject, manageProjects, setArchived, presentation, positions, categoryChanged, zoom });
        this.node = el('div', { class: 'workspace-preview', tabindex: '0' });
        this.clear();
    }

    guarded(callback) {
        return async (...args) => {
            try { await callback(...args); }
            catch (error) { if (error.name !== 'AbortError') this.report(error); }
        };
    }

    clear(hint = t.selectObject) {
        this.chatView?.save();
        this.chatView = null;
        this.controller?.abort();
        this.item = null;
        this.node.removeAttribute('aria-busy');
        this.node.replaceChildren(el('p', { class: 'preview-empty muted' }, hint));
    }

    async open(item, query = {}) {
        if (!item) return this.clear();
        this.chatView?.save();
        this.chatView = null;
        this.controller?.abort();
        const controller = new AbortController();
        this.controller = controller;
        this.item = item;
        this.query = query;
        const request = (path, body) => this.api(path, body, { signal: controller.signal });
        this.node.setAttribute('aria-busy', 'true');
        this.node.replaceChildren(el('p', { class: 'preview-empty muted' }, t.loadingPreview));
        this.node.scrollTop = 0;
        try {
            let content;
            let chat;
            if (item.entity === 'chat') {
                chat = await this.chat(item, request, controller.signal);
                content = chat?.contents;
            }
            if (item.entity === 'memory') content = await this.memory(item, request, controller.signal);
            if (item.entity === 'event') content = this.event(item, request, controller.signal);
            if (item.entity === 'file') content = this.file(item, controller.signal);
            if (item.entity === 'project') content = await this.project(item, request, controller.signal);
            if (!controller.signal.aborted) {
                this.node.replaceChildren(content || el('p', { class: 'muted' }, t.noData));
                if (chat) { this.chatView = chat; chat.attach(); }
                if (item.entity === 'event') content.querySelector('details').open = true;
            }
        } catch (error) {
            if (error.name !== 'AbortError' && !controller.signal.aborted) this.node.replaceChildren(el('p', { class: 'preview-error', role: 'alert' }, error.message));
        } finally { if (this.controller === controller) this.node.removeAttribute('aria-busy'); }
    }

    applyDocumentZoom(panel, signal) {
        if (!this.zoom) return;
        this.zoom.apply('document', panel);
        const unsubscribe = this.zoom.subscribe('document', () => this.zoom.apply('document', panel));
        signal?.addEventListener('abort', unsubscribe, { once: true });
    }

    async project(item, request, signal) {
        const project = await request('/workspace/projects/' + item.id);
        const zoom = this.zoom?.control('document', signal);
        const open = this.openProject && !item.archived && textButton(t.openProject, this.guarded(() => this.openProject(item)));
        const panel = el('article', { class: 'preview-article' },
            header(project.name, [dateText(project.changed), byteText(project.size), t.listCount(project.count)].join(' · '),
                open || null, zoom || null, this.archiveButton(item), this.archivePermit(item)),
            el('p', { class: 'muted' }, t.size + ' · ' + detailedByteText(project.size)),
            project.description ? el('p', { class: 'project-description' }, project.description) : null,
            el('dl', { class: 'file-properties' },
                ...dateProperties([
                    [t.sourceCreated, project.sourceCreatedAt], [t.sourceUpdated, project.sourceUpdatedAt],
                    [t.exportedAt, project.exportedAt], [t.archiveAdded, project.archiveAddedAt || project.added],
                    [t.archiveModified, project.archiveModifiedAt || project.changed]
                ])));
        this.applyDocumentZoom(panel, signal);
        return panel;
    }

    archiveButton(item) {
        if (!this.setArchived) return null;
        return textButton(item.archived ? t.archiveRestore : t.archiveSelection,
            this.guarded(() => this.setArchived([item], !item.archived)));
    }

    archivePermit(item) { return item.archived ? archiveTicketButton(item, this.api) : null; }

    snippet(item) {
        if (!item.snippet) return null;
        return el('section', { class: 'match-snippet' }, el('strong', {}, item.entity === 'file' ? t.snippetContext : t.snippet),
            el('p', {}, marks(item.snippet)));
    }

    file(item, signal, back) {
        const url = '/api/files/' + item.id;
        const source = item.chatId ? textButton(t.openChat, () => this.goToChat(item)) : null;
        const textPreview = safeText(item) || officeFormats.has(item.format);
        const zoom = textPreview ? this.zoom?.control('document', signal) : null;
        const panel = el('article', { class: 'preview-article' },
            header(item.name, metadata(item), back ? textButton(t.backToChat, back) : source, zoom || null, download(item.id, item.name),
                back ? null : this.archiveButton(item), this.archivePermit(item)));
        panel.append(this.materialDenials(item, (path, body) => this.api(path, body, { signal })));
        if (supportsImage(item)) panel.append(imageViewer(url, item.name), item.archived ? null : el('div', { class: 'preview-actions' },
            textButton(t.llmVision, this.guarded(() => analyzeImage(this.api, item)))));
        else if (mediaTypes.has(item.mime)) panel.append(el(item.mime.startsWith('audio/') ? 'audio' : 'video', { src: url, controls: true, preload: 'metadata', class: 'media-preview' }));
        else if (item.format === 'pdf' || item.mime === 'application/pdf') panel.append(details(t.pdfPreview, () => pdfPreview(item.id, signal), this.report));
        else if (officeFormats.has(item.format)) panel.append(details(t.officePreview, () => officePreview(item.id, signal), this.report));
        else if (safeText(item))
            panel.append(details(t.textFragment, async () => {
                const { text, limit } = await filePrefix(url, signal);
                const block = /^(md|markdown)$/.test(item.format) ? renderMarkdown(text, { exact: this.query.text }) : rawBlock(text);
                if (block.tagName === 'PRE') markExact(block, this.query.text);
                return el('div', {}, block, limit ? el('p', { class: 'muted' }, t.textTruncated) : null);
            }, this.report));
        else panel.append(el('p', { class: 'muted' }, t.externalFile));
        if (textPreview) this.applyDocumentZoom(panel, signal);
        panel.append(el('dl', { class: 'file-properties' },
            el('dt', {}, t.type), el('dd', {}, types[item.type]?.[0] || t.attachment),
            item.size == null ? null : el('dt', {}, t.size), item.size == null ? null : el('dd', {}, detailedByteText(item.size)),
            ...dateProperties([
                [t.archiveAdded, item.archiveAddedAt || item.added], [t.sourceCreated, item.sourceCreatedAt],
                [t.sourceUpdated, item.sourceUpdatedAt], [t.exportedAt, item.exportedAt],
                [t.archiveModified, item.archiveModifiedAt], [t.linkedMessageTime, item.linkedMessageTime]
            ]),
            item.chatName ? el('dt', {}, t.originalChat) : null, item.chatName ? el('dd', {}, item.chatName) : null));
        const excerpt = this.snippet(item);
        if (excerpt) panel.append(excerpt);
        return panel;
    }

    event(item, request, signal) {
        const zoom = this.zoom?.control('document', signal);
        const panel = el('article', { class: 'preview-article' },
            header(item.name, metadata(item), item.chatId ? textButton(t.openChat, () => this.goToChat(item)) : null,
                zoom || null, this.archivePermit(item)),
            this.snippet(item), this.eventText(item.id, request, item.snippet), this.materialDenials(item,request));
        this.applyDocumentZoom(panel, signal);
        return panel;
    }

    eventText(id, request, highlight, initialOffset = 0) {
        return details(t.eventFragment, async () => {
            const fragment = el('div');
            let offset = initialOffset;
            const next = async () => {
                const entry = await request('/workspace/event/' + id + '?offset=' + offset);
                const text = rawBlock(entry.text);
                if (highlight) for (const token of highlight.matchAll(/⟦(.*?)⟧/gs)) markExact(text, snippetText(token[1]));
                more.before(text);
                offset += [...entry.text].length;
                more.hidden = !entry.text || offset >= entry.length;
            };
            const more = textButton(t.nextFragment, this.guarded(next));
            fragment.append(more);
            await next();
            return fragment;
        }, this.report);
    }

    async memory(item, request, signal) {
        const record = await request('/workspace/memory/' + item.id);
        const zoom = this.zoom?.control('document', signal);
        const category = el('select', { 'aria-label': t.memoryCategory },
            el('option', { value: '' }, t.memoryDefault + (record.category && !record.manual_category ? ' · ' + memoryCategories[record.category] : '')),
            ...Object.entries(memoryCategories).map(([key, name]) => el('option', { value: key }, name)));
        category.value = record.manual_category || '';
        category.addEventListener('change', this.guarded(async () => {
            await this.api('/workspace/memory/' + item.id + '/category', { category: category.value || null }, { method: 'PUT' });
            await this.refresh(t.memoryChanged, item);
        }));
        const panel = el('article', { class: 'preview-article' },
            header(item.name, metadata({ ...item, model: record.model }),
                item.chatId ? textButton(t.openChat, () => this.goToChat(item)) : null, zoom || null, this.archiveButton(item), this.archivePermit(item)),
            el('div', { class: 'preview-actions' },
                category,
                textButton(t.edit, () => this.edit(record.text, '/memories/' + item.id + '/edit', record.version)),
                accessToggle(record.model_access, allowed => this.api('/memories/' + item.id + '/access', { allowed }).catch(error => {
                    this.report(error);
                    return false;
                }))),
            this.snippet(item),
            this.materialDenials(item,request),
            renderMarkdown(record.text, { edited: record.version > 0, before: record.original_text, match: item.snippet }),
            el('dl', { class: 'file-properties' },
                el('dt', {}, t.memoryRecordKind), el('dd', {}, record.kind),
                item.size == null ? null : el('dt', {}, t.size), item.size == null ? null : el('dd', {}, detailedByteText(item.size)),
                ...dateProperties([
                    [t.archiveAdded, record.archive_added_at || record.received_at],
                    [t.sourceCreated, record.source_created_at], [t.sourceUpdated, record.source_updated_at],
                    [t.exportedAt, record.exported_at], [t.archiveModified, record.archive_modified_at]
                ]),
                record.provenance ? el('dt', {}, t.memoryOrigin) : null, record.provenance ? el('dd', {}, record.provenance) : null,
                item.chatName ? el('dt', {}, t.originalChat) : null, item.chatName ? el('dd', {}, item.chatName) : null),
            details(t.originalRecord, () => rawBlock(record.original_text), this.report),
            record.edits.length ? details(t.editHistory, () => rawBlock(record.edits), this.report) : null,
            record.variants.length ? details(t.observations, () => rawBlock(record.variants), this.report) : null);
        this.applyDocumentZoom(panel, signal);
        return panel;
    }

    materialDenials(item, request) {
        const path = '/workspace/materials/' + item.entity + '/' + item.id + '/agent-denials';
        return details(t.materialAgentDenials, () => denialChoices(path, { request, api: this.api,
            guard: callback => this.guarded(callback) }), this.report);
    }

    chat(item, request, signal) {
        return buildChat(item, {
            api: this.api, request, signal, report: this.report, scroller: this.node,
            presentation: this.presentation, positions: this.positions, zoom: this.zoom,
            guard: callback => this.guarded(callback), header, rawBlock, marks, accessToggle, renderMarkdown,
            details: (name, loader) => details(name, loader, this.report), thumbnail: thumbnailUrl,
            manageProjects: this.manageProjects,
            categoryChanged: () => this.categoryChanged?.(),
            edit: (...args) => this.edit(...args), refresh: (...args) => this.refresh(...args),
            snippet: object => this.snippet(object), attachment: (file, chat) => this.attachment(file, chat),
            eventText: (id, fetch, offset) => this.eventText(id, fetch, null, offset)
        });
    }

    attachment(file, chat) {
        const nodes = [...this.node.childNodes];
        const top = this.node.scrollTop;
        const suffix = file.name.split('.').at(-1)?.toLowerCase();
        const type = supportsImage(file) ? 'image' : officeFormats.has(suffix) ? 'document' : 'file';
        const item = { ...file, entity: 'file', type, format: suffix,
            source: chat.source, model: chat.model, added: file.archive_added_at || file.received_at,
            archiveAddedAt: file.archive_added_at || file.received_at, archiveModifiedAt: file.archive_modified_at,
            sourceCreatedAt: file.source_created_at, sourceUpdatedAt: file.source_updated_at,
            exportedAt: file.exported_at, linkedMessageTime: file.linked_message_time, chatName: chat.name };
        const fileController = new AbortController();
        const cancel = () => fileController.abort();
        const source = this.controller.signal;
        source.addEventListener('abort', cancel, { once: true });
        const focus = document.activeElement;
        this.node.replaceChildren(this.file(item, fileController.signal, () => {
            cancel();
            source.removeEventListener('abort', cancel);
            this.node.replaceChildren(...nodes);
            focus?.focus({ preventScroll: true });
            this.node.scrollTop = top;
        }));
        this.node.scrollTop = 0;
    }

    edit(value, route, version, title = t.workingCopy, original) {
        const dialog = el('dialog', { class: 'workspace-dialog' });
        const singleLine = route.endsWith('/rename');
        const editor = el(singleLine ? 'input' : 'textarea', { 'aria-label': title, rows: singleLine ? undefined : '12' });
        editor.value = value;
        const form = el('form', {}, el('h2', {}, title),
            original === undefined ? null : el('p', { class: 'muted' }, t.original + ' · ' + original), editor);
        const save = el('button', { type: 'submit', class: 'primary' }, t.save);
        form.append(el('div', { class: 'dialog-actions' }, textButton(t.cancel, () => dialog.close()), save));
        dialog.append(form);
        form.addEventListener('submit', this.guarded(async event => {
            event.preventDefault();
            save.disabled = true;
            try {
                await this.api(route, { text: editor.value, expectedVersion: version });
                dialog.close();
                await this.refresh(t.saved, this.item);
            } finally { save.disabled = false; }
        }));
        dialog.addEventListener('close', () => dialog.remove(), { once: true });
        document.body.append(dialog);
        dialog.showModal();
    }
}
