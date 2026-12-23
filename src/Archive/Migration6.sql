-- Re-read native logs once when extraction gains support for tool result images.
ALTER TABLE archive.collector_offsets ADD COLUMN parser_version integer NOT NULL DEFAULT 1;
