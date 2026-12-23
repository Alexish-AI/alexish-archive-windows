-- Requirements 2 and 16: active health problems survive an application restart
-- with their first/last observation time and repeat count. The row exists only
-- while the problem is active; resolved history stays append-only in
-- archive.audit (payload eventKind/count/time), never in this table.
--
-- Only the owner connection (archive_human) may read or write this table.
-- External collector/agent roles get no grant and no policy. The table is
-- still FORCE RLS so even a future accidental grant cannot bypass the policy.
CREATE TABLE archive.active_health_problems (
    key text PRIMARY KEY CHECK (length(key) BETWEEN 1 AND 512),
    severity text NOT NULL CHECK (length(severity) BETWEEN 1 AND 32),
    text text NOT NULL,
    cause text NOT NULL DEFAULT '',
    action text NOT NULL DEFAULT '',
    route text NOT NULL DEFAULT '',
    first_seen timestamptz NOT NULL,
    last_seen timestamptz NOT NULL,
    count integer NOT NULL CHECK (count > 0)
);

ALTER TABLE archive.active_health_problems ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.active_health_problems FORCE ROW LEVEL SECURITY;

REVOKE ALL ON archive.active_health_problems FROM PUBLIC;
REVOKE ALL ON archive.active_health_problems FROM archive_collector, archive_agent;
GRANT SELECT, INSERT, UPDATE, DELETE ON archive.active_health_problems TO archive_human;

CREATE POLICY human ON archive.active_health_problems
    TO archive_human USING (true) WITH CHECK (true);
