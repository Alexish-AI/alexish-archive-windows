using System.Globalization;
using System.Text.Json;

namespace Alexish.Archive;

// Native strings (tray, wizard, installer messages, startup errors) use the
// same canonical language codes as settings.json and /api/language:
// ru, en, es, de, fr, pt-BR, zh-CN, ja, ko, ar.
// The ru/en text remains at the call site; added locales live in embedded
// Localization/native.<code>.json keyed by the English source text.
internal static class NativeText
{
    internal static readonly string[] Supported = ["ru", "en", "es", "de", "fr", "pt-BR", "zh-CN", "ja", "ko", "ar"];

    private static readonly Dictionary<string, Dictionary<string, string>> Catalogs = new(StringComparer.Ordinal);
    private static readonly object CatalogGate = new();

    internal static string OpenArchive(string language) =>
        Get(language, "Открыть Alexish Archive", "Open Alexish Archive");

    // Canonicalizes known tags and aliases. Unsupported languages return null,
    // so callers can choose an explicit fallback (the UI falls back to English).
    // The single source of truth is InterfaceLanguages, shared with the web
    // catalogs and /api/language; every Portuguese tag maps to pt-BR and only
    // Simplified Chinese tags map to zh-CN.
    internal static string? TryNormalize(string? language) => InterfaceLanguages.Canonical(language);

    internal static string Normalize(string? language) => InterfaceLanguages.Canonical(language) ?? "en";

    internal static bool IsRtl(string? language) => Normalize(language) == "ar";

    internal static string Language(Settings settings) => InterfaceLanguages.Effective(settings.Language);

    internal static string Language(string root)
    {
        try
        {
            using var json=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"settings.json")));
            var stored=json.RootElement.TryGetProperty("language",out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
            return stored is null?"ru":InterfaceLanguages.Canonical(stored)??InterfaceLanguages.Fallback;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return TryNormalize(CultureInfo.CurrentUICulture.Name) ??
                TryNormalize(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? "en";
        }
    }

    // Maps the numeric LCID passed by NSIS ($LANGUAGE) to the application code.
    // Unknown values fall back to English instead of silently using Russian.
    internal static string InstallerLanguage(string? lcid) => lcid?.Trim() switch
    {
        "1049" => "ru",
        "1033" => "en",
        "3082" or "1034" => "es",
        "1031" => "de",
        "1036" => "fr",
        "1046" => "pt-BR",
        "2052" => "zh-CN",
        "1041" => "ja",
        "1042" => "ko",
        "1025" => "ar",
        _ => "en"
    };

    internal static string Get(string language, string ru, string en)
    {
        var locale = Normalize(language);
        if (locale == "ru") return ru;
        if (locale == "en") return en;
        return Translate(locale, en);
    }

    internal static string Format(string language, string ru, string en, params object?[] values) =>
        string.Format(CultureInfo.InvariantCulture, Get(language, ru, en), values);

    private static Dictionary<string, string>? LoadCatalog(string locale)
    {
        if (locale is "ru" or "en") return null;
        lock (CatalogGate)
        {
            if (Catalogs.TryGetValue(locale, out var cached)) return cached;
            using var stream = typeof(NativeText).Assembly.GetManifestResourceStream(
                "Alexish.Archive.Localization.native." + locale + ".json");
            var catalog = stream is null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
            if (catalog is not null) Catalogs[locale] = catalog;
            return catalog;
        }
    }

    internal static bool HasTranslation(string language, string english)
    {
        var locale = Normalize(language);
        if (locale is "ru" or "en") return true;
        return LoadCatalog(locale)?.ContainsKey(english) == true;
    }

    internal static IReadOnlyDictionary<string,string> Catalog(string language) =>
        LoadCatalog(Normalize(language)) ?? new Dictionary<string,string>();

    internal static IReadOnlyCollection<string> ErrorEnglishSources => Errors.Values.Distinct(StringComparer.Ordinal).ToArray();

    internal static bool IsKnownError(string text) => Errors.ContainsKey(text);

    // Returns the translated string, or English when the selected catalog has
    // no entry (or its resource is unavailable). Never returns a language name.
    internal static string Translate(string language, string english)
    {
        var locale = Normalize(language);
        if (locale == "en") return english;
        if (locale == "ru") return english;
        return LoadCatalog(locale) is { } catalog && catalog.TryGetValue(english, out var translated) &&
               !string.IsNullOrWhiteSpace(translated) ? translated : english;
    }

    internal static string Health(string language, string key, string text)
    {
        var locale = Normalize(language);
        if (locale == "ru") return text;
        var english = key.Split(':', 2)[0] switch
        {
            "setup" => "Initial setup is incomplete.",
            "starting" => "The archive is starting.",
            "recorder" => "Recording stopped or is not responding. Check the archive status.",
            "service" => "The archive needs attention.",
            "backup" => "Check the backup folder and backup status.",
            "backup-config" => "Automatic backups are enabled, but no backup folder is selected.",
            "backup-sftp" => "The local backup succeeded. Check the SFTP connection.",
            "backup-sftp-retention" => "Check SFTP backup retention.",
            "backup-integrity" => "A missing or damaged file prevented a complete backup.",
            "backup-retention" => "Expired backups could not be removed.",
            "agent-lan" => "Check the local address, HTTPS port, and certificate in connection settings.",
            "verify-files" or "integrity" => "Some original files are missing or damaged.",
            "attachment-coverage" => "Some attachments do not have saved originals.",
            "source" => "Check the browser collector in Sources and integrity.",
            "database" => "The database is unavailable. Recording stopped.",
            "request" => "A request failed.",
            "worker" => "A background service stopped. Check current tasks and restart the archive.",
            "codex" or "codex-profiles" or "codex-root" or "codex-images" => "Check the Codex source and its local files.",
            "import" => "Check the import in Original exports.",
            "pairing" => "The extension is waiting for approval in Connections.",
            _ => null
        };
        if (english is null)
            return locale == "en" || !HasCyrillic(text) ? text : Translate(locale, "Check the archive status and try again.");
        return locale == "en" ? english : Translate(locale, english);
    }

    private static bool HasCyrillic(string text) => text.Any(ch => ch is >= '\u0400' and <= '\u04ff');

    internal static string Error(string language, string text, string fallback)
    {
        var locale = Normalize(language);
        if (locale == "ru") return text;
        if (Errors.TryGetValue(text, out var english)) return locale == "en" ? english : Translate(locale, english);
        if (HasCyrillic(text)) return locale == "en" ? fallback : Translate(locale, fallback);
        if (locale == "en") return text;
        // Already translated by the caller (for example the setup wizard T()).
        if (LoadCatalog(locale)?.ContainsKey(text) == true) return Translate(locale, text);
        // Do not expose lower-level technical text in added locales.
        return Translate(locale, fallback);
    }

    private static readonly Dictionary<string, string> Errors = new(StringComparer.Ordinal)
    {
        ["Архив не вернул результат проверки. Повтори операцию."] = "The archive did not return the result. Try again.",
        ["Подтверди переключение рабочего хранилища."] = "Confirm the active storage change.",
        ["Сначала открой восстановленный архив без параметра --restore."] = "Open the restored archive without --restore first.",
        ["Укажи период от 1 до 720 часов или 0 для ручного резервирования."] = "Enter 1 to 720 hours, or 0 for manual backups.",
        ["Укажи срок от 1 до 3650 дней или 0 для бессрочного хранения."] = "Enter 1 to 3650 days, or 0 to keep backups indefinitely.",
        ["Выбери браузер из списка установленных."] = "Choose an installed browser.",
        ["Браузер больше недоступен. Открой настройки снова и выбери другой."] = "The browser is no longer available. Open Settings and choose another.",
        ["Выбери папку резервных копий вне рабочего хранилища."] = "Select a backup folder outside the active archive.",
        ["Неверный адрес расширения"] = "Invalid extension address.",
        ["Достигнут лимит модели для этого запроса."] = "This request would exceed the model's limit.",
        ["API модели не ответил вовремя. Проверь расход перед повтором."] = "The model API timed out. Check usage before retrying.",
        ["Соединение с API модели не установлено."] = "Could not connect to the model API.",
        ["Подтверди отправку изображения в выбранный API."] = "Confirm sending the image to the selected API.",
        ["Проверь права модели и подтверди отправку ещё раз."] = "Check the model permissions and confirm again.",
        ["Изображение повреждено, слишком велико или его формат не поддерживается."] = "The image is damaged, too large, or uses an unsupported format.",
        ["Проверь параметры модели, область доступа и лимиты."] = "Check the model settings, data permissions, and limits.",
        ["Укажи базовый адрес API по HTTPS или локальный HTTP."] = "Use an HTTPS API base URL or local HTTP.",
        ["Для этой модели уже есть незавершённая задача."] = "This model already has an unfinished task.",
        ["Для модели уже есть незавершённая задача этого типа."] = "This model already has an unfinished task of this type.",
        ["Область модели изменилась. Пересчитай объём обработки."] = "The model's permissions changed. Recalculate usage.",
        ["Подтверди отправку фрагментов для этого этапа мастера."] = "Confirm sending excerpts for this step.",
        ["Сначала проверь состав и целостность архива."] = "Check archive contents and integrity first.",
        ["Сначала создай стандартные библиотеки в мастере."] = "Create the standard libraries in the wizard first.",
        ["Для записи уже выбрана категория или доступ изменился."] = "The memory record already has a category or its access has changed.",
        ["Название категории должно содержать от 1 до 80 символов в одну строку."] = "Enter a category name of 1 to 80 characters on a single line.",
        ["Запусти анализ из предпросмотра изображения или через расписание."] = "Start the analysis from the image preview or schedule it.",
        ["Для анализа изображений нужно подтверждённое расписание."] = "Image analysis needs a confirmed schedule.",
        ["Подключению нужен доступ к файлам."] = "The model connection needs access to files.",
        ["Неверная позиция чтения."] = "Invalid reading position.",
        ["Введи версию из имени установщика."] = "Enter the version from the installer name.",
        ["Не удалось определить версию приложения."] = "The running version could not be determined.",
        ["Выбери существующую папку с установщиками на локальном диске."] = "Choose an existing folder on a local drive.",
        ["Не удалось прочитать папку с установщиками."] = "The installer folder could not be read.",
        ["Выбранная папка должна быть пустой."] = "Choose an empty folder.",
        ["Выбери отдельную папку на локальном диске."] = "Choose a separate folder on a local disk.",
        ["На выбранном диске не хватает свободного места для архива."] = "There is not enough free space for the archive.",
        ["Проверь доступ к папке, свободное место и состояние PostgreSQL. Рабочая папка сохранена."] = "Check folder access, free space and PostgreSQL. The active folder was kept.",
        ["Проверка обнаружила повреждённые или отсутствующие оригиналы. Переключение отменено."] = "The verification found missing or damaged originals. The archive did not switch folders.",
        ["Не удалось запустить выбранную папку. Открыта прежняя рабочая папка."] = "The selected folder could not start. The previous working folder is active.",
        ["Создай ключ восстановления перед включением SFTP."] = "Create or enter a recovery key before enabling SFTP.",
        ["Настрой сервер SFTP."] = "Set up an SFTP server first.",
        ["Выбери завершённую резервную копию SFTP."] = "Select a completed SFTP backup.",
        ["Ключ восстановления должен содержать 32 случайных байта в Base64."] = "The recovery key must contain 32 random bytes encoded in Base64.",
        ["Операция SFTP не завершена. Проверь доступность сервера, отпечаток ключа, права на папку и целостность копии."] = "SFTP failed. Check the host, key fingerprint, directory permissions, and backup integrity.",
        ["Резервная копия не завершена"] = "The backup did not finish.",
        ["Выбери пустую папку или подключение существующего архива."] = "Choose an empty folder or connect an existing archive.",
        ["Нужно не менее 1 ГиБ свободного места."] = "At least 1 GiB of free space is required.",
        ["Для восстановления нужна отдельная папка."] = "Restore requires a separate folder.",
        ["Добавь папку для проверки."] = "Add a folder to check.",
        ["Папка «Загрузки» доступна только для чтения: перемещение исходников запрещено."] = "The Downloads folder is read-only: source files cannot be moved.",
        ["Выбери разные папки вне хранилища."] = "Choose different folders outside the archive.",
        ["Выбери папку резервных копий или отключи автоматическое резервирование."] = "Choose a backup folder or turn off automatic backups.",
        ["Выбери отдельную папку для копий."] = "Choose a separate folder for backups.",
        ["Окно выбора папки уже открыто. Заверши текущий выбор."] = "A folder selection window is already open. Finish the current selection.",
        ["Это окно уже открыто. Заверши текущее окно и повтори попытку."] = "This window is already open. Close it and try again.",
        ["Мастер уже открыт."] = "The setup wizard is already open.",
        ["Заверши установку повторным запуском установщика."] = "Finish the installation by running Setup again.",
        ["Указатель архива недоступен. Запусти установщик."] = "The archive pointer is unavailable. Run Setup.",
        ["Требуется первоначальная настройка."] = "Initial setup is required.",
        ["Закрой работающий архив перед откатом."] = "Close the running archive before rollback.",
        ["Для автозапуска установи программу в обычном режиме."] = "To use autostart, install the app in standard mode.",
        ["Автозагрузка доступна в собранном EXE"] = "Autostart requires the built application.",
        ["Не удалось однозначно определить хранилище. / Select the existing storage folder."] = "Select the existing storage folder.",
        ["Другой установщик уже работает. / Another setup is running."] = "Another setup is already running.",
        ["Ожидается выход из архива. / Exit the archive first."] = "Exit the archive first.",
        ["Нет версии для отката. / No previous version."] = "No previous version to roll back to.",
        ["Старое хранилище изменено. Откат остановлен. / Original storage has changed. Rollback stopped."] = "The original storage has changed. Rollback stopped.",
        ["Служба ещё работает. / The service is still running."] = "The service is still running.",
        ["Хранилище занято. / The archive is in use."] = "The archive is in use.",
        ["Выбери «Выход» в трее работающего архива и нажми «Повторить»."] = "Exit the running archive from the tray, then select Retry.",
        ["Закрой приложение и проверь доступность хранилища, свободное место и права. После прерывания запусти установщик повторно."] = "Close the application and check storage, disk space and permissions. If interrupted, run Setup again.",
        ["Не удалось восстановить прежние настройки мастера."] = "The previous setup settings could not be restored.",
        ["Не удалось запустить запись"] = "Could not start the recording service.",
        ["Выбери другую локальную папку. / Choose a local folder with a shorter path."] = "Choose a local folder with a shorter path.",
        ["Обновление возможно в каталоге установленной программы. / Use the existing installation folder."] = "Use the existing installation folder.",
        ["Выбери пустую папку. / Choose an empty folder."] = "Choose an empty folder.",
        ["Понижение версии запрещено. / Downgrade is not allowed."] = "Downgrade is not allowed.",
        ["Отсутствует указатель на архив. / Missing archive location."] = "Missing archive location.",
        ["Путь к архиву не совпадает. / Storage path mismatch."] = "Storage path mismatch.",
        ["Укажи папку существующего архива. / Existing storage is required."] = "Existing storage is required.",
        ["Раздели папки программы и данных. / Choose separate application and storage folders."] = "Choose separate application and storage folders.",
        ["В папке программы есть посторонние файлы. / Unexpected files in the application folder."] = "Unexpected files in the application folder."
    };
}
