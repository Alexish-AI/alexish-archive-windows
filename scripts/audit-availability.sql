-- Read-only, anonymized audit of missing original attachments and memory
-- history evidence. Run only in a READ ONLY transaction against the current
-- archive; this script returns aggregate counts, never names, paths, text,
-- tokens or raw payloads. It does not repair, delete, merge or change access.
-- It intentionally does not inspect old archives/backups or Downloads files.
BEGIN TRANSACTION READ ONLY;

\echo 'missing_original_refs_by_source_and_state'
WITH refs AS (
    SELECT r.id, r.source, r.state,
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
SELECT source, state, provenance, count(*)::bigint AS refs
FROM refs
GROUP BY source, state, provenance
ORDER BY source, state, provenance;

\echo 'provider_declared_vs_saved_aggregate'
SELECT source, state,
       count(*)::bigint AS runs,
       coalesce(sum((progress->>'FilesMissing')::bigint),0)::bigint AS declared_missing,
       coalesce(sum((progress->>'Extracted')::bigint),0)::bigint AS extracted_text_copies,
       coalesce(sum((progress->>'Uncertain')::bigint),0)::bigint AS uncertain
FROM archive.import_runs
WHERE progress ? 'FilesMissing' OR progress ? 'Extracted' OR progress ? 'Uncertain'
GROUP BY source, state
ORDER BY source, state;

\echo 'audit_actions_relevant_to_memory_or_merges'
SELECT action, count(*)::bigint AS entries,
       count(*) FILTER (WHERE target IS NOT NULL)::bigint AS with_target,
       min(created_at) AS first_seen, max(created_at) AS last_seen
FROM archive.audit
WHERE action ILIKE '%memory%' OR action ILIKE '%profile%'
   OR action ILIKE '%merge%' OR action ILIKE '%duplicate%' OR action ILIKE '%delete%'
GROUP BY action
ORDER BY action;

\echo 'memory_revision_coverage_aggregate'
SELECT
       (SELECT count(*) FROM archive.profile_records)::bigint AS records,
       (SELECT count(*) FROM archive.profile_variants)::bigint AS variants,
       (SELECT count(*) FROM archive.profile_edits)::bigint AS edits,
       (SELECT count(*) FROM archive.audit WHERE action='memory-merge-preserve')::bigint AS preservation_bundles,
       (SELECT count(*) FROM archive.profile_records r WHERE EXISTS(
           SELECT 1 FROM archive.project_links l WHERE l.memory_id=r.id))::bigint AS records_with_project_links;

ROLLBACK;
