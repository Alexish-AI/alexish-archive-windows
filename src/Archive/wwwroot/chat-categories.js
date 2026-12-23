import { catalogFor } from './locales/index.js';
import { effectiveLanguage } from './locales/languages.js';

export const chatCategoryPreference = 'chat.categoryNames';

class ChatCategoryNames extends EventTarget {
    constructor() {
        super();
        this.defaults = catalogFor('ru').chatCategories;
        this.overrides = {};
    }

    useLanguage(language) { this.defaults = catalogFor(language || effectiveLanguage(document.documentElement.lang)).chatCategories; }

    name(key) { return this.overrides[key] || this.defaults[key]; }

    entries() { return Object.entries(this.defaults).map(([key, name]) => [key, this.overrides[key] || name]); }

    replace(overrides = {}) {
        this.overrides = overrides;
        this.dispatchEvent(new Event('change'));
    }
}

export const chatCategoryNames = new ChatCategoryNames();
