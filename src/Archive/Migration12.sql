CREATE TABLE archive.model_jobs (
    id uuid PRIMARY KEY,
    model_id uuid NOT NULL,
    task text NOT NULL CHECK (task IN ('projects','memory')),
    state text NOT NULL CHECK (state IN ('queued','running','paused','stopped','complete','failed')),
    total integer NOT NULL CHECK (total>=0),
    processed integer NOT NULL DEFAULT 0 CHECK (processed>=0 AND processed<=total),
    created_at timestamptz NOT NULL DEFAULT now(),
    changed_at timestamptz NOT NULL DEFAULT now(),
    error text
);
CREATE INDEX model_jobs_queue ON archive.model_jobs(state,created_at);

CREATE TABLE archive.model_job_parts (
    job_id uuid NOT NULL REFERENCES archive.model_jobs(id),
    position integer NOT NULL,
    entity text NOT NULL,
    object_id uuid NOT NULL,
    record_id uuid NOT NULL,
    version integer NOT NULL,
    part integer NOT NULL,
    slice integer NOT NULL,
    PRIMARY KEY (job_id,position)
);

CREATE TABLE archive.model_processed (
    model_id uuid NOT NULL,
    task text NOT NULL,
    entity text NOT NULL,
    object_id uuid NOT NULL,
    record_id uuid NOT NULL,
    version integer NOT NULL,
    part integer NOT NULL,
    slice integer NOT NULL,
    PRIMARY KEY (model_id,task,entity,object_id,record_id,version,part,slice)
);

CREATE TABLE archive.model_findings (
    id uuid PRIMARY KEY,
    job_id uuid NOT NULL REFERENCES archive.model_jobs(id),
    position integer NOT NULL,
    finding jsonb NOT NULL,
    resolved boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (job_id,position)
);
CREATE INDEX model_findings_job ON archive.model_findings(job_id,position);

DO $$
DECLARE table_name text;
BEGIN
    FOREACH table_name IN ARRAY ARRAY['model_jobs','model_job_parts','model_processed','model_findings'] LOOP
        EXECUTE format('ALTER TABLE archive.%I ENABLE ROW LEVEL SECURITY',table_name);
        EXECUTE format('ALTER TABLE archive.%I FORCE ROW LEVEL SECURITY',table_name);
        EXECUTE format('GRANT SELECT, INSERT, UPDATE ON archive.%I TO archive_human',table_name);
        EXECUTE format('CREATE POLICY human ON archive.%I TO archive_human USING (true) WITH CHECK (true)',table_name);
    END LOOP;
END $$;
