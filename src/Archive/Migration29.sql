-- Owner maintenance can backfill the derived search chunks through the existing
-- security-definer helpers. The helpers still write only derived index rows;
-- their TEXT search is not a new data-access path for archive_agent.
GRANT EXECUTE ON FUNCTION archive.index_text(text,uuid,integer,text) TO archive_human;
GRANT EXECUTE ON FUNCTION archive.searchable_text(jsonb,integer) TO archive_human;
GRANT DELETE ON archive.search_chunks TO archive_human;
