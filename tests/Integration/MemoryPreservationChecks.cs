using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alexish.Archive;
using Npgsql;

namespace Integration;

internal static class MemoryPreservationChecks
{
    private static string Sha256(JsonElement data)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.GetRawText()))).ToLowerInvariant();

    private static bool ContainsAny(string text, IEnumerable<string> markers)
        => markers.Any(marker => text.Contains(marker, StringComparison.Ordinal));

    private static async Task<bool> SnapshotReadDenied(ArchiveStore store, Access access)
    {
        try
        {
            await using var db = await store.Open(access);
            var count = await db.Scalar<long>("SELECT count(*) FROM archive.memory_preservation_snapshots");
            return count == 0;
        }
        catch (PostgresException error) when (error.SqlState == "42501")
        {
            return true;
        }
    }

    private static async Task<bool> SnapshotWriteDenied(ArchiveStore store, Access access, Guid record)
    {
        try
        {
            await using var db = await store.Open(access);
            await db.Exec("""
                INSERT INTO archive.memory_preservation_snapshots(record_id,sha256,payload)
                VALUES($1,$2,'{}'::jsonb)
                """, record, new string('0', 64));
            return false;
        }
        catch (PostgresException error) when (error.SqlState == "42501")
        {
            return true;
        }
    }

    private static async Task<bool> AuditReadDenied(ArchiveStore store, Access access)
    {
        try
        {
            await using var db = await store.Open(access);
            await db.Scalar<long>("SELECT count(*) FROM archive.audit WHERE action='memory-merge-preserve'");
            return false;
        }
        catch (PostgresException error) when (error.SqlState == "42501")
        {
            return true;
        }
    }

    public static async Task Run(ArchiveStore store, string root, Action<bool,string> check)
    {
        var human = ArchiveStore.Human;
        var primary = Guid.NewGuid();
        var duplicate = Guid.NewGuid();
        var project = Guid.NewGuid();
        var library = Guid.NewGuid();
        var profile = Guid.NewGuid();
        var collection = Ids.Stable("collection", "ChatGPT");
        await using (var db = await store.Open(human))
        {
            await db.Exec("INSERT INTO archive.profiles(id,name,kind,token_hash,enabled) VALUES($1,'Synthetic audit profile','agent',$2,true)", profile, Ids.Hash("synthetic"));
            foreach (var (id, external) in new[] { (primary, "preserve-primary"), (duplicate, "preserve-duplicate") })
            {
                await db.Exec("INSERT INTO archive.profile_records(id,collection_id,source,account,external_id,kind,text,raw,model_access) VALUES($1,$2,'ChatGPT','audit', $3,'memory',$4,$5::jsonb,false)",
                    id, collection, external, "Original " + external, "{\"synthetic\":true}");
                await db.Exec("INSERT INTO archive.profile_variants(id,record_id,text,raw,hash) VALUES($1,$2,$3,$4::jsonb,$5)",
                    Guid.NewGuid(), id, "Variant A " + external, "{\"variant\":\"A\"}", Ids.Hash("variant-a-" + external));
                await db.Exec("INSERT INTO archive.profile_variants(id,record_id,text,raw,hash) VALUES($1,$2,$3,$4::jsonb,$5)",
                    Guid.NewGuid(), id, "Variant B " + external, "{\"variant\":\"B\"}", Ids.Hash("variant-b-" + external));
                await db.Exec("INSERT INTO archive.profile_edits(record_id,version,text,created_at) VALUES($1,1,$2,now()),($1,2,$3,now())",
                    id, "First user edit " + external, "Second user edit " + external);
                await db.Exec("INSERT INTO archive.memory_categories(record_id,category) VALUES($1,'preferences')", id);
                await db.Exec("INSERT INTO archive.agent_material_denials(profile_id,record_id) VALUES($1,$2)", profile, id);
            }
            await db.Exec("INSERT INTO archive.projects(id,name,description) VALUES($1,'Preservation project','synthetic')", project);
            await db.Exec("INSERT INTO archive.project_links(project_id,memory_id,included) VALUES($1,$2,true),($1,$3,false)", project, primary, duplicate);
            await db.Exec("INSERT INTO archive.libraries(id,name,kind) VALUES($1,'Preservation library','manual')", library);
            await db.Exec("INSERT INTO archive.library_links(library_id,memory_id,included) VALUES($1,$2,true),($1,$3,false)", library, primary, duplicate);
            await db.Commit();
        }

        var collectorProfile = await store.CreateProfile(new ProfileRequest("Preservation collector", "collector", [collection], null));
        var collector = await store.Authenticate(collectorProfile.Token)
            ?? throw new InvalidOperationException("Collector authentication failed");
        var agentProfile = await store.CreateProfile(new ProfileRequest("Preservation agent", "agent", [collection], null));
        var agent = await store.Authenticate(agentProfile.Token)
            ?? throw new InvalidOperationException("Agent authentication failed");
        var anonymousCollector = new Access("collector");
        var anonymousAgent = new Access("agent");

        var privateMarkers = new[]
        {
            "Original preserve-primary", "Original preserve-duplicate",
            "Variant A preserve-primary", "Variant B preserve-duplicate",
            "First user edit preserve-primary", "Second user edit preserve-duplicate",
            "Preservation project", "Preservation library",
            project.ToString(), library.ToString(), profile.ToString(),
        };

        var first = await store.ExportMemoryPreservation(primary);
        var second = await store.ExportMemoryPreservation(primary);
        var sha = first.GetProperty("sha256").GetString();
        check(first.GetProperty("version").GetString() == "memory-preservation-v1" && sha?.Length == 64,
            "memory preservation bundle has a deterministic version and SHA-256");
        check(sha == second.GetProperty("sha256").GetString(), "repeated preservation snapshot of unchanged memory has identical hash");
        var data = first.GetProperty("data");
        check(data.GetProperty("variants").GetArrayLength() == 2 && data.GetProperty("edits").GetArrayLength() == 2 &&
            data.GetProperty("category").GetProperty("category").GetString() == "preferences" &&
            data.GetProperty("projectLinks").GetArrayLength() == 1 && data.GetProperty("libraryLinks").GetArrayLength() == 1 &&
            data.GetProperty("denials").GetArrayLength() == 1,
            "preservation snapshot keeps variants, every edit, category, project/library links and agent denials");
        check(data.GetProperty("record").GetProperty("text").GetString() == "Original preserve-primary" &&
            data.GetProperty("variants")[0].GetProperty("text").GetString() != data.GetProperty("variants")[1].GetProperty("text").GetString(),
            "snapshot keeps original text separately from all observed variants");
        check(Sha256(data) == sha, "exported snapshot hash is SHA-256 of its canonical bundle text");

        var preserved = await store.PreserveMemoryForMerge(primary, [duplicate]);
        var snapshots = preserved.GetProperty("snapshots");
        check(preserved.GetProperty("merged").GetBoolean() == false && snapshots.GetArrayLength() == 2 &&
            snapshots.EnumerateArray().All(item => item.GetProperty("snapshotId").GetInt64() > 0 &&
                item.GetProperty("auditId").GetInt64() > 0 &&
                item.GetProperty("sha256").GetString()?.Length == 64),
            "pre-merge capture stores owner-only primary and duplicate snapshots in one transaction without merging");
        var snapshotByRecord = snapshots.EnumerateArray().ToDictionary(
            item => item.GetProperty("recordId").GetGuid(), item => item.Clone());
        check(snapshotByRecord[primary].GetProperty("primary").GetBoolean() &&
            !snapshotByRecord[duplicate].GetProperty("primary").GetBoolean(),
            "pre-merge capture marks only the primary snapshot");
        var duplicateExport = await store.ExportMemoryPreservation(duplicate);
        check(snapshotByRecord[duplicate].GetProperty("sha256").GetString() ==
            duplicateExport.GetProperty("sha256").GetString(),
            "duplicate snapshot hash matches the standalone preservation snapshot");

        var primarySnapshotId = snapshotByRecord[primary].GetProperty("snapshotId").GetInt64();
        var duplicateSnapshotId = snapshotByRecord[duplicate].GetProperty("snapshotId").GetInt64();

        await using (var db = await store.Open(human))
        {
            var storedCount = await db.Scalar<long>(
                "SELECT count(*) FROM archive.memory_preservation_snapshots WHERE record_id=ANY($1)", new[] { primary, duplicate });
            var storedText = await db.Scalar<string>(
                "SELECT payload::text FROM archive.memory_preservation_snapshots WHERE id=$1", duplicateSnapshotId);
            check(storedCount == 2 && storedText.Contains("Original preserve-duplicate", StringComparison.Ordinal) &&
                storedText.Contains("Variant B preserve-duplicate", StringComparison.Ordinal) &&
                storedText.Contains("Second user edit preserve-duplicate", StringComparison.Ordinal) &&
                storedText.Contains(project.ToString(), StringComparison.Ordinal) &&
                storedText.Contains(library.ToString(), StringComparison.Ordinal) &&
                storedText.Contains(profile.ToString(), StringComparison.Ordinal),
                "owner-only snapshot table keeps original, every variant, edits, links and denials");
            check(await db.Scalar<long>(
                    "SELECT count(*) FROM archive.memory_preservation_snapshots WHERE record_id=ANY($1) AND created_at IS NOT NULL",
                    new[] { primary, duplicate }) == 2 &&
                await db.Scalar<long>("""
                    SELECT count(*) FROM archive.memory_preservation_snapshots
                    WHERE id=ANY($1) AND sha256 ~ '^[a-f0-9]{64}$'
                      AND jsonb_typeof(payload)='object'
                    """, new[] { primarySnapshotId, duplicateSnapshotId }) == 2,
                "snapshot rows carry id, record id, SHA-256, payload and creation time");
        }

        await using (var db = await store.Open(human))
        {
            var audit = await db.Rows("""
                SELECT jsonb_build_object('id',id,'target',target,'payload',payload)
                FROM archive.audit WHERE action='memory-merge-preserve' AND target=ANY($1) ORDER BY id
                """, new[] { primary, duplicate });
            var auditText = string.Join("\n", audit.Select(row => row.GetProperty("payload").GetRawText()));
            check(audit.Length == 2 && !ContainsAny(auditText, privateMarkers) &&
                !auditText.Contains("\"data\"", StringComparison.Ordinal) &&
                !auditText.Contains("\"variants\"", StringComparison.Ordinal) &&
                !auditText.Contains("\"edits\"", StringComparison.Ordinal) &&
                !auditText.Contains("\"projectLinks\"", StringComparison.Ordinal) &&
                !auditText.Contains("\"libraryLinks\"", StringComparison.Ordinal) &&
                !auditText.Contains("\"denials\"", StringComparison.Ordinal),
                "audit rows contain no memory text, variants, edits, links, denials or bundle data");
            check(audit.All(row =>
                {
                    var payload = row.GetProperty("payload");
                    var recordId = row.GetProperty("target").GetGuid();
                    var snapshot = snapshotByRecord[recordId];
                    return payload.GetProperty("metadataOnly").GetBoolean() &&
                        payload.GetProperty("recordId").GetGuid() == recordId &&
                        payload.GetProperty("snapshotId").GetInt64() == snapshot.GetProperty("snapshotId").GetInt64() &&
                        payload.GetProperty("sha256").GetString() == snapshot.GetProperty("sha256").GetString() &&
                        payload.GetProperty("version").GetString() == "memory-preservation-v1";
                }),
                "audit metadata points to the snapshot id, record id, version and SHA-256 only");
            check(await db.Scalar<long>(
                    "SELECT count(*) FROM archive.profile_records WHERE id=ANY($1) AND model_access=false",
                    new[] { primary, duplicate }) == 2 &&
                await db.Scalar<long>("SELECT count(*) FROM archive.profile_records WHERE id=ANY($1)", new[] { primary, duplicate }) == 2,
                "preservation and merge preparation leave both records and their model access untouched");
        }

        // The ordinary journal is owner-facing, but it must not become a second
        // payment-free path to preserved memory or even advertise the internal action.
        var journal = await store.Journal("all", 0, 500);
        var journalText = string.Join("\n", journal.Select(entry => entry.GetRawText()));
        check(!ContainsAny(journalText, privateMarkers),
            "ordinary journal contains no preserved memory text, variants, edits, links or denials");
        check(!journal.Any(entry => entry.GetProperty("title").GetString() == "memory-merge-preserve" ||
                (entry.TryGetProperty("data", out var entryData) && entryData.TryGetProperty("action", out var action) &&
                 action.GetString() == "memory-merge-preserve")),
            "ordinary journal omits the memory-merge-preserve audit action");
        var actionJournal = await store.Journal("actions", 0, 500);
        check(!actionJournal.Any(entry => entry.GetProperty("title").GetString() == "memory-merge-preserve"),
            "actions journal filter omits the memory-merge-preserve audit action");

        check(await SnapshotReadDenied(store, collector) && await SnapshotReadDenied(store, agent) &&
            await SnapshotReadDenied(store, anonymousCollector) && await SnapshotReadDenied(store, anonymousAgent),
            "collector, agent and unauthenticated external roles cannot read preservation snapshots");
        check(await SnapshotWriteDenied(store, collector, primary) && await SnapshotWriteDenied(store, agent, primary),
            "collector and agent cannot insert preservation snapshots");
        check(await AuditReadDenied(store, collector) && await AuditReadDenied(store, agent),
            "collector and agent have no direct read access to audit metadata");

        await using (var db = await store.Open(human))
        {
            check(await db.Scalar<bool>("""
                    SELECT relrowsecurity AND relforcerowsecurity FROM pg_class
                    WHERE oid='archive.memory_preservation_snapshots'::regclass
                    """),
                "snapshot table has forced row level security");
            check(await db.Scalar<long>("""
                    SELECT count(*) FROM pg_policies WHERE schemaname='archive'
                      AND tablename='memory_preservation_snapshots' AND 'archive_human'=ANY(roles)
                    """) == 1 &&
                await db.Scalar<long>("""
                    SELECT count(*) FROM pg_policies WHERE schemaname='archive'
                      AND tablename='memory_preservation_snapshots'
                      AND roles && ARRAY['archive_collector','archive_agent']::name[]
                    """) == 0,
                "only an archive_human RLS policy exists on preservation snapshots");
            check(await db.Scalar<bool>("SELECT has_table_privilege('archive_human','archive.memory_preservation_snapshots','SELECT')") &&
                await db.Scalar<bool>("SELECT has_table_privilege('archive_human','archive.memory_preservation_snapshots','INSERT')") &&
                !await db.Scalar<bool>("SELECT has_table_privilege('archive_human','archive.memory_preservation_snapshots','UPDATE')") &&
                !await db.Scalar<bool>("SELECT has_table_privilege('archive_human','archive.memory_preservation_snapshots','DELETE')") &&
                !await db.Scalar<bool>("SELECT has_table_privilege('archive_collector','archive.memory_preservation_snapshots','SELECT')") &&
                !await db.Scalar<bool>("SELECT has_table_privilege('archive_agent','archive.memory_preservation_snapshots','SELECT')") &&
                !await db.Scalar<bool>("SELECT has_table_privilege('archive_collector','archive.memory_preservation_snapshots','INSERT')") &&
                !await db.Scalar<bool>("SELECT has_table_privilege('archive_agent','archive.memory_preservation_snapshots','INSERT')"),
                "snapshots are append-only for archive_human and have no grant for collector or agent");
        }

        var roundtrip = await store.ReadMemoryPreservationSnapshot(primarySnapshotId)
            ?? throw new InvalidOperationException("Stored preservation snapshot is missing");
        var roundtripData = roundtrip.GetProperty("data");
        check(roundtrip.GetProperty("id").GetInt64() == primarySnapshotId &&
            roundtrip.GetProperty("recordId").GetGuid() == primary &&
            roundtrip.GetProperty("version").GetString() == "memory-preservation-v1" &&
            roundtrip.GetProperty("sha256").GetString() == snapshotByRecord[primary].GetProperty("sha256").GetString() &&
            roundtrip.GetProperty("verified").GetBoolean() && Sha256(roundtripData) == roundtrip.GetProperty("sha256").GetString() &&
            roundtripData.GetProperty("record").GetProperty("text").GetString() == "Original preserve-primary" &&
            roundtripData.GetProperty("variants").GetArrayLength() == 2 &&
            roundtripData.GetProperty("edits").GetArrayLength() == 2 &&
            roundtripData.GetProperty("projectLinks").GetArrayLength() == 1 &&
            roundtripData.GetProperty("libraryLinks").GetArrayLength() == 1 &&
            roundtripData.GetProperty("denials").GetArrayLength() == 1,
            "owner round-trip returns the complete snapshot and its stored SHA-256 verifies");
        check(await store.ReadMemoryPreservationSnapshot(long.MaxValue) is null,
            "unknown preservation snapshot id returns no data");

        var repeated = await store.PreserveMemoryForMerge(primary, [duplicate]);
        var repeatedIdsMatch = repeated.GetProperty("snapshots").EnumerateArray().All(item =>
            item.GetProperty("snapshotId").GetInt64() ==
                snapshotByRecord[item.GetProperty("recordId").GetGuid()].GetProperty("snapshotId").GetInt64() &&
            item.GetProperty("sha256").GetString() ==
                snapshotByRecord[item.GetProperty("recordId").GetGuid()].GetProperty("sha256").GetString());
        bool repeatedStorageOk;
        await using (var db = await store.Open(human))
        {
            var count = await db.Scalar<long>(
                "SELECT count(*) FROM archive.memory_preservation_snapshots WHERE record_id=ANY($1)", new[] { primary, duplicate });
            var auditText = await db.Scalar<string>(
                "SELECT coalesce(string_agg(payload::text, E'\\n'),'') FROM archive.audit WHERE action='memory-merge-preserve' AND target=ANY($1)",
                new[] { primary, duplicate });
            var auditLength = await db.Scalar<long>(
                "SELECT count(*) FROM archive.audit WHERE action='memory-merge-preserve' AND target=ANY($1)", new[] { primary, duplicate });
            repeatedStorageOk = count == 2 && auditLength >= 2 && !ContainsAny(auditText, privateMarkers) &&
                !auditText.Contains("\"data\"", StringComparison.Ordinal);
        }
        check(repeatedIdsMatch && repeatedStorageOk,
            "repeated preservation is idempotent for snapshots and still writes metadata-only audit rows");

        await using (var db = await store.Open(human))
        {
            await db.Exec("INSERT INTO archive.profile_edits(record_id,version,text,created_at) VALUES($1,3,'Third user edit',now())", primary);
            await db.Commit();
        }
        var changed = await store.ExportMemoryPreservation(primary);
        check(changed.GetProperty("sha256").GetString() != sha, "preservation hash changes when a new user edit is added");
        var changedPreserved = await store.PreserveMemoryForMerge(primary, []);
        var changedSnapshot = changedPreserved.GetProperty("snapshots")[0];
        check(changedSnapshot.GetProperty("sha256").GetString() == changed.GetProperty("sha256").GetString() &&
            changedSnapshot.GetProperty("snapshotId").GetInt64() != primarySnapshotId,
            "changed memory becomes a new immutable snapshot without replacing the previous one");
        await using (var db = await store.Open(human))
        {
            check(await db.Scalar<long>("SELECT count(*) FROM archive.memory_preservation_snapshots WHERE record_id=$1", primary) == 2 &&
                await db.Scalar<long>("SELECT count(*) FROM archive.memory_preservation_snapshots WHERE id=$1 AND payload::text LIKE '%Third user edit%'", primarySnapshotId) == 0,
                "the earlier primary snapshot remains unchanged after a new edit is preserved");
        }
        var oldRoundtrip = await store.ReadMemoryPreservationSnapshot(primarySnapshotId)
            ?? throw new InvalidOperationException("Earlier preservation snapshot disappeared");
        check(oldRoundtrip.GetProperty("verified").GetBoolean() && oldRoundtrip.GetProperty("data").GetProperty("edits").GetArrayLength() == 2,
            "owner can still read the pre-edit snapshot with its original two edits");

        try
        {
            await store.PreserveMemoryForMerge(primary, [primary]);
            check(false, "duplicate preservation rejects repeated identifiers");
        }
        catch (ArgumentException)
        {
            check(true, "duplicate preservation rejects repeated identifiers");
        }

        // DSH events: every stored revision stays available to the owner (and to
        // the ingestion collector for compatibility), but an agent must not see
        // superseded payloads through history, direct table reads or the index.
        var dsh = Ids.Stable("collection", "DeepSeek Harness");
        var dshCollectorProfile = await store.CreateProfile(
            new ProfileRequest("Preservation DSH collector", "collector", [dsh], dsh));
        var dshCollector = await store.Authenticate(dshCollectorProfile.Token)
            ?? throw new InvalidOperationException("DSH collector authentication failed");
        var dshAgentProfile = await store.CreateProfile(
            new ProfileRequest("Preservation DSH agent", "agent", [dsh], null));
        var dshAgent = await store.Authenticate(dshAgentProfile.Token)
            ?? throw new InvalidOperationException("DSH agent authentication failed");
        const string dshSource = "DeepSeek Harness";
        const string dshAccount = "preservation-dsh-account";
        const string dshExternal = "preservation-dsh-chat";
        var dshChatId = Ids.Stable("chat", dshSource, dshAccount, dshExternal);
        var dshEventId = Ids.Stable("event", dshChatId.ToString(), "dsh-event:1");
        var oldStamp = DateTimeOffset.UtcNow.AddMinutes(-5);
        var newStamp = oldStamp.AddSeconds(1);
        var oldPayload = JsonSerializer.SerializeToElement(new
        {
            seq = 1, type = "tool/call", arguments = "preservationoldsecretmarker",
        });
        var newPayload = JsonSerializer.SerializeToElement(new
        {
            seq = 1, type = "tool/call", arguments = "preservationnewpublicmarker",
        });
        await store.Ingest(dshCollector, dsh, new IncomingChat(
            dshSource, dshAccount, dshExternal, "Preservation DSH chat", null, null, [],
            [new IncomingEvent("dsh-event:1", "dsh:tool/call", oldPayload, oldStamp)]));
        await store.Ingest(dshCollector, dsh, new IncomingChat(
            dshSource, dshAccount, dshExternal, "Preservation DSH chat", null, null, [],
            [new IncomingEvent("dsh-event:1", "dsh:tool/call", newPayload, newStamp)]));
        await store.ReindexSearch(CancellationToken.None);

        static string EventArgument(JsonElement history) => history.GetProperty("payload").GetProperty("arguments").GetString() ?? "";
        var ownerHistory = await store.EventHistory(ArchiveStore.Human, dshEventId);
        var collectorHistory = await store.EventHistory(dshCollector, dshEventId);
        var agentHistory = await store.EventHistory(dshAgent, dshEventId);
        check(ownerHistory.Length == 2 && ownerHistory[0].GetProperty("version").GetInt32() == 0 &&
            EventArgument(ownerHistory[0]) == "preservationoldsecretmarker" &&
            ownerHistory[1].GetProperty("version").GetInt32() == 1 &&
            EventArgument(ownerHistory[1]) == "preservationnewpublicmarker",
            "owner keeps both the original and the accepted DSH event revision");
        check(collectorHistory.Length == 2, "collector history compatibility keeps the full DSH event history");
        check(agentHistory.Length == 1 && agentHistory[0].GetProperty("version").GetInt32() == 1 &&
            EventArgument(agentHistory[0]) == "preservationnewpublicmarker",
            "agent event history exposes only the current accepted version, never a superseded payload");

        var agentEvent = await store.ReadRecord(dshAgent, "event", dshEventId);
        check(agentEvent?.GetProperty("version").GetInt32() == 1 &&
            (agentEvent?.GetProperty("text").GetString() ?? "").Contains("preservationnewpublicmarker", StringComparison.Ordinal) &&
            !(agentEvent?.GetProperty("text").GetString() ?? "").Contains("preservationoldsecretmarker", StringComparison.Ordinal),
            "agent ordinary event read shows only the current version");
        check((await store.EventSearch(dshAgent, "preservationnewpublicmarker", literal: true))
                .Any(hit => hit.GetProperty("id").GetGuid() == dshEventId) &&
            !(await store.EventSearch(dshAgent, "preservationoldsecretmarker", literal: true))
                .Any(hit => hit.GetProperty("id").GetGuid() == dshEventId),
            "agent event search follows the current version after index rebuild");
        await using (var db = await store.Open(dshAgent))
        {
            var versions = await db.Rows("""
                SELECT jsonb_build_object('version',version,'arguments',payload->>'arguments')
                FROM archive.event_versions WHERE event_id=$1 ORDER BY version
                """, dshEventId);
            var chunks = await db.Rows("""
                SELECT jsonb_build_object('version',version,'content',content)
                FROM archive.search_chunks WHERE kind='event' AND record_id=$1 ORDER BY version,part
                """, dshEventId);
            check(versions.Length == 1 && versions[0].GetProperty("version").GetInt32() == 1 &&
                versions[0].GetProperty("arguments").GetString() == "preservationnewpublicmarker",
                "agent RLS on event_versions exposes only the current revision");
            check(chunks.Length > 0 &&
                chunks.All(chunk => !chunk.GetProperty("content").GetString()!.Contains("preservationoldsecretmarker", StringComparison.Ordinal)) &&
                chunks.Any(chunk => chunk.GetProperty("content").GetString()!.Contains("preservationnewpublicmarker", StringComparison.Ordinal)),
                "agent RLS on search fragments hides superseded DSH event versions after index rebuild");
            check(await db.Scalar<long>("""
                    SELECT count(*) FROM archive.event_versions
                    WHERE event_id=$1 AND payload->>'arguments'='preservationoldsecretmarker'
                    """, dshEventId) == 0,
                "agent cannot count the superseded DSH event revision directly");
        }
        await using (var db = await store.Open(ArchiveStore.Human))
        {
            var oldChunks = await db.Scalar<long>("""
                SELECT count(*) FROM archive.search_chunks
                WHERE kind='event' AND record_id=$1 AND content LIKE '%preservationoldsecretmarker%'
                """, dshEventId);
            check(oldChunks > 0, "owner index keeps superseded DSH fragments for preservation and history");
        }
    }
}
