using System.Text;
using System.Text.Json;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Alexish.Archive;
using Npgsql;

namespace Integration;

internal static class DshReviewChecks
{
    private static void Check(bool value, string name)
    {
        if (!value) throw new Exception("FAILED: " + name);
        Console.WriteLine("PASS " + name);
    }

    private static string Resource(string name)
    {
        using var stream = typeof(PostgresRuntime).Assembly.GetManifestResourceStream("Alexish.Archive." + name)
            ?? throw new InvalidDataException("Schema resource is missing: " + name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static async Task<NpgsqlConnection> AdminConnection(int port, string password, string database)
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = port,
            Database = database,
            Username = "postgres",
            Password = password,
            Timeout = 10,
        };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static IncomingMessage Message(string id, string role, string text, params IncomingAttachment[] attachments)
        => new(id, role, text, null, null, null, attachments.Length > 0 ? [.. attachments] : null);

    private static IncomingMessage MessageRaw(string id, string role, string text, JsonElement? raw)
        => new(id, role, text, raw, null, null, null);

    private static IncomingAttachment Attachment(string id, string name, string mime)
        => new(id, name, mime, null);

    private static IncomingEvent Event(string id, string kind, object payload)
        => new(id, kind, JsonSerializer.SerializeToElement(payload));

    private static JsonElement FindChat(JsonElement[] rows, Guid id)
        => rows.Single(row => row.GetProperty("id").GetGuid() == id);

    public static async Task RunDatabase(string dataRoot, string pgBin, string tempRoot)
    {
        var archiveAssembly = Encoding.UTF8.GetString(File.ReadAllBytes(typeof(PostgresRuntime).Assembly.Location));
        Check(!archiveAssembly.Contains("alexish-local-recovery", StringComparison.Ordinal),
            "PostgreSQL has no loopback trust recovery marker");
        Check(!archiveAssembly.Contains("host postgres postgres 127.0.0.1/32 trust", StringComparison.Ordinal),
            "PostgreSQL has no compiled loopback trust rule");
        var credentialMethods = typeof(PostgresRuntime).GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Where(method => method.Name is "RecoverLocalCredentials" or "ApplyLocalRolePasswords")
            .ToArray();
        Check(credentialMethods.Length == 0, "PostgreSQL exposes no automatic password recovery API");
        var settings = Settings.Load(dataRoot);
        var secrets = settings.Secrets();
        var databaseName = "alexish_dsh_review_" + Guid.NewGuid().ToString("N")[..12];
        var runRoot = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runRoot);
        var pg = new PostgresRuntime(dataRoot, pgBin, settings, secrets);
        var created = false;
        try
        {
            await using (var admin = await AdminConnection(settings.DatabasePort, secrets.Admin, "postgres"))
            {
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
                await create.ExecuteNonQueryAsync();
                created = true;
            }
            var builder = new NpgsqlConnectionStringBuilder
            {
                Host = "127.0.0.1",
                Port = settings.DatabasePort,
                Database = databaseName,
                Username = "postgres",
                Password = secrets.Admin,
                Timeout = 10,
                CommandTimeout = 3600,
            };
            await using (var database = new NpgsqlConnection(builder.ConnectionString))
            {
                await database.OpenAsync();
                await using var transaction = await database.BeginTransactionAsync();
                for (var version = 1; version <= PostgresRuntime.CurrentSchema; version++)
                {
                    var name = version == 1 ? "Schema.sql" : $"Migration{version}.sql";
                    await using var command = new NpgsqlCommand(Resource(name), database, transaction)
                    {
                        CommandTimeout = version >= 24 ? 3600 : 600,
                    };
                    await command.ExecuteNonQueryAsync();
                }
                await transaction.CommitAsync();
            }

            await using (var store = new ArchiveStore(pg, runRoot, databaseName))
            {
                await store.Seed();
                var dsh = Ids.Stable("collection", "DeepSeek Harness");
                var collectorProfile = await store.CreateProfile(
                    new ProfileRequest("DSH review collector", "collector", [], dsh));
                var agentProfile = await store.CreateProfile(
                    new ProfileRequest("DSH review agent writer", "agent", [dsh], dsh));
                var collector = await store.Authenticate(collectorProfile.Token)
                    ?? throw new InvalidOperationException("Collector authentication failed");
                var agent = await store.Authenticate(agentProfile.Token)
                    ?? throw new InvalidOperationException("Agent authentication failed");
                var chatId = Ids.Stable("chat", "DeepSeek Harness", "test-account", "chat-one");
                var userMessageId = Ids.Stable("message", chatId.ToString(), "dsh-message:user-one");
                var initial = new IncomingChat(
                    Source: "DeepSeek Harness",
                    Account: "test-account",
                    Id: "chat-one",
                    Title: "Test",
                    Url: null,
                    Model: "model-a",
                    Messages:
                    [
                        Message("dsh-message:user-one", "user", "First prompt", Attachment("att-one", "image.png", "image/png")),
                        Message("dsh-message:assistant-one", "assistant", "First answer"),
                    ],
                    Events:
                    [
                        Event("dsh-session-header", "dsh:session-header", new { id = "chat-one" }),
                        Event("dsh-event:2", "dsh:tool/call", new { seq = 2, type = "tool/call" }),
                    ],
                    RefreshTitle: true,
                    RefreshModel: true);
                await store.Ingest(collector, dsh, initial);
                using (var bytes = new MemoryStream(Encoding.UTF8.GetBytes("synthetic attachment")))
                await store.PutFile(collector, userMessageId, "att-one", "image.png", "image/png", bytes);
                var headerPayload = JsonSerializer.SerializeToElement(new { id = "chat-one" });
                var toolPayload = JsonSerializer.SerializeToElement(new { seq = 2, type = "tool/call" });
                var expected = SyncDigest.Compute(
                    [
                        ("dsh-message:user-one", SyncDigest.MessageHash("First prompt", null)),
                        ("dsh-message:assistant-one", SyncDigest.MessageHash("First answer", null)),
                    ],
                    [
                        ("dsh-session-header", SyncDigest.EventHash("dsh:session-header", headerPayload)),
                        ("dsh-event:2", SyncDigest.EventHash("dsh:tool/call", toolPayload)),
                    ],
                    [("dsh-message:user-one", "att-one")]);
                var check = await store.SyncCheck(collector, dsh,
                    new SyncCheckRequest("DeepSeek Harness", "test-account", "chat-one", expected,
                        "Test", "model-a", true, true));
                Check(check.ChatExists && check.Matches, "DSH sync checkpoint matches stored history");

                var manifest = await store.SyncManifest(collector, dsh, new SyncManifestRequest(
                    "DeepSeek Harness", "test-account", "chat-one",
                    [
                        new SyncMessageHashes("dsh-message:user-one",
                            [SyncDigest.MessageHash("First prompt", null), "missing-hash"]),
                        new SyncMessageHashes("dsh-message:assistant-one",
                            [SyncDigest.MessageHash("First answer", null)]),
                        new SyncMessageHashes("dsh-message:unknown", ["x"]),
                    ],
                    ["dsh-session-header", "dsh-event:2", "dsh-event:3"],
                    [
                        new SyncAttachmentRequest("dsh-message:user-one", "att-one"),
                        new SyncAttachmentRequest("dsh-message:user-one", "att-missing"),
                    ]));
                Check(manifest.ChatExists &&
                      manifest.Messages.ContainsKey("dsh-message:user-one") &&
                      manifest.Messages.ContainsKey("dsh-message:assistant-one"),
                    "DSH manifest returns receipts for existing messages");
                Check(manifest.MissingMessages.Contains("dsh-message:unknown"),
                    "DSH manifest reports a missing message");
                Check(manifest.MissingHashes.TryGetValue("dsh-message:user-one", out var missingHashes) &&
                      missingHashes.Contains("missing-hash"),
                    "DSH manifest reports a missing message version");
                Check(manifest.MissingEvents.Contains("dsh-event:3"),
                    "DSH manifest reports a missing technical event");
                Check(manifest.MissingAttachments.TryGetValue("dsh-message:user-one", out var missingFiles) &&
                      missingFiles.Contains("att-missing") && !missingFiles.Contains("att-one"),
                    "DSH manifest reports only missing attachment bytes");

                await store.Ingest(agent, dsh, new IncomingChat(
                    Source: "DeepSeek Harness",
                    Account: "test-account",
                    Id: "chat-one",
                    Title: "Agent title",
                    Url: null,
                    Model: "agent-model",
                    Messages: [],
                    RefreshTitle: true,
                    RefreshModel: true));
                var afterAgent = FindChat(await store.Chats(ArchiveStore.Human), chatId);
                Check(afterAgent.GetProperty("title").GetString() == "Test" &&
                      afterAgent.GetProperty("model").GetString() == "model-a",
                    "an agent write profile cannot refresh source metadata");

                await store.Ingest(collector, dsh, new IncomingChat(
                    Source: "ChatGPT",
                    Account: "other-account",
                    Id: "chat-other",
                    Title: "Other source",
                    Url: null,
                    Model: "other-model",
                    Messages: [Message("other-message", "user", "Other text")]));
                var otherId = Ids.Stable("chat", "ChatGPT", "other-account", "chat-other");
                await store.Ingest(collector, dsh, new IncomingChat(
                    Source: "ChatGPT",
                    Account: "other-account",
                    Id: "chat-other",
                    Title: "Changed other source",
                    Url: null,
                    Model: "changed-other-model",
                    Messages: [],
                    RefreshTitle: true,
                    RefreshModel: true));
                var other = FindChat(await store.Chats(ArchiveStore.Human), otherId);
                Check(other.GetProperty("title").GetString() == "Other source" &&
                      other.GetProperty("model").GetString() == "other-model",
                    "metadata refresh is limited to the DeepSeek Harness source");

                await store.Rename(chatId, new EditRequest("Owner title", 0));
                await store.Ingest(collector, dsh, new IncomingChat(
                    Source: "DeepSeek Harness",
                    Account: "test-account",
                    Id: "chat-one",
                    Title: "Source changed",
                    Url: null,
                    Model: "model-b",
                    Messages: [],
                    RefreshTitle: true,
                    RefreshModel: true));
                var owner = FindChat(await store.Chats(ArchiveStore.Human), chatId);
                Check(owner.GetProperty("title").GetString() == "Owner title" &&
                      owner.GetProperty("original_title").GetString() == "Test" &&
                      owner.GetProperty("model").GetString() == "model-b",
                    "source refresh preserves an owner title edit and updates the model");

                await store.Hide(chatId);
                await store.Ingest(collector, dsh, new IncomingChat(
                    Source: "DeepSeek Harness",
                    Account: "test-account",
                    Id: "chat-one",
                    Title: "Source after hide",
                    Url: null,
                    Model: "model-c",
                    Messages: [Message("dsh-message:later", "user", "Later text")],
                    RefreshTitle: true,
                    RefreshModel: true));
                var hidden = FindChat(await store.Chats(ArchiveStore.Human, hidden: true), chatId);
                Check(hidden.GetProperty("hidden").GetBoolean() &&
                      !hidden.GetProperty("model_access").GetBoolean() &&
                      hidden.GetProperty("archived_at").ValueKind != JsonValueKind.Null &&
                      hidden.GetProperty("message_count").GetInt32() == 3,
                    "a hidden chat is not restored and new observations are retained");
                var hiddenDigest = SyncDigest.Compute(
                    [
                        ("dsh-message:user-one", SyncDigest.MessageHash("First prompt", null)),
                        ("dsh-message:assistant-one", SyncDigest.MessageHash("First answer", null)),
                        ("dsh-message:later", SyncDigest.MessageHash("Later text", null)),
                    ],
                    [
                        ("dsh-session-header", SyncDigest.EventHash("dsh:session-header", headerPayload)),
                        ("dsh-event:2", SyncDigest.EventHash("dsh:tool/call", toolPayload)),
                    ],
                    [("dsh-message:user-one", "att-one")]);
                var hiddenCheck = await store.SyncCheck(collector, dsh,
                    new SyncCheckRequest("DeepSeek Harness", "test-account", "chat-one", hiddenDigest,
                        "Source after hide", "model-c", true, true));
                Check(hiddenCheck.ChatExists && hiddenCheck.Matches,
                    "the checkpoint still works for a hidden chat");

                var agentDenied = false;
                try
                {
                    await store.SyncCheck(agent, dsh,
                        new SyncCheckRequest("DeepSeek Harness", "test-account", "chat-one", expected));
                }
                catch (UnauthorizedAccessException)
                {
                    agentDenied = true;
                }
                Check(agentDenied, "an agent profile cannot use the collector checkpoint");

                var contentChatId = Ids.Stable("chat", "DeepSeek Harness", "test-account", "chat-content");
                var rawFirst = JsonSerializer.SerializeToElement(new
                {
                    type = "user/message", seq = 0,
                    data = new { id = "raw-one", role = "user", text = "Stable text", custom = new { value = "first" } },
                });
                var rawSecond = JsonSerializer.SerializeToElement(new
                {
                    type = "user/message", seq = 0,
                    data = new { id = "raw-one", role = "user", text = "Stable text", custom = new { value = "second" } },
                });
                var contentHeaderPayload = JsonSerializer.SerializeToElement(new { id = "chat-content" });
                var contentToolOldPayload = JsonSerializer.SerializeToElement(new
                {
                    seq = 1, type = "tool/call", arguments = "{\"a\":1}",
                });
                var contentToolNewPayload = JsonSerializer.SerializeToElement(new
                {
                    seq = 1, type = "tool/call", arguments = "{\"a\":2}",
                });
                await store.Ingest(collector, dsh, new IncomingChat(
                    Source: "DeepSeek Harness",
                    Account: "test-account",
                    Id: "chat-content",
                    Title: "Content initial",
                    Url: null,
                    Model: "content-model",
                    Messages:
                    [
                        MessageRaw("dsh-message:raw-one", "user", "Stable text", rawFirst),
                        Message("dsh-message:other", "assistant", "Other text"),
                    ],
                    Events:
                    [
                        Event("dsh-session-header", "dsh:session-header", new { id = "chat-content" }),
                        Event("dsh-event:1", "dsh:tool/call", new { seq = 1, type = "tool/call", arguments = "{\"a\":1}" }),
                    ],
                    RefreshTitle: true,
                    RefreshModel: true));
                var rawOldHash = SyncDigest.MessageHash("Stable text", rawFirst);
                var rawNewHash = SyncDigest.MessageHash("Stable text", rawSecond);
                var otherMessageHash = SyncDigest.MessageHash("Other text", null);
                var contentHeaderHash = SyncDigest.EventHash("dsh:session-header", contentHeaderPayload);
                var contentToolOldHash = SyncDigest.EventHash("dsh:tool/call", contentToolOldPayload);
                var contentToolNewHash = SyncDigest.EventHash("dsh:tool/call", contentToolNewPayload);
                Check(rawOldHash != rawNewHash,
                    "a message payload change with the same id and extracted text changes its content hash");
                Check(contentToolOldHash != contentToolNewHash,
                    "an event payload change with the same id changes its content hash");
                var contentDigestOld = SyncDigest.Compute(
                    [
                        ("dsh-message:raw-one", rawOldHash),
                        ("dsh-message:other", otherMessageHash),
                    ],
                    [
                        ("dsh-session-header", contentHeaderHash),
                        ("dsh-event:1", contentToolOldHash),
                    ],
                    []);
                var contentCheck = await store.SyncCheck(collector, dsh,
                    new SyncCheckRequest("DeepSeek Harness", "test-account", "chat-content",
                        contentDigestOld, "Content initial", "content-model", true, true));
                Check(contentCheck.ChatExists && contentCheck.Matches,
                    "DSH sync checkpoint matches the original full message and event payloads");

                var rawManifest = await store.SyncManifest(collector, dsh, new SyncManifestRequest(
                    "DeepSeek Harness", "test-account", "chat-content",
                    [
                        new SyncMessageHashes("dsh-message:raw-one", [rawOldHash, rawNewHash]),
                        new SyncMessageHashes("dsh-message:other", [otherMessageHash]),
                    ],
                    ["dsh-session-header", "dsh-event:1"],
                    [],
                    [
                        new SyncEventHashes("dsh-session-header", [contentHeaderHash]),
                        new SyncEventHashes("dsh-event:1", [contentToolOldHash]),
                    ]));
                Check(rawManifest.ChatExists &&
                      rawManifest.Messages.ContainsKey("dsh-message:raw-one") &&
                      rawManifest.Messages.ContainsKey("dsh-message:other") &&
                      rawManifest.MissingMessages.Length == 0,
                    "the manifest returns receipts for existing messages with changed raw content");
                Check(rawManifest.MissingHashes.TryGetValue("dsh-message:raw-one", out var rawMissing) &&
                      rawMissing.Length == 1 && rawMissing[0] == rawNewHash &&
                      !rawManifest.MissingHashes.ContainsKey("dsh-message:other"),
                    "only the new message version hash is reported missing");
                Check(rawManifest.MissingEvents.Length == 0,
                    "unchanged technical events are not reported missing");

                await store.Ingest(collector, dsh, new IncomingChat(
                    Source: "DeepSeek Harness",
                    Account: "test-account",
                    Id: "chat-content",
                    Title: "Content initial",
                    Url: null,
                    Model: "content-model",
                    Messages: [MessageRaw("dsh-message:raw-one", "user", "Stable text", rawSecond)]));
                var contentDigestWithVariant = SyncDigest.Compute(
                    [
                        ("dsh-message:raw-one", rawOldHash),
                        ("dsh-message:raw-one", rawNewHash),
                        ("dsh-message:other", otherMessageHash),
                    ],
                    [
                        ("dsh-session-header", contentHeaderHash),
                        ("dsh-event:1", contentToolOldHash),
                    ],
                    []);
                var afterRawVersion = await store.SyncCheck(collector, dsh,
                    new SyncCheckRequest("DeepSeek Harness", "test-account", "chat-content",
                        contentDigestWithVariant, "Content initial", "content-model", true, true));
                var afterRawOld = await store.SyncCheck(collector, dsh,
                    new SyncCheckRequest("DeepSeek Harness", "test-account", "chat-content",
                        contentDigestOld, "Content initial", "content-model", true, true));
                Check(afterRawVersion.Matches && !afterRawOld.Matches,
                    "the archive digest includes both original versions after a raw-only message change");
                var rawConverged = await store.SyncManifest(collector, dsh, new SyncManifestRequest(
                    "DeepSeek Harness", "test-account", "chat-content",
                    [
                        new SyncMessageHashes("dsh-message:raw-one", [rawOldHash, rawNewHash]),
                        new SyncMessageHashes("dsh-message:other", [otherMessageHash]),
                    ],
                    [], []));
                Check(!rawConverged.MissingHashes.ContainsKey("dsh-message:raw-one"),
                    "both stored message versions are recognized after selective upload");

                var changedEventManifest = await store.SyncManifest(collector, dsh, new SyncManifestRequest(
                    "DeepSeek Harness", "test-account", "chat-content",
                    [
                        new SyncMessageHashes("dsh-message:raw-one", [rawOldHash, rawNewHash]),
                        new SyncMessageHashes("dsh-message:other", [otherMessageHash]),
                    ],
                    ["dsh-session-header", "dsh-event:1"],
                    [],
                    [
                        new SyncEventHashes("dsh-session-header", [contentHeaderHash]),
                        new SyncEventHashes("dsh-event:1", [contentToolNewHash]),
                    ]));
                Check(changedEventManifest.MissingEvents.SequenceEqual(new[] { "dsh-event:1" }),
                    "only an event whose payload hash changed is reported missing");
                await store.Ingest(collector, dsh, new IncomingChat(
                    Source: "DeepSeek Harness",
                    Account: "test-account",
                    Id: "chat-content",
                    Title: "Content initial",
                    Url: null,
                    Model: "content-model",
                    Messages: [],
                    Events:
                    [
                        Event("dsh-event:1", "dsh:tool/call", new { seq = 1, type = "tool/call", arguments = "{\"a\":2}" }),
                    ]));
                var contentDigestWithEvent = SyncDigest.Compute(
                    [
                        ("dsh-message:raw-one", rawOldHash),
                        ("dsh-message:raw-one", rawNewHash),
                        ("dsh-message:other", otherMessageHash),
                    ],
                    [
                        ("dsh-session-header", contentHeaderHash),
                        ("dsh-event:1", contentToolNewHash),
                    ],
                    []);
                var afterEvent = await store.SyncCheck(collector, dsh,
                    new SyncCheckRequest("DeepSeek Harness", "test-account", "chat-content",
                        contentDigestWithEvent, "Content initial", "content-model", true, true));
                var afterEventOld = await store.SyncCheck(collector, dsh,
                    new SyncCheckRequest("DeepSeek Harness", "test-account", "chat-content",
                        contentDigestWithVariant, "Content initial", "content-model", true, true));
                Check(afterEvent.Matches && !afterEventOld.Matches,
                    "the archive digest reflects the updated original event payload under the same id");
                var contentDetailed = await store.Chat(ArchiveStore.Human, contentChatId)
                    ?? throw new InvalidOperationException("content chat is missing");
                var storedTool = contentDetailed.GetProperty("events").EnumerateArray()
                    .Single(item => item.GetProperty("kind").GetString() == "dsh:tool/call");
                Check(storedTool.GetProperty("payload").GetProperty("arguments").GetString() == "{\"a\":2}",
                    "the public event view follows the latest accepted version while the original stays archived");
                var eventConverged = await store.SyncManifest(collector, dsh, new SyncManifestRequest(
                    "DeepSeek Harness", "test-account", "chat-content",
                    [],
                    ["dsh-event:1"],
                    [],
                    [new SyncEventHashes("dsh-event:1", [contentToolNewHash])]));
                Check(eventConverged.MissingEvents.Length == 0,
                    "the changed event converges after selective upload");

                await store.Ingest(collector, dsh, new IncomingChat(
                    Source: "DeepSeek Harness",
                    Account: "test-account",
                    Id: "chat-content",
                    Title: "Rolled back title",
                    Url: null,
                    Model: "rolled-back-model",
                    Messages: [],
                    RefreshTitle: true,
                    RefreshModel: true));
                var restoredMetadata = await store.SyncCheck(collector, dsh,
                    new SyncCheckRequest("DeepSeek Harness", "test-account", "chat-content",
                        contentDigestWithEvent, "Restored current title", "restored-current-model", true, true));
                var restoredChat = FindChat(await store.Chats(ArchiveStore.Human), contentChatId);
                Check(restoredMetadata.Matches &&
                      restoredChat.GetProperty("title").GetString() == "Restored current title" &&
                      restoredChat.GetProperty("model").GetString() == "restored-current-model",
                    "a matching checkpoint still refreshes a restored chat title and model");

                var webBuilder = WebApplication.CreateBuilder(new WebApplicationOptions
                {
                    Args = [],
                    ApplicationName = typeof(ArchiveStore).Assembly.GetName().Name,
                });
                webBuilder.Logging.ClearProviders();
                webBuilder.WebHost.UseUrls("http://127.0.0.1:0");
                await using var app = webBuilder.Build();
                app.Use(async (context, next) =>
                {
                    var header = context.Request.Headers.Authorization.ToString();
                    var token = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header[7..] : null;
                    var access = token is null ? null : await store.Authenticate(token);
                    if (access is null)
                    {
                        context.Response.StatusCode = 401;
                        return;
                    }
                    context.Items["access"] = access;
                    await next();
                });
                app.MapPost("/api/collector/check/{collection:guid}", async (HttpContext context, Guid collection,
                    SyncCheckRequest value) =>
                {
                    try
                    {
                        var result = await store.SyncCheck((Access)context.Items["access"]!, collection, value);
                        return Results.Json(new { chatExists = result.ChatExists, matches = result.Matches, chatId = result.ChatId });
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return Results.Json(new { error = "collector_write_required" }, statusCode: 403);
                    }
                });
                app.MapPost("/api/collector/manifest/{collection:guid}", async (HttpContext context, Guid collection,
                    SyncManifestRequest value) =>
                {
                    try
                    {
                        var result = await store.SyncManifest((Access)context.Items["access"]!, collection, value);
                        return Results.Json(new
                        {
                            chatExists = result.ChatExists,
                            chatId = result.ChatId,
                            messages = result.Messages,
                            missingMessages = result.MissingMessages,
                            missingHashes = result.MissingHashes,
                            missingEvents = result.MissingEvents,
                            missingAttachments = result.MissingAttachments,
                        });
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return Results.Json(new { error = "collector_write_required" }, statusCode: 403);
                    }
                });
                await app.StartAsync();
                using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
                http.DefaultRequestHeaders.Authorization =
                    new AuthenticationHeaderValue("Bearer", collectorProfile.Token);
                var httpCheck = await http.PostAsJsonAsync($"/api/collector/check/{dsh}",
                    new SyncCheckRequest("DeepSeek Harness", "test-account", "chat-one", hiddenDigest,
                        "Source after hide", "model-c", true, true));
                var httpCheckJson = await httpCheck.Content.ReadFromJsonAsync<JsonElement>();
                Check(httpCheck.IsSuccessStatusCode &&
                      httpCheckJson.GetProperty("chatExists").GetBoolean() &&
                      httpCheckJson.GetProperty("matches").GetBoolean(),
                    "HTTP checkpoint route returns the expected JSON");
                var httpManifest = await http.PostAsJsonAsync($"/api/collector/manifest/{dsh}",
                    new SyncManifestRequest("DeepSeek Harness", "test-account", "chat-one",
                        [new SyncMessageHashes("dsh-message:later", [SyncDigest.TextHash("Later text")])],
                        ["dsh-session-header", "dsh-event:2", "dsh-event:3"],
                        [new SyncAttachmentRequest("dsh-message:user-one", "att-one")]));
                var httpManifestJson = await httpManifest.Content.ReadFromJsonAsync<JsonElement>();
                Check(httpManifest.IsSuccessStatusCode &&
                      httpManifestJson.GetProperty("chatExists").GetBoolean() &&
                      httpManifestJson.GetProperty("messages").TryGetProperty("dsh-message:later", out _) &&
                      httpManifestJson.GetProperty("missingEvents").EnumerateArray()
                          .Any(item => item.GetString() == "dsh-event:3"),
                    "HTTP manifest route returns receipts and missing events");
                await app.StopAsync();
            }
        }
        finally
        {
            if (created)
            {
                try
                {
                    await using var admin = await AdminConnection(settings.DatabasePort, secrets.Admin, "postgres");
                    await using var drop = new NpgsqlCommand(
                        $"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)", admin);
                    await drop.ExecuteNonQueryAsync();
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine("Could not drop review database: " + error.GetType().Name);
                }
            }
            try { Directory.Delete(runRoot, recursive: true); } catch { }
        }
    }

    public static Task RunProviderChecks(string dataRoot, string pgBin, string tempRoot)
        => WithFreshDatabase(dataRoot, pgBin, tempRoot,
            async (store, root) => await ProviderChecks.Run(store, root, Check));

    public static Task RunImportChecks(string dataRoot, string pgBin, string tempRoot)
        => WithFreshDatabase(dataRoot, pgBin, tempRoot,
            async (store, root) => await ImportChecks.Run(store, root, Check));

    private static async Task WithFreshDatabase(string dataRoot, string pgBin, string tempRoot,
        Func<ArchiveStore, string, Task> run)
    {
        var settings = Settings.Load(dataRoot);
        var secrets = settings.Secrets();
        var databaseName = "alexish_review_" + Guid.NewGuid().ToString("N")[..12];
        var runRoot = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runRoot);
        var pg = new PostgresRuntime(dataRoot, pgBin, settings, secrets);
        var created = false;
        try
        {
            await using (var admin = await AdminConnection(settings.DatabasePort, secrets.Admin, "postgres"))
            {
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
                await create.ExecuteNonQueryAsync();
                created = true;
            }
            var builder = new NpgsqlConnectionStringBuilder
            {
                Host = "127.0.0.1",
                Port = settings.DatabasePort,
                Database = databaseName,
                Username = "postgres",
                Password = secrets.Admin,
                Timeout = 10,
                CommandTimeout = 3600,
            };
            await using (var database = new NpgsqlConnection(builder.ConnectionString))
            {
                await database.OpenAsync();
                await using var transaction = await database.BeginTransactionAsync();
                for (var version = 1; version <= PostgresRuntime.CurrentSchema; version++)
                {
                    var name = version == 1 ? "Schema.sql" : $"Migration{version}.sql";
                    await using var command = new NpgsqlCommand(Resource(name), database, transaction)
                    {
                        CommandTimeout = version >= 24 ? 3600 : 600,
                    };
                    await command.ExecuteNonQueryAsync();
                }
                await transaction.CommitAsync();
            }
            await using (var store = new ArchiveStore(pg, runRoot, databaseName))
            {
                await store.Seed();
                await run(store, runRoot);
            }
        }
        finally
        {
            if (created)
            {
                try
                {
                    await using var admin = await AdminConnection(settings.DatabasePort, secrets.Admin, "postgres");
                    await using var drop = new NpgsqlCommand(
                        $"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)", admin);
                    await drop.ExecuteNonQueryAsync();
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine("Could not drop review database: " + error.GetType().Name);
                }
            }
            try { Directory.Delete(runRoot, recursive: true); } catch { }
        }
    }
}
