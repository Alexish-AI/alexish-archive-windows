// Canonical extension/application language codes:
// ru, en, es, de, fr, pt-BR, zh-CN, ja, ko, ar.
// Chromium _locales directory names use underscores for regional variants.
export const SUPPORTED_LOCALES = ['ru', 'en', 'es', 'de', 'fr', 'pt-BR', 'zh-CN', 'ja', 'ko', 'ar'];

export function resolveLocale(language = 'en') {
    const tag = String(language || '').trim().replace(/_/g, '-').toLowerCase();
    if (!tag) return 'en';
    if (tag === 'pt' || tag === 'pt-br' || tag.startsWith('pt-br-')) return 'pt-BR';
    if (tag === 'zh' || tag === 'zh-cn' || tag === 'zh-hans' || tag === 'zh-hans-cn' || tag === 'zh-sg' || tag.startsWith('zh-hans-'))
        return 'zh-CN';
    const primary = tag.split('-')[0];
    if (SUPPORTED_LOCALES.includes(primary)) return primary;
    return 'en';
}

export function localeDirectory(locale) {
    const code = resolveLocale(locale);
    if (code === 'pt-BR') return 'pt_BR';
    if (code === 'zh-CN') return 'zh_CN';
    return code;
}

export function isRtl(locale) {
    return resolveLocale(locale) === 'ar';
}

export function message(catalog, key, ...values) {
    return (catalog?.[key]?.message || '').replace(/\$(\d+)/g, (_, index) => String(values[Number(index) - 1] ?? ''));
}

export function localize(selected, english, key, ...values) {
    return message(selected, key, ...values) || message(english, key, ...values);
}

export async function loadCatalog(locale) {
    const response = await fetch(new URL('./_locales/' + localeDirectory(locale) + '/messages.json', import.meta.url));
    if (!response.ok) throw new Error('Locale catalog is unavailable');
    return response.json();
}

export async function pageLanguage(language = navigator.language) {
    const locale = resolveLocale(language);
    const english = await loadCatalog('en');
    const catalog = locale === 'en' ? english : await loadCatalog(locale);
    return {
        locale,
        dir: isRtl(locale) ? 'rtl' : 'ltr',
        catalog,
        english,
        t: (key, ...values) => localize(catalog, english, key, ...values)
    };
}
