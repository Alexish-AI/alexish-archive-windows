-- The DSH checkpoint stores the current full technical-event payload under
-- its stable external id. The collector is the only external role allowed
-- to update events, and only inside a collection it may already write.
GRANT UPDATE ON archive.events TO archive_collector;

CREATE POLICY external_event_update ON archive.events
    FOR UPDATE TO archive_collector
    USING (archive.chat_allowed(chat_id,true))
    WITH CHECK (archive.chat_allowed(chat_id,true));
