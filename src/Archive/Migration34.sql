-- Serialize the derived search-index rebuild with every writer that can add
-- or version searchable rows. The caller remains inside its transaction; the
-- locks are released on COMMIT or ROLLBACK. EXCLUSIVE permits reads but blocks
-- imports, inserts, edits and event-version appends while the snapshot is built.
CREATE OR REPLACE FUNCTION archive.lock_search_sources() RETURNS void
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path=pg_catalog,archive
AS $$
BEGIN
    LOCK TABLE archive.messages, archive.message_edits, archive.events,
        archive.event_versions, archive.profile_records, archive.profile_edits,
        archive.search_chunks IN EXCLUSIVE MODE;
END;
$$;

REVOKE ALL ON FUNCTION archive.lock_search_sources() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION archive.lock_search_sources() TO archive_human;
