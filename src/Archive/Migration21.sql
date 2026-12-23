ALTER TABLE archive.model_jobs DROP CONSTRAINT model_jobs_task_check;
ALTER TABLE archive.model_jobs ADD CONSTRAINT model_jobs_task_check CHECK (task IN ('projects','memory','classify','classify-chats'));
ALTER TABLE archive.organization_wizard ADD COLUMN classify_chats_job uuid REFERENCES archive.model_jobs(id);

CREATE TABLE archive.chat_categories (
    chat_id uuid PRIMARY KEY REFERENCES archive.chats(id),
    category text CHECK (category IN ('work','development','learning','creative','personal','other')),
    changed_at timestamptz NOT NULL DEFAULT now()
);
ALTER TABLE archive.chat_categories ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.chat_categories FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT, UPDATE ON archive.chat_categories TO archive_human;
CREATE POLICY human ON archive.chat_categories TO archive_human USING (true) WITH CHECK (true);
