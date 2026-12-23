CREATE TABLE archive.chat_positions (
    chat_id uuid PRIMARY KEY REFERENCES archive.chats(id) ON DELETE CASCADE,
    message_id uuid NOT NULL REFERENCES archive.messages(id) ON DELETE CASCADE,
    offset_pixels integer NOT NULL CHECK (offset_pixels BETWEEN 0 AND 500000),
    branch text CHECK (length(branch)<=120)
);
ALTER TABLE archive.chat_positions ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.chat_positions FORCE ROW LEVEL SECURITY;
GRANT SELECT, INSERT, UPDATE ON archive.chat_positions TO archive_human;
CREATE POLICY human ON archive.chat_positions TO archive_human USING (true) WITH CHECK (true);
