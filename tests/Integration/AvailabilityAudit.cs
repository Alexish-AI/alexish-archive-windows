using System.Text.Json;
using Alexish.Archive;

namespace Integration;

/// <summary>
/// Runs only against a caller-made temporary copy of the archive database.
/// Outputs aggregate counts only: no names, paths, text, tokens, payloads or
/// per-row identifiers are printed. The original archive is never opened.
/// </summary>
internal static class AvailabilityAudit
{
    public static async Task Run(string copiedRoot, string pgBin)
    {
        var settings = Settings.Load(copiedRoot);
        await using var pg = new PostgresRuntime(copiedRoot, pgBin, settings, settings.Secrets());
        await pg.Start();
        await using var store = new ArchiveStore(pg, copiedRoot);
        await using var s = await store.Open(ArchiveStore.Human);

        Console.WriteLine("MISSING_ORIGINALS_BY_SOURCE_AND_PROVENANCE");
        foreach (var row in await s.Rows("""
            WITH refs AS (
                SELECT r.source, r.state,
                    CASE
                      WHEN ar.id IS NULL THEN 'orphan_ref_without_provenance_row'
                      WHEN a.id IS NOT NULL THEN 'original_found_after_other_import'
                      WHEN e.id IS NOT NULL THEN 'only_extracted_text_copy'
                      ELSE 'still_missing_original'
                    END AS provenance
                FROM archive.import_runs r
                CROSS JOIN LATERAL jsonb_array_elements_text(coalesce(r.progress->'MissingRefs','[]'::jsonb)) AS ref(id)
                LEFT JOIN archive.attachment_refs ar ON ar.id::text = ref.id
                LEFT JOIN archive.attachments a ON ar.message_id=a.message_id AND ar.external_id=a.external_id
                LEFT JOIN archive.attachments e ON e.message_id=ar.message_id AND e.external_id='extracted:'||ar.external_id
            )
            SELECT jsonb_build_object('source',source,'state',state,'provenance',provenance,'refs',count(*)::bigint) FROM refs
            GROUP BY source,state,provenance ORDER BY source,state,provenance
            """))
            Console.WriteLine(row.GetRawText());

        Console.WriteLine("PROVIDER_DECLARED_AGGREGATE");
        foreach (var row in await s.Rows("""
            SELECT jsonb_build_object('source',source,'state',state,'runs',count(*)::bigint,
              'declaredMissing',coalesce(sum((progress->>'FilesMissing')::bigint),0)::bigint,
              'extractedTextCopies',coalesce(sum((progress->>'Extracted')::bigint),0)::bigint,
              'uncertain',coalesce(sum((progress->>'Uncertain')::bigint),0)::bigint)
            FROM archive.import_runs
            WHERE progress ? 'FilesMissing' OR progress ? 'Extracted' OR progress ? 'Uncertain'
            GROUP BY source,state ORDER BY source,state
            """))
            Console.WriteLine(row.GetRawText());

        Console.WriteLine("AUDIT_ACTIONS_RELEVANT_TO_MEMORY_OR_MERGES");
        foreach (var row in await s.Rows("""
            SELECT jsonb_build_object('action',action,'entries',count(*)::bigint,
              'withTarget',count(*) FILTER (WHERE target IS NOT NULL)::bigint,
              'firstSeen',min(created_at),'lastSeen',max(created_at))
            FROM archive.audit
            WHERE action ILIKE '%memory%' OR action ILIKE '%profile%'
               OR action ILIKE '%merge%' OR action ILIKE '%duplicate%' OR action ILIKE '%delete%'
            GROUP BY action ORDER BY action
            """))
            Console.WriteLine(row.GetRawText());

        Console.WriteLine("MEMORY_REVISION_COVERAGE_AGGREGATE");
        foreach (var row in await s.Rows("""
            SELECT jsonb_build_object(
              'records',(SELECT count(*) FROM archive.profile_records)::bigint,
              'variants',(SELECT count(*) FROM archive.profile_variants)::bigint,
              'edits',(SELECT count(*) FROM archive.profile_edits)::bigint,
              'preservationBundles',(SELECT count(*) FROM archive.audit WHERE action='memory-merge-preserve')::bigint,
              'recordsWithProjectLinks',(SELECT count(*) FROM archive.profile_records r WHERE EXISTS(
                    SELECT 1 FROM archive.project_links l WHERE l.memory_id=r.id))::bigint)
            """))
            Console.WriteLine(row.GetRawText());
    }
}
