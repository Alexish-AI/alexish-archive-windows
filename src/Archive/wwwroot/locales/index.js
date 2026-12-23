// Locale catalogs and fallback resolver for the web interface.
//   ru  - complete Russian source catalog (legacy form texts are identities);
//   en  - complete English catalog and the leaf-level fallback for everyone;
//   other overlays - only explicitly translated entries; everything else is
//   inherited from English at runtime and counted as missing by coverageFor().
import ru from './ru.js';
import en from './en.js';
import es from './es.js';
import de from './de.js';
import fr from './fr.js';
import ptBR from './pt-BR.js';
import zhCN from './zh-CN.js';
import ja from './ja.js';
import ko from './ko.js';
import ar from './ar.js';
import { LANGUAGES, canonicalLanguage, effectiveLanguage } from './languages.js';
import { mergeCatalog, compareCatalogs, leafEntries, cloneCatalog } from './merge.js';

const overlays = { ru, en, es, de, fr, 'pt-BR': ptBR, 'zh-CN': zhCN, ja, ko, ar };
const cache = new Map();
const coverageCache = new Map();
let english = null;

function baseEnglish() {
    if (!english) english = cloneCatalog(en);
    return english;
}

// Always returns the merged catalog for the effective language: unknown
// selections resolve to English, never to Russian. Returned objects are
// shared and must not be mutated by callers.
export function catalogFor(value) {
    const code = effectiveLanguage(value);
    if (cache.has(code)) return cache.get(code);
    let catalog;
    if (code === 'ru') {
        // The Russian source has no separate legacy form catalog: every form
        // text maps to itself so the original markup stays Russian.
        const legacy = Object.fromEntries(Object.keys(en.legacy || {}).map(key => [key, key]));
        catalog = mergeCatalog(baseEnglish(), { ...ru, legacy });
    } else if (code === 'en') {
        catalog = baseEnglish();
    } else {
        catalog = mergeCatalog(baseEnglish(), overlays[code]);
    }
    cache.set(code, catalog);
    return catalog;
}

// Exact coverage for one supported language. `translated` counts explicit
// entries in the locale overlay; `missing` lists keys served from English.
// For the two source catalogs coverage is complete by definition.
export function coverageFor(code) {
    const canonical = canonicalLanguage(code);
    if (!canonical) return { code, supported: false, total: 0, translated: 0, missing: [], invalid: [], extra: [], areas: {}, percent: 0 };
    if (coverageCache.has(canonical)) return coverageCache.get(canonical);
    let report;
    if (canonical === 'en' || canonical === 'ru') {
        const leaves = leafEntries(catalogFor(canonical));
        const areas = {};
        for (const key of leaves.keys()) {
            const name = key.split('.')[0];
            (areas[name] ??= { area: name, total: 0, translated: 0, missing: [], invalid: [], extra: [] }).total++;
            areas[name].translated++;
        }
        report = { code: canonical, supported: true, source: true, total: leaves.size, translated: leaves.size,
            missing: [], invalid: [], extra: [], areas, percent: 100 };
    } else {
        report = { code: canonical, supported: true, source: false, ...compareCatalogs(baseEnglish(), overlays[canonical]) };
    }
    coverageCache.set(canonical, report);
    return report;
}

export function allCoverage() {
    return LANGUAGES.map(language => coverageFor(language.code));
}

export { mergeCatalog, compareCatalogs, leafEntries };
