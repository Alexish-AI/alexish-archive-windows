CREATE TABLE archive.memory_categories (
    record_id uuid PRIMARY KEY REFERENCES archive.profile_records(id),
    category text NOT NULL CHECK (category IN ('about','preferences','instructions','knowledge')),
    changed_at timestamptz NOT NULL DEFAULT now()
);
ALTER TABLE archive.memory_categories ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.memory_categories FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT, UPDATE, DELETE ON archive.memory_categories TO archive_human;
CREATE POLICY human ON archive.memory_categories TO archive_human USING (true) WITH CHECK (true);

ALTER TABLE archive.chats ADD COLUMN archived_at timestamptz;
UPDATE archive.chats c SET archived_at=(
    SELECT max(a.created_at) FROM archive.audit a WHERE a.target=c.id AND a.action='hide-chat'
) WHERE c.hidden;
ALTER TABLE archive.projects ADD COLUMN archived_at timestamptz;
ALTER TABLE archive.attachments ADD COLUMN archived_at timestamptz;
ALTER TABLE archive.profile_records ADD COLUMN archived_at timestamptz;
ALTER TABLE archive.events ADD COLUMN archived_at timestamptz;

-- Active agent policies remain in force. Restrictive policies add an independent
-- object-level check without affecting the collector's ability to append.
CREATE POLICY active_file ON archive.attachments AS RESTRICTIVE FOR SELECT TO archive_agent USING (archived_at IS NULL);
CREATE POLICY active_profile ON archive.profile_records AS RESTRICTIVE FOR SELECT TO archive_agent USING (archived_at IS NULL);
CREATE POLICY active_event ON archive.events AS RESTRICTIVE FOR SELECT TO archive_agent USING (archived_at IS NULL);

CREATE OR REPLACE FUNCTION archive.profile_allowed(rid uuid,write_access boolean DEFAULT false) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
 SELECT (archive.collection_allowed(r.collection_id,write_access) OR
         (session_user='archive_collector' AND archive.collection_allowed(r.collection_id,true)))
     AND (session_user='archive_collector' OR
         (r.archived_at IS NULL AND r.model_access AND
          (r.origin_chat_id IS NULL OR archive.chat_allowed(r.origin_chat_id,write_access)) AND
          (NOT r.derived_from_chats OR NOT EXISTS(
               SELECT 1 FROM archive.chats c WHERE c.collection_id=r.collection_id
                 AND c.account=r.account AND (NOT c.model_access OR c.hidden)))))
 FROM archive.profile_records r WHERE r.id=rid
$$;

CREATE OR REPLACE FUNCTION archive.search_record_allowed(k text,r uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
 SELECT CASE k
    WHEN 'message' THEN archive.message_allowed(r)
    WHEN 'profile' THEN archive.profile_allowed(r)
    WHEN 'event' THEN (SELECT archived_at IS NULL AND archive.chat_allowed(chat_id) FROM archive.events WHERE id=r)
    ELSE false END
$$;
