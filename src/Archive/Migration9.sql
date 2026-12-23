CREATE TABLE archive.libraries (
    id uuid PRIMARY KEY,
    name text NOT NULL CHECK (char_length(btrim(name)) BETWEEN 1 AND 160),
    kind text NOT NULL CHECK (kind IN ('manual','dynamic')),
    rule jsonb NOT NULL DEFAULT '{}' CHECK (jsonb_typeof(rule)='object' AND (kind='dynamic' OR rule='{}')),
    version integer NOT NULL DEFAULT 1 CHECK (version>0),
    changed_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE archive.library_links (
    library_id uuid NOT NULL REFERENCES archive.libraries(id) ON DELETE CASCADE,
    file_id uuid REFERENCES archive.attachments(id),
    memory_id uuid REFERENCES archive.profile_records(id),
    event_id uuid REFERENCES archive.events(id),
    entity text GENERATED ALWAYS AS (
        CASE WHEN file_id IS NOT NULL THEN 'file' WHEN memory_id IS NOT NULL THEN 'memory' WHEN event_id IS NOT NULL THEN 'event' END
    ) STORED NOT NULL,
    object_id uuid GENERATED ALWAYS AS (coalesce(file_id,memory_id,event_id)) STORED NOT NULL,
    included boolean NOT NULL,
    CHECK (num_nonnulls(file_id,memory_id,event_id)=1),
    PRIMARY KEY (library_id,entity,object_id)
);

CREATE INDEX library_links_by_object ON archive.library_links(entity,object_id,library_id);

ALTER TABLE archive.libraries ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.libraries FORCE ROW LEVEL SECURITY;
ALTER TABLE archive.library_links ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.library_links FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT, UPDATE, DELETE ON archive.libraries,archive.library_links TO archive_human;
CREATE POLICY human ON archive.libraries TO archive_human USING (true) WITH CHECK (true);
CREATE POLICY human ON archive.library_links TO archive_human USING (true) WITH CHECK (true);

CREATE FUNCTION archive.library_matches(
    rule jsonb, item_type text, item_entity text, item_id uuid, item_name text, item_source text,
    item_model text, item_extension text, item_size bigint, item_added timestamptz, item_changed timestamptz
) RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog,archive AS $$
    SELECT (NOT rule ? 'types' OR rule->'types' ? item_type)
        AND (NOT rule ? 'sources' OR rule->'sources' ? item_source)
        AND (NOT rule ? 'models' OR rule->'models' ? item_model)
        AND (NOT rule ? 'name' OR strpos(lower(item_name COLLATE archive.unicode),lower((rule->>'name') COLLATE archive.unicode))>0)
        AND (NOT rule ? 'extension' OR item_extension=rule->>'extension')
        AND (NOT rule ? 'minBytes' OR item_size >= (rule->>'minBytes')::bigint)
        AND (NOT rule ? 'maxBytes' OR item_size <= (rule->>'maxBytes')::bigint)
        AND (NOT rule ? 'addedFrom' OR item_added >= (rule->>'addedFrom')::timestamptz)
        AND (NOT rule ? 'addedBefore' OR item_added < (rule->>'addedBefore')::timestamptz)
        AND (NOT rule ? 'changedFrom' OR item_changed >= (rule->>'changedFrom')::timestamptz)
        AND (NOT rule ? 'changedBefore' OR item_changed < (rule->>'changedBefore')::timestamptz)
        AND (NOT rule ? 'projectId' OR EXISTS (
            SELECT 1 FROM archive.project_links WHERE project_id=(rule->>'projectId')::uuid
                AND entity=item_entity AND object_id=item_id AND included
        ))
        AND (NOT rule ? 'withoutProject' OR NOT EXISTS (
            SELECT 1 FROM archive.project_links WHERE entity=item_entity AND object_id=item_id AND included
        ))
$$;
REVOKE ALL ON FUNCTION archive.library_matches(jsonb,text,text,uuid,text,text,text,text,bigint,timestamptz,timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION archive.library_matches(jsonb,text,text,uuid,text,text,text,text,bigint,timestamptz,timestamptz) TO archive_human;
