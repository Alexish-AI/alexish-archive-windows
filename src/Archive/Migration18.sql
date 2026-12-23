CREATE TABLE archive.agent_archive_tickets (
    id uuid PRIMARY KEY,
    profile_id uuid NOT NULL REFERENCES archive.profiles(id) ON DELETE CASCADE,
    entity text NOT NULL CHECK (entity IN ('chat','file','memory','event','project')),
    object_id uuid NOT NULL,
    expires_at timestamptz NOT NULL,
    archive_mark timestamptz NOT NULL,
    used_at timestamptz,
    revoked_at timestamptz
);
CREATE INDEX agent_archive_tickets_object ON archive.agent_archive_tickets(entity,object_id,expires_at DESC);
ALTER TABLE archive.agent_archive_tickets ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.agent_archive_tickets FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT, UPDATE, DELETE ON archive.agent_archive_tickets TO archive_human;
CREATE POLICY human ON archive.agent_archive_tickets TO archive_human USING (true) WITH CHECK (true);

-- A dedicated read does not alter the ordinary read/search policies. The only
-- relaxed condition is the archive flag on the exact requested object.
CREATE FUNCTION archive.agent_archive_chat_ok(cid uuid,allow_archived boolean) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
    SELECT EXISTS (SELECT 1 FROM archive.chats c WHERE c.id=cid AND c.model_access
        AND (NOT c.hidden OR allow_archived AND c.archived_at IS NOT NULL)
        AND archive.collection_allowed(c.collection_id,false)
        AND NOT EXISTS (SELECT 1 FROM archive.agent_chat_denials d WHERE d.chat_id=c.id
                        AND d.profile_id=nullif(current_setting('archive.profile',true),'')::uuid))
$$;
REVOKE ALL ON FUNCTION archive.agent_archive_chat_ok(uuid,boolean) FROM PUBLIC;

CREATE FUNCTION archive.agent_redeem_archive(ticket uuid,offset_chars integer,take_chars integer,text_only boolean) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
DECLARE
    permit archive.agent_archive_tickets%ROWTYPE;
    current_profile uuid;
    result jsonb;
BEGIN
    IF session_user<>'archive_agent' OR offset_chars<0 OR take_chars NOT BETWEEN 1 AND 10000 THEN RETURN NULL; END IF;
    current_profile := nullif(current_setting('archive.profile',true),'')::uuid;
    SELECT * INTO permit FROM archive.agent_archive_tickets g WHERE g.id=ticket AND g.profile_id=current_profile
        AND g.expires_at>clock_timestamp() AND g.used_at IS NULL AND g.revoked_at IS NULL FOR UPDATE;
    IF NOT FOUND OR NOT EXISTS (SELECT 1 FROM archive.profiles p WHERE p.id=current_profile AND p.enabled AND p.kind='agent')
        THEN RETURN NULL; END IF;
    IF archive.agent_material_denied(permit.entity,permit.object_id) THEN RETURN NULL; END IF;

    CASE permit.entity
    WHEN 'chat' THEN
        IF NOT archive.agent_archive_chat_ok(permit.object_id,true) THEN RETURN NULL; END IF;
        SELECT jsonb_build_object('id',c.id,'title',coalesce(t.title,c.title),'messages',(
            SELECT coalesce(jsonb_agg(jsonb_build_object('id',q.id,'role',q.role,'text',q.text) ORDER BY q.position,q.id),'[]')
            FROM (SELECT m.id,m.role,left(coalesce(e.text,m.text),take_chars) text,m.position
                FROM archive.messages m LEFT JOIN LATERAL (SELECT text FROM archive.message_edits WHERE message_id=m.id ORDER BY version DESC LIMIT 1) e ON true
                WHERE m.chat_id=c.id ORDER BY m.position,m.id LIMIT 40 OFFSET offset_chars) q
        )) INTO result FROM archive.chats c
        LEFT JOIN LATERAL (SELECT title FROM archive.chat_edits WHERE chat_id=c.id ORDER BY version DESC LIMIT 1) t ON true
        WHERE c.id=permit.object_id AND c.hidden AND c.archived_at=permit.archive_mark;
    WHEN 'memory' THEN
        SELECT jsonb_build_object('id',r.id,'kind',r.kind,'text',substring(coalesce(e.text,r.text) FROM offset_chars+1 FOR take_chars),
                                  'length',length(coalesce(e.text,r.text)))
        INTO result FROM archive.profile_records r
        LEFT JOIN LATERAL (SELECT text FROM archive.profile_edits WHERE record_id=r.id ORDER BY version DESC LIMIT 1) e ON true
        WHERE r.id=permit.object_id AND r.archived_at=permit.archive_mark AND r.model_access
          AND archive.collection_allowed(r.collection_id,false)
          AND (r.origin_chat_id IS NULL OR archive.agent_archive_chat_ok(r.origin_chat_id,false))
          AND (NOT r.derived_from_chats OR NOT EXISTS (
              SELECT 1 FROM archive.chats c WHERE c.collection_id=r.collection_id AND c.account=r.account
              AND NOT archive.agent_archive_chat_ok(c.id,false)));
    WHEN 'event' THEN
        SELECT jsonb_build_object('id',e.id,'kind',e.kind,'text',substring(e.payload::text FROM offset_chars+1 FOR take_chars),
                                  'length',length(e.payload::text))
        INTO result FROM archive.events e WHERE e.id=permit.object_id AND e.archived_at=permit.archive_mark
          AND archive.agent_archive_chat_ok(e.chat_id,false) AND archive.agent_chat_raw_allowed(e.chat_id);
    WHEN 'file' THEN
        SELECT jsonb_build_object('id',f.id,'messageId',f.message_id,'name',f.name,'mime',f.mime,'size',f.size,'sha256',f.sha256)
        INTO result FROM archive.attachments f JOIN archive.messages m ON m.id=f.message_id
        WHERE f.id=permit.object_id AND f.archived_at=permit.archive_mark AND archive.agent_archive_chat_ok(m.chat_id,false);
    WHEN 'project' THEN
        IF NOT archive.agent_project_allowed(permit.object_id) THEN RETURN NULL; END IF;
        SELECT jsonb_build_object('id',p.id,'name',p.name,'items',(
            SELECT coalesce(jsonb_agg(jsonb_build_object('entity',q.entity,'id',q.object_id) ORDER BY q.entity,q.object_id),'[]')
            FROM (SELECT l.entity,l.object_id FROM archive.project_links l WHERE l.project_id=p.id AND l.included AND (
                l.entity='chat' AND archive.chat_allowed(l.object_id) OR
                l.entity='memory' AND archive.profile_allowed(l.object_id) OR
                l.entity='event' AND archive.search_record_allowed('event',l.object_id) OR
                l.entity='file' AND NOT archive.agent_material_denied('file',l.object_id) AND EXISTS (
                    SELECT 1 FROM archive.attachments f WHERE f.id=l.object_id AND f.archived_at IS NULL AND archive.message_allowed(f.message_id)
                )) ORDER BY l.entity,l.object_id LIMIT 40 OFFSET offset_chars) q))
        INTO result FROM archive.projects p WHERE p.id=permit.object_id AND p.archived_at=permit.archive_mark;
    END CASE;
    IF result IS NULL THEN RETURN NULL; END IF;
    IF permit.entity='file' AND text_only THEN RETURN jsonb_build_object('entity','file','unconsumed',true); END IF;
    UPDATE archive.agent_archive_tickets SET used_at=clock_timestamp()
        WHERE id=permit.id AND expires_at>clock_timestamp();
    IF NOT FOUND THEN RETURN NULL; END IF;
    RETURN jsonb_build_object('entity',permit.entity,'data',result);
END
$$;
REVOKE ALL ON FUNCTION archive.agent_redeem_archive(uuid,integer,integer,boolean) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION archive.agent_redeem_archive(uuid,integer,integer,boolean) TO archive_agent;
