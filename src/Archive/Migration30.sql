-- DSH technical events are immutable originals with append-only revisions.
-- Version 0 is the row in archive.events. Changed observations are stored in
-- archive.event_versions by archive.record_event_version; nothing overwrites
-- an accepted original or an accepted revision.
--
-- Migration27 let the shared collector role UPDATE every event in a writable
-- collection. That was too broad: collectors only need to append a revision
-- through the checked security-definer function below.
REVOKE UPDATE ON archive.events FROM archive_collector;
DROP POLICY IF EXISTS external_event_update ON archive.events;

CREATE TABLE archive.event_versions (
    event_id uuid NOT NULL REFERENCES archive.events(id) ON DELETE CASCADE,
    version integer NOT NULL CHECK (version > 0),
    kind text NOT NULL,
    payload jsonb NOT NULL,
    source_time timestamptz,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (event_id, version)
);

ALTER TABLE archive.event_versions ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.event_versions FORCE ROW LEVEL SECURITY;

-- History is readable under the same restrictions as its original event.
-- There is deliberately no INSERT/UPDATE/DELETE grant or write policy for an
-- external role: only record_event_version appends.
GRANT SELECT ON archive.event_versions TO archive_human,archive_collector,archive_agent;
CREATE POLICY human ON archive.event_versions FOR SELECT TO archive_human USING (true);

CREATE FUNCTION archive.event_version_allowed(eid uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
    SELECT EXISTS (
        SELECT 1 FROM archive.events e
        WHERE e.id=eid AND archive.chat_allowed(e.chat_id)
          AND (session_user <> 'archive_agent' OR (
              e.archived_at IS NULL
              AND NOT archive.agent_material_denied('event',e.id)
              AND archive.agent_chat_raw_allowed(e.chat_id)
          ))
    )
$$;
REVOKE ALL ON FUNCTION archive.event_version_allowed(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION archive.event_version_allowed(uuid) TO archive_collector,archive_agent;

CREATE POLICY external_event_version_read ON archive.event_versions
    FOR SELECT TO archive_collector,archive_agent
    USING (archive.event_version_allowed(event_id));

-- The only write path for an existing event. The owner role bypasses RLS as
-- before; external roles must be enabled, match the database role, be allowed
-- to write the chat's collection, and target an existing DSH chat. The event
-- row lock serializes concurrent appends per event. No caller-controlled SQL
-- is executed and no existing content is updated.
CREATE FUNCTION archive.record_event_version(
    p_id uuid, p_chat_id uuid, p_kind text, p_payload jsonb, p_source_time timestamptz)
RETURNS integer
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
DECLARE
    current_profile uuid;
    expected_kind text;
    authorized_chat uuid;
    original archive.events%ROWTYPE;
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

    -- A new event is still created by INSERT into events. Its RLS check is
    -- mirrored above for external roles, so this function cannot insert into
    -- a chat or collection the caller is not allowed to write.
    SELECT coalesce(max(position),0)+1 INTO next_position
    FROM archive.events WHERE chat_id=p_chat_id;
    INSERT INTO archive.events(id,chat_id,kind,payload,source_time,position)
    VALUES(p_id,p_chat_id,p_kind,p_payload,p_source_time,next_position)
    ON CONFLICT (id) DO NOTHING;
    IF FOUND THEN RETURN 0; END IF;

    SELECT * INTO original FROM archive.events e WHERE e.id=p_id FOR UPDATE;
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
REVOKE ALL ON FUNCTION archive.record_event_version(uuid,uuid,text,jsonb,timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION archive.record_event_version(uuid,uuid,text,jsonb,timestamptz)
    TO archive_human,archive_collector,archive_agent;

-- Index every accepted revision under its integer version. The original row
-- keeps version 0. Inserts happen in the same transaction as the revision;
-- cancellation or a rejected write leaves neither a version nor fragments.
CREATE OR REPLACE FUNCTION archive.index_insert() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
BEGIN
    CASE TG_TABLE_NAME
        WHEN 'messages' THEN PERFORM archive.index_text('message',NEW.id,0,NEW.text);
        WHEN 'message_edits' THEN PERFORM archive.index_text('message',NEW.message_id,NEW.version,NEW.text);
        WHEN 'events' THEN PERFORM archive.index_text('event',NEW.id,0,archive.searchable_text(NEW.payload));
        WHEN 'event_versions' THEN PERFORM archive.index_text('event',NEW.event_id,NEW.version,archive.searchable_text(NEW.payload));
        WHEN 'profile_records' THEN PERFORM archive.index_text('profile',NEW.id,0,NEW.text);
        WHEN 'profile_edits' THEN PERFORM archive.index_text('profile',NEW.record_id,NEW.version,NEW.text);
    END CASE;
    RETURN NEW;
END
$$;
REVOKE ALL ON FUNCTION archive.index_insert() FROM PUBLIC;
CREATE TRIGGER index_event_version AFTER INSERT ON archive.event_versions
    FOR EACH ROW EXECUTE FUNCTION archive.index_insert();
