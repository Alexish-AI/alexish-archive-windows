// Labels for the shared operation center and journal panel come from the
// active locale catalog (legacy operations-i18n.js was their first home).
import { catalogFor } from './locales/index.js';

function formatDuration(seconds) {
    if (!Number.isFinite(seconds) || seconds < 0) return '—';
    const total = Math.max(0, Math.round(seconds));
    const h = Math.floor(total / 3600), m = Math.floor(total % 3600 / 60), s = total % 60;
    return h ? `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}` : `${m}:${String(s).padStart(2, '0')}`;
}

function currentTag(language) {
    if (language) return language;
    return typeof document === 'undefined' ? 'ru' : (document.documentElement.lang || 'ru');
}

// Unknown languages fall back to English through the catalog resolver;
// callers may pass an explicit stored tag or an already effective code.
export function operationText(language) {
    return catalogFor(currentTag(language)).operations;
}

export function operationStage(view, language) {
    const d = operationText(language);
    return d.stages[view.stage] || d.kinds[view.kind] || view.stage || d.states[view.state] || d.event;
}
