-- Privacy of memory preservation snapshots and of superseded DSH event versions.
-- Applied migrations are immutable. Migration 33 moves full memory bundles out
-- of archive.audit into an owner-only append-only table, scrubs any legacy
-- memory-merge-preserve bundle from audit, and stops the agent role from reading
-- superseded DSH event versions through history or search fragments.
--
-- Root registration (not part of this migration):
--   * Archive.csproj: EmbeddedResource Migration33.sql
--   * PostgresRuntime.CurrentSchema and the migration list: 33 (with 32 if used)
--   * ArchiveStore.Journal.cs must omit action='memory-merge-preserve' from the
--     ordinary action journal; audit payload is metadata-only from now on.

CREATE TABLE archive.memory_preservation_snapshots (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    record_id uuid NOT NULL,
    sha256 text NOT NULL CHECK (sha256 ~ '^[a-f0-9]{64}$'),
    payload jsonb NOT NULL CHECK (jsonb_typeof(payload) = 'object'),
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (record_id, sha256)
);
CREATE INDEX memory_preservation_snapshots_record
    ON archive.memory_preservation_snapshots(record_id, created_at);

-- Owner/human may only read and insert. There is deliberately no UPDATE or
-- DELETE grant for anyone: a captured preservation snapshot is immutable.
-- External roles get no table or sequence privilege at all. RLS is forced so
-- the owner policy is the only row policy and cannot be bypassed by a future
-- grant to an external role.
REVOKE ALL ON TABLE archive.memory_preservation_snapshots FROM PUBLIC;
REVOKE ALL ON TABLE archive.memory_preservation_snapshots FROM archive_collector, archive_agent;
REVOKE ALL ON SEQUENCE archive.memory_preservation_snapshots_id_seq FROM PUBLIC;
REVOKE ALL ON SEQUENCE archive.memory_preservation_snapshots_id_seq FROM archive_collector, archive_agent;
GRANT SELECT, INSERT ON TABLE archive.memory_preservation_snapshots TO archive_human;
GRANT USAGE, SELECT ON SEQUENCE archive.memory_preservation_snapshots_id_seq TO archive_human;

ALTER TABLE archive.memory_preservation_snapshots ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.memory_preservation_snapshots FORCE ROW LEVEL SECURITY;
CREATE POLICY human ON archive.memory_preservation_snapshots
    FOR ALL TO archive_human USING (true) WITH CHECK (true);

-- Move already stored memory-merge-preserve bundles from audit to the protected
-- table, preserving their hash and creation time, and replace the audit payload
-- with metadata only. Malformed legacy rows lose their data key unconditionally.
INSERT INTO archive.memory_preservation_snapshots(record_id, sha256, payload, created_at)
SELECT CASE
           WHEN coalesce(a.payload->>'recordId', '') <> ''
                AND pg_input_is_valid(a.payload->>'recordId', 'uuid')
           THEN (a.payload->>'recordId')::uuid
           ELSE a.target
       END,
       a.payload->>'sha256',
       a.payload->'data',
       a.created_at
FROM archive.audit a
WHERE a.action = 'memory-merge-preserve'
  AND jsonb_typeof(a.payload) = 'object'
  AND a.payload ? 'data'
  AND jsonb_typeof(a.payload->'data') = 'object'
  AND a.payload->>'sha256' ~ '^[a-f0-9]{64}$'
  AND (CASE
           WHEN coalesce(a.payload->>'recordId', '') <> ''
                AND pg_input_is_valid(a.payload->>'recordId', 'uuid')
           THEN (a.payload->>'recordId')::uuid
           ELSE a.target
       END) IS NOT NULL
ORDER BY a.created_at, a.id
ON CONFLICT (record_id, sha256) DO NOTHING;

UPDATE archive.audit a SET payload = jsonb_build_object(
        'version', coalesce(nullif(a.payload->>'version', ''), 'memory-preservation-v1'),
        'recordId', s.record_id,
        'snapshotId', s.id,
        'sha256', s.sha256,
        'metadataOnly', true)
FROM archive.memory_preservation_snapshots s
WHERE a.action = 'memory-merge-preserve'
  AND jsonb_typeof(a.payload) = 'object'
  AND a.payload ? 'data'
  AND s.record_id = (CASE
           WHEN coalesce(a.payload->>'recordId', '') <> ''
                AND pg_input_is_valid(a.payload->>'recordId', 'uuid')
           THEN (a.payload->>'recordId')::uuid
           ELSE a.target
       END)
  AND s.sha256 = a.payload->>'sha256';

UPDATE archive.audit
SET payload = payload - 'data'
WHERE action = 'memory-merge-preserve' AND payload ? 'data';

-- The newest accepted DSH revision (version 0 when no revision exists) is the
-- only one an agent may see. SECURITY DEFINER is required because the function
-- is called from row policies on event_versions and search_chunks.
CREATE FUNCTION archive.event_version_current(eid uuid, ver integer) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
    SELECT ver = coalesce((SELECT max(v.version) FROM archive.event_versions v
                           WHERE v.event_id=eid), 0)
$$;
REVOKE ALL ON FUNCTION archive.event_version_current(uuid,integer) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION archive.event_version_current(uuid,integer) TO archive_collector,archive_agent;

-- Collectors keep full history (unchanged). Agents see only the current
-- accepted version: older payloads, kinds and timestamps stay owner-only.
DROP POLICY IF EXISTS external_event_version_read ON archive.event_versions;
CREATE POLICY external_event_version_read ON archive.event_versions
    FOR SELECT TO archive_collector,archive_agent
    USING (
        archive.event_version_allowed(event_id)
        AND (session_user = 'archive_collector'
             OR archive.event_version_current(event_id, version))
    );

-- Every revision is still indexed for the owner and ReindexSearch remains
-- complete. Fragment reads by archive_agent follow the current version only,
-- exactly like EventSearch and WorkspaceSearch already did; superseded event
-- chunks are not readable through direct table access either.
DROP POLICY IF EXISTS readable ON archive.search_chunks;
CREATE POLICY readable ON archive.search_chunks
    FOR SELECT TO archive_agent
    USING (
        archive.search_record_allowed(kind, record_id)
        AND (kind <> 'event' OR archive.event_version_current(record_id, version))
    );
