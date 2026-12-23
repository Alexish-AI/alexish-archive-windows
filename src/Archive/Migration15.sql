CREATE TABLE archive.agent_library_grants (
    profile_id uuid NOT NULL REFERENCES archive.profiles(id) ON DELETE CASCADE,
    library_id uuid NOT NULL REFERENCES archive.libraries(id) ON DELETE CASCADE,
    PRIMARY KEY (profile_id,library_id)
);

ALTER TABLE archive.agent_library_grants ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.agent_library_grants FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT, DELETE ON archive.agent_library_grants TO archive_human;
CREATE POLICY human ON archive.agent_library_grants TO archive_human USING (true) WITH CHECK (true);

CREATE FUNCTION archive.agent_library_allowed(library uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
    SELECT session_user='archive_agent' AND EXISTS (
        SELECT 1 FROM archive.agent_library_grants g JOIN archive.profiles p ON p.id=g.profile_id
        WHERE g.library_id=library AND p.enabled AND p.kind='agent'
          AND p.id=nullif(current_setting('archive.profile',true),'')::uuid
    )
$$;
REVOKE ALL ON FUNCTION archive.agent_library_allowed(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION archive.agent_library_allowed(uuid) TO archive_agent;

GRANT SELECT (id,name,kind) ON archive.libraries TO archive_agent;
CREATE POLICY agent_read ON archive.libraries FOR SELECT TO archive_agent USING (archive.agent_library_allowed(id));

-- The actual membership result is computed by the archive for a saved object.
-- The agent cannot read the rule or ask it to evaluate fabricated metadata.
CREATE FUNCTION archive.agent_library_contains(library uuid,entity_kind text,object_key uuid) RETURNS boolean
LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
DECLARE
    selected archive.libraries%ROWTYPE;
    membership boolean;
BEGIN
    IF NOT archive.agent_library_allowed(library) THEN RETURN false; END IF;
    SELECT * INTO selected FROM archive.libraries WHERE id=library;
    IF NOT FOUND THEN RETURN false; END IF;
    IF entity_kind='file' THEN
        SELECT f.archived_at IS NULL AND archive.message_allowed(f.message_id)
        INTO membership FROM archive.attachments f WHERE f.id=object_key;
    ELSIF entity_kind='memory' THEN
        membership := archive.profile_allowed(object_key);
    ELSIF entity_kind='event' THEN
        membership := archive.search_record_allowed('event',object_key);
    END IF;
    IF membership IS DISTINCT FROM true THEN RETURN false; END IF;

    SELECT included INTO membership FROM archive.library_links
    WHERE library_id=library AND entity=entity_kind AND object_id=object_key;
    IF selected.kind='manual' THEN RETURN coalesce(membership,false); END IF;
    IF membership IS FALSE THEN RETURN false; END IF;
    -- Absence from all projects is owner-only information.
    IF selected.rule ? 'withoutProject' THEN RETURN false; END IF;
    IF selected.rule ? 'projectId' AND NOT EXISTS (
        SELECT 1 FROM archive.projects WHERE id=(selected.rule->>'projectId')::uuid AND archived_at IS NULL AND archive.agent_project_allowed(id)
    ) THEN RETURN false; END IF;

    IF entity_kind='file' THEN
        SELECT archive.library_matches(selected.rule,
            CASE
                WHEN f.mime LIKE 'image/%' THEN 'image'
                WHEN f.mime LIKE 'audio/%' THEN 'audio'
                WHEN f.mime LIKE 'video/%' THEN 'video'
                WHEN ext.format IN ('cs','js','mjs','ts','jsx','tsx','py','rb','rs','go','java','php','sql','sh','ps1','json','xml','yaml','yml','css','html','htm','cpp','c','h','toml') THEN 'code'
                WHEN ext.format IN ('txt','md','markdown','pdf','doc','docx','xls','xlsx','ppt','pptx','csv','tsv','odt','ods','odp','rtf')
                    OR f.mime LIKE 'text/%' OR f.mime='application/pdf' THEN 'document'
                ELSE 'file' END,
            entity_kind,f.id,f.name,c.source,c.model,ext.format,f.size,f.received_at,NULL)
        INTO membership FROM archive.attachments f JOIN archive.messages m ON m.id=f.message_id JOIN archive.chats c ON c.id=m.chat_id
        CROSS JOIN LATERAL (SELECT coalesce(lower(substring(f.name FROM '\.([^.]+)$')),'') AS format) ext
        WHERE f.id=object_key;
    ELSIF entity_kind='memory' THEN
        SELECT archive.library_matches(selected.rule,CASE WHEN r.kind ILIKE '%instruction%' THEN 'instruction' ELSE 'memory' END,
            entity_kind,r.id,coalesce(
                CASE WHEN jsonb_typeof(r.raw->'title')='string' THEN nullif(left(r.raw->>'title',400),'') END,
                CASE WHEN jsonb_typeof(r.raw->'name')='string' THEN nullif(left(r.raw->>'name',400),'') END,r.kind),
            r.source,CASE WHEN jsonb_typeof(r.raw->'model')='string' THEN nullif(left(r.raw->>'model',500),'') END,
            NULL,octet_length(coalesce(e.text,r.text))::bigint,r.received_at,e.created_at)
        INTO membership FROM archive.profile_records r
        LEFT JOIN LATERAL (SELECT text,created_at FROM archive.profile_edits WHERE record_id=r.id ORDER BY version DESC LIMIT 1) e ON true
        WHERE r.id=object_key;
    ELSE
        SELECT archive.library_matches(selected.rule,'event',entity_kind,e.id,e.kind,c.source,c.model,NULL,NULL,e.received_at,NULL)
        INTO membership FROM archive.events e JOIN archive.chats c ON c.id=e.chat_id WHERE e.id=object_key;
    END IF;
    RETURN coalesce(membership,false);
END
$$;
REVOKE ALL ON FUNCTION archive.agent_library_contains(uuid,text,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION archive.agent_library_contains(uuid,text,uuid) TO archive_agent;

GRANT SELECT ON archive.library_links TO archive_agent;
CREATE POLICY agent_read ON archive.library_links FOR SELECT TO archive_agent USING (
    included AND archive.agent_library_contains(library_id,entity,object_id)
);
