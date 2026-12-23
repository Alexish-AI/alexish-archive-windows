// Built-in local help center. It has no network or external dependency:
// instructions come from local ES modules and are searched in the current
// document language with an English fallback.
import { element as el } from './workspace-components.js';
import { helpContent, helpTopicForSection } from './workspace-help-content.js';
import { helpLocale, helpText, helpSectionName } from './workspace-help-i18n.js';

const TRIGGER_SECTIONS = new Set(['search', 'chats', 'projects', 'library', 'memory', 'archive', 'settings']);
const triggerUpdaters = new Set();

export function refreshHelpTriggers() {
    for (const update of triggerUpdaters) update();
}

// The help view is created lazily, but section triggers exist earlier. Watch
// the language attribute once here so their tooltips also follow the locale.
if (typeof MutationObserver !== 'undefined')
    new MutationObserver(refreshHelpTriggers).observe(document.documentElement, { attributes: true, attributeFilter: ['lang'] });

export function helpTrigger(sectionId, onOpen) {
    const button = el('button', { type: 'button', class: 'help-trigger', 'data-help-section': sectionId }, 'ⓘ');
    const update = () => {
        const locale = helpLocale(document.documentElement.lang);
        const label = helpText(locale, 'openHelp', { section: helpSectionName(locale, sectionId) });
        button.title = label;
        button.setAttribute('aria-label', label);
    };
    triggerUpdaters.add(update);
    button.addEventListener('click', onOpen);
    button.addEventListener('pointerenter', update);
    button.addEventListener('focus', update);
    update();
    return button;
}

function foldText(value) {
    const points = [...String(value || '')];
    let folded = '';
    const starts = [], ends = [];
    for (let index = 0; index < points.length; index++) {
        const unit = points[index].toLowerCase().normalize('NFKD').replace(/\p{M}/gu, '').replace(/ё/g, 'е');
        for (const character of unit) {
            folded += character;
            starts.push(index);
            ends.push(index + 1);
        }
    }
    return { points, folded, starts, ends };
}

function queryTerms(query) {
    const terms = String(query || '').trim().split(/\s+/u)
        .map(token => token.replace(/^[«»"“”„'‘’(),;:!?]+|[«»"“”„'‘’(),;:!?]+$/gu, ''))
        .map(token => foldText(token).folded)
        .filter(Boolean);
    return [...new Set(terms)];
}

function rangesFor(map, terms) {
    const ranges = [];
    for (const term of terms) {
        let from = 0;
        while (term && from <= map.folded.length) {
            const found = map.folded.indexOf(term, from);
            if (found < 0) break;
            ranges.push([map.starts[found], map.ends[found + term.length - 1]]);
            from = found + term.length;
        }
    }
    ranges.sort((left, right) => left[0] - right[0] || left[1] - right[1]);
    const merged = [];
    for (const range of ranges) {
        const last = merged.at(-1);
        if (last && range[0] <= last[1]) last[1] = Math.max(last[1], range[1]);
        else merged.push([...range]);
    }
    return merged;
}

function appendHighlighted(node, text, terms) {
    const value = String(text ?? '');
    if (!terms?.length) {
        node.append(document.createTextNode(value));
        return node;
    }
    const map = foldText(value);
    let cursor = 0;
    for (const [start, end] of rangesFor(map, terms)) {
        if (start > cursor) node.append(document.createTextNode(map.points.slice(cursor, start).join('')));
        node.append(el('mark', {}, map.points.slice(start, end).join('')));
        cursor = end;
    }
    if (cursor < map.points.length) node.append(document.createTextNode(map.points.slice(cursor).join('')));
    return node;
}

function snippetFor(topic, terms) {
    const candidates = [topic.summary, ...topic.steps, ...(topic.note ? [topic.note] : [])];
    for (const candidate of candidates) {
        const map = foldText(candidate);
        let best = -1, bestLength = 0;
        for (const term of terms) {
            const found = map.folded.indexOf(term);
            if (found >= 0 && (best < 0 || found < best)) { best = found; bestLength = term.length; }
        }
        if (best < 0) continue;
        const matchStart = map.starts[best];
        const matchEnd = map.ends[best + Math.max(0, bestLength - 1)];
        const from = Math.max(0, matchStart - 32);
        const to = Math.min(map.points.length, Math.max(matchEnd + 48, from + 96));
        return (from > 0 ? '…' : '') + map.points.slice(from, to).join('') + (to < map.points.length ? '…' : '');
    }
    const fallback = topic.summary || topic.title;
    return fallback.length > 120 ? fallback.slice(0, 120) + '…' : fallback;
}

function orderedIds(data) {
    const seen = new Set();
    const ids = [];
    for (const group of data?.groups || []) {
        for (const id of group.ids || []) {
            if (data.topics?.[id] && !seen.has(id)) { seen.add(id); ids.push(id); }
        }
    }
    return ids;
}

export function createHelpView({ onReturn } = {}) {
    const root = el('section', { class: 'workspace-view view-help help-view', hidden: true });
    const title = el('h1');
    const back = el('button', { type: 'button', class: 'help-back', hidden: true });
    const header = el('div', { class: 'view-header help-header' }, title, el('div', { class: 'view-tools help-header-tools' }, back));

    const searchLabel = el('label', { class: 'help-search-label', for: 'help-search-input' });
    const searchInput = el('input', { id: 'help-search-input', type: 'search', class: 'help-search-input', autocomplete: 'off', spellcheck: 'false', maxlength: '200' });
    const clearSearch = el('button', { type: 'button', class: 'help-search-clear' });
    const searchForm = el('form', { class: 'help-search-form', role: 'search' }, searchInput, clearSearch);
    const status = el('p', { class: 'help-search-status', role: 'status', 'aria-live': 'polite' });
    const toc = el('nav', { class: 'help-toc' });
    const sidebar = el('aside', { class: 'help-sidebar' }, searchLabel, searchForm, status, toc);
    const article = el('article', { class: 'help-article', tabindex: '-1', 'aria-labelledby': 'help-help-topic-title' });
    const pane = el('div', { class: 'help-article-pane', tabindex: '-1' }, el('div', { class: 'help-article-wrap' }, article));
    const layout = el('div', { class: 'help-layout' }, sidebar, pane);
    root.append(header, layout);

    const state = { locale: null, data: null, topic: null, query: '', terms: [], results: null };
    const indexCache = new Map();
    let origin = '';

    const t = (key, values) => helpText(state.locale, key, values);

    function contentFor(locale) { return helpContent[locale] || helpContent.en; }
    function indexFor(locale) {
        if (!indexCache.has(locale)) {
            const data = contentFor(locale);
            const index = new Map();
            for (const id of orderedIds(data)) {
                const topic = data.topics[id];
                const searchable = [topic.title, topic.summary, ...topic.steps, topic.note || '', ...(topic.keywords || [])].join('\n');
                index.set(id, foldText(searchable));
            }
            indexCache.set(locale, index);
        }
        return indexCache.get(locale);
    }
    function resultsFor(terms) {
        if (!terms.length) return null;
        const data = state.data;
        const index = indexFor(state.locale);
        const matches = orderedIds(data).filter(id => terms.every(term => index.get(id).folded.includes(term)));
        const query = foldText(state.query.trim()).folded;
        const priority = id => {
            const title = foldText(data.topics[id].title).folded;
            return title === query ? 0 : terms.every(term => title.includes(term)) ? 1 : 2;
        };
        return matches.sort((left, right) => priority(left) - priority(right));
    }

    function renderBack() {
        if (!origin) {
            back.hidden = true;
            back.textContent = '';
            back.removeAttribute('aria-label');
            back.removeAttribute('title');
            return;
        }
        const section = helpSectionName(state.locale, origin);
        const label = t('backTo', { section });
        back.hidden = false;
        back.textContent = label;
        back.setAttribute('aria-label', label);
        back.title = t('backAria');
    }

    function refreshSearch() {
        state.terms = queryTerms(state.query);
        state.results = resultsFor(state.terms);
        if (state.results?.length && (!state.results.includes(state.topic) ||
            foldText(state.data.topics[state.results[0]].title).folded === foldText(state.query.trim()).folded))
            state.topic = state.results[0];
        clearSearch.hidden = !state.query;
        status.textContent = !state.terms.length ? '' : state.results.length
            ? t('searchStatus', { count: state.results.length }) : t('searchNone');
    }

    function renderToc() {
        toc.replaceChildren();
        if (state.results && !state.results.length) {
            toc.append(el('p', { class: 'help-toc-empty muted' }, t('noResultsToc')));
            return;
        }
        for (const group of state.data.groups) {
            const ids = group.ids.filter(id => state.data.topics[id] && (!state.results || state.results.includes(id)));
            if (!ids.length) continue;
            toc.append(el('h2', { class: 'help-toc-group' }, group.title));
            const list = el('ul', { class: 'help-toc-list' });
            for (const id of ids) {
                const topic = state.data.topics[id];
                const button = el('button', { type: 'button', class: 'help-toc-item', 'data-topic': id,
                    'aria-current': id === state.topic ? 'true' : undefined });
                const titleNode = el('span', { class: 'help-toc-title' });
                appendHighlighted(titleNode, topic.title, state.terms);
                button.append(titleNode);
                if (state.terms.length) {
                    const hit = el('span', { class: 'help-toc-hit' });
                    appendHighlighted(hit, snippetFor(topic, state.terms), state.terms);
                    button.append(hit);
                }
                button.addEventListener('click', () => selectTopic(id, 'toc'));
                list.append(el('li', {}, button));
            }
            toc.append(list);
        }
    }

    function renderArticle() {
        article.setAttribute('aria-label', t('article'));
        if (state.results && !state.results.length) {
            article.replaceChildren(el('div', { class: 'help-empty' },
                el('h2', {}, t('noResultsTitle')), el('p', {}, t('noResultsText'))));
            return;
        }
        const order = orderedIds(state.data);
        const current = state.topic;
        const topic = state.data.topics[current];
        if (!topic) { article.replaceChildren(); return; }
        const index = order.indexOf(current);
        const titleNode = el('h2', { class: 'help-topic-title', id: 'help-help-topic-title' });
        appendHighlighted(titleNode, topic.title, state.terms);
        const lead = el('p', { class: 'help-lead' });
        appendHighlighted(lead, topic.summary, state.terms);
        const steps = el('ol', { class: 'help-steps' });
        for (const step of topic.steps) {
            const item = el('li');
            appendHighlighted(item, step, state.terms);
            steps.append(item);
        }
        const children = [
            el('p', { class: 'help-position' }, t('position', { current: index + 1, total: order.length })),
            titleNode, lead, el('h3', { class: 'help-steps-title' }, t('steps')), steps
        ];
        if (topic.note) {
            const noteText = el('p');
            appendHighlighted(noteText, topic.note, state.terms);
            children.push(el('aside', { class: 'help-note' }, el('strong', {}, t('note')), noteText));
        }
        const nav = el('nav', { class: 'help-nav' });
        if (index > 0) {
            const previous = order[index - 1];
            const button = el('button', { type: 'button', class: 'help-nav-button help-nav-prev' },
                el('span', { class: 'help-nav-label' }, t('previousTopic')),
                el('span', { class: 'help-nav-title' }, state.data.topics[previous].title));
            button.setAttribute('aria-label', t('previousTopic') + ': ' + state.data.topics[previous].title);
            button.addEventListener('click', () => selectTopic(previous, 'article'));
            nav.append(button);
        }
        if (index >= 0 && index < order.length - 1) {
            const next = order[index + 1];
            const button = el('button', { type: 'button', class: 'help-nav-button help-nav-next' },
                el('span', { class: 'help-nav-label' }, t('nextTopic')),
                el('span', { class: 'help-nav-title' }, state.data.topics[next].title));
            button.setAttribute('aria-label', t('nextTopic') + ': ' + state.data.topics[next].title);
            button.addEventListener('click', () => selectTopic(next, 'article'));
            nav.append(button);
        }
        children.push(nav);
        article.replaceChildren(...children);
    }

    function selectTopic(id, focus) {
        if (!state.data.topics[id]) return;
        state.topic = id;
        renderToc();
        pane.scrollTop = 0;
        renderArticle();
        if (focus === 'article') article.focus({ preventScroll: true });
        if (focus === 'toc') {
            const button = [...toc.querySelectorAll('[data-topic]')].find(node => node.dataset.topic === id);
            button?.focus({ preventScroll: true });
        }
    }

    function applyUiText() {
        root.lang = state.locale;
        root.dir = state.locale === 'ar' ? 'rtl' : 'ltr';
        root.setAttribute('aria-label', t('title'));
        title.textContent = t('title');
        searchLabel.textContent = t('searchLabel');
        searchInput.placeholder = t('searchPlaceholder');
        searchInput.setAttribute('aria-label', t('searchLabel'));
        clearSearch.textContent = t('clearSearch');
        clearSearch.setAttribute('aria-label', t('clearSearch'));
        toc.setAttribute('aria-label', t('contents'));
        sidebar.setAttribute('aria-label', t('contents'));
        article.setAttribute('aria-label', t('article'));
        renderBack();
    }

    function useLocale() {
        const locale = helpLocale(document.documentElement.lang);
        state.locale = locale;
        state.data = contentFor(locale);
        if (!state.topic || !state.data.topics[state.topic]) state.topic = orderedIds(state.data)[0];
        applyUiText();
        refreshSearch();
        renderToc();
        renderArticle();
        refreshHelpTriggers();
    }

    function resetHelpQuery(focus) {
        const wasEmpty = !!state.results && state.results.length === 0;
        state.query = '';
        searchInput.value = '';
        refreshSearch();
        renderToc();
        if (wasEmpty) pane.scrollTop = 0;
        renderArticle();
        if (focus) searchInput.focus({ preventScroll: true });
    }

    searchInput.addEventListener('input', () => {
        state.query = searchInput.value;
        const previous = state.topic;
        refreshSearch();
        renderToc();
        if (state.topic !== previous) pane.scrollTop = 0;
        renderArticle();
    });
    searchInput.addEventListener('keydown', event => {
        if (event.key === 'Escape' && searchInput.value) {
            event.preventDefault();
            resetHelpQuery(true);
        }
    });
    clearSearch.addEventListener('click', () => resetHelpQuery(true));
    searchForm.addEventListener('submit', event => {
        event.preventDefault();
        if (state.results?.length) selectTopic(state.results[0], 'article');
        else if (!state.terms.length && state.topic) article.focus({ preventScroll: true });
    });
    back.addEventListener('click', () => onReturn?.());

    function openFor(section) {
        origin = TRIGGER_SECTIONS.has(section) ? section : '';
        state.query = '';
        searchInput.value = '';
        state.terms = [];
        state.results = null;
        status.textContent = '';
        clearSearch.hidden = true;
        const fallback = orderedIds(state.data)[0];
        const wanted = helpTopicForSection[origin] || fallback;
        state.topic = state.data.topics[wanted] ? wanted : fallback;
        renderBack();
        renderToc();
        pane.scrollTop = 0;
        renderArticle();
        article.focus({ preventScroll: true });
    }

    // Redraw the help text if a future language switcher updates the document
    // language while the help view is already alive.
    new MutationObserver(() => {
        if (helpLocale(document.documentElement.lang) !== state.locale) useLocale();
    }).observe(document.documentElement, { attributes: true, attributeFilter: ['lang'] });

    useLocale();
    return {
        id: 'help', node: root, openFor,
        focusArticle: () => article.focus({ preventScroll: true }),
        get topic() { return state.topic; }
    };
}
