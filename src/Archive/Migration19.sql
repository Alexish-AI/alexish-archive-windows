CREATE TABLE archive.model_schedules (
    id uuid PRIMARY KEY,
    model_id uuid NOT NULL,
    task text NOT NULL CHECK (task IN ('projects','memory')),
    review_stamp text NOT NULL CHECK (length(review_stamp)=64),
    enabled boolean NOT NULL DEFAULT true,
    interval_minutes integer NOT NULL CHECK (interval_minutes BETWEEN 15 AND 43200),
    minimum_parts integer NOT NULL CHECK (minimum_parts BETWEEN 1 AND 100000),
    next_at timestamptz NOT NULL,
    last_at timestamptz,
    last_job uuid REFERENCES archive.model_jobs(id),
    status text NOT NULL DEFAULT 'waiting' CHECK (status IN ('waiting','queued','no_data','busy','review','error')),
    UNIQUE (model_id,task)
);
CREATE INDEX model_schedules_due ON archive.model_schedules(next_at) WHERE enabled;
ALTER TABLE archive.model_schedules ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.model_schedules FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT, UPDATE, DELETE ON archive.model_schedules TO archive_human;
CREATE POLICY human ON archive.model_schedules TO archive_human USING (true) WITH CHECK (true);

ALTER TABLE archive.model_jobs ADD COLUMN schedule_id uuid REFERENCES archive.model_schedules(id) ON DELETE SET NULL;
ALTER TABLE archive.model_jobs ADD COLUMN active_seconds double precision NOT NULL DEFAULT 0 CHECK(active_seconds>=0);
ALTER TABLE archive.model_jobs ADD COLUMN timed_parts integer NOT NULL DEFAULT 0 CHECK(timed_parts>=0);
