import { dateText, element as el, textButton } from './workspace-components.js';
import { ChatLookupPanel } from './chat-lookup.js';
import { chatMessage } from './chat-content.js';
import { ChatFeed } from './chat-feed.js';
import { strings as t } from './workspace-strings.js';
import { chatCategoryNames } from './chat-categories.js';
import { denialChoices } from './agent-denials.js';
import { archiveTicketButton } from './archive-ticket.js';

const roleName = role => ['human', 'user'].includes(role) ? t.userRole : role === 'assistant' ? t.assistantRole : role;
const detailsForEvent = kind => String(kind || '').toLowerCase();

function branchMembers(nodes, leaf) {
    const visited = new Set(), ids = [];
    for (let key = leaf; key && Object.hasOwn(nodes, key) && !visited.has(key); key = nodes[key].parent) {
        visited.add(key);
        if (nodes[key].messageId) ids.push(nodes[key].messageId);
    }
    return ids.length ? ids : null;
}

function eventKind(value) {
    const name = detailsForEvent(value);
    if (/reason|think|analysis/.test(name)) return 'reasoning';
    if (/instruction|developer/.test(name)) return 'instructions';
    if (/system_prompt/.test(name)) return 'system';
    if (/call|tool|function/.test(name)) return /result|output|end/.test(name) ? 'results' :
        /call|use|begin/.test(name) ? 'calls' : 'events';
    return 'events';
}

const eventGroups = ['events', 'calls', 'arguments', 'results', 'reasoning', 'instructions', 'system'];

function savedField(value, keys) {
    if (!value || typeof value !== 'object') return undefined;
    for (const key of keys) if (Object.hasOwn(value, key)) return value[key];
    return undefined;
}

function eventBody(option, saved, rawBlock) {
    if (option === 'events') return rawBlock(saved.text);
    let payload;
    try { payload = JSON.parse(saved.text); }
    catch { return rawBlock(saved.text); }
    const value = payload?.payload ?? payload;
    const inner = value?.function;
    const fields = {
        calls: ['name', 'tool_name', 'call_id', 'type'], arguments: ['arguments', 'parameters', 'input', 'tool_input'],
        results: ['output', 'result', 'content', 'text', 'response'], reasoning: ['summary', 'text', 'reasoning', 'thinking', 'content'],
        instructions: ['instructions', 'content', 'text'], system: ['system_prompt', 'content', 'text']
    };
    const selected = savedField(inner, fields[option]) ?? savedField(value, fields[option]);
    return selected === undefined ? el('p', { class: 'muted' }, t.noSeparateData) : rawBlock(selected);
}

function eventDisclosures(url, chat, tools) {
    if (!chat.event_count) return null;
    const { request, details, rawBlock, guard, eventText } = tools;
    const pages = new Map(), payloads = new Map();
    const memo = (map, key, get) => {
        if (!map.has(key)) {
            if (map.size >= 12) map.delete(map.keys().next().value);
            map.set(key, get().catch(error => { map.delete(key); throw error; }));
        }
        return map.get(key);
    };
    const container = el('div', { class: 'chat-events' });
    for (const option of eventGroups) {
        const label = option === 'events' ? t.chatEvents : t.chatDisplayGroups[1][1][option];
        const disclosure = details(label, async () => {
            const list = el('div');
            let offset = 0;
            const next = textButton(t.nextEvents, guard(async () => load()));
            const load = async () => {
                next.disabled = true;
                let count = 0;
                try {
                    // Bound the number of unclassified event rows examined per user action.
                    for (let turn = 0; turn < 4 && count === 0 && offset < chat.event_count; turn++) {
                        const from = offset;
                        const entries = await memo(pages, from, () => request(url + '/events?offset=' + from));
                        offset += entries.length || chat.event_count;
                        for (const event of entries) {
                            const type = eventKind(event.payload_type || event.kind);
                            if (option !== 'events' && option !== type && !(option === 'arguments' && type === 'calls')) continue;
                            count++;
                            next.before(details(event.payload_type || event.kind, async () => {
                                const saved = await memo(payloads, event.id, () => request('/workspace/event/' + event.id));
                                const summary = eventBody(option, saved, rawBlock);
                                const shown = [...saved.text].length;
                                return el('div', {},
                                    (event.source_created_at || event.source_time) ? el('p', { class: 'muted', 'data-option': 'date' }, t.sourceCreated + ' · ' + dateText(event.source_created_at || event.source_time, 'date')) : null,
                                    el('p', { class: 'muted', 'data-option': 'ids' }, event.id), summary,
                                    option === 'events' && saved.length > shown ? eventText(event.id, request, shown) : null);
                            }));
                        }
                    }
                    next.hidden = offset >= chat.event_count;
                    if (next.hidden && !list.querySelector('details')) next.before(el('p', { class: 'muted' }, t.noSavedEvents));
                } finally { next.disabled = false; }
            };
            list.append(next);
            await load();
            return list;
        });
        disclosure.dataset.option = option;
        container.append(disclosure);
    }
    return container;
}

export async function buildChat(item, tools) {
    const { api, request, signal, guard, report, scroller, presentation, positions, header, details, rawBlock,
        marks, accessToggle, edit, refresh, manageProjects, snippet, renderMarkdown, thumbnail, attachment, eventText, zoom } = tools;
    const url = '/workspace/chats/' + item.id;
    const contents = el('article', { class: 'preview-article chat-preview' });
    let branch = null, leaf = null, map;
    const stored = !item.matchId && await positions.get(item.id, signal);
    const getBranches = async () => map ??= await request(url + '/branches');
    if (stored?.branch) {
        const { nodes } = await getBranches();
        if (Object.hasOwn(nodes, stored.branch)) {
            leaf = stored.branch;
            branch = branchMembers(nodes, leaf);
        }
    }

    const mode = presentation.menu(signal);
    const feed = new ChatFeed({
        scroller, branch: () => leaf, signal, report,
        request: query => request(url, { ...query, branch }),
        position: (value, keepalive) => positions.update(item.id, value, keepalive),
        draw: (message, chat, hit) => chatMessage(message, { ...chat, matchId: item.matchId, snippet: item.snippet }, hit, {
            request, guard, details, rawBlock, renderMarkdown, thumbnail, marks, attachment: file => attachment(file, { ...item, ...chat }),
            edit: (id, data) => edit(data.text, '/messages/' + id + '/edit', data.version),
            bookmark: (id, bookmarked) => api(url + '/bookmarks/' + id, { bookmarked }, { method: 'PUT' }),
            bookmarkChanged: () => lookup.updateBookmarks()
        })
    });
    const lookup = new ChatLookupPanel({
        request: (kind, body, cancel) => api(url + '/' + kind, body, { signal: cancel }),
        members: () => branch,
        openMessage: (hit, fromFind) => feed.go({ at: hit.id }, { id: hit.id, snippet: fromFind ? hit.snippet : null, mode: lookup.match }),
        excerpt: marks, role: roleName, guard, signal
    });
    let attach;
    const at = item.matchId || stored?.id;
    try {
        attach = await feed.replace(at ? { at } : { offset: 0 },
            item.matchId ? { id: item.matchId, snippet: item.snippet } : null, stored?.offset ?? null);
    } catch (reason) {
        if (!at || reason.status !== 404) throw reason;
        attach = await feed.replace({ offset: 0 });
    }
    if (signal.aborted || !attach) return null;
    const chat = attach.chat;
    const heading = el('div', { class: 'chat-sticky' });
    const menu = el('details', { class: 'chat-actions' }, el('summary', {}, t.actions));
    const projects = manageProjects && textButton(t.chatProjectLinks, guard(() => manageProjects([item])));
    const archived = chat.hidden || item.archived;
    const archive = textButton(archived ? t.unarchive : t.archiveObject, guard(async () => {
        if (!archived) {
            const projects = await request('/workspace/objects/chat/' + item.id + '/projects');
            const prompt = projects.length ? t.archiveConfirm + '\n\n' + t.projectsRelated + ' · ' + projects.join(', ') : t.archiveConfirm;
            if (!confirm(prompt)) return;
        }
        await api('/chats/' + item.id + (archived ? '/restore' : '/hide'), {});
        await refresh(archived ? t.restored : t.movedToArchive);
    }));
    const permissions = accessToggle(chat.model_access, allowed => api('/chats/' + item.id + '/access', { allowed }).catch(error => {
        report(error); return false;
    }));
    const agentDenials = details(t.chatAgentDenials, () => denialChoices(url + '/agent-denials', { request, api, guard }));
    const category = el('select', { 'aria-label': t.chatCategory },
        el('option', { value: '' }, t.chatUncategorized),
        ...chatCategoryNames.entries().map(([key, name]) => el('option', { value: key }, name)));
    let categoryValue = category.value = chat.category || '';
    const categoryName = el('span', { class: 'chat-fact', hidden: !categoryValue }, chatCategoryNames.name(categoryValue) || '');
    chatCategoryNames.addEventListener('change', () => {
        for (const entry of category.options)
            if (entry.value) entry.textContent = chatCategoryNames.name(entry.value);
        categoryName.textContent = chatCategoryNames.name(categoryValue) || '';
    }, { signal });
    category.addEventListener('change', guard(async () => {
        category.disabled = true;
        try {
            await api(url + '/category', { category: category.value || null }, { method: 'PUT' });
            categoryValue = category.value;
            categoryName.textContent = chatCategoryNames.name(categoryValue) || '';
            categoryName.hidden = !categoryValue;
            await tools.categoryChanged();
        } finally {
            category.value = categoryValue;
            category.disabled = false;
        }
    }));
    menu.append(el('div', { class: 'chat-actions-menu' }, textButton(t.rename, guard(async () => {
        const title = await request(url + '/title');
        edit(chat.title, '/chats/' + item.id + '/rename', chat.title_version, t.chatTitle, title.original);
    })), el('label', { class: 'choice-line' }, t.chatCategory, category),
        projects || null, archive, permissions, archived ? archiveTicketButton({ entity: 'chat', id: item.id }, api) : null,
        agentDenials, details(t.titleHistory, async () => rawBlock(await request(url + '/title')))));
    const brand = el('span', { class: 'chat-fact', 'data-option': 'provider' }, chat.source || '');
    const model = chat.model ? el('span', { class: 'chat-fact', 'data-option': 'model' }, chat.model) : null;
    const indexes = el('span', { class: 'chat-fact', 'data-option': 'ids' }, chat.id);
    const zoomControl = zoom?.control('chat', signal);
    const controls = el('div', { class: 'chat-header-tools preview-actions' }, zoomControl || null, ...lookup.buttons, feed.first, feed.last);
    const title = header(chat.title, null, controls, menu, mode);
    title.classList.add('chat-heading');
    const dates = [
        [t.sourceCreated, chat.source_created_at], [t.sourceUpdated, chat.source_updated_at],
        [t.exportedAt, chat.exported_at], [t.archiveAdded, chat.archive_added_at],
        [t.archiveModified, chat.archive_modified_at]
    ].filter(([, value]) => value).map(([label, value]) =>
        el('span', { class: 'chat-fact', 'data-option': 'date' }, label + ' · ' + dateText(value, 'date')));
    title.querySelector('.preview-heading').append(el('div', { class: 'chat-header-meta' }, brand, model, categoryName, ...dates, indexes));
    heading.append(title, lookup.node);
    contents.append(heading);
    if (item.snippet) contents.append(snippet(item));
    const branches = details(t.chatBranches, async () => {
        const { nodes } = await getBranches();
        const leaves = Object.entries(nodes).filter(([, node]) => node.leaf && node.messageId);
        if (leaves.length < 2) return el('p', { class: 'muted' }, t.noChatBranches);
        const choice = el('select', { 'aria-label': t.chatBranch }, el('option', { value: '' }, t.allMessages),
            ...leaves.map(([id, node], index) => el('option', { value: id }, (index + 1) + ' · ' + (node.role || t.branch))));
        choice.value = leaf || '';
        choice.addEventListener('change', guard(async () => {
            const oldLeaf = leaf, oldBranch = branch;
            leaf = choice.value || null;
            branch = branchMembers(nodes, leaf);
            try {
                const show = await feed.replace({ offset: 0 });
                show?.();
                await lookup.updateForBranch();
            } catch (error) {
                leaf = oldLeaf; branch = oldBranch; choice.value = leaf || '';
                throw error;
            }
        }));
        return choice;
    });
    branches.classList.add('chat-branches');
    contents.append(branches, feed.message, feed.stream);
    const eventRows = eventDisclosures(url, chat, { request, details, rawBlock, guard, eventText });
    if (eventRows) contents.append(eventRows);
    const apply = () => presentation.apply(contents, chat.source);
    apply();
    presentation.addEventListener('change', () => feed.preserve(apply), { signal });
    const applyZoom = () => zoom?.apply('chat', contents);
    applyZoom();
    if (zoom) {
        const unsubscribeZoom = zoom.subscribe('chat', () => feed.preserve(applyZoom));
        signal.addEventListener('abort', unsubscribeZoom, { once: true });
    }
    return { contents, attach, save: () => feed.save() };
}
