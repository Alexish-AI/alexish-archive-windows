using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Alexish.Archive;

namespace Integration;

/// <summary>
/// Requirement 21: source dates, linked-message dates, export dates and
/// archive dates are stored and reported separately.
/// Root registration (tests/Integration/Program.cs), after the store is seeded:
///   if(args.Contains("--date-metadata-checks"))
///   {
///       await DateMetadataChecks.Run(store, root, Assert);
///       Console.WriteLine($"ALL {passed.Count} CHECKS PASSED");
///       return;
///   }
/// Registration of Migration31 in Archive.csproj/PostgresRuntime is done by root.
/// </summary>
internal static class DateMetadataChecks
{
    private static byte[] Zip(params (string Name, byte[] Bytes)[] files)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            foreach (var file in files)
            {
                var entry = archive.CreateEntry(file.Name);
                using var output = entry.Open();
                output.Write(file.Bytes);
            }
        return buffer.ToArray();
    }

    private static DateTimeOffset At(int seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds);

    internal static async Task Run(ArchiveStore store, string root, Action<bool, string> check)
    {
        var human = ArchiveStore.Human;
        var service = new ImportService(store, new Health());
        async Task<Guid> Queue(byte[] bytes, string account, string source = "ChatGPT")
        {
            var file = await store.PutSourceFile(source, account, "export.zip", "application/zip", new MemoryStream(bytes));
            return await store.QueueImport(file, source, account);
        }
        async Task<ImportService.ImportProgress> Import(byte[] bytes, string account, string source = "ChatGPT")
        {
            var job = await Queue(bytes, account, source);
            return await service.Process(job, default) ?? throw new Exception("Import failed");
        }
        async Task<DateTime?> Time(string sql, params object[] args)
        {
            await using var db = await store.Open(human);
            var value = await db.Scalar<object?>(sql, args);
            return value is null or DBNull ? null : (DateTime)value;
        }

        const string account = "date-metadata";
        var chatId = Ids.Stable("chat", "ChatGPT", account, "dates-chat");
        var messageId = Ids.Stable("message", chatId.ToString(), "m1");
        var attachmentId = Ids.Stable("attachment", messageId.ToString(), "file-dates", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("attachment body"))));

        static byte[] Conversation(int chatCreate, int chatUpdate, int messageCreate, int messageUpdate, string? exportDate, string text) =>
            JsonSerializer.SerializeToUtf8Bytes(new[]
            {
                new
                {
                    id = "dates-chat", title = "Date fixture", create_time = chatCreate, update_time = chatUpdate,
                    exported_at = exportDate,
                    mapping = new Dictionary<string, object>
                    {
                        ["node"] = new
                        {
                            parent = (string?)null,
                            message = new
                            {
                                id = "m1", author = new { role = "user" }, content = new { parts = new[] { text } },
                                create_time = messageCreate, update_time = messageUpdate,
                                attachments = new[]
                                {
                                    new
                                    {
                                        file_id = "file-dates", file_name = "note.txt",
                                        created_at = "2024-01-02T03:04:05Z", updated_at = "2024-02-03T04:05:06Z"
                                    }
                                }
                            }
                        }
                    }
                }
            });

        var body = Encoding.UTF8.GetBytes("attachment body");
        var first = await Import(Zip(
            ("conversations.json", Conversation(1000, 2000, 1100, 1500, "2024-03-01T00:00:00Z", "first")),
            ("file-dates.dat", body)), account);
        check(first.Added >= 1, "date fixture imported");

        var chatCreated = await Time("SELECT source_created_at FROM archive.chats WHERE id=$1", chatId);
        var chatUpdated = await Time("SELECT source_updated_at FROM archive.chats WHERE id=$1", chatId);
        var chatArchiveAdded = await Time("SELECT archive_added_at FROM archive.chats WHERE id=$1", chatId);
        var chatExported = await Time("SELECT exported_at FROM archive.chats WHERE id=$1", chatId);
        var chatLegacyModified = await Time("SELECT archive_modified_at FROM archive.chats WHERE id=$1", chatId);
        check(chatCreated == At(1000).UtcDateTime, "chat own source_created_at comes from create_time");
        check(chatUpdated == At(2000).UtcDateTime, "chat own source_updated_at comes from update_time");
        check(chatExported == DateTimeOffset.Parse("2024-03-01T00:00:00Z").UtcDateTime, "chat exported_at comes from the export metadata");
        check(chatArchiveAdded is not null && chatArchiveAdded != At(1000).UtcDateTime && chatArchiveAdded != At(2000).UtcDateTime,
            "chat archive_added_at is the archive receipt time, not a source date");
        check(chatLegacyModified is null, "a chat that was never changed inside the archive has no archive_modified_at");

        var messageCreated = await Time("SELECT source_created_at FROM archive.messages WHERE id=$1", messageId);
        var messageUpdated = await Time("SELECT source_updated_at FROM archive.messages WHERE id=$1", messageId);
        var messageAdded = await Time("SELECT archive_added_at FROM archive.messages WHERE id=$1", messageId);
        var messageExported = await Time("SELECT exported_at FROM archive.messages WHERE id=$1", messageId);
        check(messageCreated == At(1100).UtcDateTime, "message own source_created_at comes from create_time");
        check(messageUpdated == At(1500).UtcDateTime, "message own source_updated_at comes from update_time");
        check(messageExported == DateTimeOffset.Parse("2024-03-01T00:00:00Z").UtcDateTime, "message exported_at is stored separately");
        check(messageAdded is not null && messageAdded != At(1100).UtcDateTime, "message archive_added_at stays the archive receipt time");

        var attachmentOwnCreated = await Time("SELECT source_created_at FROM archive.attachments WHERE message_id=$1", messageId);
        var attachmentOwnUpdated = await Time("SELECT source_updated_at FROM archive.attachments WHERE message_id=$1", messageId);
        var attachmentLinked = await Time("SELECT linked_message_time FROM archive.attachments WHERE message_id=$1", messageId);
        var attachmentSourceTime = await Time("SELECT source_time FROM archive.attachments WHERE message_id=$1", messageId);
        var attachmentExported = await Time("SELECT exported_at FROM archive.attachments WHERE message_id=$1", messageId);
        var attachmentAdded = await Time("SELECT archive_added_at FROM archive.attachments WHERE message_id=$1", messageId);
        check(attachmentOwnCreated == DateTimeOffset.Parse("2024-01-02T03:04:05Z").UtcDateTime, "attachment own source_created_at comes from its own metadata");
        check(attachmentOwnUpdated == DateTimeOffset.Parse("2024-02-03T04:05:06Z").UtcDateTime, "attachment own source_updated_at comes from its own metadata");
        check(attachmentLinked == At(1100).UtcDateTime, "parent message date is stored only as linked_message_time");
        check(attachmentSourceTime is null, "attachments.source_time is not filled from the parent message");
        check(attachmentExported == DateTimeOffset.Parse("2024-03-01T00:00:00Z").UtcDateTime, "attachment exported_at is stored separately");
        check(attachmentAdded is not null && attachmentAdded != At(1100).UtcDateTime, "attachment archive_added_at is the archive receipt time");

        // Re-import fills/advances source metadata without touching archive dates.
        var second = await Import(Zip(
            ("conversations.json", Conversation(1000, 3000, 1100, 2500, "2024-03-01T00:00:00Z", "first")),
            ("file-dates.dat", body)), account);
        check(second.Skipped >= 1 || second.Updated >= 1, "re-import of the same fixture is processed");
        check(await Time("SELECT source_updated_at FROM archive.chats WHERE id=$1", chatId) == At(3000).UtcDateTime,
            "re-import updates chat source_updated_at");
        check(await Time("SELECT archive_added_at FROM archive.chats WHERE id=$1", chatId) == chatArchiveAdded,
            "re-import preserves chat archive_added_at");
        check(await Time("SELECT source_created_at FROM archive.chats WHERE id=$1", chatId) == At(1000).UtcDateTime,
            "re-import preserves chat source_created_at");
        check(await Time("SELECT source_updated_at FROM archive.messages WHERE id=$1", messageId) == At(2500).UtcDateTime,
            "re-import updates message source_updated_at");
        check(await Time("SELECT archive_added_at FROM archive.messages WHERE id=$1", messageId) == messageAdded,
            "re-import preserves message archive_added_at");

        // Unknown source dates stay NULL; they are not replaced with now or the message date.
        var unknownAccount = "date-metadata-unknown";
        var unknownChat = Ids.Stable("chat", "ChatGPT", unknownAccount, "unknown-chat");
        var unknownMessage = Ids.Stable("message", unknownChat.ToString(), "u1");
        var unknown = JsonSerializer.SerializeToUtf8Bytes(new[]
        {
            new
            {
                id = "unknown-chat", title = "Unknown dates",
                mapping = new Dictionary<string, object>
                {
                    ["node"] = new
                    {
                        parent = (string?)null,
                        message = new { id = "u1", author = new { role = "user" }, content = new { parts = new[] { "no dates" } } }
                    }
                }
            }
        });
        await Import(unknown, unknownAccount);
        check(await Time("SELECT source_created_at FROM archive.chats WHERE id=$1", unknownChat) is null, "unknown chat creation date stays NULL");
        check(await Time("SELECT source_updated_at FROM archive.chats WHERE id=$1", unknownChat) is null, "unknown chat update date stays NULL (no last-message proxy)");
        check(await Time("SELECT exported_at FROM archive.chats WHERE id=$1", unknownChat) is null, "missing export date stays NULL");
        check(await Time("SELECT source_created_at FROM archive.messages WHERE id=$1", unknownMessage) is null, "unknown message creation date stays NULL");
        check(await Time("SELECT source_updated_at FROM archive.messages WHERE id=$1", unknownMessage) is null, "unknown message update date stays NULL");
        check(await Time("SELECT archive_added_at FROM archive.chats WHERE id=$1", unknownChat) is not null, "archive_added_at is still recorded for an undated chat");

        // Workspace list: separate names, NULL sorts last in both directions, source filters do not match NULL.
        var sortedDesc = await store.WorkspaceItems(new WorkspaceQuery(Section: "chats", Sort: "sourceCreated", Descending: true, Limit: 100), default);
        var sortedAsc = await store.WorkspaceItems(new WorkspaceQuery(Section: "chats", Sort: "sourceCreated", Descending: false, Limit: 100), default);
        int Position(JsonElement list, Guid id)
        {
            var index = 0;
            foreach (var item in list.GetProperty("items").EnumerateArray())
            {
                if (item.GetProperty("id").GetGuid() == id) return index;
                index++;
            }
            return -1;
        }
        var descKnown = Position(sortedDesc, chatId);
        var descUnknown = Position(sortedDesc, unknownChat);
        var ascKnown = Position(sortedAsc, chatId);
        var ascUnknown = Position(sortedAsc, unknownChat);
        check(descKnown >= 0 && descUnknown >= 0 && descKnown < descUnknown, "descending source date sort puts unknown date last");
        check(ascKnown >= 0 && ascUnknown >= 0 && ascKnown < ascUnknown, "ascending source date sort puts unknown date last");
        var filtered = await store.WorkspaceItems(new WorkspaceQuery(Section: "chats", Sort: "sourceCreated", Descending: true, Limit: 100,
            SourceCreatedFrom: At(500)), default);
        check(Position(filtered, chatId) >= 0 && Position(filtered, unknownChat) < 0, "source creation filter matches known dates and not NULL dates");
        var items = sortedDesc.GetProperty("items").EnumerateArray().Where(item => item.TryGetProperty("id", out var id) && id.GetGuid() == chatId).ToArray();
        check(items.Length == 1 && items[0].TryGetProperty("sourceCreatedAt", out var sc) && sc.ValueKind == JsonValueKind.String &&
            items[0].TryGetProperty("archiveAddedAt", out var aa) && aa.ValueKind == JsonValueKind.String &&
            items[0].TryGetProperty("sourceUpdatedAt", out _) && items[0].TryGetProperty("exportedAt", out _) &&
            items[0].GetProperty("sourceCreatedAt").GetDateTimeOffset() == At(1000), "API exposes separate sourceCreatedAt/sourceUpdatedAt/exportedAt/archiveAddedAt/archiveModifiedAt names");
        var unknownItem = sortedDesc.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == unknownChat);
        check(unknownItem.GetProperty("sourceCreatedAt").ValueKind == JsonValueKind.Null && unknownItem.GetProperty("sourceUpdatedAt").ValueKind == JsonValueKind.Null &&
            unknownItem.GetProperty("exportedAt").ValueKind == JsonValueKind.Null, "API reports unknown dates as null");

        // Memory records keep explicit source/archive dates too.
        var collection = Ids.Stable("collection", "ChatGPT");
        var memoryId = Ids.Stable("profile", "ChatGPT", account, "date-memory");
        var memoryCreated = At(1200).UtcDateTime;
        var memoryUpdated = At(2200).UtcDateTime;
        await store.IngestProfile(human, collection, new IncomingProfile("ChatGPT", account, "date-memory", "memory", "memory fixture",
            JsonSerializer.SerializeToElement(new { text = "memory fixture" }), CreatedAt: At(1200), UpdatedAt: At(2200), ExportedAt: At(4000)));
        check(await Time("SELECT source_created_at FROM archive.profile_records WHERE id=$1", memoryId) == memoryCreated, "memory own source_created_at is stored");
        check(await Time("SELECT source_updated_at FROM archive.profile_records WHERE id=$1", memoryId) == memoryUpdated, "memory own source_updated_at is stored");
        check(await Time("SELECT exported_at FROM archive.profile_records WHERE id=$1", memoryId) == At(4000).UtcDateTime, "memory exported_at is stored separately");
        check(await Time("SELECT archive_added_at FROM archive.profile_records WHERE id=$1", memoryId) is not null, "memory archive_added_at is the receipt time");
        check(await Time("SELECT archive_modified_at FROM archive.profile_records WHERE id=$1", memoryId) is null, "untouched memory has no archive_modified_at");
        var unknownMemory = Ids.Stable("profile", "ChatGPT", account, "date-memory-unknown");
        await store.IngestProfile(human, collection, new IncomingProfile("ChatGPT", account, "date-memory-unknown", "memory", "undated",
            JsonSerializer.SerializeToElement(new { text = "undated" })));
        check(await Time("SELECT source_created_at FROM archive.profile_records WHERE id=$1", unknownMemory) is null &&
            await Time("SELECT source_updated_at FROM archive.profile_records WHERE id=$1", unknownMemory) is null,
            "memory without source dates keeps them NULL");

        // Events: own time goes to source_created_at, archive receipt stays separate.
        var eventChatId = await store.Ingest(human, collection, new IncomingChat("ChatGPT", account, "event-chat", "Events", null, null, [],
            [new IncomingEvent("e1", "tool", JsonSerializer.SerializeToElement(new { type = "tool" }), At(1300))]));
        var eventId = Ids.Stable("event", eventChatId.ToString(), "e1");
        check(await Time("SELECT source_created_at FROM archive.events WHERE id=$1", eventId) == At(1300).UtcDateTime, "event source_created_at is stored");
        check(await Time("SELECT archive_added_at FROM archive.events WHERE id=$1", eventId) is not null, "event archive_added_at is stored");
        check(await Time("SELECT exported_at FROM archive.events WHERE id=$1", eventId) is null, "event without export metadata keeps exported_at NULL");
    }
}
