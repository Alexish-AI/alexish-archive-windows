CREATE TABLE archive.projects (
    id uuid PRIMARY KEY,
    name text NOT NULL CHECK (char_length(btrim(name)) BETWEEN 1 AND 200),
    description text NOT NULL CHECK (char_length(description) <= 12000),
    version integer NOT NULL DEFAULT 1 CHECK (version > 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    changed_at timestamptz NOT NULL DEFAULT now()
);

-- Typed references keep existing UUIDs and enforce that every target exists.
-- An excluded row records an explicit user decision for future classification.
CREATE TABLE archive.project_links (
    project_id uuid NOT NULL REFERENCES archive.projects(id),
    chat_id uuid REFERENCES archive.chats(id),
    file_id uuid REFERENCES archive.attachments(id),
    memory_id uuid REFERENCES archive.profile_records(id),
    event_id uuid REFERENCES archive.events(id),
    entity text GENERATED ALWAYS AS (
        CASE WHEN chat_id IS NOT NULL THEN 'chat' WHEN file_id IS NOT NULL THEN 'file'
             WHEN memory_id IS NOT NULL THEN 'memory' WHEN event_id IS NOT NULL THEN 'event' END
    ) STORED NOT NULL,
    object_id uuid GENERATED ALWAYS AS (coalesce(chat_id,file_id,memory_id,event_id)) STORED NOT NULL,
    included boolean NOT NULL,
    changed_at timestamptz NOT NULL DEFAULT now(),
    CHECK (num_nonnulls(chat_id,file_id,memory_id,event_id)=1),
    PRIMARY KEY (project_id,entity,object_id)
);

CREATE INDEX project_links_by_object ON archive.project_links(entity,object_id,project_id) WHERE included;

ALTER TABLE archive.projects ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.projects FORCE ROW LEVEL SECURITY;
ALTER TABLE archive.project_links ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.project_links FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT, UPDATE ON archive.projects,archive.project_links TO archive_human;
CREATE POLICY human ON archive.projects TO archive_human USING (true) WITH CHECK (true);
CREATE POLICY human ON archive.project_links TO archive_human USING (true) WITH CHECK (true);
