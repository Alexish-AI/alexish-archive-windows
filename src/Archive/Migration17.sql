CREATE TABLE archive.agent_material_denials (
    profile_id uuid NOT NULL REFERENCES archive.profiles(id) ON DELETE CASCADE,
    file_id uuid REFERENCES archive.attachments(id) ON DELETE CASCADE,
    record_id uuid REFERENCES archive.profile_records(id) ON DELETE CASCADE,
    event_id uuid REFERENCES archive.events(id) ON DELETE CASCADE,
    entity text GENERATED ALWAYS AS (CASE WHEN file_id IS NOT NULL THEN 'file'
        WHEN record_id IS NOT NULL THEN 'memory' WHEN event_id IS NOT NULL THEN 'event' END) STORED NOT NULL,
    object_id uuid GENERATED ALWAYS AS (coalesce(file_id,record_id,event_id)) STORED NOT NULL,
    CHECK (num_nonnulls(file_id,record_id,event_id)=1),
    PRIMARY KEY (entity,object_id,profile_id)
);
CREATE INDEX agent_material_denials_file ON archive.agent_material_denials(file_id) WHERE file_id IS NOT NULL;
CREATE INDEX agent_material_denials_record ON archive.agent_material_denials(record_id) WHERE record_id IS NOT NULL;
CREATE INDEX agent_material_denials_event ON archive.agent_material_denials(event_id) WHERE event_id IS NOT NULL;

ALTER TABLE archive.agent_material_denials ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.agent_material_denials FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT, DELETE ON archive.agent_material_denials TO archive_human;
CREATE POLICY human ON archive.agent_material_denials TO archive_human USING (true) WITH CHECK (true);

CREATE FUNCTION archive.agent_material_denied(kind text,id uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
    SELECT session_user='archive_agent' AND EXISTS (
        SELECT 1 FROM archive.agent_material_denials d WHERE d.entity=kind AND d.object_id=id
        AND d.profile_id=nullif(current_setting('archive.profile',true),'')::uuid
    )
$$;
REVOKE ALL ON FUNCTION archive.agent_material_denied(text,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION archive.agent_material_denied(text,uuid) TO archive_agent;

CREATE POLICY agent_material_access ON archive.attachments AS RESTRICTIVE FOR SELECT TO archive_agent
    USING (NOT archive.agent_material_denied('file',id));
CREATE POLICY agent_material_access ON archive.events AS RESTRICTIVE FOR SELECT TO archive_agent
    USING (NOT archive.agent_material_denied('event',id));

-- Keep the existing function OID so prior RLS policies and functions pick up the check.
CREATE OR REPLACE FUNCTION archive.profile_allowed(rid uuid,write_access boolean DEFAULT false) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
    SELECT (archive.collection_allowed(r.collection_id,write_access) OR
            (session_user='archive_collector' AND archive.collection_allowed(r.collection_id,true)))
        AND (session_user='archive_collector' OR (
            r.archived_at IS NULL AND r.model_access AND NOT archive.agent_material_denied('memory',rid) AND
            (r.origin_chat_id IS NULL OR archive.chat_allowed(r.origin_chat_id,write_access)) AND
            (NOT r.derived_from_chats OR NOT EXISTS (
                SELECT 1 FROM archive.chats c WHERE c.collection_id=r.collection_id AND c.account=r.account
                AND (NOT c.model_access OR c.hidden OR EXISTS (
                    SELECT 1 FROM archive.agent_chat_denials d
                    WHERE d.chat_id=c.id AND d.profile_id=nullif(current_setting('archive.profile',true),'')::uuid
                ))
            ))
        ))
    FROM archive.profile_records r WHERE r.id=rid
$$;

ALTER FUNCTION archive.agent_library_contains(uuid,text,uuid) RENAME TO agent_library_contains_before_material_denials;
CREATE FUNCTION archive.agent_library_contains(library uuid,entity_kind text,object_key uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
    SELECT NOT archive.agent_material_denied(entity_kind,object_key) AND
           archive.agent_library_contains_before_material_denials(library,entity_kind,object_key)
$$;
ALTER POLICY agent_read ON archive.library_links USING (included AND archive.agent_library_contains(library_id,entity,object_id));
REVOKE ALL ON FUNCTION archive.agent_library_contains_before_material_denials(uuid,text,uuid) FROM PUBLIC,archive_agent;
REVOKE ALL ON FUNCTION archive.agent_library_contains(uuid,text,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION archive.agent_library_contains(uuid,text,uuid) TO archive_agent;

CREATE FUNCTION archive.agent_attachment_ref_denied(mid uuid,external text) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
    SELECT session_user='archive_agent' AND archive.message_allowed(mid) AND EXISTS (
        SELECT 1 FROM archive.attachments f WHERE f.message_id=mid AND f.external_id=external
        AND archive.agent_material_denied('file',f.id)
    )
$$;
REVOKE ALL ON FUNCTION archive.agent_attachment_ref_denied(uuid,text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION archive.agent_attachment_ref_denied(uuid,text) TO archive_agent;
CREATE POLICY agent_attachment_ref_access ON archive.attachment_refs AS RESTRICTIVE FOR SELECT TO archive_agent
    USING (NOT archive.agent_attachment_ref_denied(message_id,external_id));

-- Provider metadata may carry copies of binary assets or technical payloads.
CREATE FUNCTION archive.agent_chat_raw_allowed(cid uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
    SELECT session_user<>'archive_agent' OR (archive.chat_allowed(cid) AND NOT EXISTS (
        SELECT 1 FROM archive.agent_material_denials d WHERE d.profile_id=nullif(current_setting('archive.profile',true),'')::uuid
        AND (EXISTS (SELECT 1 FROM archive.events e WHERE e.id=d.event_id AND e.chat_id=cid)
            OR EXISTS (SELECT 1 FROM archive.profile_records r WHERE r.id=d.record_id AND r.origin_chat_id=cid)
            OR EXISTS (SELECT 1 FROM archive.attachments f JOIN archive.messages m ON m.id=f.message_id
                       WHERE f.id=d.file_id AND m.chat_id=cid))
    ))
$$;
CREATE INDEX agent_material_denials_profile ON archive.agent_material_denials(profile_id);
REVOKE ALL ON FUNCTION archive.agent_chat_raw_allowed(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION archive.agent_chat_raw_allowed(uuid) TO archive_agent,archive_human,archive_collector;

CREATE POLICY agent_chat_payload_access ON archive.events AS RESTRICTIVE FOR SELECT TO archive_agent
    USING (archive.agent_chat_raw_allowed(chat_id));

CREATE OR REPLACE FUNCTION archive.search_record_allowed(k text,r uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
    SELECT CASE k
        WHEN 'message' THEN archive.message_allowed(r)
        WHEN 'profile' THEN archive.profile_allowed(r)
        WHEN 'event' THEN (SELECT archived_at IS NULL AND archive.chat_allowed(chat_id)
            AND archive.agent_chat_raw_allowed(chat_id) FROM archive.events WHERE id=r)
        ELSE false END
$$;
