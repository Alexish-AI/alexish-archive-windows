import { detailedByteText } from './workspace-format.js';
import { dateText, element as el, glyph, iconButton, textButton } from './workspace-components.js';
import { chatAvatar } from './chat-presentation.js';
import { strings as t } from './workspace-strings.js';
import { effectiveLanguage } from './locales/languages.js';

const userRoles = new Set(['user', 'human']);
const technicalPrefix = /^(# AGENTS|# Skills|<environment_context>|<permissions|<collaboration_mode>|<user_instructions>)/;
const instructionPrefix = /^(# AGENTS|# Skills|<user_instructions>)/;
const formats = new Map();
const localized = () => {
    const code = effectiveLanguage(document.documentElement.lang);
    if (!formats.has(code)) formats.set(code, { time: new Intl.DateTimeFormat(code, { timeStyle: 'short' }), quantity: new Intl.NumberFormat(code) });
    return formats.get(code);
};
const blockKinds = {
    reasoning: ['thinking', 'redacted_thinking', 'reasoning', 'analysis'],
    calls: ['tool_use', 'tool_call', 'function_call', 'mcp_tool_use'],
    results: ['tool_result', 'function_call_output', 'mcp_tool_result'],
    artifacts: ['artifact', 'document', 'code', 'json', 'table'],
    system: ['system', 'system_prompt'], instructions: ['instruction', 'instructions', 'developer']
};
const structuredKeys = {
    reasoning: ['thinking', 'reasoning', 'reasoning_content', 'thoughts', 'analysis', 'agent_thinking_traces', 'thinking_trace'],
    calls: ['tool_calls', 'function_call'], results: ['tool_result', 'tool_results', 'web_search_results'],
    artifacts: ['artifact', 'artifacts'], system: ['system_prompt'], instructions: ['instructions', 'developer_instructions']
};
const nonempty = value => value !== null && value !== undefined && value !== '' && (!Array.isArray(value) || value.length > 0);
const array = value => Array.isArray(value) ? value : nonempty(value) ? [value] : [];
const roleName = role => userRoles.has(role) ? t.userRole : role === 'assistant' ? t.assistantRole : role;
const option = (element, key) => {
    element.dataset.option = key;
    return element;
};

function messageKind(message) {
    const text = message.text.trimStart();
    if (message.role === 'system') return 'system';
    if (message.role === 'developer' || instructionPrefix.test(text)) return 'instructions';
    if (message.role === 'reasoning' || message.details?.channel === 'analysis') return 'reasoning';
    if (['tool', 'function'].includes(message.role)) return 'results';
    if (technicalPrefix.test(text) || !userRoles.has(message.role) && message.role !== 'assistant') return 'events';
    return null;
}

function safeExcerpt(value) {
    if (typeof value === 'string') return value.length > 24000 ? value.slice(0, 24000) + '\n…' : value;
    const serialized = JSON.stringify(value, (key, content) => typeof content === 'string' && content.length > 6000 ?
        content.slice(0, 6000) + '…' : content, 2) || '';
    return serialized.length > 24000 ? serialized.slice(0, 24000) + '\n…' : serialized;
}

function rawFields(raw, kind) {
    if (!raw || typeof raw !== 'object') return [];
    const blocks = [raw.content?.parts, raw.content, raw.content_blocks, raw.parts].find(Array.isArray) || [];
    const fields = structuredKeys[kind] || [];
    const direct = fields.flatMap(key => [raw[key], raw.metadata?.[key]]).flatMap(array);
    const embedded = blocks.filter(block => block && blockKinds[kind]?.includes(block.type || block.content_type));
    const fragments = Array.isArray(raw.fragments) ? raw.fragments : [];
    for (const fragment of fragments) {
        if (kind === 'reasoning' && fragment?.type === 'THINK') direct.push(fragment.content);
        if (!['TOOL_SEARCH', 'TOOL_OPEN'].includes(fragment?.type)) continue;
        if (kind === 'calls') direct.push({ name: fragment.type, arguments: fragment.queries || fragment.url });
        if (kind === 'results') direct.push(fragment.results || fragment);
    }
    return [...direct, ...embedded];
}

function callName(call) {
    return typeof call === 'string' ? call : call?.function?.name || call?.name || call?.tool_name || call?.type;
}

function callArguments(call) {
    return call?.function?.arguments ?? call?.arguments ?? call?.input ?? call?.parameters;
}

function roleHeading(message, chat, kind) {
    const details = message.details || {};
    const own = userRoles.has(message.role);
    // Own source creation date only. An archive receipt date is shown separately.
    const created = message.source_created_at || message.source_time;
    const knownTime = created ? new Date(created) : null;
    const model = details.model;
    const heading = el('div', { class: 'chat-message-header' }, chatAvatar(message.role),
        el('span', { class: 'chat-author' }, kind ? t.chatSections[kind] : roleName(message.role)));
    if (!own && !kind && chat.source) heading.append(option(el('span', { class: 'chat-provider' }, chat.source), 'provider'));
    if (model) heading.append(option(el('span', { class: 'chat-fact' }, model), 'model'));
    if (knownTime && Number.isFinite(knownTime.valueOf()))
        heading.append(option(el('time', { class: 'chat-fact', datetime: created }, dateText(created, 'date')), 'date'),
            option(el('time', { class: 'chat-fact', datetime: created }, localized().time.format(knownTime)), 'time'));
    for (const [label, value] of [
        [t.sourceUpdated, message.source_updated_at], [t.exportedAt, message.exported_at],
        [t.archiveAdded, message.archive_added_at], [t.archiveModified, message.archive_modified_at]
    ]) if (value) heading.append(option(el('time', { class: 'chat-fact', datetime: value }, label + ' ' + dateText(value, 'date')), 'metadata'));
    if (message.version)
        heading.append(option(el('span', { class: 'chat-fact chat-edited' }, t.edited), 'edits'));
    return heading;
}

export function chatMessage(message, chat, hit, tools) {
    const { request, guard, details, rawBlock, renderMarkdown, marks, thumbnail, attachment, edit, bookmark, bookmarkChanged } = tools;
    const state = message.details || {};
    const kind = messageKind(message);
    const role = userRoles.has(message.role) ? 'user' : message.role === 'assistant' ? 'assistant' : 'other';
    const node = el('section', { class: 'chat-message', 'data-message-id': message.id, 'data-role': message.role,
        'data-speaker': role, 'data-message-kind': kind, tabindex: '0',
        'aria-label': kind ? t.chatSections[kind] : roleName(message.role) });
    const body = el('div', { class: 'message-body' });
    const presentation = { edited: message.version > 0, before: message.original_preview,
        match: hit?.snippet || (chat.matchId === message.id ? chat.snippet : null), insensitive: hit?.mode === 'words' };
    let record;
    const saved = () => record ??= request('/workspace/messages/' + message.id).catch(error => { record = null; throw error; });
    const files = new Set(message.attachments);
    const missing = name => el('p', { class: 'missing-file' }, t.originalNotSaved + (name ? ' · ' + name : ''));
    const addFile = file => {
        files.delete(file);
        const label = file.name + (file.size == null ? '' : ' · ' + detailedByteText(file.size));
        const preview = thumbnail({ ...file, entity: 'file' });
        const open = textButton('', () => attachment(file), preview ? 'chat-image' : 'chat-file');
        open.setAttribute('aria-label', label);
        open.title = label;
        if (preview) {
            const image = el('img', { src: preview, alt: file.name, loading: 'lazy', decoding: 'async' });
            image.addEventListener('error', () => {
                image.replaceWith(el('span', { class: 'chat-image-unavailable' }, t.imageUnavailable));
            }, { once: true });
            open.append(image, el('span', {}, file.name));
        } else open.append(glyph('file'), el('span', {}, label));
        body.append(open);
    };

    // Only interleave saved blocks when their text agrees with the canonical
    // message. Never replace a manual revision with an imported representation.
    const blocks = message.blocks || [];
    const visibleText = blocks.filter(block => typeof block.text === 'string').map(block => block.text).join('\n');
    let namedMissing = 0;
    if (!message.version && blocks.some(block => Object.hasOwn(block, 'image')) &&
        visibleText.trimEnd() === message.text.trimEnd()) {
        const inline = message.attachments.filter(file => file.external_id?.startsWith('inline:'));
        const unknown = blocks.filter(block => Object.hasOwn(block, 'image') && !block.image).length;
        for (const block of blocks) {
            if (Object.hasOwn(block, 'text')) body.append(renderMarkdown(block.text, presentation));
            else {
                const file = block.image ? [...files].find(item => item.external_id === block.image) :
                    inline.length === unknown ? inline.find(item => files.has(item)) : null;
                if (file) addFile(file);
                else body.append(missing(message.missing[namedMissing++] || null));
            }
        }
    } else if (message.text) body.append(renderMarkdown(message.text, presentation));
    for (const file of files) addFile(file);
    for (const file of message.missing.slice(namedMissing)) body.append(missing(file));
    if (hit?.snippet && !body.querySelector('mark'))
        body.append(el('p', { class: 'chat-hit-excerpt' }, marks(hit.snippet)));
    if (message.length > [...message.text].length) body.append(details(t.messageFullText, async () => {
        const data = await saved();
        return renderMarkdown(data.text, { ...presentation, before: data.original_text });
    }));

    let bookmarked = message.bookmarked;
    const favorite = iconButton('bookmark', t.addBookmark, guard(async () => {
        favorite.disabled = true;
        try {
            await bookmark(message.id, !bookmarked);
            bookmarked = !bookmarked;
            mark();
            await bookmarkChanged();
        } finally { favorite.disabled = false; }
    }), 'message-bookmark');
    const mark = () => {
        favorite.title = bookmarked ? t.removeBookmark : t.addBookmark;
        favorite.setAttribute('aria-label', favorite.title);
        favorite.setAttribute('aria-pressed', String(bookmarked));
    };
    mark();
    const historyPane = el('div', { class: 'chat-message-details' });
    const originalText = () => details(t.chatSections.originals, async () => renderMarkdown((await saved()).original_text));
    const history = () => details(t.chatSections.history, async () => {
        const data = await saved();
        return data.edits.length ? el('div', { class: 'revision-history' },
            ...data.edits.map(revision => el('details', {},
                el('summary', {}, t.revision(revision.version) + ' · ' + dateText(revision.created_at)), rawBlock(safeExcerpt(revision.text))))) :
            el('p', { class: 'muted' }, t.noManualEdits);
    });
    const raw = () => details(t.chatSections.metadata, async () => {
        const data = await saved();
        return rawBlock(safeExcerpt({ raw: data.raw, observations: data.variants }));
    });
    historyPane.append(option(originalText(), 'originals'), option(history(), 'history'), option(raw(), 'metadata'));

    const more = iconButton('more', t.messageActions, () => {
        actionMenu.hidden = !actionMenu.hidden;
        more.setAttribute('aria-expanded', String(!actionMenu.hidden));
    });
    more.setAttribute('aria-expanded', 'false');
    const extras = [];
    const reveal = panel => {
        for (const item of extras) item.remove();
        extras.length = 0;
        extras.push(panel);
        historyPane.append(panel);
        panel.open = true;
        panel.querySelector('summary')?.focus({ preventScroll: true });
        actionMenu.hidden = true;
        more.setAttribute('aria-expanded', 'false');
    };
    const editButton = textButton(t.edit, guard(async () => {
        const data = await saved();
        edit(message.id, data);
    }));
    const originalAndHistory = () => details(t.chatChangedOriginal, async () => {
        const data = await saved();
        return el('div', { class: 'revision-history' }, el('strong', {}, t.originalRecord), rawBlock(data.original_text),
            ...data.edits.map(revision => el('details', {},
                el('summary', {}, t.revision(revision.version) + ' · ' + dateText(revision.created_at)), rawBlock(revision.text))));
    });
    const actionMenu = el('div', { class: 'message-action-menu', hidden: true },
        textButton(t.originalRecord, () => reveal(originalText())),
        textButton(t.chatChangedOriginal, () => reveal(originalAndHistory())),
        textButton(t.chatSections.metadata, () => reveal(raw())));
    const actions = el('div', { class: 'message-actions' }, favorite, editButton, more, actionMenu);
    node.addEventListener('contextmenu', event => {
        if (event.target.closest('a, pre, img, button') || window.getSelection()?.toString()) return;
        event.preventDefault();
        actionMenu.hidden = false;
        more.setAttribute('aria-expanded', 'true');
        actionMenu.querySelector('button').focus({ preventScroll: true });
    });
    node.addEventListener('keydown', event => {
        if (event.key === 'Escape' && !actionMenu.hidden) {
            actionMenu.hidden = true;
            more.setAttribute('aria-expanded', 'false');
            more.focus({ preventScroll: true });
        }
    });
    node.addEventListener('focusout', event => {
        if (!node.contains(event.relatedTarget)) {
            actionMenu.hidden = true;
            more.setAttribute('aria-expanded', 'false');
        }
    });

    const facts = el('div', { class: 'chat-facts' });
    if (state.tokens && Object.keys(state.tokens).length) facts.append(option(el('p', {},
        t.tokenCountName + ' · ' + Object.entries(state.tokens).map(([field, count]) => (t.chatTokenNames[field] || field) + ' ' + localized().quantity.format(count)).join(' · ')), 'tokens'));
    if (nonempty(state.cost)) facts.append(option(el('p', {}, t.costName + ' · ' + [state.cost, state.currency].filter(nonempty).join(' ')), 'cost'));
    facts.append(option(el('p', {}, t.messageId + ' · ' + message.id +
        (message.external_id ? ' · ' + t.sourceId + ' ' + message.external_id : '') +
        (message.parent_id ? ' · ' + t.parentId + ' ' + message.parent_id : '')), 'ids'));
    if (state.recipient || state.format || message.archive_added_at || message.received_at)
        facts.append(option(el('p', {}, [state.recipient ? t.recipient + ' · ' + state.recipient : '', state.format || '',
            message.archive_added_at || message.received_at ? t.archiveAdded + ' · ' + dateText(message.archive_added_at || message.received_at) : ''].filter(Boolean).join(' · ')), 'metadata'));
    const structured = (kind, label = t.chatSections[kind], pick = value => value) => option(details(label, async () => {
        const data = await saved();
        const parts = rawFields(data.raw, kind).map(pick).filter(nonempty);
        return parts.length ? rawBlock(safeExcerpt(parts.length === 1 ? parts[0] : parts)) :
            el('p', { class: 'muted' }, t.noSeparateData);
    }), label === t.chatSections.arguments ? 'arguments' : kind);
    if (state.has_reasoning && kind !== 'reasoning') historyPane.append(structured('reasoning'));
    if (state.has_calls) historyPane.append(structured('calls', t.chatSections.calls, callName), structured('calls', t.chatSections.arguments, callArguments));
    if (state.has_results && kind !== 'results') historyPane.append(structured('results'));
    if (state.has_artifacts) historyPane.append(structured('artifacts'));
    if (state.has_system && kind !== 'system') historyPane.append(structured('system'));
    if (state.has_instructions && kind !== 'instructions') historyPane.append(structured('instructions'));
    node.append(roleHeading(message, chat, kind), body, facts, historyPane, actions);
    return node;
}
