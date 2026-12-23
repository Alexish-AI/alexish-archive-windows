ALTER TABLE archive.model_jobs DROP CONSTRAINT model_jobs_task_check;
ALTER TABLE archive.model_jobs ADD CONSTRAINT model_jobs_task_check CHECK (task IN ('projects','memory','classify'));

CREATE TABLE archive.organization_wizard (
    id boolean PRIMARY KEY DEFAULT true CHECK (id),
    inventory jsonb,
    integrity jsonb,
    libraries_done boolean NOT NULL DEFAULT false,
    project_job uuid REFERENCES archive.model_jobs(id),
    classify_job uuid REFERENCES archive.model_jobs(id),
    memory_job uuid REFERENCES archive.model_jobs(id),
    checked_at timestamptz
);
ALTER TABLE archive.organization_wizard ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.organization_wizard FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT, UPDATE ON archive.organization_wizard TO archive_human;
CREATE POLICY human ON archive.organization_wizard TO archive_human USING (true) WITH CHECK (true);
