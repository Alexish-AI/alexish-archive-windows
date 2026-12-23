-- Privacy and date consistency for versioned DeepSeek Harness events.
-- Applied migrations are immutable. Migration 35 keeps storage and write
-- paths on archive.event_originals, exposes archive.events as the role-aware
-- read surface, and ensures the original row carries its known dates.
--
-- For archive_human and archive_collector the events view is the same
-- immutable original as before. An archive_agent sees the current accepted
-- revision (the original when no revision exists), and only when the event is
-- visible under the existing collection, chat, archive, denial and raw-data
-- rules. Raw originals and superseded rows stay inaccessible to that role.

ALTER TABLE archive.events RENAME TO event_originals;

-- Rows created by record_event_version after migration 31 lacked the explicit
-- date columns even though source_time and received_at were known. Preserve
-- those known values without overwriting a date that is already explicit.
UPDATE archive.event_originals
SET source_created_at=coalesce(source_created_at,source_time),
    archive_added_at=coalesce(archive_added_at,received_at)
WHERE source_created_at IS NULL OR archive_added_at IS NULL;

-- This helper is called from the read view. It must inspect the physical
-- table, otherwise it would recurse through archive.events for an agent.
CREATE OR REPLACE FUNCTION archive.agent_chat_raw_allowed(cid uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
    SELECT session_user<>'archive_agent' OR (archive.chat_allowed(cid) AND NOT EXISTS (
        SELECT 1 FROM archive.agent_material_denials d WHERE d.profile_id=nullif(current_setting('archive.profile',true),'')::uuid
        AND (EXISTS (SELECT 1 FROM archive.event_originals e WHERE e.id=d.event_id AND e.chat_id=cid)
            OR EXISTS (SELECT 1 FROM archive.profile_records r WHERE r.id=d.record_id AND r.origin_chat_id=cid)
            OR EXISTS (SELECT 1 FROM archive.attachments f JOIN archive.messages m ON m.id=f.message_id
                       WHERE f.id=d.file_id AND m.chat_id=cid))
    ))
$$;

-- The index trigger lives on the renamed physical table, so TG_TABLE_NAME is
-- now event_originals. Keep handling events too for compatibility with any
-- relation created from the older definition during recovery.
CREATE OR REPLACE FUNCTION archive.index_insert() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
BEGIN
    CASE TG_TABLE_NAME
        WHEN 'messages' THEN PERFORM archive.index_text('message',NEW.id,0,NEW.text);
        WHEN 'message_edits' THEN PERFORM archive.index_text('message',NEW.message_id,NEW.version,NEW.text);
        WHEN 'events' THEN PERFORM archive.index_text('event',NEW.id,0,archive.searchable_text(NEW.payload));
        WHEN 'event_originals' THEN PERFORM archive.index_text('event',NEW.id,0,archive.searchable_text(NEW.payload));
        WHEN 'event_versions' THEN PERFORM archive.index_text('event',NEW.event_id,NEW.version,archive.searchable_text(NEW.payload));
        WHEN 'profile_records' THEN PERFORM archive.index_text('profile',NEW.id,0,NEW.text);
        WHEN 'profile_edits' THEN PERFORM archive.index_text('profile',NEW.record_id,NEW.version,NEW.text);
    END CASE;
    RETURN NEW;
END
$$;

-- The view owner is the migration role, so the explicit predicate below is
-- the complete SELECT policy for every caller that receives access to it.
-- session_user deliberately remains the authenticated caller inside the
-- SECURITY DEFINER helper functions used here.
CREATE VIEW archive.events AS
SELECT e.id,e.chat_id,
    CASE WHEN session_user='archive_agent' AND v.version IS NOT NULL THEN v.kind ELSE e.kind END AS kind,
    CASE WHEN session_user='archive_agent' AND v.version IS NOT NULL THEN v.payload ELSE e.payload END AS payload,
    e.position,
    CASE WHEN session_user='archive_agent' AND v.version IS NOT NULL THEN v.source_time ELSE e.source_time END AS source_time,
    e.received_at,e.archived_at,e.source_created_at,e.source_updated_at,e.exported_at,
    e.archive_added_at,e.archive_modified_at
FROM archive.event_originals e
LEFT JOIN LATERAL (
    SELECT version,kind,payload,source_time FROM archive.event_versions
    WHERE event_id=e.id ORDER BY version DESC LIMIT 1
) v ON true
WHERE session_user NOT IN ('archive_agent','archive_collector')
   OR (archive.chat_allowed(e.chat_id)
       AND (session_user<>'archive_agent'
            OR (e.archived_at IS NULL
                AND NOT archive.agent_material_denied('event',e.id)
                AND archive.agent_chat_raw_allowed(e.chat_id))));

REVOKE ALL ON archive.events FROM PUBLIC;
GRANT SELECT,INSERT ON archive.events TO archive_collector,archive_agent;
GRANT SELECT,INSERT,UPDATE,DELETE ON archive.events TO archive_human;

-- An agent keeps INSERT through the view for the existing external-write
-- contract, but must not bypass the read surface by querying the physical
-- table directly. Owner and collector keep their historical table access.
REVOKE SELECT ON archive.event_originals FROM archive_agent;

-- The role-aware view calls this helper in its predicate. Its own body first
-- requires session_user='archive_agent', so allowing the view's other limited
-- callers to execute it cannot deny or disclose anything for them.
GRANT EXECUTE ON FUNCTION archive.agent_material_denied(text,uuid) TO archive_human,archive_collector;

-- This agent policy was parsed while archive.events was still a table and
-- would keep addressing the renamed physical rows directly. Recreate it so
-- its event existence check follows the role-aware read view (and therefore
-- the existing agent visibility rules) again.
DROP POLICY IF EXISTS agent_read ON archive.project_links;
CREATE POLICY agent_read ON archive.project_links FOR SELECT TO archive_agent USING (
    included AND EXISTS (SELECT 1 FROM archive.projects p WHERE p.id=project_id) AND (
        EXISTS (SELECT 1 FROM archive.chats c WHERE c.id=chat_id) OR
        EXISTS (SELECT 1 FROM archive.attachments f WHERE f.id=file_id) OR
        EXISTS (SELECT 1 FROM archive.profile_records r WHERE r.id=memory_id) OR
        EXISTS (SELECT 1 FROM archive.events e WHERE e.id=event_id)
    )
);

-- Keep ordinary INSERT/UPDATE/DELETE statements and synthetic maintenance
-- scripts working through archive.events. Application write paths use the
-- physical table directly; these invoker-rights triggers preserve the same
-- RLS and privilege checks for callers of the compatibility surface.
CREATE FUNCTION archive.event_view_insert() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog,archive AS $$
BEGIN
    INSERT INTO archive.event_originals(id,chat_id,kind,payload,position,source_time,received_at,
        archived_at,source_created_at,source_updated_at,exported_at,archive_added_at,archive_modified_at)
    VALUES(NEW.id,NEW.chat_id,NEW.kind,NEW.payload,NEW.position,NEW.source_time,coalesce(NEW.received_at,now()),
        NEW.archived_at,coalesce(NEW.source_created_at,NEW.source_time),NEW.source_updated_at,NEW.exported_at,
        coalesce(NEW.archive_added_at,NEW.received_at,now()),NEW.archive_modified_at);
    RETURN NEW;
END $$;

CREATE FUNCTION archive.event_view_update() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog,archive AS $$
BEGIN
    UPDATE archive.event_originals SET id=NEW.id,chat_id=NEW.chat_id,kind=NEW.kind,payload=NEW.payload,
        position=NEW.position,source_time=NEW.source_time,received_at=NEW.received_at,archived_at=NEW.archived_at,
        source_created_at=NEW.source_created_at,source_updated_at=NEW.source_updated_at,exported_at=NEW.exported_at,
        archive_added_at=NEW.archive_added_at,archive_modified_at=NEW.archive_modified_at
    WHERE id=OLD.id RETURNING * INTO NEW;
    IF NOT FOUND THEN RETURN NULL; END IF;
    RETURN NEW;
END $$;

CREATE FUNCTION archive.event_view_delete() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog,archive AS $$
BEGIN
    DELETE FROM archive.event_originals WHERE id=OLD.id RETURNING * INTO NEW;
    IF NOT FOUND THEN RETURN NULL; END IF;
    RETURN NEW;
END $$;

REVOKE ALL ON FUNCTION archive.event_view_insert() FROM PUBLIC;
REVOKE ALL ON FUNCTION archive.event_view_update() FROM PUBLIC;
REVOKE ALL ON FUNCTION archive.event_view_delete() FROM PUBLIC;

CREATE TRIGGER event_view_insert INSTEAD OF INSERT ON archive.events
    FOR EACH ROW EXECUTE FUNCTION archive.event_view_insert();
CREATE TRIGGER event_view_update INSTEAD OF UPDATE ON archive.events
    FOR EACH ROW EXECUTE FUNCTION archive.event_view_update();
CREATE TRIGGER event_view_delete INSTEAD OF DELETE ON archive.events
    FOR EACH ROW EXECUTE FUNCTION archive.event_view_delete();

-- Existing versioning contract, now writing to the physical table. New
-- originals receive both explicit known dates from the first observation.
CREATE OR REPLACE FUNCTION archive.record_event_version(
    p_id uuid, p_chat_id uuid, p_kind text, p_payload jsonb, p_source_time timestamptz)
RETURNS integer
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
DECLARE
    current_profile uuid;
    expected_kind text;
    authorized_chat uuid;
    original archive.event_originals%ROWTYPE;
    latest archive.event_versions%ROWTYPE;
    next_position bigint;
    next_version integer;
BEGIN
    IF session_user NOT IN ('archive_human','archive_collector','archive_agent') THEN
        RAISE EXCEPTION 'Event history is not writable' USING ERRCODE='42501';
    END IF;
    IF p_id IS NULL OR p_chat_id IS NULL OR p_kind IS NULL OR p_payload IS NULL THEN
        RAISE EXCEPTION 'An event version requires an id, chat, kind and payload' USING ERRCODE='22023';
    END IF;

    IF session_user='archive_human' THEN
        SELECT c.id INTO authorized_chat FROM archive.chats c
        WHERE c.id=p_chat_id AND c.source='DeepSeek Harness'
        FOR UPDATE;
    ELSE
        expected_kind := CASE session_user WHEN 'archive_collector' THEN 'collector' ELSE 'agent' END;
        current_profile := nullif(current_setting('archive.profile',true),'')::uuid;
        SELECT c.id INTO authorized_chat
        FROM archive.chats c
        WHERE c.id=p_chat_id AND c.source='DeepSeek Harness'
          AND EXISTS (
              SELECT 1 FROM archive.profiles p
              JOIN archive.profile_collections pc ON pc.profile_id=p.id
              WHERE p.id=current_profile AND p.enabled AND p.kind=expected_kind
                AND pc.collection_id=c.collection_id AND pc.can_write
          )
          AND (expected_kind<>'agent' OR archive.chat_allowed(c.id,true))
        FOR UPDATE OF c;
    END IF;
    IF authorized_chat IS NULL THEN
        RAISE EXCEPTION 'Event history is not writable' USING ERRCODE='42501';
    END IF;

    SELECT coalesce(max(position),0)+1 INTO next_position
    FROM archive.event_originals WHERE chat_id=p_chat_id;
    INSERT INTO archive.event_originals(id,chat_id,kind,payload,source_time,position,source_created_at,archive_added_at)
    VALUES(p_id,p_chat_id,p_kind,p_payload,p_source_time,next_position,p_source_time,now())
    ON CONFLICT (id) DO NOTHING;
    IF FOUND THEN RETURN 0; END IF;

    SELECT * INTO original FROM archive.event_originals e WHERE e.id=p_id FOR UPDATE;
    IF NOT FOUND OR original.chat_id IS DISTINCT FROM p_chat_id THEN
        RAISE EXCEPTION 'Event history is not writable' USING ERRCODE='42501';
    END IF;

    SELECT * INTO latest FROM archive.event_versions v
    WHERE v.event_id=p_id ORDER BY v.version DESC LIMIT 1;
    IF FOUND THEN
        IF latest.kind IS NOT DISTINCT FROM p_kind
           AND latest.payload=p_payload
           AND latest.source_time IS NOT DISTINCT FROM p_source_time THEN
            RETURN latest.version;
        END IF;
        next_version := latest.version+1;
    ELSE
        IF original.kind IS NOT DISTINCT FROM p_kind
           AND original.payload=p_payload
           AND original.source_time IS NOT DISTINCT FROM p_source_time THEN
            RETURN 0;
        END IF;
        next_version := 1;
    END IF;

    INSERT INTO archive.event_versions(event_id,version,kind,payload,source_time)
    VALUES(p_id,next_version,p_kind,p_payload,p_source_time);
    RETURN next_version;
END
$$;

-- Serialize the rebuild with writers to the physical event table.
CREATE OR REPLACE FUNCTION archive.lock_search_sources() RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
BEGIN
    LOCK TABLE archive.messages, archive.message_edits, archive.event_originals,
        archive.event_versions, archive.profile_records, archive.profile_edits,
        archive.search_chunks IN EXCLUSIVE MODE;
END $$;

-- A one-time ticket for an archived event must also return only the current
-- accepted revision. The definer reads the physical tables directly because
-- an agent's ordinary read surface intentionally excludes archived events.
CREATE OR REPLACE FUNCTION archive.agent_redeem_archive(ticket uuid,offset_chars integer,take_chars integer,text_only boolean) RETURNS jsonb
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
        SELECT jsonb_build_object('id',e.id,'kind',coalesce(v.kind,e.kind),
                                  'text',substring(coalesce(v.payload,e.payload)::text FROM offset_chars+1 FOR take_chars),
                                  'length',length(coalesce(v.payload,e.payload)::text))
        INTO result FROM archive.event_originals e
        LEFT JOIN LATERAL (
            SELECT kind,payload FROM archive.event_versions WHERE event_id=e.id ORDER BY version DESC LIMIT 1
        ) v ON true
        WHERE e.id=permit.object_id AND e.archived_at=permit.archive_mark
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
