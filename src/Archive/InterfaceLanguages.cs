namespace Alexish.Archive;

// Shared server-side contract for the interface language selection.
//
// * The stored value is the user's choice and is never overwritten merely
//   because the server has no translation for it. Recognized legacy aliases
//   (ru-RU, en_US, pt-br, zh-Hans-CN, ...) normalize to a canonical code.
// * Unknown/future values stay in settings.json and are returned verbatim by
//   /api/language, while the effective interface falls back to English.
// * Server-generated text has only Russian and English resources. It uses
//   Russian for "ru" and the effective English fallback for every other code;
//   the actual selection remains available separately for the web catalogs,
//   tray, installer and future localized server resources.
//
// Keep canonicalization in sync with
// src/Archive/wwwroot/locales/languages.js and docs/LOCALE-0.9.0.md.
internal static class InterfaceLanguages
{
    internal const string Default = "ru";
    internal const string Fallback = "en";

    internal static readonly string[] Supported = ["ru", "en", "es", "de", "fr", "pt-BR", "zh-CN", "ja", "ko", "ar"];

    // Returns the canonical supported code for an exact code or a compatible
    // BCP-47/legacy alias; null when the tag is not supported. Traditional
    // Chinese tags are intentionally not mapped to the Simplified catalog.
    internal static string? Canonical(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var tag = value.Trim().Replace('_', '-').ToLowerInvariant();
        foreach (var code in Supported)
            if (string.Equals(code, tag, StringComparison.OrdinalIgnoreCase)) return code;
        var family = tag.Split('-', 2)[0];
        if (family == "zh")
        {
            if (tag is "zh" or "zh-cn" or "zh-sg" or "zh-hans" || tag.StartsWith("zh-hans-", StringComparison.Ordinal))
                return "zh-CN";
            return null;
        }
        return family switch
        {
            "ru" => "ru", "en" => "en", "es" => "es", "de" => "de", "fr" => "fr",
            "pt" => "pt-BR", "ja" => "ja", "ko" => "ko", "ar" => "ar", _ => null
        };
    }

    // Stored selection: canonical when recognized, otherwise the trimmed raw
    // value; an absent/empty value uses the product default (Russian).
    internal static string NormalizeStored(string? value)
    {
        var canonical = Canonical(value);
        if (canonical is not null) return canonical;
        return string.IsNullOrWhiteSpace(value) ? Default : value.Trim();
    }

    // Effective web/interface catalog: unknown values use English fallback.
    internal static string Effective(string? value) => Canonical(NormalizeStored(value)) ?? Fallback;

    internal static string Direction(string? value) => Effective(value) == "ar" ? "rtl" : "ltr";

    // Effective catalog code for native/server-generated text. After the
    // native catalogs were added every supported language has real resources;
    // unknown selections still use the English fallback.
    internal static string NativeTextLanguage(string? value) => Effective(value);

    // JSON payload of GET /api/language. `language` preserves the selection;
    // `effective` is the catalog the web client must use; `supported` tells
    // whether the selection matched a real catalog (false for fallback).
    internal static object Describe(string? value)
    {
        var canonical = Canonical(NormalizeStored(value));
        return new
        {
            language = NormalizeStored(value),
            effective = canonical ?? Fallback,
            direction = canonical == "ar" ? "rtl" : "ltr",
            supported = canonical is not null
        };
    }
}
