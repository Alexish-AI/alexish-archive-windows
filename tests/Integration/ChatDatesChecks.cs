using System.Text.Json;
using System.Text.Json.Nodes;
using Alexish.Archive;

namespace Integration;

/// <summary>
/// 0.8.2: chat dates for the Chats list, its server-side sorting before paging,
/// and the one-time workspace preference migration. Uses only a compact
/// synthetic archive in the test root; neither installed app nor owner data.
/// </summary>
internal static class ChatDatesChecks
{
    private static DateTimeOffset At(int seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds);
    private static JsonElement Json(string raw) => JsonSerializer.Deserialize<JsonElement>(raw);
    private static IEnumerable<JsonElement> Items(JsonElement page) => page.GetProperty("items").EnumerateArray();

    private static async Task Preferences(string root, Action<bool, string> check)
    {
        var prefsRoot = Path.Combine(root, "preferences-checks");
        Directory.CreateDirectory(prefsRoot);
        var prefsPath = Path.Combine(prefsRoot, "workspace-ui.json");
        const string legacy = """
            {
              "general":{"start":"chats","theme":"dark","fontSize":17},
              "chats.layout":{"list":{"width":460}},
              "chats.list":{"order":["name","date","widths"],"visible":["name","date"],"widths":{"date":137},"sort":"date","desc":true,"date":"short","bytes":"auto","chatDate":"changed","mode":"list"},
              "search.list":{"order":["name"],"visible":["name"],"sort":"relevance","desc":true,"date":"short","bytes":"auto","chatDate":"changed","mode":"list"},
              "settings.journal":{"width":520,"collapsed":false}
            }
            """;
        await File.WriteAllTextAsync(prefsPath, legacy);
        var preferences = new WorkspacePreferences(prefsRoot);
        var read = await preferences.Read();
        var chatList = read["chats.list"];
        check(chatList.GetProperty("chatDate").GetString() == "lastMessage" &&
              chatList.GetProperty("chatDateVersion").GetInt32() == 2,
            "старый дефолт chatDate=changed/sort=date/desc=true однократно переведён в lastMessage с маркером версии");
        var onDisk = JsonNode.Parse(await File.ReadAllTextAsync(prefsPath))!.AsObject();
        check(onDisk["chats.list"]!["chatDate"]!.GetValue<string>() == "lastMessage" &&
              onDisk["chats.list"]!["chatDateVersion"]!.GetValue<int>() == 2,
            "миграция даты чатов сохранена на диск при первом чтении");
        check(chatList.GetProperty("sort").GetString() == "date" && chatList.GetProperty("desc").GetBoolean() &&
              chatList.GetProperty("date").GetString() == "short" && chatList.GetProperty("bytes").GetString() == "auto" &&
              chatList.GetProperty("mode").GetString() == "list" &&
              chatList.GetProperty("order").EnumerateArray().Select(value => value.GetString()).SequenceEqual(new[] { "name", "date", "widths" }) &&
              chatList.GetProperty("widths").GetProperty("date").GetInt32() == 137,
            "миграция даты чатов сохраняет остальные поля chats.list");
        check(onDisk["general"]!["theme"]!.GetValue<string>() == "dark" &&
              onDisk["general"]!["fontSize"]!.GetValue<int>() == 17 &&
              onDisk["chats.layout"]!["list"]!["width"]!.GetValue<int>() == 460 &&
              onDisk["search.list"]!["sort"]!.GetValue<string>() == "relevance" &&
              onDisk["settings.journal"]!["width"]!.GetValue<int>() == 520,
            "миграция даты чатов сохраняет несвязанные настройки и другие списки");

        // An explicit choice after the update must survive the same date/sort
        // combination that used to be the untouched legacy default.
        var explicitChanged = JsonNode.Parse(chatList.GetRawText())!.AsObject();
        explicitChanged["chatDate"] = "changed";
        await preferences.Update("chats.list", Json(explicitChanged.ToJsonString()));
        var reopened = await new WorkspacePreferences(prefsRoot).Read();
        check(reopened["chats.list"].GetProperty("chatDate").GetString() == "changed" &&
              reopened["chats.list"].GetProperty("chatDateVersion").GetInt32() == 2,
            "явный выбор changed после обновления не мигрирует повторно");

        // Old files without the marker are migrated only when they are the old
        // untouched default; explicit archive/version and non-default sorting stay.
        await File.WriteAllTextAsync(prefsPath,
            """{"chats.list":{"sort":"date","desc":true,"date":"short","bytes":"auto","chatDate":"added","mode":"list"}}""");
        var explicitAdded = await new WorkspacePreferences(prefsRoot).Read();
        check(explicitAdded["chats.list"].GetProperty("chatDate").GetString() == "added" &&
              explicitAdded["chats.list"].GetProperty("chatDateVersion").GetInt32() == 2,
            "старый явный выбор added сохраняется и получает маркер версии");
        await File.WriteAllTextAsync(prefsPath,
            """{"chats.list":{"sort":"name","desc":false,"date":"short","bytes":"auto","chatDate":"changed","mode":"list"}}""");
        var explicitChangedOld = await new WorkspacePreferences(prefsRoot).Read();
        check(explicitChangedOld["chats.list"].GetProperty("chatDate").GetString() == "changed" &&
              explicitChangedOld["chats.list"].GetProperty("chatDateVersion").GetInt32() == 2,
            "старый changed с нестандартной сортировкой считается явным выбором");

        // Updating another key first must not lose the one-time migration.
        await File.WriteAllTextAsync(prefsPath, legacy);
        var updateFirst = new WorkspacePreferences(prefsRoot);
        await updateFirst.Update("general", Json("""{"theme":"light"}"""));
        var afterOtherUpdate = JsonNode.Parse(await File.ReadAllTextAsync(prefsPath))!.AsObject();
        check(afterOtherUpdate["chats.list"]!["chatDate"]!.GetValue<string>() == "lastMessage" &&
              afterOtherUpdate["chats.list"]!["chatDateVersion"]!.GetValue<int>() == 2 &&
              afterOtherUpdate["general"]!["theme"]!.GetValue<string>() == "light",
            "обновление другой настройки одновременно фиксирует миграцию даты чатов");

        // New preferences: zoom is validated and stored without touching user data.
        await updateFirst.Update("viewer.zoom", Json("""{"chat":140,"document":70,"unknown":true}"""));
        var zoom = (await new WorkspacePreferences(prefsRoot).Read())["viewer.zoom"];
        check(zoom.GetProperty("chat").GetInt32() == 140 && zoom.GetProperty("document").GetInt32() == 70 &&
              !zoom.TryGetProperty("unknown", out _),
            "масштаб текста чата и документа сохраняется отдельно и очищается от лишних полей");
        await updateFirst.Update("viewer.zoom", Json("""{"chat":60,"document":210}"""));
        zoom = (await new WorkspacePreferences(prefsRoot).Read())["viewer.zoom"];
        check(zoom.GetProperty("chat").GetInt32() == 100 && zoom.GetProperty("document").GetInt32() == 100,
            "недопустимый масштаб возвращается к 100%");
        await updateFirst.Update("viewer.zoom", Json("""{"chat":200,"document":100}"""));
        check((await new WorkspacePreferences(prefsRoot).Read())["viewer.zoom"].GetProperty("chat").GetInt32() == 200,
            "граница масштаба 200% сохраняется");
        await updateFirst.Update("viewer.zoom", Json("""{"chat":70,"document":100}"""));
        check((await new WorkspacePreferences(prefsRoot).Read())["viewer.zoom"].GetProperty("chat").GetInt32() == 70,
            "граница масштаба 70% сохраняется");

        // Journal: widths above the former 640 ceiling persist; out-of-range
        // widths are rejected without overwriting the saved value.
        await updateFirst.Update("settings.journal", Json("""{"width":1060,"collapsed":false}"""));
        var journal = (await new WorkspacePreferences(prefsRoot).Read())["settings.journal"];
        check(journal.GetProperty("width").GetInt32() == 1060 && !journal.GetProperty("collapsed").GetBoolean(),
            "ширина журнала больше 640 сохраняется и читается новым экземпляром");
        var rejected = false;
        try { await updateFirst.Update("settings.journal", Json("""{"width":2001,"collapsed":false}""")); }
        catch (ArgumentException) { rejected = true; }
        check(rejected && (await updateFirst.Read())["settings.journal"].GetProperty("width").GetInt32() == 1060,
            "ширина журнала выше нового предела отклоняется без потери сохранённого значения");
    }

    internal static async Task Run(ArchiveStore store, string root, Action<bool, string> check)
    {
        await Preferences(root, check);

        var collection = Ids.Stable("collection", "ChatGPT");
        async Task<Guid> Add(string external, string title, DateTimeOffset? created, DateTimeOffset? updated, params IncomingMessage[] messages)
            => await store.Ingest(ArchiveStore.Human, collection, new IncomingChat("ChatGPT", "chat-dates-fixture", external, title, null, null,
                messages.ToList(), CreatedAt: created, UpdatedAt: updated));

        var chatTrueCreated = await Add("true-created", "Needle fixture", At(500), At(4500),
            new IncomingMessage("m1", "user", "fixture prompt", Time: At(6000)),
            new IncomingMessage("m2", "assistant", "fixture reply", Time: At(7000)));
        var chatFallback = await Add("fallback", "Fallback fixture", null, null,
            new IncomingMessage("m1", "user", "fixture prompt", Time: At(4000)),
            new IncomingMessage("m2", "assistant", "fixture reply", Time: At(5000)));
        var tieA = await Add("tie-a", "Tie fixture A", null, null,
            new IncomingMessage("m1", "user", "fixture prompt", Time: At(3500)));
        var tieB = await Add("tie-b", "Tie fixture B", null, null,
            new IncomingMessage("m1", "assistant", "fixture reply", Time: At(3500)));
        var chatLast = await Add("last-message", "Last message fixture", At(100), At(9500),
            new IncomingMessage("m1", "user", "fixture prompt", Time: At(1000)),
            new IncomingMessage("m2", "assistant", "fixture reply", Time: At(3000), UpdatedAt: At(8000)),
            new IncomingMessage("m3", "system", "fixture system", Time: At(9000)),
            new IncomingMessage("m4", "tool", "fixture tool", Time: At(9100)),
            new IncomingMessage("m5", "developer", "fixture developer", Time: At(9200)),
            new IncomingMessage("m6", "user", "undated fixture prompt"));
        var chatTimeOnly = await Add("time-only", "Time only fixture", null, At(12000),
            new IncomingMessage("m1", "user", "fixture prompt", Time: At(2000)),
            new IncomingMessage("m2", "assistant", "undated fixture reply"));
        var chatUndated = await Add("undated", "Undated fixture", null, null,
            new IncomingMessage("m1", "user", "undated fixture prompt"),
            new IncomingMessage("m2", "assistant", "undated fixture reply"));
        var chatEventsOnly = await Add("events-only", "Events only fixture", null, null,
            new IncomingMessage("m1", "system", "fixture system", Time: At(9900)),
            new IncomingMessage("m2", "tool", "fixture tool", Time: At(9800)),
            new IncomingMessage("m3", "user", "undated fixture prompt"));
        var chatHidden = await Add("hidden", "Hidden fixture", null, null,
            new IncomingMessage("m1", "user", "fixture prompt", Time: At(11000)));
        await store.Hide(chatHidden);

        await using (var db = await store.Open(ArchiveStore.Human))
        {
            await db.Exec("UPDATE archive.chats SET archive_modified_at=clock_timestamp() WHERE id=$1", chatLast);
            await db.Exec("UPDATE archive.messages SET archive_modified_at=clock_timestamp() WHERE chat_id=$1", chatLast);
            await db.Exec("UPDATE archive.messages SET source_created_at=NULL WHERE chat_id=$1 AND external_id='m1'", chatTimeOnly);
            await db.Commit();
        }

        async Task<JsonElement> List(string sort, bool descending, int offset = 0, int limit = 100)
            => await store.WorkspaceItems(new WorkspaceQuery(Section: "chats", Sort: sort, Descending: descending,
                Offset: offset, Limit: limit, Archive: "active"), default);
        async Task<List<Guid>> PageIds(string sort, bool descending, int limit = 100)
            => Items(await List(sort, descending, 0, limit)).Select(item => item.GetProperty("id").GetGuid()).ToList();
        JsonElement Item(JsonElement page, Guid id) => Items(page).Single(item => item.GetProperty("id").GetGuid() == id);

        var lastDescPage = await List("lastMessage", true);
        var lastDesc = Items(lastDescPage).Select(item => item.GetProperty("id").GetGuid()).ToList();
        var lastAsc = await PageIds("lastMessage", false);
        check(lastDescPage.GetProperty("total").GetInt32() == 8 && lastDesc.Count == 8 && !lastDesc.Contains(chatHidden) && !lastAsc.Contains(chatHidden),
            "активный список чатов содержит только 8 видимых синтетических чатов, скрытый исключён");
        check(lastDesc.Take(2).SequenceEqual(new[] { chatTrueCreated, chatFallback }) &&
              lastDesc.Skip(2).Take(2).OrderBy(id => id).SequenceEqual(new[] { tieA, tieB }.OrderBy(id => id)) &&
              lastDesc[4] == chatLast && lastDesc[5] == chatTimeOnly &&
              lastDesc.Skip(6).OrderBy(id => id).SequenceEqual(new[] { chatUndated, chatEventsOnly }.OrderBy(id => id)),
            "lastMessage DESC: реальные даты по убыванию, NULL в конце, скрытый чат отсутствует");
        check(lastAsc.Take(2).SequenceEqual(new[] { chatTimeOnly, chatLast }) &&
              lastAsc.Skip(2).Take(2).OrderBy(id => id).SequenceEqual(new[] { tieA, tieB }.OrderBy(id => id)) &&
              lastAsc.Skip(4).Take(2).SequenceEqual(new[] { chatFallback, chatTrueCreated }) &&
              lastAsc.Skip(6).OrderBy(id => id).SequenceEqual(new[] { chatUndated, chatEventsOnly }.OrderBy(id => id)),
            "lastMessage ASC: обратный порядок известных дат, NULL по-прежнему в конце");

        var lastItem = Item(lastDescPage, chatLast);
        check(lastItem.GetProperty("lastMessageAt").GetDateTimeOffset() == At(3000) &&
              lastItem.GetProperty("firstMessageAt").GetDateTimeOffset() == At(1000),
            "дата последнего сообщения не подменяется source_updated_at, системными/служебными ролями или временем правки");
        var timeOnlyItem = Item(lastDescPage, chatTimeOnly);
        check(timeOnlyItem.GetProperty("sourceCreatedAt").ValueKind == JsonValueKind.Null &&
              timeOnlyItem.GetProperty("lastMessageAt").GetDateTimeOffset() == At(2000) &&
              timeOnlyItem.GetProperty("firstMessageAt").GetDateTimeOffset() == At(2000),
            "source_time учитывается, если source_created_at сообщения отсутствует; отсутствие source_created_at чата не подменяется");
        var undatedItem = Item(lastDescPage, chatUndated);
        var eventsOnlyItem = Item(lastDescPage, chatEventsOnly);
        check(undatedItem.GetProperty("lastMessageAt").ValueKind == JsonValueKind.Null && undatedItem.GetProperty("firstMessageAt").ValueKind == JsonValueKind.Null &&
              eventsOnlyItem.GetProperty("lastMessageAt").ValueKind == JsonValueKind.Null && eventsOnlyItem.GetProperty("firstMessageAt").ValueKind == JsonValueKind.Null,
            "без source-меток у обычных реплик last/firstMessageAt остаются NULL; system/tool не дают дату");
        check(Item(lastDescPage, chatTrueCreated).GetProperty("sourceCreatedAt").GetDateTimeOffset() == At(500) &&
              Item(lastDescPage, chatTrueCreated).GetProperty("firstMessageAt").GetDateTimeOffset() == At(6000) &&
              Item(lastDescPage, chatTrueCreated).GetProperty("lastMessageAt").GetDateTimeOffset() == At(7000),
            "source_created_at чата, первое и последнее сообщение возвращаются раздельно");

        var createdDescPage = await List("created", true);
        var createdDesc = Items(createdDescPage).Select(item => item.GetProperty("id").GetGuid()).ToList();
        var createdAsc = await PageIds("created", false);
        check(createdDesc.Take(1).SequenceEqual(new[] { chatFallback }) &&
              createdDesc.Skip(1).Take(2).OrderBy(id => id).SequenceEqual(new[] { tieA, tieB }.OrderBy(id => id)) &&
              createdDesc.Skip(3).Take(3).SequenceEqual(new[] { chatTimeOnly, chatTrueCreated, chatLast }) &&
              createdDesc.Skip(6).OrderBy(id => id).SequenceEqual(new[] { chatUndated, chatEventsOnly }.OrderBy(id => id)),
            "created DESC: подлинная source_created_at чата имеет приоритет, иначе первая дата сообщения; NULL в конце");
        check(createdAsc.Take(3).SequenceEqual(new[] { chatLast, chatTrueCreated, chatTimeOnly }) &&
              createdAsc.Skip(3).Take(2).OrderBy(id => id).SequenceEqual(new[] { tieA, tieB }.OrderBy(id => id)) &&
              createdAsc[5] == chatFallback &&
              createdAsc.Skip(6).OrderBy(id => id).SequenceEqual(new[] { chatUndated, chatEventsOnly }.OrderBy(id => id)),
            "created ASC: fallback не выдаётся за source_created_at и не заменяется временем импорта; NULL в конце");
        var fallbackItem = Item(createdDescPage, chatFallback);
        check(fallbackItem.GetProperty("sourceCreatedAt").ValueKind == JsonValueKind.Null &&
              fallbackItem.GetProperty("firstMessageAt").GetDateTimeOffset() == At(4000) &&
              fallbackItem.GetProperty("archiveAddedAt").ValueKind == JsonValueKind.String,
            "для чата без source_created_at API хранит sourceCreatedAt=NULL и отдельную дату первой реплики");

        foreach (var sort in new[] { "lastMessage", "created" })
        foreach (var descending in new[] { true, false })
        {
            var full = await PageIds(sort, descending);
            var paged = new List<Guid>();
            for (var offset = 0; offset < 8; offset += 2)
            {
                var page = await List(sort, descending, offset, 2);
                paged.AddRange(Items(page).Select(item => item.GetProperty("id").GetGuid()));
            }
            check(paged.SequenceEqual(full) && paged.Count == full.Count && paged.Distinct().Count() == paged.Count,
                $"{sort}/{(descending ? "DESC" : "ASC")}: страницы LIMIT/OFFSET совпадают с полной сортировкой без пропусков и дублей");
        }

        var search = await store.WorkspaceItems(new WorkspaceQuery(Section: "chats", Text: "Needle", Sort: "lastMessage", Descending: true, Limit: 100), default);
        check(search.GetProperty("total").GetInt32() == 1 && Items(search).Single().GetProperty("id").GetGuid() == chatTrueCreated &&
              Items(search).Single().GetProperty("lastMessageAt").GetDateTimeOffset() == At(7000),
            "поиск по чатам работает с новыми полями дат и не затронут сортировкой");
        var memberships = await store.WorkspaceMemberships(new[] { new ObjectReference("chat", chatLast) });
        check(memberships.TryGetProperty("projects", out var projects) && projects.GetArrayLength() == 0 &&
              memberships.TryGetProperty("libraries", out var libraries) && libraries.GetArrayLength() == 0,
            "WorkspaceMemberships с общим WorkspaceFiles выполняется без рассинхронизации колонок UNION ALL");
        var memory = await store.WorkspaceItems(new WorkspaceQuery(Section: "memory", Sort: "sourceCreated", Descending: true, Limit: 100), default);
        check(memory.GetProperty("total").GetInt32() == 0,
            "раздел памяти с прежней сортировкой продолжает работать и не требует date-агрегатов чатов");
    }
}
