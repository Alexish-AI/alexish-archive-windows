-- Keep the agent's date metadata on the same accepted revision as its text.
-- Migration 35 replaced source_time for agents but left source_created_at and
-- other source timestamps on the original v0 row. A revision's own date is
-- event_versions.source_time, and NULL is a real value (the revision has no
-- known source date), not a reason to fall back to the superseded original.
-- Owner and collector keep the immutable original and full history.
--
-- CREATE OR REPLACE VIEW keeps the view OID, grants, INSTEAD OF triggers and
-- the project_links policy that depends on archive.events.
CREATE OR REPLACE VIEW archive.events AS
SELECT e.id,e.chat_id,
    CASE WHEN session_user='archive_agent' AND v.version IS NOT NULL THEN v.kind ELSE e.kind END AS kind,
    CASE WHEN session_user='archive_agent' AND v.version IS NOT NULL THEN v.payload ELSE e.payload END AS payload,
    e.position,
    CASE WHEN session_user='archive_agent' AND v.version IS NOT NULL THEN v.source_time ELSE e.source_time END AS source_time,
    e.received_at,e.archived_at,
    CASE WHEN session_user='archive_agent' AND v.version IS NOT NULL THEN v.source_time ELSE e.source_created_at END AS source_created_at,
    CASE WHEN session_user='archive_agent' AND v.version IS NOT NULL THEN NULL::timestamptz ELSE e.source_updated_at END AS source_updated_at,
    CASE WHEN session_user='archive_agent' AND v.version IS NOT NULL THEN NULL::timestamptz ELSE e.exported_at END AS exported_at,
    e.archive_added_at,
    CASE WHEN session_user='archive_agent' AND v.version IS NOT NULL THEN greatest(e.archive_modified_at,v.created_at)
         ELSE e.archive_modified_at END AS archive_modified_at
FROM archive.event_originals e
LEFT JOIN LATERAL (
    SELECT version,kind,payload,source_time,created_at FROM archive.event_versions
    WHERE event_id=e.id ORDER BY version DESC LIMIT 1
) v ON true
WHERE session_user NOT IN ('archive_agent','archive_collector')
   OR (archive.chat_allowed(e.chat_id)
       AND (session_user<>'archive_agent'
            OR (e.archived_at IS NULL
                AND NOT archive.agent_material_denied('event',e.id)
                AND archive.agent_chat_raw_allowed(e.chat_id))));
