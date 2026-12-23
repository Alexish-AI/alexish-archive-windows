REVOKE CREATE ON SCHEMA public FROM PUBLIC;
CREATE SCHEMA archive;
GRANT USAGE ON SCHEMA archive TO archive_human,archive_collector,archive_agent;
CREATE TABLE archive.collections(id uuid PRIMARY KEY, name text NOT NULL UNIQUE);
CREATE TABLE archive.profiles(id uuid PRIMARY KEY, name text NOT NULL, kind text NOT NULL CHECK(kind IN ('collector','agent')), token_hash text NOT NULL UNIQUE, enabled boolean NOT NULL DEFAULT true);
CREATE TABLE archive.profile_collections(profile_id uuid NOT NULL REFERENCES archive.profiles, collection_id uuid NOT NULL REFERENCES archive.collections, can_read boolean NOT NULL, can_write boolean NOT NULL, PRIMARY KEY(profile_id,collection_id));
CREATE TABLE archive.chats(id uuid PRIMARY KEY, collection_id uuid NOT NULL REFERENCES archive.collections, source text NOT NULL, account text NOT NULL, external_id text NOT NULL, title text NOT NULL, url text, model text, created_at timestamptz NOT NULL DEFAULT now(), model_access boolean NOT NULL DEFAULT true, hidden boolean NOT NULL DEFAULT false, UNIQUE(source,account,external_id));
CREATE TABLE archive.messages(id uuid PRIMARY KEY, chat_id uuid NOT NULL REFERENCES archive.chats, external_id text NOT NULL, role text NOT NULL, text text NOT NULL, raw jsonb NOT NULL, parent_id text, position bigint NOT NULL, source_time timestamptz, received_at timestamptz NOT NULL DEFAULT now(), hash text NOT NULL, search tsvector GENERATED ALWAYS AS (to_tsvector('russian',text)) STORED, UNIQUE(chat_id,external_id));
CREATE INDEX messages_chat ON archive.messages(chat_id);
CREATE INDEX messages_search ON archive.messages USING gin(search);
CREATE TABLE archive.message_variants(id uuid PRIMARY KEY, message_id uuid NOT NULL REFERENCES archive.messages, text text NOT NULL, raw jsonb NOT NULL, hash text NOT NULL, received_at timestamptz NOT NULL DEFAULT now(), UNIQUE(message_id,hash));
CREATE TABLE archive.message_edits(message_id uuid NOT NULL REFERENCES archive.messages, version integer NOT NULL, text text NOT NULL, created_at timestamptz NOT NULL DEFAULT now(), search tsvector GENERATED ALWAYS AS (to_tsvector('russian',text)) STORED, PRIMARY KEY(message_id,version));
CREATE INDEX edits_search ON archive.message_edits USING gin(search);
CREATE TABLE archive.events(id uuid PRIMARY KEY, chat_id uuid NOT NULL REFERENCES archive.chats, kind text NOT NULL, payload jsonb NOT NULL, position bigint NOT NULL, source_time timestamptz, received_at timestamptz NOT NULL DEFAULT now());
CREATE INDEX events_chat ON archive.events(chat_id);
CREATE TABLE archive.attachments(id uuid PRIMARY KEY, message_id uuid NOT NULL REFERENCES archive.messages, external_id text NOT NULL, name text NOT NULL, mime text NOT NULL, sha256 text NOT NULL CHECK(sha256 ~ '^[a-f0-9]{64}$'), size bigint NOT NULL CHECK(size>=0), received_at timestamptz NOT NULL DEFAULT now(), UNIQUE(message_id,external_id,sha256));
CREATE TABLE archive.profile_records(id uuid PRIMARY KEY, collection_id uuid NOT NULL REFERENCES archive.collections, source text NOT NULL, account text NOT NULL, external_id text NOT NULL, kind text NOT NULL, text text NOT NULL, raw jsonb NOT NULL, origin_chat_id uuid REFERENCES archive.chats, model_access boolean NOT NULL DEFAULT false, received_at timestamptz NOT NULL DEFAULT now(), UNIQUE(source,account,external_id));
CREATE TABLE archive.profile_variants(id uuid PRIMARY KEY, record_id uuid NOT NULL REFERENCES archive.profile_records, text text NOT NULL, raw jsonb NOT NULL, hash text NOT NULL, received_at timestamptz NOT NULL DEFAULT now(), UNIQUE(record_id,hash));
CREATE TABLE archive.profile_edits(record_id uuid NOT NULL REFERENCES archive.profile_records, version integer NOT NULL, text text NOT NULL, created_at timestamptz NOT NULL DEFAULT now(), PRIMARY KEY(record_id,version));
CREATE TABLE archive.collector_offsets(path text PRIMARY KEY, identity text NOT NULL, position bigint NOT NULL, anchor text NOT NULL, updated_at timestamptz NOT NULL DEFAULT now());
CREATE TABLE archive.audit(id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, action text NOT NULL, target uuid, payload jsonb NOT NULL, created_at timestamptz NOT NULL DEFAULT now());

CREATE FUNCTION archive.collection_allowed(cid uuid, write_access boolean) RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
 SELECT EXISTS(SELECT 1 FROM archive.profile_collections pc JOIN archive.profiles p ON p.id=pc.profile_id WHERE pc.collection_id=cid AND p.id=nullif(current_setting('archive.profile',true),'')::uuid AND p.enabled AND p.kind=CASE session_user WHEN 'archive_agent' THEN 'agent' WHEN 'archive_collector' THEN 'collector' ELSE '' END AND CASE WHEN write_access THEN pc.can_write ELSE pc.can_read END)
$$;
-- session_user remains the authenticated database role inside SECURITY DEFINER functions.
CREATE FUNCTION archive.chat_allowed(cid uuid, write_access boolean DEFAULT false) RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
 SELECT EXISTS(SELECT 1 FROM archive.chats c WHERE c.id=cid AND archive.collection_allowed(c.collection_id,write_access) AND (session_user='archive_collector' OR (c.model_access AND NOT c.hidden)))
$$;
CREATE FUNCTION archive.message_allowed(mid uuid, write_access boolean DEFAULT false) RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
 SELECT archive.chat_allowed(m.chat_id,write_access) FROM archive.messages m WHERE m.id=mid
$$;
CREATE FUNCTION archive.profile_allowed(rid uuid, write_access boolean DEFAULT false) RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
 SELECT archive.collection_allowed(r.collection_id,write_access) AND (session_user='archive_collector' OR (r.model_access AND (r.origin_chat_id IS NULL OR archive.chat_allowed(r.origin_chat_id,write_access)))) FROM archive.profile_records r WHERE r.id=rid
$$;
REVOKE ALL ON ALL FUNCTIONS IN SCHEMA archive FROM PUBLIC;
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA archive TO archive_human,archive_collector,archive_agent;
GRANT SELECT,INSERT,UPDATE,DELETE ON ALL TABLES IN SCHEMA archive TO archive_human;
GRANT USAGE ON ALL SEQUENCES IN SCHEMA archive TO archive_human;
GRANT SELECT ON archive.collections TO archive_collector,archive_agent;
GRANT SELECT,INSERT ON archive.chats,archive.messages,archive.message_variants,archive.events,archive.attachments,archive.profile_records,archive.profile_variants TO archive_collector,archive_agent;
GRANT SELECT ON archive.message_edits,archive.profile_edits TO archive_agent;
GRANT SELECT,INSERT,UPDATE ON archive.collector_offsets TO archive_collector;

DO $$ DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY['collections','chats','messages','message_variants','message_edits','events','attachments','profile_records','profile_variants','profile_edits'] LOOP
   EXECUTE format('ALTER TABLE archive.%I ENABLE ROW LEVEL SECURITY',t);
   EXECUTE format('ALTER TABLE archive.%I FORCE ROW LEVEL SECURITY',t);
   EXECUTE format('CREATE POLICY human ON archive.%I TO archive_human USING (true) WITH CHECK (true)',t);
 END LOOP;
END $$;
CREATE POLICY external_collections ON archive.collections FOR SELECT TO archive_agent,archive_collector USING(archive.collection_allowed(id,false) OR archive.collection_allowed(id,true));
CREATE POLICY external_chat_read ON archive.chats FOR SELECT TO archive_agent,archive_collector USING(archive.chat_allowed(id));
CREATE POLICY external_chat_insert ON archive.chats FOR INSERT TO archive_agent,archive_collector WITH CHECK(archive.collection_allowed(collection_id,true) AND model_access AND NOT hidden);
CREATE POLICY external_message_read ON archive.messages FOR SELECT TO archive_agent,archive_collector USING(archive.chat_allowed(chat_id));
CREATE POLICY external_message_insert ON archive.messages FOR INSERT TO archive_agent,archive_collector WITH CHECK(archive.chat_allowed(chat_id,true));
CREATE POLICY external_variant_read ON archive.message_variants FOR SELECT TO archive_agent,archive_collector USING(archive.message_allowed(message_id));
CREATE POLICY external_variant_insert ON archive.message_variants FOR INSERT TO archive_agent,archive_collector WITH CHECK(archive.message_allowed(message_id,true));
CREATE POLICY external_edit_read ON archive.message_edits FOR SELECT TO archive_agent USING(archive.message_allowed(message_id));
CREATE POLICY external_event_read ON archive.events FOR SELECT TO archive_agent,archive_collector USING(archive.chat_allowed(chat_id));
CREATE POLICY external_event_insert ON archive.events FOR INSERT TO archive_agent,archive_collector WITH CHECK(archive.chat_allowed(chat_id,true));
CREATE POLICY external_file_read ON archive.attachments FOR SELECT TO archive_agent,archive_collector USING(archive.message_allowed(message_id));
CREATE POLICY external_file_insert ON archive.attachments FOR INSERT TO archive_agent,archive_collector WITH CHECK(archive.message_allowed(message_id,true));
CREATE POLICY external_profile_read ON archive.profile_records FOR SELECT TO archive_agent,archive_collector USING(archive.profile_allowed(id));
CREATE POLICY external_profile_insert ON archive.profile_records FOR INSERT TO archive_collector WITH CHECK(archive.collection_allowed(collection_id,true) AND NOT model_access);
CREATE POLICY external_profile_variant_read ON archive.profile_variants FOR SELECT TO archive_agent,archive_collector USING(archive.profile_allowed(record_id));
CREATE POLICY external_profile_variant_insert ON archive.profile_variants FOR INSERT TO archive_collector WITH CHECK(archive.profile_allowed(record_id,true));
CREATE POLICY external_profile_edit_read ON archive.profile_edits FOR SELECT TO archive_agent USING(archive.profile_allowed(record_id));
