using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Alexish.Archive;

/// <summary>
/// Read-only, reproducible snapshots of a memory record and every user-visible
/// revision/link. A future duplicate merge must capture these bundles in the
/// owner-only archive.memory_preservation_snapshots table before moving or
/// hiding any source record. audit keeps only metadata and the SHA-256 hash,
/// never the memory text, variants, edits, links or denials. Nothing here
/// deletes records, edits user text, or changes model access.
/// </summary>
public sealed partial class ArchiveStore
{
    private const string PreservationVersion = "memory-preservation-v1";
    private const string PreservationAuditAction = "memory-merge-preserve";

    private static string PreservationHash(JsonElement bundle)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bundle.GetRawText()))).ToLowerInvariant();

    /// <summary>
    /// SHA-256 representations used by legitimate preservation writers:
    /// * raw PostgreSQL JSONB text (the historical schema-31 audit bundle
    ///   writer and rows copied by migration 33);
    /// * System.Text.Json's normalized `data` text (PreserveMemoryForMerge
    ///   and the owner-only snapshot round-trip, including escaping rules).
    /// Both are computed from the actual payload; an arbitrary declared hash
    /// is accepted only if it matches one of them.
    /// </summary>
    internal static (string PostgresText,string SerializerText) PreservationActualHashes(JsonElement payload)
    {
        var postgres=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload.GetRawText())));
        var data=JsonSerializer.SerializeToElement(new { data = payload }).GetProperty("data");
        return (postgres,PreservationHash(data));
    }

    internal static bool PreservationStoredHashMatches(JsonElement payload,string? storedHash)
    {
        if(storedHash is not {Length:64}||
           !storedHash.All(ch=>ch is >= '0' and <= '9' or >= 'a' and <= 'f'))return false;
        var actual=PreservationActualHashes(payload);
        return string.Equals(actual.PostgresText,storedHash,StringComparison.Ordinal)||
            string.Equals(actual.SerializerText,storedHash,StringComparison.Ordinal);
    }

    private async Task<JsonElement> PreservationBundle(Session s, Guid recordId)
    {
        var rows = await s.Rows("""
            SELECT jsonb_build_object(
                'record',to_jsonb(r)-'search',
                'variants',coalesce((SELECT jsonb_agg(to_jsonb(v) ORDER BY v.hash,v.id)
                    FROM archive.profile_variants v WHERE v.record_id=r.id),'[]'),
                'edits',coalesce((SELECT jsonb_agg(to_jsonb(e) ORDER BY e.version,e.created_at)
                    FROM archive.profile_edits e WHERE e.record_id=r.id),'[]'),
                'category',(SELECT to_jsonb(c) FROM archive.memory_categories c WHERE c.record_id=r.id),
                'projectLinks',coalesce((SELECT jsonb_agg(to_jsonb(l) ORDER BY l.project_id,l.included)
                    FROM archive.project_links l WHERE l.memory_id=r.id),'[]'),
                'libraryLinks',coalesce((SELECT jsonb_agg(to_jsonb(l) ORDER BY l.library_id,l.included)
                    FROM archive.library_links l WHERE l.memory_id=r.id),'[]'),
                'denials',coalesce((SELECT jsonb_agg(to_jsonb(d) ORDER BY d.profile_id)
                    FROM archive.agent_material_denials d WHERE d.record_id=r.id),'[]')
            )
            FROM archive.profile_records r WHERE r.id=$1
            """, recordId);
        if (rows.Length == 0) throw new KeyNotFoundException("Запись памяти не найдена.");
        return rows[0];
    }

    /// <summary>
    /// Owner-only read of a complete in-memory bundle. The result is returned
    /// only to the caller and is never written to the audit log or journal.
    /// </summary>
    public async Task<JsonElement> ExportMemoryPreservation(Guid recordId)
    {
        await using var s = await Open(Human);
        var bundle = await PreservationBundle(s, recordId);
        // Hash the exact JSON representation returned to the caller. STJ may
        // escape non-ASCII text when embedding a JsonElement in an envelope;
        // hashing before that step made exported sha256 differ from data text.
        var data = JsonSerializer.SerializeToElement(new { data = bundle }).GetProperty("data");
        var hash = PreservationHash(data);
        return JsonSerializer.SerializeToElement(new
        {
            version = PreservationVersion,
            recordId,
            sha256 = hash,
            data,
        });
    }

    /// <summary>
    /// Captures the primary record and all proposed duplicates in one transaction.
    /// The full bundle is stored only in archive.memory_preservation_snapshots
    /// (RLS and grants: archive_human only, append-only). The audit row contains
    /// only the snapshot id, record id, version, hash and primary flag. Nothing is
    /// merged or removed by this operation.
    /// </summary>
    public async Task<JsonElement> PreserveMemoryForMerge(Guid primary, Guid[] duplicates)
    {
        var allIds = new[] { primary }.Concat(duplicates ?? []).ToArray();
        if (allIds.Any(id => id == Guid.Empty) || allIds.Distinct().Count() != allIds.Length)
            throw new ArgumentException("Нужны уникальные идентификаторы основной записи и дубликатов.");
        await using var s = await Open(Human);
        var snapshots = new List<object>();
        foreach (var id in allIds)
        {
            var bundle = await PreservationBundle(s, id);
            var data = JsonSerializer.SerializeToElement(new { data = bundle }).GetProperty("data");
            var hash = PreservationHash(data);
            // Snapshots are content-addressed per record: repeating the operation
            // for an unchanged record reuses the same owner-only row.
            var inserted = await s.Rows("""
                INSERT INTO archive.memory_preservation_snapshots(record_id,sha256,payload)
                VALUES($1,$2,$3::jsonb)
                ON CONFLICT (record_id,sha256) DO NOTHING
                RETURNING to_jsonb(id)
                """, id, hash, data.GetRawText());
            var snapshotId = inserted.Length == 1
                ? inserted[0].GetInt64()
                : await s.Scalar<long>(
                    "SELECT id FROM archive.memory_preservation_snapshots WHERE record_id=$1 AND sha256=$2", id, hash);
            var metadata = JsonSerializer.SerializeToElement(new
            {
                version = PreservationVersion,
                recordId = id,
                snapshotId,
                sha256 = hash,
                primary = id == primary,
                metadataOnly = true,
            });
            var auditId = await s.Scalar<long>("""
                INSERT INTO archive.audit(action,target,payload) VALUES($1,$2,$3::jsonb)
                RETURNING id
                """, PreservationAuditAction, id, metadata.GetRawText());
            snapshots.Add(new { recordId = id, snapshotId, auditId, sha256 = hash, primary = id == primary });
        }
        await s.Commit();
        return JsonSerializer.SerializeToElement(new { version = PreservationVersion, primary, snapshots, merged = false });
    }

    /// <summary>
    /// Owner-only round-trip of one stored preservation snapshot. verifies that
    /// the canonical payload text still hashes to the stored SHA-256.
    /// </summary>
    public async Task<JsonElement?> ReadMemoryPreservationSnapshot(long snapshotId)
    {
        await using var s = await Open(Human);
        var rows = await s.Rows("""
            SELECT jsonb_build_object(
                'id',id,'recordId',record_id,'sha256',sha256,'version',$2::text,
                'data',payload,'createdAt',created_at)
            FROM archive.memory_preservation_snapshots WHERE id=$1
            """, snapshotId, PreservationVersion);
        if (rows.Length != 1) return null;
        var row = rows[0];
        var rawData = row.GetProperty("data");
        var data = JsonSerializer.SerializeToElement(new { data = rawData }).GetProperty("data");
        var storedHash = row.GetProperty("sha256").GetString();
        return JsonSerializer.SerializeToElement(new
        {
            id = row.GetProperty("id").GetInt64(),
            recordId = row.GetProperty("recordId").GetGuid(),
            version = row.GetProperty("version").GetString(),
            sha256 = storedHash,
            verified = PreservationStoredHashMatches(rawData, storedHash),
            createdAt = row.GetProperty("createdAt"),
            data,
        });
    }
}
