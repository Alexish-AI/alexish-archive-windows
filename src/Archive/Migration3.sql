-- Classify memory restored from an older archive conservatively.
UPDATE archive.profile_records SET derived_from_chats=true WHERE lower(kind) LIKE '%memory%';
