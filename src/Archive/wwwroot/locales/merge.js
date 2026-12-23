// Leaf-level catalog helpers. Plain objects are dictionaries; strings,
// functions and arrays are atomic translated entries. A missing leaf is
// filled from the English catalog, never from Russian unless the English
// entry itself is missing.

export const isPlainObject = value => value !== null && typeof value === 'object' && !Array.isArray(value);

export function cloneCatalog(value) {
    if (Array.isArray(value)) return value.slice();
    if (isPlainObject(value)) {
        const copy = {};
        for (const [key, entry] of Object.entries(value)) copy[key] = cloneCatalog(entry);
        return copy;
    }
    return value;
}

export function mergeCatalog(base, overlay) {
    if (overlay === undefined) return cloneCatalog(base);
    if (!isPlainObject(base) || !isPlainObject(overlay)) return cloneCatalog(overlay);
    const merged = {};
    for (const [key, value] of Object.entries(base)) {
        merged[key] = Object.hasOwn(overlay, key) && overlay[key] !== undefined
            ? mergeCatalog(value, overlay[key]) : cloneCatalog(value);
    }
    // Unknown overlay keys are ignored at runtime and reported by compareCatalogs().
    return merged;
}

// Every non-plain-object entry is one leaf, addressed by its dotted path.
// Arrays (for example [singular, plural] type labels) count as one entry,
// as do functions (dynamic templates).
export function leafEntries(value, prefix = '', result = new Map()) {
    if (isPlainObject(value)) {
        for (const [key, entry] of Object.entries(value)) leafEntries(entry, prefix ? prefix + '.' + key : key, result);
    } else if (prefix) {
        result.set(prefix, value);
    }
    return result;
}

export function sameLeafKind(base, translated) {
    if (Array.isArray(base)) return Array.isArray(translated);
    return typeof base === typeof translated && typeof base !== 'object' && translated !== null;
}

const areaOf = key => key.split('.')[0];

// Coverage distinguishes a key that exists in the locale catalog from one
// that is filled by the English fallback at runtime. Text identical to the
// English text still counts as translated when it is an explicit entry.
export function compareCatalogs(base, overlay) {
    const baseLeaves = leafEntries(base);
    const overlayLeaves = leafEntries(overlay);
    const missing = [], invalid = [], extra = [];
    const areas = {};
    const area = name => areas[name] ??= { area: name, total: 0, translated: 0, missing: [], invalid: [], extra: [] };
    let translated = 0;
    for (const [key, value] of baseLeaves) {
        const bucket = area(areaOf(key));
        bucket.total++;
        if (!overlayLeaves.has(key)) { missing.push(key); bucket.missing.push(key); continue; }
        if (sameLeafKind(value, overlayLeaves.get(key))) { translated++; bucket.translated++; }
        else { invalid.push(key); bucket.invalid.push(key); }
    }
    for (const key of overlayLeaves.keys()) if (!baseLeaves.has(key)) { extra.push(key); area(areaOf(key)).extra.push(key); }
    return {
        total: baseLeaves.size,
        translated,
        missing,
        invalid,
        extra,
        areas,
        percent: baseLeaves.size ? Math.round(translated * 1000 / baseLeaves.size) / 10 : 0
    };
}
