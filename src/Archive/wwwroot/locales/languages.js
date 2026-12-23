// Locale registry shared by the web interface, the coverage tool and the
// tests. It has no DOM dependency so it can be imported by Node as well.
// Keep normalizeSelection/canonicalLanguage in sync with
// src/Archive/InterfaceLanguages.cs (locale contract in docs/LOCALE-0.9.0.md).

export const DEFAULT_LANGUAGE = 'ru';
export const FALLBACK_LANGUAGE = 'en';

// `name` is the autonym shown in the language picker; never translate it.
export const LANGUAGES = Object.freeze([
    { code: 'ru', name: 'Русский', dir: 'ltr' },
    { code: 'en', name: 'English', dir: 'ltr' },
    { code: 'es', name: 'Español', dir: 'ltr' },
    { code: 'de', name: 'Deutsch', dir: 'ltr' },
    { code: 'fr', name: 'Français', dir: 'ltr' },
    { code: 'pt-BR', name: 'Português (Brasil)', dir: 'ltr' },
    { code: 'zh-CN', name: '简体中文', dir: 'ltr' },
    { code: 'ja', name: '日本語', dir: 'ltr' },
    { code: 'ko', name: '한국어', dir: 'ltr' },
    { code: 'ar', name: 'العربية', dir: 'rtl' }
]);

const exact = new Map(LANGUAGES.map(language => [language.code.toLowerCase(), language.code]));
const base = new Map([
    ['ru', 'ru'], ['en', 'en'], ['es', 'es'], ['de', 'de'], ['fr', 'fr'],
    // There is one Portuguese catalog (Brazilian); every Portuguese tag maps to it.
    ['pt', 'pt-BR'], ['ja', 'ja'], ['ko', 'ko'], ['ar', 'ar']
]);

// Resolve a supported code, including legacy/BCP-47 spellings such as
// ru-RU, en_US, pt-br, zh-Hans-CN or es-419. Simplified-Chinese tags map to
// zh-CN; traditional-Chinese tags stay unsupported and fall back to English.
export function canonicalLanguage(value) {
    if (typeof value !== 'string') return null;
    const tag = value.trim().replace(/_/g, '-').toLowerCase();
    if (!tag) return null;
    if (exact.has(tag)) return exact.get(tag);
    const family = tag.split('-')[0];
    if (family === 'zh') {
        if (tag === 'zh' || tag === 'zh-cn' || tag === 'zh-sg' || tag === 'zh-hans' || tag.startsWith('zh-hans-')) return 'zh-CN';
        return null;
    }
    return base.get(family) ?? null;
}

// The stored selection is never discarded. Recognized aliases are normalized
// to their canonical code; an unknown value is kept verbatim so the user can
// see that their choice was remembered while the UI falls back to English.
export function normalizeSelection(value) {
    const canonical = canonicalLanguage(value);
    if (canonical) return canonical;
    if (typeof value !== 'string' || !value.trim()) return DEFAULT_LANGUAGE;
    return value.trim();
}

export function effectiveLanguage(value) {
    return canonicalLanguage(normalizeSelection(value)) ?? FALLBACK_LANGUAGE;
}

export function directionFor(value) {
    return effectiveLanguage(value) === 'ar' ? 'rtl' : 'ltr';
}

export function resolveLanguage(value) {
    const selected = normalizeSelection(value);
    const canonical = canonicalLanguage(selected);
    const effective = canonical ?? FALLBACK_LANGUAGE;
    return {
        selected,
        language: effective,
        effective,
        direction: effective === 'ar' ? 'rtl' : 'ltr',
        supported: canonical !== null
    };
}

export function languageInfo(code) {
    return LANGUAGES.find(language => language.code === canonicalLanguage(code)) || null;
}
