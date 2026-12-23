using System.Text.RegularExpressions;
using System.Windows.Forms;
using Alexish.Archive;

internal static class NativeLocalizationChecks
{
    private static readonly string[] Added = ["es", "de", "fr", "pt-BR", "zh-CN", "ja", "ko", "ar"];
    private static readonly HashSet<string> SameAsEnglish = ["Status", "Local", "Cloud", "Import", "Autostart", " h"];

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    internal static void Run(Action<bool, string> check)
    {
        check(NativeText.Supported.SequenceEqual(["ru", "en", "es", "de", "fr", "pt-BR", "zh-CN", "ja", "ko", "ar"]),
            "канонические коды языков native совпадают с контрактом settings/API");

        check(NativeText.TryNormalize("pt_BR") == "pt-BR" && NativeText.TryNormalize("pt-br") == "pt-BR" &&
              NativeText.TryNormalize("zh_CN") == "zh-CN" && NativeText.TryNormalize("zh-Hans") == "zh-CN" &&
              NativeText.TryNormalize("es-MX") == "es" && NativeText.TryNormalize("de-AT") == "de" &&
              NativeText.TryNormalize("fr-CA") == "fr" && NativeText.TryNormalize("ja-JP") == "ja" &&
              NativeText.TryNormalize("ko-KR") == "ko" && NativeText.TryNormalize("ar-SA") == "ar" &&
              NativeText.TryNormalize("en-US") == "en" && NativeText.TryNormalize("ru-RU") == "ru",
            "native нормализует регистр, подчёркивания и региональные варианты");
        check(NativeText.TryNormalize("it") is null && NativeText.TryNormalize("pt-PT") == "pt-BR" &&
              NativeText.TryNormalize("zh-TW") is null && NativeText.TryNormalize("") is null &&
              NativeText.Normalize("it") == "en" && NativeText.Get("it", "ru", "English fallback") == "English fallback",
            "неподдерживаемый язык использует английский резерв, а не русский или имя языка");
        check(NativeText.IsRtl("ar") && NativeText.IsRtl("ar-SA") && !NativeText.IsRtl("he") &&
              Added.Where(x => x != "ar").All(x => !NativeText.IsRtl(x)),
            "RTL включается только для арабского");

        var lcid = new Dictionary<string, string>
        {
            ["1049"] = "ru", ["1033"] = "en", ["3082"] = "es", ["1034"] = "es", ["1031"] = "de",
            ["1036"] = "fr", ["1046"] = "pt-BR", ["2052"] = "zh-CN", ["1041"] = "ja", ["1042"] = "ko",
            ["1025"] = "ar", ["9999"] = "en", [""] = "en"
        };
        check(lcid.All(pair => NativeText.InstallerLanguage(pair.Key) == pair.Value),
            "NSIS LCID всех десяти языков преобразуются в канонические коды; неизвестный — в английский");

        var root = Path.Combine(Path.GetTempPath(), "alexish-native-l10n-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var template = new Regex(@"\{\d+\}");
            foreach (var language in Added)
            {
                var catalog = NativeText.Catalog(language);
                check(catalog.Count >= 250, $"{language}: встроенный каталог native загружен и полон ({catalog.Count} строк)");
                check(catalog.Values.All(v => !string.IsNullOrWhiteSpace(v) && !v.Contains('\uFFFD') &&
                                               !v.Any(ch => ch is >= '\u0400' and <= '\u04ff')),
                    $"{language}: нет пустых строк, символов замены и русского текста в переводах");
                check(catalog.All(pair => template.Matches(pair.Key).Select(m => m.Value).Order()
                        .SequenceEqual(template.Matches(pair.Value).Select(m => m.Value).Order())),
                    $"{language}: все плейсхолдеры {{0}} сохранены");
                check(catalog.Where(pair => pair.Key == pair.Value).All(pair => SameAsEnglish.Contains(pair.Key)),
                    $"{language}: совпадения с английским допустимы только для заимствованных терминов");
                check(catalog.ContainsKey("Status") && NativeText.Get(language, "Состояние", "Status") == catalog["Status"] &&
                      NativeText.Get(language, "Настройки", "Settings") == catalog["Settings"] &&
                      NativeText.Get(language, "Открыть Alexish Archive", "Open Alexish Archive") ==
                          catalog["Open Alexish Archive"] && NativeText.OpenArchive(language) == catalog["Open Alexish Archive"],
                    $"{language}: меню и команды трея берутся из каталога");
                check(NativeText.Get(language, "ru", "An untranslated English source") == "An untranslated English source" &&
                      NativeText.Translate(language, "An untranslated English source") == "An untranslated English source",
                    $"{language}: отсутствующая строка возвращает английский оригинал");

                check(NativeText.Error(language, "Укажи период от 1 до 720 часов или 0 для ручного резервирования.",
                        "Check the selected values and try again.") == catalog["Enter 1 to 720 hours, or 0 for manual backups."] &&
                      NativeText.Error(language, "Неизвестная техническая ошибка", "Check the selected values and try again.") ==
                          catalog["Check the selected values and try again."] &&
                      NativeText.Error(language, "Операция SFTP не завершена. Проверь доступность сервера, отпечаток ключа, права на папку и целостность копии.",
                          "fallback") == catalog["SFTP failed. Check the host, key fingerprint, directory permissions, and backup integrity."],
                    $"{language}: известные и неизвестные ошибки локализованы без технического текста");
                check(NativeText.ErrorEnglishSources.All(source => NativeText.HasTranslation(language, source)),
                    $"{language}: все {NativeText.ErrorEnglishSources.Count} английских источников ошибок имеют перевод");
                check(NativeText.Error("en", "Укажи период от 1 до 720 часов или 0 для ручного резервирования.", "fallback") ==
                          "Enter 1 to 720 hours, or 0 for manual backups." &&
                      NativeText.Error("ru", "Укажи период от 1 до 720 часов или 0 для ручного резервирования.", "fallback") ==
                          "Укажи период от 1 до 720 часов или 0 для ручного резервирования.",
                    "ru/en поведение NativeText.Error сохранено");

                check(NativeText.Health(language, "backup", "резервная копия") == catalog["Check the backup folder and backup status."] &&
                      NativeText.Health(language, "integrity:abc", "файл") == catalog["Some original files are missing or damaged."] &&
                      NativeText.Health(language, "source:profile:ChatGPT:a", "источник") == catalog["Check the browser collector in Sources and integrity."] &&
                      NativeText.Health(language, "agent-lan", "локальная сеть") == catalog["Check the local address, HTTPS port, and certificate in connection settings."] &&
                      NativeText.Health(language, "backup-config", "папка") == catalog["Automatic backups are enabled, but no backup folder is selected."] &&
                      NativeText.Health(language, "starting", "Архив запускается") == catalog["The archive is starting."] &&
                      NativeText.Health(language, "unknown-key", "Неизвестный текст") == catalog["Check the archive status and try again."] &&
                      NativeText.Health("ru", "backup", "исходный русский текст") == "исходный русский текст",
                    $"{language}: активные проблемы Health локализованы, ru/en сохранены");

                var list = NativeText.Format(language, "Найдены новые выгрузки: {0}. Они поставлены на импорт.",
                    "Found new exports: {0}. They were queued for import.", 7);
                check(list == catalog["Found new exports: {0}. They were queued for import."].Replace("{0}", "7") && !list.Contains("{0}"),
                    $"{language}: шаблон уведомления о новых выгрузках подставляет число");
                check(NativeText.Format("en", "Ошибка проверки: {0}", "Check failed: {0}", "x") == "Check failed: x" &&
                      NativeText.Format("ru", "Ошибка проверки: {0}", "Check failed: {0}", "x") == "Ошибка проверки: x",
                    "шаблон ошибки проверки сохраняет ru/en");

                check(ArchiveIcons.TrayText("green", language) == "Alexish AI · " + catalog["All data saved"] &&
                      ArchiveIcons.TrayText("red", language) == "Alexish AI · " + catalog["Recording needs attention"] &&
                      ArchiveIcons.TrayText("yellow", language) == "Alexish AI · " + catalog["Attention needed"] &&
                      ImportTray.Label(language) == catalog["Check downloads"],
                    $"{language}: подсказка и меню трея локализованы");
                check(Maintenance.Title("copying", language) == catalog["Copying and verifying files"] &&
                      Maintenance.Title("index42", language) == catalog["Rebuilding search indexes · {0}"].Replace("{0}", "42") &&
                      Maintenance.Title("migration17", language) == catalog["Updating database · {0}"].Replace("{0}", "17") &&
                      Maintenance.Title("done", language) == catalog["Complete"],
                    $"{language}: заголовки хода установки/обслуживания локализованы");

                var draft = Path.Combine(root, language + ".draft.json");
                using (var wizard = new SetupWizard(new SetupPlan { Page = 0, Language = language, Mode = 1, Folder = root }, draft, false))
                {
                    var texts = Descendants(wizard).Select(control => control.Text).Where(text => !string.IsNullOrEmpty(text)).ToArray();
                    check(texts.Contains(catalog["Language and appearance"]) && texts.Contains(catalog["Next"]) &&
                          texts.Contains(catalog["Set up later"]) && texts.Contains(catalog["Language and appearance"]) &&
                          texts.Contains(catalog["Theme"]),
                        $"{language}: реальные WinForms-страницы мастера показывают переводы, а не только названия языков");
                    if (language == "ar")
                        check(wizard.RightToLeft == RightToLeft.Yes && wizard.RightToLeftLayout,
                            "ar: мастер открывается с направлением RTL и зеркальной раскладкой");
                    else
                        check(wizard.RightToLeft == RightToLeft.No && !wizard.RightToLeftLayout,
                            $"{language}: мастер остаётся LTR");
                    var picker = Descendants(wizard).OfType<ComboBox>().Single(box => box.Name == "Language");
                    check(picker.Items.Count == 10 && picker.SelectedIndex == Array.IndexOf(NativeText.Supported, language) &&
                          picker.Items.Cast<string>().Distinct().Count() == 10,
                        $"{language}: список языка мастера содержит 10 уникальных родных названий и выбран текущий язык");
                }

                if (language is "zh-CN" or "ar")
                {
                    var sample = catalog["Language and appearance"];
                    check(language == "ar" ? sample.Any(ch => ch is >= '\u0600' and <= '\u06FF') :
                                            sample.Any(ch => ch is >= '\u4e00' and <= '\u9fff'),
                        $"{language}: проверка письменности каталога (не латинская заглушка)");
                }
            }

            using (var ru = new SetupWizard(new SetupPlan { Page = 0, Language = "ru", Mode = 1, Folder = root }, Path.Combine(root, "ru.draft.json"), false))
                check(Descendants(ru).Any(control => control.Text == "Язык и оформление") &&
                      Descendants(ru).Any(control => control.Text == "Далее") &&
                      Descendants(ru).OfType<ComboBox>().Single(box => box.Name == "Language").SelectedIndex == 0,
                    "ru: русский мастер и выбор языка сохранены");
            using (var en = new SetupWizard(new SetupPlan { Page = 0, Language = "en", Mode = 1, Folder = root }, Path.Combine(root, "en.draft.json"), false))
                check(Descendants(en).Any(control => control.Text == "Language and appearance") &&
                      Descendants(en).Any(control => control.Text == "Next") &&
                      Descendants(en).OfType<ComboBox>().Single(box => box.Name == "Language").SelectedIndex == 1,
                    "en: английский мастер и выбор языка сохранены");

            // Selector changes must persist the canonical code and rerender the
            // entire wizard in the new language (including RTL for Arabic).
            using (var switching = new SetupWizard(new SetupPlan { Page = 0, Language = "ru", Mode = 1, Folder = root }, Path.Combine(root, "switch.draft.json"), false))
            {
                var picker = Descendants(switching).OfType<ComboBox>().Single(box => box.Name == "Language");
                picker.SelectedIndex = Array.IndexOf(NativeText.Supported, "ar");
                var read = (Action)typeof(SetupWizard).GetField("read", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(switching)!;
                read();
                var render = (Action)typeof(SetupWizard).GetMethod("Render", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.CreateDelegate<Action>(switching);
                render();
                var plan = (SetupPlan)typeof(SetupWizard).GetField("plan", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(switching)!;
                check(plan.Language == "ar" && switching.RightToLeft == RightToLeft.Yes &&
                      Descendants(switching).Any(control => control.Text == NativeText.Catalog("ar")["Language and appearance"]),
                    "смена языка в мастере сохраняет канонический код ar и перерисовывает RTL");
            }

            // An unsupported stored selection must not be silently rewritten
            // when only another setting (theme) is read or changed, while a
            // real picker change still stores its canonical code.
            using (var preserving = new SetupWizard(new SetupPlan { Page = 0, Language = "xx-YY", Mode = 1, Folder = root }, Path.Combine(root, "preserve.draft.json"), false))
            {
                var picker = Descendants(preserving).OfType<ComboBox>().Single(box => box.Name == "Language");
                var plan = (SetupPlan)typeof(SetupWizard).GetField("plan", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(preserving)!;
                var read = (Action)typeof(SetupWizard).GetField("read", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(preserving)!;
                check(picker.SelectedIndex == Array.IndexOf(NativeText.Supported, "en") && plan.Language == "xx-YY",
                    "неподдерживаемый сохранённый код показан в мастере как английский резерв без потери выбора");
                read();
                check(plan.Language == "xx-YY",
                    "изменение только темы или повторное чтение не перезаписывает неизвестный сохранённый код");
                picker.SelectedIndex = Array.IndexOf(NativeText.Supported, "ar");
                read();
                check(plan.Language == "ar", "явный выбор арабского в мастере сохраняет канонический ar");
                picker.SelectedIndex = Array.IndexOf(NativeText.Supported, "en");
                read();
                check(plan.Language == "en", "возврат списка языка к English сохраняет канонический en, а не прежний неизвестный код");
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
