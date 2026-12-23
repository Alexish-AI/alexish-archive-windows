CREATE TABLE archive.agent_project_grants (
    profile_id uuid NOT NULL REFERENCES archive.profiles(id) ON DELETE CASCADE,
    project_id uuid NOT NULL REFERENCES archive.projects(id) ON DELETE CASCADE,
    PRIMARY KEY (profile_id,project_id)
);

ALTER TABLE archive.agent_project_grants ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.agent_project_grants FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT, DELETE ON archive.agent_project_grants TO archive_human;
CREATE POLICY human ON archive.agent_project_grants TO archive_human USING (true) WITH CHECK (true);

CREATE FUNCTION archive.agent_project_allowed(project uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
    SELECT session_user='archive_agent' AND EXISTS (
        SELECT 1 FROM archive.agent_project_grants g JOIN archive.profiles p ON p.id=g.profile_id
        WHERE g.project_id=project AND p.enabled AND p.kind='agent'
          AND p.id=nullif(current_setting('archive.profile',true),'')::uuid
    )
$$;
REVOKE ALL ON FUNCTION archive.agent_project_allowed(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION archive.agent_project_allowed(uuid) TO archive_agent;

GRANT SELECT (id,name) ON archive.projects TO archive_agent;
GRANT SELECT ON archive.project_links TO archive_agent;
CREATE POLICY agent_read ON archive.projects FOR SELECT TO archive_agent
    USING (archived_at IS NULL AND archive.agent_project_allowed(id));
CREATE POLICY agent_read ON archive.project_links FOR SELECT TO archive_agent USING (
    included AND EXISTS (SELECT 1 FROM archive.projects p WHERE p.id=project_id) AND (
        EXISTS (SELECT 1 FROM archive.chats c WHERE c.id=chat_id) OR
        EXISTS (SELECT 1 FROM archive.attachments f WHERE f.id=file_id) OR
        EXISTS (SELECT 1 FROM archive.profile_records r WHERE r.id=memory_id) OR
        EXISTS (SELECT 1 FROM archive.events e WHERE e.id=event_id)
    )
);
