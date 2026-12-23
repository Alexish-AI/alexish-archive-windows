CREATE TABLE archive.message_bookmarks (
    message_id uuid PRIMARY KEY REFERENCES archive.messages(id),
    created_at timestamptz NOT NULL DEFAULT now()
);

ALTER TABLE archive.message_bookmarks ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.message_bookmarks FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT, DELETE ON archive.message_bookmarks TO archive_human;
CREATE POLICY human ON archive.message_bookmarks TO archive_human USING (true) WITH CHECK (true);
