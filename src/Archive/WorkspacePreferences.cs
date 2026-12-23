using System.Text.Json;
using System.Text.Json.Nodes;

namespace Alexish.Archive;

public sealed class WorkspacePreferences(string root)
{
    private const string ChatCategoryNames = "chat.categoryNames";
    private const string JournalSettings = "settings.journal";
    private const int CategoryNameLimit = 80;
    private static readonly HashSet<string> Keys =
    [
        "general", "search.presets", "search.filterGroups", "chat.presentation", "chat.positions", ChatCategoryNames,
        "search.layout", "search.list", "chats.layout", "chats.list",
        "projects.layout", "projects.list", "project-items.list", "project-picker.list", "project-destination.list",
        "library.layout", "library.list", "library-picker.list", "memory.layout", "memory.list",
        "archive.layout", "archive.list", JournalSettings, "viewer.zoom"
    ];
    private const string ChatList = "chats.list";
    private const string ChatDateFormatVersion = "chatDateVersion";
    private const int CurrentChatDateFormatVersion = 2;
    private const int JournalMinWidth = 280;
    private const int JournalMaxWidth = 2000;
    private readonly string path = Path.Combine(root, "workspace-ui.json");
    private readonly SemaphoreSlim gate = new(1,1);
    internal string FilePath => path;

    public async Task<Dictionary<string, JsonElement>> Read()
    {
        await gate.WaitAsync();
        try
        {
            var values = ReadCurrent();
            if (MigrateChatDateFormat(values)) WriteCurrent(values);
            return values;
        }
        finally { gate.Release(); }
    }

    private Dictionary<string, JsonElement> ReadCurrent()
    {
        try
        {
            var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
                File.ReadAllText(path), Settings.Json) ?? [];
            var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var item in values)
            {
                if (!Keys.Contains(item.Key) || item.Value.ValueKind != JsonValueKind.Object) continue;
                if (item.Key == ChatCategoryNames)
                    result[item.Key] = JsonSerializer.SerializeToElement(NormalizeCategoryNames(item.Value, strict: false));
                else if (item.Key == JournalSettings)
                {
                    // Older or damaged files may contain an invalid journal layout.
                    // Ignore it on read so the client falls back to its defaults.
                    if (TryNormalizeJournal(item.Value, out var journal)) result[item.Key] = journal;
                }
                else result[item.Key] = item.Value;
            }
            return result;
        }
        catch (FileNotFoundException) { return []; }
        catch (JsonException) { return []; }
    }

    public async Task Update(string key, JsonElement value)
    {
        value = Normalize(key,value);
        await gate.WaitAsync();
        try
        {
            var all = ReadCurrent();
            MigrateChatDateFormat(all);
            all[key] = value;
            WriteCurrent(all);
        }
        finally { gate.Release(); }
    }

    private static JsonElement Normalize(string key, JsonElement value)
    {
        if (!Keys.Contains(key) || value.ValueKind != JsonValueKind.Object || value.GetRawText().Length > 64*1024)
            throw new ArgumentException("Неверные настройки отображения.");
        if (key == ChatCategoryNames)
            value = JsonSerializer.SerializeToElement(NormalizeCategoryNames(value, strict: true));
        if (key == ChatList)
        {
            if (value.ValueKind != JsonValueKind.Object) throw new ArgumentException("Неверные настройки отображения.");
            var chatList = JsonNode.Parse(value.GetRawText())!.AsObject();
            chatList[ChatDateFormatVersion] = CurrentChatDateFormatVersion;
            value = JsonSerializer.SerializeToElement(chatList);
        }
        if (key == "viewer.zoom")
        {
            static int Percent(JsonElement source, string name)
            {
                return source.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number &&
                    property.TryGetInt32(out var value) && value is >= 70 and <= 200 && value % 10 == 0 ? value : 100;
            }
            value = JsonSerializer.SerializeToElement(new { chat = Percent(value, "chat"), document = Percent(value, "document") });
        }
        if (key == JournalSettings)
        {
            if (!TryNormalizeJournal(value, out var journal))
                throw new ArgumentException("Настройки журнала должны содержать ширину от 280 до 2000 и признак сворачивания.");
            value = journal;
        }
        if (key == "general")
        {
            var allowed = new HashSet<string>(StringComparer.Ordinal)
                { "start","theme","font","fontSize","density","chatFontSize","documentFontSize","codeFont" };
            value = JsonSerializer.SerializeToElement(value.EnumerateObject().Where(item => allowed.Contains(item.Name))
                .ToDictionary(item => item.Name,item => item.Value));
        }
        if (key == "chat.presentation")
            value = JsonSerializer.SerializeToElement(value.EnumerateObject()
                .Where(item => item.Name == "mode" && item.Value.ValueKind == JsonValueKind.String &&
                    item.Value.GetString() is "original" or "universal" or "technical" ||
                    item.Name is "original" or "universal" or "technical" && item.Value.ValueKind == JsonValueKind.Object)
                .ToDictionary(item => item.Name,item => item.Name == "mode" ? item.Value :
                    JsonSerializer.SerializeToElement(item.Value.EnumerateObject()
                        .Where(option => option.Name is "date" or "time" or "provider" or "model" or "avatars" or "system" or "instructions"
                            or "reasoning" or "calls" or "arguments" or "results" or "events" or "tokens" or "cost" or "ids"
                            or "originals" or "history" or "edits" or "metadata" && option.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        .ToDictionary(option => option.Name,option => option.Value))));
        if (key == "search.filterGroups")
            value = JsonSerializer.SerializeToElement(value.EnumerateObject()
                .Where(item => item.Name is "types" or "format" or "size" or "added" or "changed" or "models" or "sources" or "projects" or "archive" or "presets"
                    && item.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                .ToDictionary(item => item.Name, item => item.Value));
        if (key == "chat.positions")
            value = JsonSerializer.SerializeToElement(value.EnumerateObject().Take(250)
                .Where(item => Guid.TryParseExact(item.Name,"D",out _) && item.Value.ValueKind == JsonValueKind.Object &&
                    item.Value.TryGetProperty("id",out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out _))
                .ToDictionary(item => item.Name,item => new
                {
                    id=item.Value.GetProperty("id").GetGuid(),
                    offset=item.Value.TryGetProperty("offset",out var delta) && delta.ValueKind==JsonValueKind.Number &&
                        delta.TryGetInt32(out var pixels) ? Math.Clamp(pixels,0,500000) : 0,
                    branch=item.Value.TryGetProperty("branch",out var branch) && branch.ValueKind==JsonValueKind.String &&
                        branch.GetString() is { Length: <= 120 } leaf ? leaf : null
                }));

        return value;
    }

    // Before 0.8.2 the untouched chat list default was "changed" (archive
    // modification date) with sort=date and descending order. Keep an explicit
    // choice made after this migration: the version marker is written once and
    // is carried by the client with subsequent saves.
    private static bool MigrateChatDateFormat(Dictionary<string, JsonElement> values)
    {
        if (!values.TryGetValue(ChatList, out var current) || current.ValueKind != JsonValueKind.Object) return false;
        if (current.TryGetProperty(ChatDateFormatVersion, out var version) && version.ValueKind == JsonValueKind.Number &&
            version.TryGetInt32(out var number) && number >= CurrentChatDateFormatVersion) return false;
        var chatList = JsonNode.Parse(current.GetRawText())!.AsObject();
        var oldDefault = true;
        if (chatList.TryGetPropertyValue("chatDate", out var chatDate) &&
            (!(chatDate is JsonValue chatDateValue) || !chatDateValue.TryGetValue<string>(out var selected) || selected != "changed"))
            oldDefault = false;
        if (chatList.TryGetPropertyValue("sort", out var sort) &&
            (!(sort is JsonValue sortValue) || !sortValue.TryGetValue<string>(out var order) || order != "date"))
            oldDefault = false;
        if (chatList.TryGetPropertyValue("desc", out var desc) &&
            (!(desc is JsonValue descValue) || !descValue.TryGetValue<bool>(out var descending) || !descending))
            oldDefault = false;
        if (oldDefault) chatList["chatDate"] = "lastMessage";
        chatList[ChatDateFormatVersion] = CurrentChatDateFormatVersion;
        values[ChatList] = JsonSerializer.SerializeToElement(chatList);
        return true;
    }

    private void WriteCurrent(Dictionary<string, JsonElement> all)
    {
        GuardedFiles.WriteAllTextAtomic(path,JsonSerializer.Serialize(all, Settings.Json),"запись настроек отображения");
    }

    internal async Task<PreferencesTransaction> BeginTransactionAsync()
    {
        await gate.WaitAsync();
        try
        {
            var values = ReadCurrent();
            if (MigrateChatDateFormat(values)) WriteCurrent(values);
            return new(this, values);
        }
        catch { gate.Release(); throw; }
    }

    internal sealed class PreferencesTransaction:IDisposable
    {
        private readonly WorkspacePreferences owner;
        private readonly Dictionary<string,JsonElement> values;
        internal PreferencesTransaction(WorkspacePreferences owner,Dictionary<string,JsonElement> values)
        {this.owner=owner;this.values=values;}
        internal Dictionary<string,JsonElement> Values => values;
        internal void Set(string key,JsonElement value) => values[key]=Normalize(key,value);
        internal string Serialize() => JsonSerializer.Serialize(values,Settings.Json);
        public void Dispose() => owner.gate.Release();
    }

    private static Dictionary<string, string> NormalizeCategoryNames(JsonElement value, bool strict)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var category in value.EnumerateObject())
        {
            var name = category.Value.ValueKind == JsonValueKind.String ? category.Value.GetString()?.Trim() : null;
            if (ArchiveStore.ChatCategories.Contains(category.Name) && name is { Length: > 0 and <= CategoryNameLimit }
                && !name.Any(char.IsControl) && names.TryAdd(category.Name, name))
                continue;
            if (strict)
                throw new ArgumentException("Название категории должно содержать от 1 до 80 символов в одну строку.");
        }
        return names;
    }

    // The journal panel stores exactly its two layout values. Width is an integer
    // number of pixels in the supported range; collapsed is a JSON boolean.
    private static bool TryNormalizeJournal(JsonElement value, out JsonElement normalized)
    {
        normalized = default;
        if (value.ValueKind != JsonValueKind.Object) return false;
        if (!value.TryGetProperty("width", out var width) || width.ValueKind != JsonValueKind.Number ||
            !width.TryGetInt32(out var pixels) || pixels < JournalMinWidth || pixels > JournalMaxWidth) return false;
        if (!value.TryGetProperty("collapsed", out var collapsed) ||
            collapsed.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
        normalized = JsonSerializer.SerializeToElement(new { width = pixels, collapsed = collapsed.GetBoolean() });
        return true;
    }
}
