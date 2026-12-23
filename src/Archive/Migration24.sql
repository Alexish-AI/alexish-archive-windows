-- Preserve the raw text and the existing plain-text highlight protocol. Escape
-- source brackets separately so pasted markers cannot impersonate a match.
CREATE FUNCTION archive.snippet_text(t text) RETURNS text
LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE AS $$
    SELECT replace(replace(replace(t, chr(8291), chr(8291)||chr(8291)),
        '⟦', chr(8291)||'['), '⟧', chr(8291)||']')
$$;

-- Use the same Russian parser and tsquery as the index. HighlightAll keeps
-- original spelling and markup. The viewer renders snippets as text nodes.
CREATE OR REPLACE FUNCTION archive.fts_headline(t text,q text) RETURNS text
LANGUAGE plpgsql IMMUTABLE STRICT PARALLEL SAFE AS $$
DECLARE
    marked text;
    excerpt text;
    boundary integer;
BEGIN
    marked := ts_headline('russian', archive.snippet_text(t), archive.fts_query(q),
                          'StartSel=⟦, StopSel=⟧, HighlightAll=true');
    boundary := greatest(1, strpos(marked, '⟦') - 100);
    excerpt := substring(marked FROM boundary FOR 700);
    -- A long lexeme can cross the end of the window. Keep its closing marker.
    IF strpos(reverse(excerpt), '⟦') > 0 AND
       (strpos(reverse(excerpt), '⟧') = 0 OR strpos(reverse(excerpt), '⟦') < strpos(reverse(excerpt), '⟧')) THEN
        excerpt := excerpt || split_part(substring(marked FROM boundary + 700), '⟧', 1) || '⟧';
    END IF;
    RETURN excerpt;
END $$;

CREATE EXTENSION IF NOT EXISTS pg_trgm WITH SCHEMA public;
CREATE INDEX search_chunks_literal ON archive.search_chunks USING gin (content public.gin_trgm_ops);
