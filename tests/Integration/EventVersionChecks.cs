using System.Globalization;
using System.Text.Json;
using Alexish.Archive;
using Npgsql;

namespace Integration;

/// <summary>
/// Regression checks for section 2 of the release acceptance: DSH technical
/// events are immutable originals with append-only revisions, and every read,
/// search and sync path follows the current accepted version.
///
/// Root registration (tests/Integration/Program.cs):
///   if(args.Contains("--event-version-db"))
///   {
///       var at=Array.IndexOf(args,"--event-version-db");
///       if(at+3>=args.Length)throw new ArgumentException(
///           "Usage: --event-version-db &lt;dataRoot&gt; &lt;pgBin&gt; &lt;tempRoot&gt;");
///       await EventVersionChecks.RunDatabase(args[at+1],args[at+2],args[at+3]);
///       return;
///   }
/// The run uses a new temporary database in the configured local PostgreSQL
/// instance and drops it afterwards; it never opens the working archive.
/// </summary>
internal static class EventVersionChecks
{
    private const string Source = "DeepSeek Harness";
    private const string Account = "event-version-account";
    private const string ExternalChat = "event-version-chat";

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

    private static DateTimeOffset Stamp(string value)
        => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private static IncomingChat Chat(params IncomingEvent[] events)
        => new(Source, Account, ExternalChat, "Event version checks", null, null, [], events.ToList());

    private static string Arguments(JsonElement payload)
        => payload.GetProperty("arguments").GetString() ?? "";

    private static async Task<bool> RpcDenied(ArchiveStore store, Access access, Guid eventId, Guid chatId,
        string kind, JsonElement payload, DateTimeOffset? time)
    {
        try
        {
            await using var s = await store.Open(access);
            await s.Scalar<int>(
                "SELECT archive.record_event_version($1::uuid,$2::uuid,$3::text,$4::jsonb,$5::timestamptz)",
                eventId, chatId, kind, payload.GetRawText(), time?.ToUniversalTime());
            return false;
        }
        catch (PostgresException error) when (error.SqlState == "42501")
        {
            return true;
        }
    }

    private static async Task<bool> InsertEvent(ArchiveStore store, Access access, Guid eventId, Guid chatId,
        string kind, string payload, DateTimeOffset time)
    {
        try
        {
            await using var s = await store.Open(access);
            await s.Exec("""
                INSERT INTO archive.events(id,chat_id,kind,payload,position,source_time)
                VALUES($1,$2,$3,$4::jsonb,1,$5)
                """, eventId, chatId, kind, payload, time.ToUniversalTime());
            await s.Commit();
            return true;
        }
        catch (PostgresException error) when (error.SqlState == "42501")
        {
            return false;
        }
    }

    public static async Task RunDatabase(string dataRoot, string pgBin, string tempRoot)
    {
        Directory.CreateDirectory(dataRoot);
        var settings = Settings.Load(dataRoot);
        var runRoot = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runRoot);
        await using var pg = new PostgresRuntime(dataRoot, pgBin, settings, settings.Secrets());
        try
        {
            await pg.Start();
            Check(PostgresRuntime.CurrentSchema >= 30, "event-version checks run with schema 30 or newer");
            await using var store = new ArchiveStore(pg, dataRoot);
            await store.Seed();
            await RunChecks(store);
        }
        finally
        {
            try { Directory.Delete(runRoot, recursive: true); } catch { }
        }
    }

    private static async Task RunChecks(ArchiveStore store)
    {
        var dsh = Ids.Stable("collection", Source);
        var otherCollection = Ids.Stable("collection", "ChatGPT");
        var collectorProfile = await store.CreateProfile(
            new ProfileRequest("Event version collector", "collector", [], dsh));
        var collector = await store.Authenticate(collectorProfile.Token)
            ?? throw new InvalidOperationException("Collector authentication failed");
        var agentProfile = await store.CreateProfile(
            new ProfileRequest("Event version reader", "agent", [dsh], null));
        var agent = await store.Authenticate(agentProfile.Token)
            ?? throw new InvalidOperationException("Agent authentication failed");
        var foreignProfile = await store.CreateProfile(
            new ProfileRequest("Event version foreign agent", "agent", [otherCollection], null));
        var foreign = await store.Authenticate(foreignProfile.Token)
            ?? throw new InvalidOperationException("Foreign agent authentication failed");

        var chatId = Ids.Stable("chat", Source, Account, ExternalChat);
        var eventId = Ids.Stable("event", chatId.ToString(), "dsh-event:1");
        var t1 = Stamp("2024-03-01T10:20:30.123Z");
        var t2 = Stamp("2024-03-01T10:20:31.456Z");
        var headerPayload = JsonSerializer.SerializeToElement(new { id = ExternalChat });
        var kindA = "dsh:tool/call";
        var kindB = "dsh:tool/result";
        var payloadA = JsonSerializer.SerializeToElement(new
        {
            seq = 1, type = "tool/call", arguments = "alphamarkeronly first payload",
        });
        var payloadB = JsonSerializer.SerializeToElement(new
        {
            seq = 1, type = "tool/call", arguments = "betamarkeronly second payload",
        });
        var header = new IncomingEvent("dsh-session-header", "dsh:session-header", headerPayload);
        var headerHash = SyncDigest.EventHash("dsh:session-header", headerPayload);
        string Digest(string toolHash) => SyncDigest.Compute(
            [], [("dsh-session-header", headerHash), ("dsh-event:1", toolHash)], []);
        async Task<bool> CheckMatches(string digest)
        {
            var result = await store.SyncCheck(collector, dsh,
                new SyncCheckRequest(Source, Account, ExternalChat, digest));
            return result.ChatExists && result.Matches;
        }
        async Task<bool> IsMissing(string toolHash)
        {
            var manifest = await store.SyncManifest(collector, dsh,
                new SyncManifestRequest(Source, Account, ExternalChat, [], [], [],
                    [new SyncEventHashes("dsh-event:1", [toolHash])]));
            return manifest.ChatExists && manifest.MissingEvents.Contains("dsh-event:1");
        }
        async Task<JsonElement> CurrentEvent(Access access,Guid? id=null)
        {
            var record = await store.ReadRecord(access, "event", id ?? eventId)
                ?? throw new InvalidOperationException("Current event is missing");
            return record;
        }
        async Task<bool> EventSearchFinds(Access access, string query)
        {
            var hits = await store.EventSearch(access, query, literal: true);
            return hits.Any(hit => hit.GetProperty("id").GetGuid() == eventId);
        }
        async Task<bool> WorkspaceSearchFinds(string query)
        {
            var result = await store.WorkspaceItems(new WorkspaceQuery(
                Text: query, Mode: "literal", Types: ["event"], Limit: 20), CancellationToken.None);
            return result.GetProperty("items").EnumerateArray()
                .Any(item => item.GetProperty("id").GetGuid() == eventId);
        }
        async Task<JsonElement> WorkspaceEvent()
        {
            var rows = await store.WorkspaceEvents(chatId, 0);
            return rows.Single(row => row.GetProperty("id").GetGuid() == eventId);
        }
        async Task<Guid> IssueTicket(string entity,Guid target) =>
            (await store.IssueAgentArchiveTicket(entity,target,new(agentProfile.Id,5)))
                .GetProperty("id").GetGuid();

        // Initial observation: version 0 lives only in archive.events.
        await store.Ingest(collector, dsh, Chat(
            header, new IncomingEvent("dsh-event:1", kindA, payloadA, t1)));
        var history = await store.EventHistory(collector, eventId);
        Check(history.Length == 1 &&
              history[0].GetProperty("version").GetInt32() == 0 &&
              history[0].GetProperty("kind").GetString() == kindA &&
              Arguments(history[0].GetProperty("payload")) == Arguments(payloadA),
            "initial DSH event is stored once as immutable version 0");
        var original = await CurrentEvent(ArchiveStore.Human);
        Check(original.GetProperty("version").GetInt32() == 0 &&
              original.GetProperty("kind").GetString() == kindA &&
              original.GetProperty("text").GetString()!.Contains("alphamarkeronly"),
            "agent read of an unmodified event shows its original content");
        var initialAgent = await CurrentEvent(agent);
        Check(initialAgent.GetProperty("version").GetInt32() == 0 &&
              Stamp(initialAgent.GetProperty("source_time").GetString()!) == t1 &&
              Stamp(initialAgent.GetProperty("source_created_at").GetString()!) == t1 &&
              initialAgent.GetProperty("archive_added_at").ValueKind == JsonValueKind.String,
            "a new DSH event without revisions exposes its known source and archive dates");

        var hashA = SyncDigest.EventHash(kindA, payloadA, t1);
        Check(await CheckMatches(Digest(hashA)), "initial checkpoint matches the full event hash including source time");
        Check(!await IsMissing(hashA), "manifest recognizes the stored original event version");
        Check(await EventSearchFinds(agent, "alphamarkeronly"), "initial event text is searchable");
        Check(await WorkspaceSearchFinds("alphamarkeronly"), "Workspace search finds the initial event");

        // Replaying the identical original does not add a version.
        await store.Ingest(collector, dsh, Chat(
            header, new IncomingEvent("dsh-event:1", kindA, payloadA, t1)));
        Check((await store.EventHistory(collector, eventId)).Length == 1,
            "identical replay of the original does not create a version");

        // 1. Payload change under the same event id.
        await store.Ingest(collector, dsh, Chat(new IncomingEvent("dsh-event:1", kindA, payloadB, t1)));
        history = await store.EventHistory(collector, eventId);
        Check(history.Length == 2 &&
              history[0].GetProperty("version").GetInt32() == 0 &&
              Arguments(history[0].GetProperty("payload")) == Arguments(payloadA) &&
              history[1].GetProperty("version").GetInt32() == 1 &&
              history[1].GetProperty("kind").GetString() == kindA &&
              Arguments(history[1].GetProperty("payload")) == Arguments(payloadB),
            "changed payload appends version 1 and keeps version 0 intact");
        var current = await CurrentEvent(agent);
        Check(current.GetProperty("version").GetInt32() == 1 &&
              current.GetProperty("kind").GetString() == kindA &&
              current.GetProperty("text").GetString()!.Contains("betamarkeronly"),
            "agent read follows the new payload version");
        var humanChat = await store.Chat(ArchiveStore.Human, chatId)
            ?? throw new InvalidOperationException("Event chat is missing");
        var currentInChat = humanChat.GetProperty("events").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == eventId);
        Check(currentInChat.GetProperty("version").GetInt32() == 1 &&
              currentInChat.GetProperty("kind").GetString() == kindA &&
              Arguments(currentInChat.GetProperty("payload")) == Arguments(payloadB) &&
              currentInChat.GetProperty("original_kind").GetString() == kindA,
            "Chat returns current event content and revision number");
        var page = await store.ChatPage(agent, chatId, eventLimit: 100)
            ?? throw new InvalidOperationException("Agent chat page is missing");
        var pagedEvent = page.GetProperty("events").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == eventId);
        Check(pagedEvent.GetProperty("version").GetInt32() == 1 &&
              pagedEvent.GetProperty("payload_text").GetString()!.Contains("betamarkeronly"),
            "Agent ChatPage returns the current event payload");
        Check(await EventSearchFinds(agent, "betamarkeronly") &&
              !await EventSearchFinds(agent, "alphamarkeronly"),
            "agent event search follows only the accepted new version");
        Check((await store.EventSearch(agent, "betamarkeronly"))
                .Any(hit => hit.GetProperty("id").GetGuid() == eventId),
            "full-text event search also indexes the accepted new payload version");
        Check(await WorkspaceSearchFinds("betamarkeronly") &&
              !await WorkspaceSearchFinds("alphamarkeronly"),
            "Workspace search follows only the accepted new version");
        var hashB = SyncDigest.EventHash(kindA, payloadB, t1);
        Check(!await CheckMatches(Digest(hashA)) && await CheckMatches(Digest(hashB)),
            "checkpoint changes after a payload revision and converges on its full hash");
        Check(await IsMissing(hashA) && !await IsMissing(hashB),
            "manifest requests the new payload version and accepts the stored current version");

        // 2. Kind change with identical payload and time.
        await store.Ingest(collector, dsh, Chat(new IncomingEvent("dsh-event:1", kindB, payloadB, t1)));
        history = await store.EventHistory(collector, eventId);
        Check(history.Length == 3 &&
              history[1].GetProperty("kind").GetString() == kindA &&
              history[2].GetProperty("version").GetInt32() == 2 &&
              history[2].GetProperty("kind").GetString() == kindB &&
              Arguments(history[2].GetProperty("payload")) == Arguments(payloadB),
            "changed kind appends version 2 without mutating earlier kinds");
        var hashC = SyncDigest.EventHash(kindB, payloadB, t1);
        current = await CurrentEvent(ArchiveStore.Human);
        Check(current.GetProperty("kind").GetString() == kindB &&
              current.GetProperty("version").GetInt32() == 2,
            "agent read shows the current kind");
        Check(!await CheckMatches(Digest(hashB)) && await CheckMatches(Digest(hashC)),
            "checkpoint covers the event kind");
        Check(await EventSearchFinds(agent, "betamarkeronly") &&
              (await store.EventSearch(agent, "betamarkeronly", literal: true))
                .Single(hit => hit.GetProperty("id").GetGuid() == eventId)
                .GetProperty("kind").GetString() == kindB,
            "event search returns one current hit with the new kind");

        // 3. Source-time-only change.
        await store.Ingest(collector, dsh, Chat(new IncomingEvent("dsh-event:1", kindB, payloadB, t2)));
        history = await store.EventHistory(collector, eventId);
        Check(history.Length == 4 &&
              history[0].GetProperty("version").GetInt32() == 0 &&
              history[1].GetProperty("version").GetInt32() == 1 &&
              history[2].GetProperty("version").GetInt32() == 2 &&
              history[3].GetProperty("version").GetInt32() == 3 &&
              Stamp(history[3].GetProperty("source_time").GetString()!) == t2 &&
              Stamp(history[2].GetProperty("source_time").GetString()!) == t1,
            "changed source_time appends version 3 while the earlier timestamp stays stored");
        var hashD = SyncDigest.EventHash(kindB, payloadB, t2);
        Check(!await CheckMatches(Digest(hashC)) && await CheckMatches(Digest(hashD)),
            "checkpoint covers the source timestamp");
        Check(await IsMissing(hashA) && !await IsMissing(hashD),
            "manifest treats the current timestamp version as present and older hashes as missing");
        current = await CurrentEvent(agent);
        Check(current.GetProperty("version").GetInt32() == 3 &&
              current.GetProperty("kind").GetString() == kindB &&
              Stamp(current.GetProperty("source_time").GetString()!) == t2 &&
              current.GetProperty("text").GetString()!.Contains("betamarkeronly"),
            "agent read shows the current payload, kind and source time");
        pagedEvent = (await store.ChatPage(agent, chatId, eventLimit: 100)
                ?? throw new InvalidOperationException("Agent chat page is missing"))
            .GetProperty("events").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == eventId);
        Check(pagedEvent.GetProperty("version").GetInt32() == 3 &&
              Stamp(pagedEvent.GetProperty("source_time").GetString()!) == t2 &&
              Stamp(pagedEvent.GetProperty("time").GetString()!) == t2 &&
              pagedEvent.GetProperty("payload_text").GetString()!.Contains("betamarkeronly"),
            "Agent ChatPage shows the current version timestamp and payload");
        var workspaceEvent = await WorkspaceEvent();
        Check(workspaceEvent.GetProperty("version").GetInt32() == 3 &&
              workspaceEvent.GetProperty("kind").GetString() == kindB &&
              Stamp(workspaceEvent.GetProperty("source_time").GetString()!) == t2,
            "Workspace event list shows the current version");
        var workspaceHit = (await store.WorkspaceItems(new WorkspaceQuery(
                Text: "betamarkeronly", Mode: "literal", Types: ["event"], Limit: 20), CancellationToken.None))
            .GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == eventId);
        Check(workspaceHit.GetProperty("name").GetString() == kindB &&
              workspaceHit.GetProperty("snippet").GetString()!.Contains("betamarkeronly"),
            "Workspace search hit carries the current kind and snippet");

        // Replaying the current revision is a no-op, including its full timestamp.
        await store.Ingest(collector, dsh, Chat(new IncomingEvent("dsh-event:1", kindB, payloadB, t2)));
        Check((await store.EventHistory(collector, eventId)).Length == 4,
            "identical replay of the current version creates no version");
        Check(await CheckMatches(Digest(hashD)) && !await IsMissing(hashD),
            "identical replay leaves checkpoint and manifest converged");

        // The original row and every old revision remain exactly as accepted.
        await using (var human = await store.Open(ArchiveStore.Human))
        {
            var raw = await human.Rows("""
                SELECT jsonb_build_object('kind',kind,'payload',payload,'source_time',source_time)
                FROM archive.event_originals WHERE id=$1
                """, eventId);
            Check(raw.Length == 1 &&
                  raw[0].GetProperty("kind").GetString() == kindA &&
                  Arguments(raw[0].GetProperty("payload")) == Arguments(payloadA) &&
                  Stamp(raw[0].GetProperty("source_time").GetString()!) == t1,
                "archive.event_originals still holds the original kind, payload and time after all revisions");
            var ownerView = await human.Rows("""
                SELECT jsonb_build_object('kind',kind,'payload',payload,'source_time',source_time)
                FROM archive.events WHERE id=$1
                """, eventId);
            Check(ownerView.Length == 1 &&
                  ownerView[0].GetProperty("kind").GetString() == kindA &&
                  Arguments(ownerView[0].GetProperty("payload")) == Arguments(payloadA) &&
                  Stamp(ownerView[0].GetProperty("source_time").GetString()!) == t1,
                "owner's archive.events read surface keeps the immutable original");
            var chunks = await human.Scalar<long>(
                "SELECT count(*) FROM archive.search_chunks WHERE kind='event' AND record_id=$1", eventId);
            Check(chunks >= 4, "search fragments exist for the original and every accepted revision");
        }
        await using (var collectorView = await store.Open(collector))
        {
            var originalView = await collectorView.Rows("""
                SELECT jsonb_build_object('kind',kind,'payload',payload,'source_time',source_time)
                FROM archive.events WHERE id=$1
                """, eventId);
            Check(originalView.Length == 1 &&
                  originalView[0].GetProperty("kind").GetString() == kindA &&
                  Arguments(originalView[0].GetProperty("payload")) == Arguments(payloadA) &&
                  Stamp(originalView[0].GetProperty("source_time").GetString()!) == t1,
                "collector's archive.events read surface keeps the full-history original");
        }
        history = await store.EventHistory(ArchiveStore.Human, eventId);
        Check(history.Length == 4 &&
              history.Select((row, index) => row.GetProperty("version").GetInt32() == index).All(ok => ok) &&
              history[0].GetProperty("kind").GetString() == kindA &&
              Arguments(history[0].GetProperty("payload")) == Arguments(payloadA) &&
              history[1].GetProperty("kind").GetString() == kindA &&
              Arguments(history[1].GetProperty("payload")) == Arguments(payloadB) &&
              history[2].GetProperty("kind").GetString() == kindB &&
              Stamp(history[2].GetProperty("source_time").GetString()!) == t1 &&
              history[3].GetProperty("kind").GetString() == kindB &&
              Stamp(history[3].GetProperty("source_time").GetString()!) == t2,
            "EventHistory returns the original and the complete ordered history");
        var agentHistory = await store.EventHistory(agent, eventId);
        Check(agentHistory.Length == 1 &&
              agentHistory[0].GetProperty("version").GetInt32() == 3 &&
              agentHistory[0].GetProperty("kind").GetString() == kindB &&
              Arguments(agentHistory[0].GetProperty("payload")) == Arguments(payloadB) &&
              Stamp(agentHistory[0].GetProperty("source_time").GetString()!) == t2,
            "agent EventHistory exposes only the current accepted event revision");
        var agentChat = await store.Chat(agent, chatId)
            ?? throw new InvalidOperationException("Agent current event chat is missing");
        var agentChatEvent = agentChat.GetProperty("events").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == eventId);
        Check(agentChatEvent.GetProperty("version").GetInt32() == 3 &&
              agentChatEvent.GetProperty("kind").GetString() == kindB &&
              Arguments(agentChatEvent.GetProperty("payload")) == Arguments(payloadB) &&
              Stamp(agentChatEvent.GetProperty("source_created_at").GetString()!) == t2 &&
              !agentChatEvent.GetRawText().Contains("alphamarkeronly", StringComparison.Ordinal),
            "agent Chat returns current content without the superseded original");

        // Every direct role path follows the same boundary. An agent reads
        // the current revision through the events view, sees only the current
        // revision row and current fragments, and cannot select the physical
        // event_originals table that retains version 0 for the owner.
        await using (var directAgent = await store.Open(agent))
        {
            var visible = await directAgent.Rows("""
                SELECT jsonb_build_object('kind',kind,'payload',payload,'source_time',source_time,
                    'source_created_at',source_created_at,'archive_added_at',archive_added_at)
                FROM archive.events WHERE id=$1
                """, eventId);
            Check(visible.Length == 1 &&
                  visible[0].GetProperty("kind").GetString() == kindB &&
                  Arguments(visible[0].GetProperty("payload")) == Arguments(payloadB) &&
                  Stamp(visible[0].GetProperty("source_time").GetString()!) == t2 &&
                  Stamp(visible[0].GetProperty("source_created_at").GetString()!) == t2 &&
                  visible[0].GetProperty("archive_added_at").ValueKind == JsonValueKind.String,
                "agent direct archive.events read returns the current revision with its current date, not the original date");
            var versionRows = await directAgent.Rows("""
                SELECT jsonb_build_object('version',version,'kind',kind,'arguments',payload->>'arguments')
                FROM archive.event_versions WHERE event_id=$1 ORDER BY version
                """, eventId);
            Check(versionRows.Length == 1 && versionRows[0].GetProperty("version").GetInt32() == 3 &&
                  versionRows[0].GetProperty("kind").GetString() == kindB &&
                  versionRows[0].GetProperty("arguments").GetString() == "betamarkeronly second payload",
                "agent direct event_versions read exposes only the current revision row");
            var oldChunks = await directAgent.Scalar<long>("""
                SELECT count(*) FROM archive.search_chunks
                WHERE kind='event' AND record_id=$1 AND version<>3
                """, eventId);
            var currentChunks = await directAgent.Scalar<long>("""
                SELECT count(*) FROM archive.search_chunks
                WHERE kind='event' AND record_id=$1 AND version=3
                """, eventId);
            Check(oldChunks == 0 && currentChunks > 0,
                "agent direct search_chunks read exposes only fragments of the current revision");
            var physicalDenied = false;
            try
            {
                _ = await directAgent.Scalar<long>("SELECT count(*) FROM archive.event_originals WHERE id=$1", eventId);
            }
            catch (PostgresException error) when (error.SqlState == "42501")
            {
                physicalDenied = true;
            }
            Check(physicalDenied, "agent cannot bypass the events view by reading archive.event_originals directly");
        }
        await using (var privilegeOwner = await store.Open(ArchiveStore.Human))
            Check(!await privilegeOwner.Scalar<bool>(
                    "SELECT has_table_privilege('archive_agent','archive.event_originals','SELECT')") &&
                  await privilegeOwner.Scalar<bool>(
                    "SELECT has_table_privilege('archive_agent','archive.events','SELECT')"),
                "agent has SELECT on the read view and no SELECT privilege on the physical event table");

        // The one-time archived-event ticket is a separate definer path and
        // must return the latest accepted revision too, never the original.
        await store.WorkspaceSetArchived(new([new("event", eventId)], true));
        var archiveTicket = await IssueTicket("event", eventId);
        var redeemed = await store.RedeemAgentArchiveTicket(agent, archiveTicket, 0, 10000);
        Check(redeemed.HasValue, "archived event ticket can be redeemed by its assigned agent");
        var redeemedValue = redeemed!.Value;
        var redeemedData = redeemedValue.GetProperty("data");
        var redeemedText = redeemedData.GetProperty("text").GetString()!;
        Check(redeemedValue.GetProperty("entity").GetString() == "event" &&
              redeemedData.GetProperty("kind").GetString() == kindB &&
              redeemedText.Contains("betamarkeronly", StringComparison.Ordinal) &&
              !redeemedText.Contains("alphamarkeronly", StringComparison.Ordinal),
            "one-time archived event ticket returns only the current accepted kind and payload");
        Check(await store.RedeemAgentArchiveTicket(agent, archiveTicket, 0, 10000) is null,
            "redeemed event ticket cannot be used a second time");
        await store.WorkspaceSetArchived(new([new("event", eventId)], false));

        // Date-only revisions: v0 old, v1 new, v2 no date. Every agent-facing
        // path must expose only the current revision's date, including NULL.
        var oldDate = Stamp("2019-12-01T00:00:00Z");
        var newDate = Stamp("2025-11-02T00:00:00Z");
        var datePayload = JsonSerializer.SerializeToElement(new
        {
            seq = 7, type = "tool/call", arguments = "date-only-revision-marker",
        });
        async Task<JsonElement> ChatEvent(Guid id) => (await store.Chat(agent, chatId)
                ?? throw new InvalidOperationException("Agent date chat is missing"))
            .GetProperty("events").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == id);
        async Task<JsonElement> PageEvent(Guid id) => (await store.ChatPage(agent, chatId, eventLimit: 100)
                ?? throw new InvalidOperationException("Agent date page is missing"))
            .GetProperty("events").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == id);
        async Task<JsonElement> DirectEvent(Guid id)
        {
            await using var direct = await store.Open(agent);
            var rows = await direct.Rows("""
                SELECT jsonb_build_object('source_time',source_time,'source_created_at',source_created_at,
                    'source_updated_at',source_updated_at,'exported_at',exported_at,
                    'archive_added_at',archive_added_at,'archive_modified_at',archive_modified_at)
                FROM archive.events WHERE id=$1
                """, id);
            return rows.Single();
        }
        bool IsNull(JsonElement value, string name) => value.GetProperty(name).ValueKind == JsonValueKind.Null;
        await store.Ingest(collector, dsh, Chat(
            new IncomingEvent("dsh-date-event", kindA, datePayload, oldDate)));
        var dateEventId = Ids.Stable("event", chatId.ToString(), "dsh-date-event");
        await store.Ingest(collector, dsh, Chat(
            new IncomingEvent("dsh-date-event", kindA, datePayload, newDate)));
        var dateDirect = await DirectEvent(dateEventId);
        var dateChat = await ChatEvent(dateEventId);
        var datePage = await PageEvent(dateEventId);
        var dateRead = await CurrentEvent(agent, dateEventId);
        Check(Stamp(dateDirect.GetProperty("source_time").GetString()!) == newDate &&
              Stamp(dateDirect.GetProperty("source_created_at").GetString()!) == newDate &&
              IsNull(dateDirect,"source_updated_at") && IsNull(dateDirect,"exported_at") &&
              Stamp(dateChat.GetProperty("source_time").GetString()!) == newDate &&
              Stamp(dateChat.GetProperty("source_created_at").GetString()!) == newDate &&
              Stamp(datePage.GetProperty("source_time").GetString()!) == newDate &&
              Stamp(datePage.GetProperty("source_created_at").GetString()!) == newDate &&
              Stamp(dateRead.GetProperty("source_time").GetString()!) == newDate &&
              Stamp(dateRead.GetProperty("source_created_at").GetString()!) == newDate,
            "agent role, Chat, ChatPage and ReadRecord expose the new revision date, not v0");
        await store.Ingest(collector, dsh, Chat(
            new IncomingEvent("dsh-date-event", kindA, datePayload, null)));
        dateDirect = await DirectEvent(dateEventId);
        dateChat = await ChatEvent(dateEventId);
        datePage = await PageEvent(dateEventId);
        dateRead = await CurrentEvent(agent, dateEventId);
        Check(IsNull(dateDirect,"source_time") && IsNull(dateDirect,"source_created_at") &&
              IsNull(dateDirect,"source_updated_at") && IsNull(dateDirect,"exported_at") &&
              dateDirect.GetProperty("archive_added_at").ValueKind == JsonValueKind.String &&
              IsNull(dateChat,"source_time") && IsNull(dateChat,"source_created_at") &&
              IsNull(datePage,"source_time") && IsNull(datePage,"source_created_at") &&
              IsNull(datePage,"time") && IsNull(dateRead,"source_time") && IsNull(dateRead,"source_created_at"),
            "agent role, Chat, ChatPage and ReadRecord keep the current revision NULL date instead of falling back to v0");
        var dateAgentHistory = await store.EventHistory(agent, dateEventId);
        Check(dateAgentHistory.Length == 1 &&
              dateAgentHistory[0].GetProperty("version").GetInt32() == 2 &&
              IsNull(dateAgentHistory[0],"source_time"),
            "agent EventHistory exposes only the current date-bearing revision with its NULL source time");
        await using(var dateStore = await store.Open(ArchiveStore.Human))
        {
            var ownerDate = await dateStore.Rows("""
                SELECT jsonb_build_object('source_time',source_time,'source_created_at',source_created_at)
                FROM archive.event_originals WHERE id=$1
                """, dateEventId);
            Check(Stamp(ownerDate[0].GetProperty("source_time").GetString()!) == oldDate &&
                  Stamp(ownerDate[0].GetProperty("source_created_at").GetString()!) == oldDate,
                "owner still has the original v0 date after date-only revisions");
        }
        var dateOwnerHistory = await store.EventHistory(ArchiveStore.Human, dateEventId);
        Check(dateOwnerHistory.Length == 3 &&
              dateOwnerHistory.Select((row, index) => row.GetProperty("version").GetInt32() == index).All(ok => ok) &&
              Stamp(dateOwnerHistory[0].GetProperty("source_time").GetString()!) == oldDate &&
              Stamp(dateOwnerHistory[1].GetProperty("source_time").GetString()!) == newDate &&
              IsNull(dateOwnerHistory[2],"source_time"),
            "owner EventHistory preserves the old, new and NULL revisions in order");

        // Full content hashing: canonical JSON, payload, kind and source time.
        var reordered = JsonSerializer.SerializeToElement(new
        {
            arguments = Arguments(payloadB), type = "tool/call", seq = 1,
        });
        Check(hashA != hashB, "event hash covers the complete payload, not only extracted fields");
        Check(hashB != hashC, "event hash covers the event kind");
        Check(hashC != hashD, "event hash covers the source timestamp");
        Check(SyncDigest.EventHash(kindA, reordered, t1) == hashB,
            "event hash ignores JSON key order and whitespace");
        Check(SyncDigest.EventHash(kindA, payloadB) != hashB,
            "a present source timestamp participates in the event hash");
        var pluginVectorPayload = JsonSerializer.SerializeToElement(new
        {
            seq = 2, type = "tool/call", data = new { arguments = "{}" },
        });
        Check(SyncDigest.EventHash("dsh:tool/call", pluginVectorPayload,
                DateTimeOffset.FromUnixTimeMilliseconds(1700000000000)) ==
              "44eb8a42072d7dc94ed7a04a3cdd60bddf1070e6574deff72eae542bd51c896e",
            "C# event version hash matches the Node.js plugin vector including timestamp");

        // A second profile without a permission on this collection sees nothing.
        Check((await store.EventHistory(foreign, eventId)).Length == 0,
            "foreign agent profile cannot read event history");
        await using (var other = await store.Open(foreign))
        {
            var events = await other.Scalar<long>("SELECT count(*) FROM archive.events WHERE id=$1", eventId);
            var versions = await other.Scalar<long>(
                "SELECT count(*) FROM archive.event_versions WHERE event_id=$1", eventId);
            var fragments = await other.Scalar<long>(
                "SELECT count(*) FROM archive.search_chunks WHERE kind='event' AND record_id=$1", eventId);
            Check(events == 0 && versions == 0 && fragments == 0,
                "RLS hides original, every revision and every search fragment from a foreign agent");
        }
        Check(!await EventSearchFinds(foreign, "betamarkeronly") &&
              (await store.EventSearch(foreign, "betamarkeronly", literal: true)).Length == 0,
            "foreign agent search returns no event versions");

        // A collector with read-only access may read history but cannot append.
        var readOnlyProfile = await store.CreateProfile(
            new ProfileRequest("Read-only event collector", "collector", [dsh], null));
        var readOnly = new Access("collector", readOnlyProfile.Id);
        Check((await store.EventHistory(readOnly, eventId)).Length == 4,
            "read-only collector can read the event history");
        Check(await RpcDenied(store, readOnly, eventId, chatId, kindB, payloadB, t2),
            "collector without can_write cannot append an event version");

        // Ordinary INSERT still works through RLS for a writable DSH chat.
        var directExternal = "event-direct-chat";
        var directChatId = Ids.Stable("chat", Source, Account, directExternal);
        await store.Ingest(collector, dsh, new IncomingChat(
            Source, Account, directExternal, "Direct event insert", null, null, []));
        var directEventId = Guid.NewGuid();
        Check(await InsertEvent(store, collector, directEventId, directChatId, "custom:direct", "{\"direct\":true}", t1),
            "collector can still INSERT an ordinary event through RLS in a writable chat");
        var directHistory = await store.EventHistory(collector, directEventId);
        Check(directHistory.Length == 1 &&
              directHistory[0].GetProperty("version").GetInt32() == 0 &&
              directHistory[0].GetProperty("kind").GetString() == "custom:direct",
            "a directly inserted event is the immutable original version 0");

        // A DSH chat in another collection, created by the owner, is not writable by this collector.
        var otherExternal = "event-other-collection-chat";
        var otherChatId = Ids.Stable("chat", Source, "other-event-account", otherExternal);
        var otherEventId = Ids.Stable("event", otherChatId.ToString(), "dsh-event:9");
        var otherPayload = JsonSerializer.SerializeToElement(new
        {
            seq = 9, type = "tool/call", arguments = "foreigncollectiononly",
        });
        await store.Ingest(ArchiveStore.Human, otherCollection, new IncomingChat(
            Source, "other-event-account", otherExternal, "Other collection chat", null, null, [],
            [new IncomingEvent("dsh-event:9", kindA, otherPayload, t1)]));
        Check((await store.EventHistory(ArchiveStore.Human, otherEventId)).Length == 1,
            "owner can record an original DSH event in another collection");
        Check((await store.EventHistory(collector, otherEventId)).Length == 0,
            "collector cannot read history outside its collection permissions");
        Check(await RpcDenied(store, collector, otherEventId, otherChatId, kindA, otherPayload, t1),
            "collector cannot append a version in another collection");
        Check(!await InsertEvent(store, collector, Guid.NewGuid(), otherChatId, kindA, otherPayload.GetRawText(), t1),
            "RLS still rejects an ordinary INSERT outside the collector's writable collection");
        Check(await RpcDenied(store, collector, eventId, directChatId, kindB, payloadB, t2),
            "version function rejects an existing event id paired with a different chat");
        Check((await store.EventHistory(ArchiveStore.Human, eventId)).Length == 4,
            "rejected mismatched-chat write appended no version");

        // Migration30 revoked the broad UPDATE from Migration27.
        await using (var human = await store.Open(ArchiveStore.Human))
        {
            Check(!await human.Scalar<bool>(
                    "SELECT has_table_privilege('archive_collector','archive.events','UPDATE')"),
                "archive_collector has no UPDATE privilege on archive.events");
            Check(!await human.Scalar<bool>("""
                    SELECT EXISTS(SELECT 1 FROM pg_policies WHERE schemaname='archive'
                        AND tablename='events' AND policyname='external_event_update')
                    """),
                "external_event_update policy no longer exists");
            Check(!await human.Scalar<bool>(
                    "SELECT has_table_privilege('archive_collector','archive.event_versions','UPDATE')") &&
                  !await human.Scalar<bool>(
                    "SELECT has_table_privilege('archive_collector','archive.event_versions','INSERT')"),
                "collector has no direct INSERT or UPDATE privilege on event_versions");
        }
        var updateDenied = false;
        await using (var collectorSession = await store.Open(collector))
        {
            try
            {
                await collectorSession.Exec(
                    "UPDATE archive.events SET payload='{}'::jsonb WHERE id=$1", eventId);
            }
            catch (PostgresException error) when (error.SqlState == "42501")
            {
                updateDenied = true;
            }
        }
        Check(updateDenied, "collector UPDATE of archive.events is denied");
        var directVersionDenied = false;
        await using (var collectorSession = await store.Open(collector))
        {
            try
            {
                await collectorSession.Exec("""
                    INSERT INTO archive.event_versions(event_id,version,kind,payload,source_time)
                    VALUES($1,99,$2,$3::jsonb,$4)
                    """, eventId, kindB, payloadB.GetRawText(), t2.ToUniversalTime());
            }
            catch (PostgresException error) when (error.SqlState == "42501")
            {
                directVersionDenied = true;
            }
        }
        Check(directVersionDenied, "collector cannot bypass the checked function with a direct version INSERT");

        // Hiding the chat removes the original, versions and fragments from the agent.
        await store.Hide(chatId);
        Check((await store.EventHistory(agent, eventId)).Length == 0,
            "hidden chat hides every event version from an agent");
        await using (var hiddenAgent = await store.Open(agent))
        {
            var events = await hiddenAgent.Scalar<long>("SELECT count(*) FROM archive.events WHERE id=$1", eventId);
            var versions = await hiddenAgent.Scalar<long>(
                "SELECT count(*) FROM archive.event_versions WHERE event_id=$1", eventId);
            var fragments = await hiddenAgent.Scalar<long>(
                "SELECT count(*) FROM archive.search_chunks WHERE kind='event' AND record_id=$1", eventId);
            Check(events == 0 && versions == 0 && fragments == 0,
                "hidden chat RLS hides original, all versions and all search fragments from an agent");
        }
        Check(!await EventSearchFinds(agent, "betamarkeronly") &&
              await store.Chat(agent, chatId) == null,
            "hidden chat no longer appears in agent event search or public chat view");
        current = await CurrentEvent(ArchiveStore.Human);
        Check(current.GetProperty("version").GetInt32() == 3 &&
              current.GetProperty("text").GetString()!.Contains("betamarkeronly") &&
              (await store.EventHistory(ArchiveStore.Human, eventId)).Length == 4,
            "owner still sees the current version and full history of the hidden chat");

        // Disabling the profile removes both read and the functional write path.
        await store.DisableProfile(collectorProfile.Id);
        Check((await store.EventHistory(collector, eventId)).Length == 0,
            "disabled collector profile cannot read event history");
        Check(await RpcDenied(store, collector, eventId, chatId, kindB, payloadB, t2),
            "disabled collector profile cannot append a version even with identical content");
        Check((await store.EventHistory(ArchiveStore.Human, eventId)).Length == 4,
            "denied writes leave the complete history intact");
    }
}
