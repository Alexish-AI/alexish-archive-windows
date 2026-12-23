-- Requirement 21: separate the object's own source dates from the date of the
-- related message, the export date, and dates inside Alexish Archive.
-- Applied migrations are immutable; every legacy value that was a proxy or a
-- guess is left NULL instead of being relabelled.
--
-- Canonical columns (the same names on chats, messages, events, attachments,
-- profile_records, projects and libraries):
--   source_created_at    own creation date in the source system
--   source_updated_at    own modification date in the source system
--   exported_at          date stated by the source export itself
--   archive_added_at     date the object was added to Alexish Archive
--   archive_modified_at  date the object was changed inside Alexish Archive
-- Legacy source_time / source_updated_at / received_at / created_at /
-- changed_at stay for compatibility; readers use the explicit columns above.

-- Parse a JSON date exactly like ExportNormalizer.Time, returning NULL instead
-- of failing the migration on malformed provider metadata.
CREATE FUNCTION archive._migration31_time(value jsonb) RETURNS timestamptz
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE parsed timestamptz;
BEGIN
    IF value IS NULL THEN RETURN NULL; END IF;
    IF jsonb_typeof(value)='number' THEN
        BEGIN
            RETURN to_timestamp((value #>> '{}')::double precision);
        EXCEPTION WHEN others THEN RETURN NULL; END;
    END IF;
    IF jsonb_typeof(value)='string' THEN
        BEGIN
            RETURN (value #>> '{}')::timestamptz;
        EXCEPTION WHEN others THEN RETURN NULL; END;
    END IF;
    RETURN NULL;
END $$;

-- Chats ---------------------------------------------------------------------
ALTER TABLE archive.chats ADD COLUMN source_created_at timestamptz;
ALTER TABLE archive.chats ADD COLUMN exported_at timestamptz;
ALTER TABLE archive.chats ADD COLUMN archive_added_at timestamptz;
ALTER TABLE archive.chats ADD COLUMN archive_modified_at timestamptz;

-- chats.created_at was overloaded: originally the archive receipt time, later
-- an import could replace it with the provider creation date. It is therefore
-- not copied into either explicit column. The earliest archive receipt of the
-- chat's own rows is a real archive timestamp; without any rows it is unknown.
UPDATE archive.chats c SET archive_added_at = x.first_added
FROM (
    SELECT chat_id, min(received_at) AS first_added FROM (
        SELECT chat_id, received_at FROM archive.messages
        UNION ALL
        SELECT chat_id, received_at FROM archive.events
    ) received GROUP BY chat_id
) x WHERE x.chat_id = c.id;

UPDATE archive.chats c SET archive_modified_at = x.modified
FROM (SELECT chat_id, max(created_at) AS modified FROM archive.chat_edits GROUP BY chat_id) x
WHERE x.chat_id = c.id;

-- Migration28 filled chats.source_updated_at with GREATEST(max message time,
-- max event time). A value that equals exactly that proxy cannot be proven to
-- come from the provider's own update_time/updated_at, so clear it. A value
-- that differs could only come from a provider observation and is preserved.
-- Re-import restores the provider date for cleared rows.
UPDATE archive.chats c SET source_updated_at = NULL
WHERE c.source_updated_at IS NOT NULL
  AND c.source_updated_at = GREATEST(
      (SELECT max(m.source_time) FROM archive.messages m WHERE m.chat_id = c.id),
      (SELECT max(e.source_time) FROM archive.events e WHERE e.chat_id = c.id));

-- Messages ------------------------------------------------------------------
ALTER TABLE archive.messages ADD COLUMN source_created_at timestamptz;
ALTER TABLE archive.messages ADD COLUMN source_updated_at timestamptz;
ALTER TABLE archive.messages ADD COLUMN exported_at timestamptz;
ALTER TABLE archive.messages ADD COLUMN archive_added_at timestamptz;
ALTER TABLE archive.messages ADD COLUMN archive_modified_at timestamptz;

-- messages.source_time has always been the message's own provider timestamp.
UPDATE archive.messages SET source_created_at = source_time WHERE source_time IS NOT NULL;
UPDATE archive.messages SET archive_added_at = received_at;
UPDATE archive.messages m SET
    source_updated_at = coalesce(
        archive._migration31_time(m.raw->'updated_at'),
        archive._migration31_time(m.raw->'update_time'),
        archive._migration31_time(m.raw->'updatedAt')),
    exported_at = coalesce(
        archive._migration31_time(m.raw->'exported_at'),
        archive._migration31_time(m.raw->'export_date'),
        archive._migration31_time(m.raw->'export_time'))
WHERE jsonb_typeof(m.raw)='object';
UPDATE archive.messages m SET archive_modified_at = e.modified
FROM (SELECT message_id, max(created_at) AS modified FROM archive.message_edits GROUP BY message_id) e
WHERE e.message_id = m.id;

-- Events --------------------------------------------------------------------
ALTER TABLE archive.events ADD COLUMN source_created_at timestamptz;
ALTER TABLE archive.events ADD COLUMN source_updated_at timestamptz;
ALTER TABLE archive.events ADD COLUMN exported_at timestamptz;
ALTER TABLE archive.events ADD COLUMN archive_added_at timestamptz;
ALTER TABLE archive.events ADD COLUMN archive_modified_at timestamptz;

UPDATE archive.events SET source_created_at = source_time WHERE source_time IS NOT NULL;
UPDATE archive.events SET archive_added_at = received_at;
UPDATE archive.events e SET archive_modified_at = v.modified
FROM (
    SELECT event_id, max(created_at) AS modified FROM archive.event_versions GROUP BY event_id
) v WHERE v.event_id = e.id;

-- Attachments ---------------------------------------------------------------
ALTER TABLE archive.attachments ADD COLUMN source_created_at timestamptz;
ALTER TABLE archive.attachments ADD COLUMN source_updated_at timestamptz;
ALTER TABLE archive.attachments ADD COLUMN exported_at timestamptz;
ALTER TABLE archive.attachments ADD COLUMN archive_added_at timestamptz;
ALTER TABLE archive.attachments ADD COLUMN archive_modified_at timestamptz;
ALTER TABLE archive.attachments ADD COLUMN linked_message_time timestamptz;

-- Migration28 copied the parent message's source_time into
-- attachments.source_time and PutFile did the same on insert. The attachment
-- has no timestamp of its own in those rows. Move the known related-message
-- date into its own clearly named column and clear the mislabelled value.
-- No provider timestamp for the attachment itself ever existed in schema 30.
UPDATE archive.attachments SET linked_message_time = source_time WHERE source_time IS NOT NULL;
UPDATE archive.attachments SET source_time = NULL WHERE source_time IS NOT NULL;

-- The reference descriptor saved from the export may carry the file's own
-- metadata. Use it when present; absent fields stay NULL.
UPDATE archive.attachments a SET
    source_created_at = coalesce(
        archive._migration31_time(r.raw->'created_at'), archive._migration31_time(r.raw->'create_time')),
    source_updated_at = coalesce(
        archive._migration31_time(r.raw->'updated_at'), archive._migration31_time(r.raw->'update_time')),
    exported_at = coalesce(
        archive._migration31_time(r.raw->'exported_at'), archive._migration31_time(r.raw->'export_date'),
        archive._migration31_time(r.raw->'export_time'))
FROM archive.attachment_refs r
WHERE r.message_id = a.message_id AND r.external_id = a.external_id AND jsonb_typeof(r.raw) = 'object';
UPDATE archive.attachments SET archive_added_at = received_at;

-- Profile records (memories, instructions, project documents) ---------------
ALTER TABLE archive.profile_records ADD COLUMN source_created_at timestamptz;
ALTER TABLE archive.profile_records ADD COLUMN source_updated_at timestamptz;
ALTER TABLE archive.profile_records ADD COLUMN exported_at timestamptz;
ALTER TABLE archive.profile_records ADD COLUMN archive_added_at timestamptz;
ALTER TABLE archive.profile_records ADD COLUMN archive_modified_at timestamptz;

UPDATE archive.profile_records SET archive_added_at = received_at;
UPDATE archive.profile_records r SET archive_modified_at = e.modified
FROM (SELECT record_id, max(created_at) AS modified FROM archive.profile_edits GROUP BY record_id) e
WHERE e.record_id = r.id;
-- Migration28's profile_records.source_time is a provider timestamp (memory
-- updated_at/created_at or an accepted source observation), so it is kept as
-- legacy ordering evidence. It cannot be attributed to creation or modification
-- without the raw field, so the explicit columns below use raw JSON only.
UPDATE archive.profile_records r SET
    source_created_at = coalesce(
        archive._migration31_time(r.raw->'created_at'), archive._migration31_time(r.raw->'create_time')),
    source_updated_at = coalesce(
        archive._migration31_time(r.raw->'updated_at'), archive._migration31_time(r.raw->'update_time')),
    exported_at = coalesce(
        archive._migration31_time(r.raw->'exported_at'), archive._migration31_time(r.raw->'export_date'),
        archive._migration31_time(r.raw->'export_time'))
WHERE jsonb_typeof(r.raw) = 'object';

-- Projects ------------------------------------------------------------------
ALTER TABLE archive.projects ADD COLUMN source_created_at timestamptz;
ALTER TABLE archive.projects ADD COLUMN source_updated_at timestamptz;
ALTER TABLE archive.projects ADD COLUMN exported_at timestamptz;
ALTER TABLE archive.projects ADD COLUMN archive_added_at timestamptz;
ALTER TABLE archive.projects ADD COLUMN archive_modified_at timestamptz;

-- created_at/changed_at are the archive's own columns. Older imports wrote
-- provider project dates here; those rows are corrected by the next import
-- from projects/*.json, which now fills the source columns instead.
UPDATE archive.projects SET archive_added_at = created_at;
UPDATE archive.projects SET archive_modified_at = changed_at WHERE changed_at IS DISTINCT FROM created_at;

-- Libraries -----------------------------------------------------------------
ALTER TABLE archive.libraries ADD COLUMN source_created_at timestamptz;
ALTER TABLE archive.libraries ADD COLUMN source_updated_at timestamptz;
ALTER TABLE archive.libraries ADD COLUMN exported_at timestamptz;
ALTER TABLE archive.libraries ADD COLUMN archive_added_at timestamptz;
ALTER TABLE archive.libraries ADD COLUMN archive_modified_at timestamptz;

-- version=1 has never been edited, so changed_at is its archive-add date;
-- after an edit the original add date is unknown and stays NULL.
UPDATE archive.libraries SET archive_added_at = changed_at WHERE version = 1;
UPDATE archive.libraries SET archive_modified_at = changed_at WHERE version > 1;

DROP FUNCTION archive._migration31_time(jsonb);
