using System.Text.Json;

namespace Alexish.Archive;

public sealed partial class ArchiveStore
{
    /// <summary>
    /// Returns the immutable original (version 0) and every accepted revision of
    /// one technical event, oldest first. RLS on both tables applies: an event
    /// the caller may not read, including a hidden chat for an agent, yields an
    /// empty result indistinguishable from a missing id. Agents receive only the
    /// current accepted version; superseded payloads remain owner/collector-only.
    /// </summary>
    public async Task<JsonElement[]> EventHistory(Access a, Guid eventId)
    {
        await using var s = await Open(a);
        return await s.Rows("""
            SELECT jsonb_build_object(
                'event_id',e.id,'chat_id',e.chat_id,'version',h.version,'kind',h.kind,
                'payload',h.payload,'source_time',h.source_time,'created_at',h.created_at)
            FROM archive.events e
            JOIN LATERAL (
                SELECT 0 AS version,e.kind,e.payload,e.source_time,e.received_at AS created_at
                UNION ALL
                SELECT v.version,v.kind,v.payload,v.source_time,v.created_at
                FROM archive.event_versions v WHERE v.event_id=e.id
            ) h ON true
            WHERE e.id=$1
              AND ($2 OR h.version=coalesce((
                  SELECT max(x.version) FROM archive.event_versions x WHERE x.event_id=e.id
              ),0))
            ORDER BY h.version
            """,eventId,a.Kind!="agent");
    }
}
