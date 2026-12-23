import { catalogFor } from './locales/index.js';
import { resolveLanguage } from './locales/languages.js';

// Exported objects keep their identity because modules import these bindings
// directly (`strings as t`, `sections`, `types`, `memoryCategories`). Their
// contents are replaced in place whenever the interface language changes.
export const sections = {};
export const types = {};
export const strings = {};
export const memoryCategories = {};

let current = null;

function replace(target, source) {
    for (const key of Object.keys(target)) delete target[key];
    Object.assign(target, source);
}

// The original Russian markup text is remembered per node/attribute so that
// calling setLanguage() repeatedly (tests, future live switching) always
// translates from the source instead of from an already translated string.
const textOriginals = new WeakMap();
const attributeOriginals = new WeakMap();

function translateLegacyForms(catalog) {
    const forms = document.querySelectorAll('body > dialog');
    for (const form of forms) {
        const nodes = document.createTreeWalker(form, NodeFilter.SHOW_TEXT);
        for (let node = nodes.nextNode(); node; node = nodes.nextNode()) {
            const key = node.nodeValue.trim();
            if (!key) continue;
            let source = textOriginals.get(node);
            if (source === undefined) {
                source = key;
                textOriginals.set(node, source);
            }
            const translated = catalog.legacy?.[source];
            const next = translated === undefined ? source : translated;
            if (node.nodeValue !== next) node.nodeValue = next;
        }
        for (const node of form.querySelectorAll('[placeholder], [aria-label]')) {
            let originals = attributeOriginals.get(node);
            if (!originals) {
                originals = {};
                attributeOriginals.set(node, originals);
            }
            for (const attribute of ['placeholder', 'aria-label']) {
                const source = originals[attribute] ?? node.getAttribute(attribute);
                if (!source) continue;
                originals[attribute] = source;
                const translated = catalog.legacy?.[source];
                const next = translated === undefined ? source : translated;
                if (node.getAttribute(attribute) !== next) node.setAttribute(attribute, next);
            }
        }
    }
}

// Apply a stored language selection (canonical code, legacy alias or an
// unknown future value). Always sets <html lang> to the effective catalog and
// <html dir> to rtl only for Arabic; the raw selection stays in data-language.
export function setLanguage(language) {
    const resolved = resolveLanguage(language);
    const catalog = catalogFor(resolved.effective);
    replace(sections, catalog.sections);
    replace(types, catalog.types);
    replace(memoryCategories, catalog.memoryCategories);
    replace(strings, catalog.strings);
    current = resolved;
    const root = document.documentElement;
    root.lang = resolved.effective;
    root.dir = resolved.direction;
    root.dataset.locale = resolved.effective;
    root.dataset.language = resolved.selected;
    translateLegacyForms(catalog);
    return resolved;
}

export function currentLanguage() {
    return current || resolveLanguage(document.documentElement?.lang || 'ru');
}

export function currentCatalog() {
    return catalogFor(currentLanguage().effective);
}

// Initialise with the source catalog so early module code never observes an
// empty dictionary; boot() calls setLanguage() once /api/language answers.
{
    const initial = catalogFor('ru');
    Object.assign(sections, initial.sections);
    Object.assign(types, initial.types);
    Object.assign(memoryCategories, initial.memoryCategories);
    Object.assign(strings, initial.strings);
}
