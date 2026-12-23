CREATE TABLE archive.attachment_refs(id uuid PRIMARY KEY, message_id uuid NOT NULL REFERENCES archive.messages, external_id text NOT NULL, name text NOT NULL, mime text NOT NULL, raw jsonb NOT NULL, received_at timestamptz NOT NULL DEFAULT now(), UNIQUE(message_id,external_id));
CREATE INDEX attachment_refs_message ON archive.attachment_refs(message_id);
CREATE INDEX attachments_message ON archive.attachments(message_id);
CREATE TABLE archive.source_files(id uuid PRIMARY KEY, source text NOT NULL, account text NOT NULL, name text NOT NULL, mime text NOT NULL, sha256 text NOT NULL CHECK(sha256 ~ '^[a-f0-9]{64}$'), size bigint NOT NULL CHECK(size>=0), received_at timestamptz NOT NULL DEFAULT now(), UNIQUE(source,account,sha256));
CREATE TABLE archive.import_runs(id uuid PRIMARY KEY, source_file uuid NOT NULL REFERENCES archive.source_files, source text NOT NULL, account text NOT NULL, state text NOT NULL, progress jsonb NOT NULL DEFAULT '{}', error text, updated_at timestamptz NOT NULL DEFAULT now());
CREATE TABLE archive.source_status(profile_id uuid NOT NULL REFERENCES archive.profiles, source text NOT NULL, account text NOT NULL, enabled boolean NOT NULL, progress jsonb NOT NULL, last_seen timestamptz NOT NULL DEFAULT now(), PRIMARY KEY(profile_id,source,account));
CREATE TABLE archive.chat_edits(chat_id uuid NOT NULL REFERENCES archive.chats, version integer NOT NULL, title text NOT NULL, created_at timestamptz NOT NULL DEFAULT now(), PRIMARY KEY(chat_id,version));
ALTER TABLE archive.profile_records ADD COLUMN derived_from_chats boolean NOT NULL DEFAULT false;
CREATE OR REPLACE FUNCTION archive.profile_allowed(rid uuid,write_access boolean DEFAULT false) RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
 SELECT archive.collection_allowed(r.collection_id,write_access) AND (session_user='archive_collector' OR (r.model_access AND (r.origin_chat_id IS NULL OR archive.chat_allowed(r.origin_chat_id,write_access)) AND (NOT r.derived_from_chats OR NOT EXISTS(SELECT 1 FROM archive.chats c WHERE c.collection_id=r.collection_id AND c.account=r.account AND (NOT c.model_access OR c.hidden))))) FROM archive.profile_records r WHERE r.id=rid
$$;
GRANT SELECT,INSERT,UPDATE,DELETE ON archive.attachment_refs,archive.source_files,archive.import_runs,archive.source_status,archive.chat_edits TO archive_human;
GRANT SELECT,INSERT ON archive.attachment_refs TO archive_collector,archive_agent;
GRANT SELECT ON archive.chat_edits TO archive_agent;
GRANT SELECT,INSERT,UPDATE ON archive.source_status TO archive_collector,archive_agent;
DO $$ DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY['attachment_refs','source_files','import_runs','source_status','chat_edits'] LOOP
  EXECUTE format('ALTER TABLE archive.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE archive.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY human ON archive.%I TO archive_human USING(true) WITH CHECK(true)',t);
 END LOOP;
END $$;
CREATE POLICY ref_read ON archive.attachment_refs FOR SELECT TO archive_agent,archive_collector USING(archive.message_allowed(message_id));
CREATE POLICY ref_insert ON archive.attachment_refs FOR INSERT TO archive_agent,archive_collector WITH CHECK(archive.message_allowed(message_id,true));
CREATE POLICY chat_edit_read ON archive.chat_edits FOR SELECT TO archive_agent USING(archive.chat_allowed(chat_id));
CREATE POLICY own_status ON archive.source_status TO archive_agent,archive_collector USING(profile_id=nullif(current_setting('archive.profile',true),'')::uuid) WITH CHECK(profile_id=nullif(current_setting('archive.profile',true),'')::uuid);
