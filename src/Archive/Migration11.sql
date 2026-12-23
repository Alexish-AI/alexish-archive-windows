CREATE TABLE archive.model_usage (
    id uuid PRIMARY KEY,
    model_id uuid NOT NULL,
    started_at timestamptz NOT NULL DEFAULT now(),
    input_tokens integer NOT NULL CHECK (input_tokens>=0),
    output_tokens integer NOT NULL CHECK (output_tokens>=0),
    usd numeric CHECK (usd>=0),
    estimated boolean NOT NULL DEFAULT true
);
CREATE INDEX model_usage_by_model ON archive.model_usage(model_id,started_at);
ALTER TABLE archive.model_usage ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.model_usage FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT, UPDATE ON archive.model_usage TO archive_human;
CREATE POLICY human ON archive.model_usage TO archive_human USING (true) WITH CHECK (true);

CREATE TABLE archive.model_threads (
    id uuid PRIMARY KEY,
    model_id uuid NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);
ALTER TABLE archive.model_threads ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.model_threads FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT ON archive.model_threads TO archive_human;
CREATE POLICY human ON archive.model_threads TO archive_human USING (true) WITH CHECK (true);
