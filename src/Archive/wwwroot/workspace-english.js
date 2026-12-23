// Compatibility re-export. The canonical English catalog now lives in
// locales/en.js so it can be merged leaf-by-leaf with other locales.
import en from './locales/en.js';

export const english = en.strings;
export const englishSections = en.sections;
export const englishTypes = en.types;
export const englishMemory = en.memoryCategories;
export const englishLegacy = en.legacy;
export const englishChatCategories = en.chatCategories;
