using System.Text.Json;
using Alexish.Archive;

namespace Integration;

/// <summary>
/// WorkspacePreferences contract: the journal layout (settings.journal) is a
/// validated, persisted server preference, and the existing preference
/// validators keep filtering their own keys.
/// Root registration in tests/Integration/Program.cs:
///   if(args.Contains("--workspace-preferences-checks"))
///   {
///       await WorkspacePreferencesChecks.Run(Assert);
///       return;
///   }
/// No database, installed application or owner archive is used: the check
/// works only inside its own compact temporary directory.
/// </summary>
internal static class WorkspacePreferencesChecks
{
    private static JsonElement Json(string raw) => JsonSerializer.Deserialize<JsonElement>(raw);

    private static async Task<bool> Rejects(WorkspacePreferences preferences, string key, JsonElement value)
    {
        try { await preferences.Update(key, value); return false; }
        catch (ArgumentException) { return true; }
    }

    internal static async Task Run(Action<bool,string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "alexish-workspace-preferences-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var preferences = new WorkspacePreferences(root);
            check((await preferences.Read()).Count == 0, "пустой каталог настроек читается как пустой набор");

            await preferences.Update("settings.journal", Json("""{"width":490,"collapsed":true}"""));
            var saved = await new WorkspacePreferences(root).Read();
            var journal = saved["settings.journal"];
            check(journal.GetProperty("width").GetInt32() == 490 && journal.GetProperty("collapsed").GetBoolean() &&
                  journal.EnumerateObject().Count() == 2,
                "settings.journal сохраняется на диск и читается новым экземпляром WorkspacePreferences");

            await preferences.Update("settings.journal", Json("""{"width":280,"collapsed":false}"""));
            journal = (await preferences.Read())["settings.journal"];
            check(journal.GetProperty("width").GetInt32() == 280 && !journal.GetProperty("collapsed").GetBoolean(),
                "минимальная ширина журнала 280 сохраняется без изменений");
            await preferences.Update("settings.journal", Json("""{"width":1060,"collapsed":true}"""));
            journal = (await preferences.Read())["settings.journal"];
            check(journal.GetProperty("width").GetInt32() == 1060 && journal.GetProperty("collapsed").GetBoolean(),
                "ширина журнала больше 640 сохраняется без изменений");

            await preferences.Update("settings.journal", Json("""{"width":400,"collapsed":false,"unknown":"ignored"}"""));
            journal = (await preferences.Read())["settings.journal"];
            check(journal.GetProperty("width").GetInt32() == 400 && !journal.GetProperty("collapsed").GetBoolean() &&
                  journal.EnumerateObject().Select(property => property.Name).Order().SequenceEqual(new[] { "collapsed", "width" }),
                "settings.journal сохраняет только контрактные поля width и collapsed");

            var invalidJournal = new[]
            {
                """{"width":279,"collapsed":true}""", """{"width":2001,"collapsed":true}""",
                """{"width":"490","collapsed":true}""", """{"width":490.5,"collapsed":true}""",
                """{"width":490,"collapsed":"true"}""", """{"width":490,"collapsed":1}""",
                """{"width":490}""", """{"collapsed":true}""", """[]""", """null"""
            };
            var rejectedAll = true;
            foreach (var raw in invalidJournal)
                rejectedAll &= await Rejects(preferences, "settings.journal", Json(raw));
            journal = (await preferences.Read())["settings.journal"];
            check(rejectedAll && journal.GetProperty("width").GetInt32() == 400 && !journal.GetProperty("collapsed").GetBoolean(),
                "settings.journal отклоняет ширину вне 280–2000, нечисловую/дробную ширину, не boolean и отсутствующие поля, не портя сохранённое значение");
            check(await Rejects(preferences, "settings.journal", Json("{\"width\":400,\"collapsed\":true,\"payload\":\"" + new string('x', 70_000) + "\"}")),
                "settings.journal отклоняет значение больше лимита предпочтения");

            // Existing preference validators must keep working alongside the new key.
            await preferences.Update("general", Json("""{"start":"chats","theme":"dark","fontSize":16,"unknown":"drop"}"""));
            var general = (await preferences.Read())["general"];
            check(general.GetProperty("start").GetString() == "chats" && general.GetProperty("theme").GetString() == "dark" &&
                  general.GetProperty("fontSize").GetInt32() == 16 && !general.TryGetProperty("unknown", out _),
                "general по-прежнему сохраняет только разрешённые поля");
            await preferences.Update("search.filterGroups", Json("""{"types":true,"format":false,"unknown":true,"size":"yes"}"""));
            var groups = (await preferences.Read())["search.filterGroups"];
            check(groups.GetProperty("types").GetBoolean() && !groups.GetProperty("format").GetBoolean() &&
                  groups.EnumerateObject().Select(property => property.Name).Order().SequenceEqual(new[] { "format", "types" }),
                "search.filterGroups по-прежнему оставляет только известные boolean-флаги");
            await preferences.Update("chat.presentation", Json("""{"mode":"technical","technical":{"date":true,"provider":false,"unknown":"x"},"unknown":{"date":true}}"""));
            var presentation = (await preferences.Read())["chat.presentation"];
            check(presentation.GetProperty("mode").GetString() == "technical" &&
                  presentation.GetProperty("technical").GetProperty("date").GetBoolean() &&
                  !presentation.GetProperty("technical").TryGetProperty("unknown", out _) &&
                  !presentation.TryGetProperty("unknown", out _),
                "chat.presentation по-прежнему оставляет допустимый режим и boolean-опции");
            var chatId = Guid.NewGuid();
            await preferences.Update("chat.positions", Json("{\"" + chatId + "\":{\"id\":\"" + chatId + "\",\"offset\":900000,\"branch\":\"main\"},\"bad\":{\"id\":\"" + Guid.NewGuid() + "\"}}"));
            var positions = (await preferences.Read())["chat.positions"];
            check(positions.EnumerateObject().Count() == 1 && positions.GetProperty(chatId.ToString()).GetProperty("offset").GetInt32() == 500000 &&
                  positions.GetProperty(chatId.ToString()).GetProperty("branch").GetString() == "main",
                "chat.positions по-прежнему проверяет GUID, отбрасывает чужие ключи и ограничивает смещение");
            await preferences.Update("chat.categoryNames", Json("""{"development":"  Разработка  "}"""));
            check((await preferences.Read())["chat.categoryNames"].GetProperty("development").GetString() == "Разработка",
                "chat.categoryNames по-прежнему нормализует допустимые названия категорий");
            check(await Rejects(preferences, "chat.categoryNames", Json("""{"development":"строка\nвторая"}""")),
                "chat.categoryNames по-прежнему отклоняет многострочное название");
            check(await Rejects(preferences, "settings.unknown", Json("""{"width":400,"collapsed":false}""")),
                "неизвестный ключ предпочтения по-прежнему отклоняется");
            check((await preferences.Read())["settings.journal"].GetProperty("width").GetInt32() == 400,
                "отклонённые обновления не меняют ранее сохранённый settings.journal");

            // Damaged/legacy data on disk: invalid journal layout is ignored, other
            // valid preferences still load, unknown keys never leak to the client.
            var corruptRoot = Path.Combine(root, "corrupt");
            Directory.CreateDirectory(corruptRoot);
            await File.WriteAllTextAsync(Path.Combine(corruptRoot, "workspace-ui.json"),
                """{"settings.journal":{"width":2001,"collapsed":true},"general":{"theme":"light"},"unknown":{"x":1}}""");
            var corrupt = await new WorkspacePreferences(corruptRoot).Read();
            check(!corrupt.ContainsKey("settings.journal") && corrupt.ContainsKey("general") && !corrupt.ContainsKey("unknown"),
                "чтение отбрасывает повреждённый settings.journal и неизвестные ключи, сохраняя остальные настройки");
            await File.WriteAllTextAsync(Path.Combine(corruptRoot, "workspace-ui.json"),
                """{"settings.journal":{"width":360,"collapsed":false},"search.list":{"columns":["name"]},"archive.layout":{"width":300}}""");
            var stored = await new WorkspacePreferences(corruptRoot).Read();
            check(stored["settings.journal"].GetProperty("width").GetInt32() == 360 &&
                  stored["search.list"].GetProperty("columns").GetArrayLength() == 1 &&
                  stored["archive.layout"].GetProperty("width").GetInt32() == 300,
                "чтение возвращает сохранённые settings.journal и прежние раскладки/списки без изменений контракта");
            Console.WriteLine("ALL WORKSPACE PREFERENCES CHECKS PASSED");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
