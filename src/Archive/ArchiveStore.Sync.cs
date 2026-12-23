using System.Globalization;
using System.Text.Json;

namespace Alexish.Archive;

/**
 * Server-side checkpoints for the DeepSeek Harness collector. The collector
 * already has write access to the collection; these read-only methods do not
 * expose content, only presence, receipts and a canonical history digest.
 */
public sealed partial class ArchiveStore
{
    private const string DshSource = "DeepSeek Harness";

    private async Task EnsureSyncAccess(Access a, Guid collection, string source)
    {
        if (a.Kind != "collector" || a.Profile is not { } profile)
            throw new UnauthorizedAccessException();
        if (!string.Equals(source, DshSource, StringComparison.Ordinal))
            throw new ArgumentException("Checkpoint synchronization is available only for DeepSeek Harness.");
        await using var s = await Open(Human);
        var allowed = await s.Scalar<bool>("""
            SELECT EXISTS(
                SELECT 1 FROM archive.profile_collections pc
                JOIN archive.profiles p ON p.id=pc.profile_id
                WHERE p.id=$1 AND p.enabled AND p.kind='collector'
                  AND pc.collection_id=$2 AND pc.can_write)
            """, profile, collection);
        if (!allowed) throw new UnauthorizedAccessException();
    }

    private static (string Source, string Account, string Id) SyncIdentity(string source, string account, string id)
    {
        if (!string.Equals(source, DshSource, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(account) || string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("A DeepSeek Harness chat identity is required.");
        return (source, account, id);
    }

    private async Task<string> HistoryDigest(Session s, Guid chat)
    {
        var messages = await s.Rows("""
            SELECT jsonb_build_object('id',external_id,'text',text,'raw',raw)
            FROM archive.messages WHERE chat_id=$1
            """, chat);
        var variants = await s.Rows("""
            SELECT jsonb_build_object('id',m.external_id,'text',v.text,'raw',v.raw)
            FROM archive.message_variants v JOIN archive.messages m ON m.id=v.message_id
            WHERE m.chat_id=$1
            """, chat);
        // A checkpoint describes the current accepted content. The local DSH
        // log has one current event under this id, so the server hashes the
        // latest stored revision as well. Older revisions remain available to
        // the manifest and to EventHistory but do not keep the digest stale.
        var events = await s.Rows("""
            WITH current_events AS (
                SELECT e.id AS event_id,
                    CASE WHEN v.event_id IS NOT NULL THEN v.kind ELSE e.kind END AS kind,
                    CASE WHEN v.event_id IS NOT NULL THEN v.payload ELSE e.payload END AS payload,
                    CASE WHEN v.event_id IS NOT NULL THEN v.source_time ELSE e.source_time END AS source_time
                FROM archive.events e
                LEFT JOIN LATERAL (
                    SELECT event_id,kind,payload,source_time FROM archive.event_versions
                    WHERE event_id=e.id ORDER BY version DESC LIMIT 1
                ) v ON true
                WHERE e.chat_id=$1
            )
            SELECT jsonb_build_object('id',
                CASE WHEN kind='dsh:session-header' THEN 'dsh-session-header'
                ELSE 'dsh-event:' || CASE
                    WHEN payload ? 'seq' AND payload->'seq' <> 'null'::jsonb THEN payload->>'seq'
                    ELSE coalesce(payload->>'type','event') || ':' || coalesce(payload->>'time','0')
                END END,'kind',kind,'payload',payload,
                'source_time',to_char(source_time AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'))
            FROM current_events
            WHERE kind LIKE 'dsh:%'
            """, chat);
        var attachments = await s.Rows("""
            SELECT jsonb_build_object('message',m.external_id,'attachment',f.external_id)
            FROM archive.attachments f JOIN archive.messages m ON m.id=f.message_id
            WHERE m.chat_id=$1
            """, chat);
        var versions = messages.Concat(variants)
            .Select(row => (
                row.GetProperty("id").GetString()!,
                SyncDigest.MessageHash(
                    row.GetProperty("text").GetString()!,
                    row.GetProperty("raw"))))
            .ToArray();
        var eventVersions = events
            .Select(row => (
                row.GetProperty("id").GetString()!,
                SyncEventHash(row)))
            .ToArray();
        var files = attachments
            .Select(row => (
                row.GetProperty("message").GetString()!,
                row.GetProperty("attachment").GetString()!))
            .ToArray();
        return SyncDigest.Compute(versions, eventVersions, files);
    }

    private static string SyncEventHash(JsonElement row)
    {
        var rawTime = row.GetProperty("source_time");
        DateTimeOffset? sourceTime = rawTime.ValueKind == JsonValueKind.String
            ? DateTimeOffset.Parse(rawTime.GetString()!, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)
            : null;
        return SyncDigest.EventHash(row.GetProperty("kind").GetString()!, row.GetProperty("payload"), sourceTime);
    }

    public async Task<SyncCheckResult> SyncCheck(Access a, Guid collection, SyncCheckRequest request)
    {
        var identity = SyncIdentity(request.Source, request.Account, request.Id);
        if (string.IsNullOrWhiteSpace(request.Checkpoint))
            throw new ArgumentException("A history checkpoint is required.");
        await EnsureSyncAccess(a, collection, identity.Source);
        var cid = Ids.Stable("chat", identity.Source, identity.Account, identity.Id);
        bool matches;
        await using (var s = await Open(a))
        {
            var rows = await s.Rows("SELECT jsonb_build_object('collection',collection_id) FROM archive.chats WHERE id=$1", cid);
            if (rows.Length == 0 || rows[0].GetProperty("collection").GetGuid() != collection)
                return new SyncCheckResult(false, false, null);
            var digest = await HistoryDigest(s, cid);
            matches = string.Equals(digest, request.Checkpoint, StringComparison.Ordinal);
        }
        if (request.RefreshTitle || request.RefreshModel)
        {
            if ((request.Title?.Length ?? 0) > 160 || (request.Model?.Length ?? 0) > 500)
                throw new ArgumentException("Chat metadata is too long.");
            var metadata = new IncomingChat(
                Source: identity.Source,
                Account: identity.Account,
                Id: identity.Id,
                Title: request.Title ?? "",
                Url: null,
                Model: request.Model,
                Messages: [],
                RefreshTitle: request.RefreshTitle,
                RefreshModel: request.RefreshModel);
            await RefreshChatMetadata(a, cid, metadata);
        }
        return new SyncCheckResult(true, matches, cid);
    }

    public async Task<SyncManifestResult> SyncManifest(Access a, Guid collection, SyncManifestRequest request)
    {
        var identity = SyncIdentity(request.Source, request.Account, request.Id);
        await EnsureSyncAccess(a, collection, identity.Source);
        var messageQueries = request.Messages ?? [];
        var eventQueries = request.Events ?? [];
        var attachmentQueries = request.Attachments ?? [];
        if (messageQueries.Length > 10000 || eventQueries.Length > 10000 || attachmentQueries.Length > 20000)
            throw new ArgumentException("The sync manifest is too large.");
        var cid = Ids.Stable("chat", identity.Source, identity.Account, identity.Id);
        await using var s = await Open(a);
        var chatRows = await s.Rows("SELECT jsonb_build_object('collection',collection_id) FROM archive.chats WHERE id=$1", cid);
        if (chatRows.Length == 0 || chatRows[0].GetProperty("collection").GetGuid() != collection)
            return new SyncManifestResult(false, null,
                new Dictionary<string, Guid>(), [], new Dictionary<string, string[]>(), [],
                new Dictionary<string, string[]>());

        var archiveMessages = new Dictionary<string, (Guid Id, HashSet<string> Hashes)>(StringComparer.Ordinal);
        foreach (var row in await s.Rows("""
            SELECT jsonb_build_object('id',id,'external',external_id,'text',text,'raw',raw)
            FROM archive.messages WHERE chat_id=$1
            """, cid))
        {
            var hashes = new HashSet<string>(StringComparer.Ordinal)
            {
                SyncDigest.MessageHash(
                    row.GetProperty("text").GetString()!,
                    row.GetProperty("raw")),
            };
            archiveMessages[row.GetProperty("external").GetString()!] =
                (row.GetProperty("id").GetGuid(), hashes);
        }
        foreach (var row in await s.Rows("""
            SELECT jsonb_build_object('external',m.external_id,'text',v.text,'raw',v.raw)
            FROM archive.message_variants v JOIN archive.messages m ON m.id=v.message_id
            WHERE m.chat_id=$1
            """, cid))
        {
            if (archiveMessages.TryGetValue(row.GetProperty("external").GetString()!, out var entry))
                entry.Hashes.Add(SyncDigest.MessageHash(
                    row.GetProperty("text").GetString()!,
                    row.GetProperty("raw")));
        }

        var requested = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var message in messageQueries)
        {
            if (string.IsNullOrWhiteSpace(message.Id) || message.Hashes is null)
                throw new ArgumentException("A manifest message needs an id and hashes.");
            if (!requested.TryGetValue(message.Id, out var hashes))
                requested[message.Id] = hashes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var hash in message.Hashes)
            {
                if (string.IsNullOrWhiteSpace(hash)) throw new ArgumentException("A message hash is empty.");
                hashes.Add(hash);
            }
        }
        var receipts = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var missingMessages = new List<string>();
        var missingHashes = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (id, hashes) in requested.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            if (!archiveMessages.TryGetValue(id, out var entry))
            {
                missingMessages.Add(id);
                continue;
            }
            receipts[id] = entry.Id;
            var missing = hashes.Where(hash => !entry.Hashes.Contains(hash))
                .OrderBy(hash => hash, StringComparer.Ordinal)
                .ToArray();
            if (missing.Length > 0) missingHashes[id] = missing;
        }

        // Existence-only checks (the original protocol) and content-hash checks
        // can arrive together. Only the current accepted event version satisfies
        // a content hash: a newer local version must be resent, and a local
        // rollback to an older already archived version must be resent too.
        // Unchanged events are not sent again.
        var requestedEvents = new Dictionary<string, HashSet<string>?>(StringComparer.Ordinal);
        foreach (var id in eventQueries.Select(id => id ?? string.Empty))
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("An event id is empty.");
            requestedEvents.TryAdd(id, null);
        }
        foreach (var version in request.EventVersions ?? [])
        {
            if (string.IsNullOrWhiteSpace(version.Id) || version.Hashes is null)
                throw new ArgumentException("A manifest event needs an id and hashes.");
            if (!requestedEvents.TryGetValue(version.Id, out var hashes))
                requestedEvents[version.Id] = hashes = new HashSet<string>(StringComparer.Ordinal);
            else if (hashes is null)
                requestedEvents[version.Id] = hashes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var hash in version.Hashes)
            {
                if (string.IsNullOrWhiteSpace(hash)) throw new ArgumentException("An event hash is empty.");
                hashes.Add(hash);
            }
        }
        var requestedEventGuids = requestedEvents.Keys
            .ToDictionary(id => id, id => Ids.Stable("event", cid.ToString(), id), StringComparer.Ordinal);
        var storedEventHashes = new Dictionary<Guid, string>();
        if (requestedEventGuids.Count > 0)
        {
            foreach (var row in await s.Rows("""
                SELECT jsonb_build_object('id',e.id,'kind',coalesce(v.kind,e.kind),
                    'payload',coalesce(v.payload,e.payload),
                    'source_time',to_char((CASE WHEN v.event_id IS NOT NULL THEN v.source_time ELSE e.source_time END)
                        AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.US"Z"'))
                FROM archive.events e
                LEFT JOIN LATERAL (
                    SELECT event_id,kind,payload,source_time FROM archive.event_versions
                    WHERE event_id=e.id ORDER BY version DESC LIMIT 1
                ) v ON true
                WHERE e.chat_id=$1 AND e.id=ANY($2)
                """, cid, requestedEventGuids.Values.ToArray()))
                storedEventHashes[row.GetProperty("id").GetGuid()] = SyncEventHash(row);
        }
        var missingEvents = requestedEvents
            .Where(item => !storedEventHashes.TryGetValue(requestedEventGuids[item.Key], out var storedHash) ||
                           (item.Value is not null && !item.Value.Contains(storedHash)))
            .Select(item => item.Key)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

        var presentAttachments = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in await s.Rows("""
            SELECT jsonb_build_object('message',m.external_id,'attachment',f.external_id)
            FROM archive.attachments f JOIN archive.messages m ON m.id=f.message_id
            WHERE m.chat_id=$1
            """, cid))
            presentAttachments.Add(row.GetProperty("message").GetString()! + "\u0000" +
                row.GetProperty("attachment").GetString()!);
        var missingAttachments = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var attachment in attachmentQueries)
        {
            if (string.IsNullOrWhiteSpace(attachment.Message) || string.IsNullOrWhiteSpace(attachment.Id))
                throw new ArgumentException("A manifest attachment needs a message and id.");
            if (presentAttachments.Contains(attachment.Message + "\u0000" + attachment.Id)) continue;
            if (!missingAttachments.TryGetValue(attachment.Message, out var set))
                missingAttachments[attachment.Message] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(attachment.Id);
        }

        return new SyncManifestResult(true, cid, receipts,
            missingMessages.ToArray(),
            missingHashes,
            missingEvents,
            missingAttachments.ToDictionary(pair => pair.Key,
                pair => pair.Value.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
                StringComparer.Ordinal));
    }
}
