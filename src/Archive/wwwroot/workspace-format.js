import { catalogFor } from './locales/index.js';
import { effectiveLanguage } from './locales/languages.js';

const formats = new Map();
const uiLanguage = () => (typeof document === 'undefined' ? 'ru' : (document.documentElement.lang || 'ru'));

export function sizeUnits(locale = uiLanguage()) {
    return catalogFor(locale).units.map((label, index) => ({ label, bytes: 1024 ** index }));
}

export function byteText(value, mode = 'auto', locale = uiLanguage()) {
    if (value === null || value === undefined || !Number.isFinite(Number(value))) return '—';
    const bytes = typeof value === 'string' && /^\d+$/.test(value) ? BigInt(value) : value;
    const count = Number(bytes);
    const code = effectiveLanguage(locale);
    const units = catalogFor(code).units;
    // Keep the persisted "mib" identifier so existing table preferences retain their meaning.
    const index = mode === 'bytes' ? 0 : mode === 'mib' ? 2 :
        units.reduce((unit, _, index) => count >= 1024 ** index ? index : unit, 0);
    const key = code + ':' + index;
    if (!formats.has(key)) formats.set(key, new Intl.NumberFormat(code, { maximumFractionDigits: index ? 1 : 0 }));
    return formats.get(key).format(index ? count / 1024 ** index : bytes) + ' ' + units[index];
}

export function detailedByteText(value, locale = uiLanguage()) {
    const exact = byteText(value, 'bytes', locale);
    const scaled = byteText(value, 'auto', locale);
    return exact === scaled ? exact : scaled + ' (' + exact + ')';
}
