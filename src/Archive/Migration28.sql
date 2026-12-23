-- Keep archive receipt times separate from source timestamps.
ALTER TABLE archive.profile_records ADD COLUMN source_time timestamptz;
ALTER TABLE archive.attachments ADD COLUMN source_time timestamptz;
ALTER TABLE archive.chats ADD COLUMN source_updated_at timestamptz;

-- Attachments inherit the original message timestamp. Chats receive the
-- latest known source activity; later imports replace this with provider
-- update_time/updated_at when the export supplies it.
UPDATE archive.attachments a
SET source_time=m.source_time
FROM archive.messages m
WHERE m.id=a.message_id AND m.source_time IS NOT NULL;

UPDATE archive.chats c
SET source_updated_at=GREATEST(
    (SELECT max(m.source_time) FROM archive.messages m WHERE m.chat_id=c.id),
    (SELECT max(e.source_time) FROM archive.events e WHERE e.chat_id=c.id)
);
