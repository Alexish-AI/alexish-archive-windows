CREATE TABLE archive.agent_chat_denials (
    chat_id uuid NOT NULL REFERENCES archive.chats(id) ON DELETE CASCADE,
    profile_id uuid NOT NULL REFERENCES archive.profiles(id) ON DELETE CASCADE,
    PRIMARY KEY (chat_id,profile_id)
);

ALTER TABLE archive.agent_chat_denials ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.agent_chat_denials FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT, DELETE ON archive.agent_chat_denials TO archive_human;
CREATE POLICY human ON archive.agent_chat_denials TO archive_human USING (true) WITH CHECK (true);

CREATE OR REPLACE FUNCTION archive.chat_allowed(cid uuid,write_access boolean DEFAULT false) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
    SELECT EXISTS (
        SELECT 1 FROM archive.chats c WHERE c.id=cid AND (
            archive.collection_allowed(c.collection_id,write_access) OR
            (session_user='archive_collector' AND archive.collection_allowed(c.collection_id,true))
        ) AND (session_user='archive_collector' OR (
            c.model_access AND NOT c.hidden AND NOT EXISTS (
                SELECT 1 FROM archive.agent_chat_denials d
                WHERE d.chat_id=c.id AND d.profile_id=nullif(current_setting('archive.profile',true),'')::uuid
            )
        ))
    )
$$;

CREATE OR REPLACE FUNCTION archive.profile_allowed(rid uuid,write_access boolean DEFAULT false) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
    SELECT (archive.collection_allowed(r.collection_id,write_access) OR
            (session_user='archive_collector' AND archive.collection_allowed(r.collection_id,true)))
        AND (session_user='archive_collector' OR (
            r.archived_at IS NULL AND r.model_access AND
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
