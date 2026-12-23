-- Owner-only evidence. The source file is immutable. Paths are not instructions
-- to touch files after a restore. Automatic actions require a local watch rule.
ALTER TABLE archive.import_runs
    ADD COLUMN discovery text,
    ADD COLUMN cancelled boolean NOT NULL DEFAULT false,
    ADD COLUMN handling text NOT NULL DEFAULT 'leave',
    ADD COLUMN format_version integer NOT NULL DEFAULT 0;
CREATE INDEX import_runs_source ON archive.import_runs(source_file,updated_at DESC);
CREATE INDEX import_discovery ON archive.import_runs(discovery) WHERE discovery IS NOT NULL;

CREATE TABLE archive.import_accounts (
    source text NOT NULL, account text NOT NULL, identity_hash text NOT NULL,
    PRIMARY KEY (source,account), UNIQUE(source,identity_hash)
);

-- A head describes the last source edition, independent of owner edits.
-- managed_version is -1 while an explicit owner decision takes precedence.
CREATE TABLE archive.import_heads (
    entity text NOT NULL, object_id uuid NOT NULL, fingerprint text NOT NULL,
    source_text text NOT NULL, source_at timestamptz, managed_version integer NOT NULL,
    run_id uuid NOT NULL REFERENCES archive.import_runs, PRIMARY KEY(entity,object_id)
);
CREATE TABLE archive.import_versions (
    entity text NOT NULL, object_id uuid NOT NULL, fingerprint text NOT NULL,
    source_at timestamptz, run_id uuid NOT NULL REFERENCES archive.import_runs,
    observed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY(entity,object_id,fingerprint)
);
CREATE TABLE archive.import_conflicts (
    id uuid PRIMARY KEY, entity text NOT NULL, object_id uuid NOT NULL, fingerprint text NOT NULL,
    reason text NOT NULL, base_text text NOT NULL, incoming text NOT NULL, source_at timestamptz,
    run_id uuid NOT NULL REFERENCES archive.import_runs, created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    resolution text, resolved_at timestamptz
);
CREATE INDEX import_open ON archive.import_conflicts(entity,object_id) WHERE resolution IS NULL;

-- Only an explicit owner restore clears a removal. The underlying data stays archived.
CREATE TABLE archive.import_removals (
    entity text NOT NULL, object_id uuid NOT NULL, removed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY(entity,object_id)
);

DO $$ DECLARE t text; BEGIN
    FOREACH t IN ARRAY ARRAY['import_accounts','import_heads','import_versions','import_conflicts','import_removals'] LOOP
        EXECUTE format('ALTER TABLE archive.%I ENABLE ROW LEVEL SECURITY',t);
        EXECUTE format('ALTER TABLE archive.%I FORCE ROW LEVEL SECURITY',t);
        EXECUTE format('CREATE POLICY human ON archive.%I TO archive_human USING(true) WITH CHECK(true)',t);
        EXECUTE format('GRANT SELECT,INSERT,UPDATE,DELETE ON archive.%I TO archive_human',t);
    END LOOP;
END $$;
