-- On Windows a supplementary character advances the PostgreSQL 18 text
-- parser by two UTF-16 units but only one UTF-8 character. Following lexemes
-- can lose their first letter. Use one non-word BMP separator in the parser
-- only. Literal comparisons and the text stored in the archive stay intact.
CREATE FUNCTION archive.fts_input(t text) RETURNS text
LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE AS $$
    SELECT regexp_replace(t COLLATE "C", U&'[\+010000-\+10FFFF]', chr(57344), 'g')
$$;

CREATE OR REPLACE FUNCTION archive.fts_query(t text) RETURNS tsquery
LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE AS $$
    SELECT websearch_to_tsquery('russian', archive.fts_input(lower(t COLLATE archive.unicode)))
$$;

CREATE FUNCTION archive.fts_vector(t text) RETURNS tsvector
LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE AS $$
    SELECT to_tsvector('russian', archive.fts_input(lower(t COLLATE archive.unicode)))
$$;

-- Recompute the stored vectors and their index, including existing documents.
-- The generated column remains authoritative for imports and restores.
ALTER TABLE archive.search_chunks ALTER COLUMN search SET EXPRESSION AS (archive.fts_vector(content));

CREATE OR REPLACE FUNCTION archive.fts_headline(t text,q text) RETURNS text
LANGUAGE plpgsql IMMUTABLE STRICT PARALLEL SAFE AS $$
DECLARE
    source text := archive.snippet_text(t);
    parsed text := archive.fts_input(source);
    marked text;
    excerpt text;
    tail text;
    boundary integer;
BEGIN
    marked := ts_headline('russian', parsed, archive.fts_query(q),
                          'StartSel=⟦, StopSel=⟧, HighlightAll=true');
    IF parsed <> source THEN
        -- Restore separators by occurrence, including any genuine U+E000.
        -- Do this before clipping so occurrences outside the excerpt count too.
        SELECT string_agg(p.part || coalesce(original.ch[1], ''), '' ORDER BY p.n)
        INTO marked
        FROM string_to_table(marked, chr(57344)) WITH ORDINALITY AS p(part,n)
        LEFT JOIN regexp_matches(source COLLATE "C", U&'[\E000\+010000-\+10FFFF]', 'g')
            WITH ORDINALITY AS original(ch,n) ON original.n=p.n;
    END IF;
    boundary := greatest(1, strpos(marked, '⟦') - 100);
    excerpt := substring(marked FROM boundary FOR 700);
    tail := reverse(excerpt);
    IF strpos(tail, '⟦') > 0 AND
       (strpos(tail, '⟧') = 0 OR strpos(tail, '⟦') < strpos(tail, '⟧')) THEN
        excerpt := excerpt || split_part(substring(marked FROM boundary + 700), '⟧', 1) || '⟧';
    END IF;
    RETURN excerpt;
END $$;
ANALYZE archive.search_chunks;
