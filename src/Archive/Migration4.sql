-- Unreleased migration: large original documents must never hit PostgreSQL's 1 MiB tsvector ceiling.
-- Original content is untouched; overlapping fragments index its entire effective version.
CREATE COLLATION archive.unicode (provider=builtin,locale='PG_UNICODE_FAST');
CREATE FUNCTION archive.fts_query(t text) RETURNS tsquery LANGUAGE sql IMMUTABLE AS $$ SELECT websearch_to_tsquery('russian',lower(t COLLATE archive.unicode)) $$;
CREATE FUNCTION archive.fts_headline(t text,q text) RETURNS text LANGUAGE plpgsql IMMUTABLE AS $$
DECLARE folded text:=lower(t COLLATE archive.unicode); marked text; result text:=''; c text; p integer:=1; i integer; start_at integer;
BEGIN
 marked:=ts_headline('russian',folded,archive.fts_query(q),'StartSel=⟦, StopSel=⟧, HighlightAll=true');
 IF length(folded)=length(t) THEN
  FOR i IN 1..length(marked) LOOP c:=substring(marked FROM i FOR 1); IF c IN ('⟦','⟧') THEN result:=result||c; ELSE result:=result||substring(t FROM p FOR 1); p:=p+1; END IF; END LOOP;
 ELSE result:=marked; END IF;
 start_at:=greatest(1,strpos(result,'⟦')-100);
 RETURN substring(result FROM start_at FOR 700);
END $$;
DROP INDEX archive.messages_search;
ALTER TABLE archive.messages DROP COLUMN search;
ALTER TABLE archive.messages ADD COLUMN search tsvector GENERATED ALWAYS AS (to_tsvector('russian',lower(left(text,40000) COLLATE archive.unicode))) STORED;
CREATE INDEX messages_search ON archive.messages USING gin(search);
DROP INDEX archive.edits_search;
ALTER TABLE archive.message_edits DROP COLUMN search;
ALTER TABLE archive.message_edits ADD COLUMN search tsvector GENERATED ALWAYS AS (to_tsvector('russian',lower(left(text,40000) COLLATE archive.unicode))) STORED;
CREATE INDEX edits_search ON archive.message_edits USING gin(search);
CREATE TABLE archive.search_chunks(kind text NOT NULL CHECK(kind IN ('message','event','profile')),record_id uuid NOT NULL,version integer NOT NULL,part integer NOT NULL,content text NOT NULL,search tsvector GENERATED ALWAYS AS(to_tsvector('russian',lower(content COLLATE archive.unicode))) STORED,PRIMARY KEY(kind,record_id,version,part));
CREATE INDEX search_chunks_words ON archive.search_chunks USING gin(search);
ALTER TABLE archive.search_chunks ENABLE ROW LEVEL SECURITY;
ALTER TABLE archive.search_chunks FORCE ROW LEVEL SECURITY;
GRANT SELECT ON archive.search_chunks TO archive_human,archive_agent;
CREATE POLICY human ON archive.search_chunks TO archive_human USING(true);
CREATE FUNCTION archive.search_record_allowed(k text,r uuid) RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
 SELECT CASE k WHEN 'message' THEN archive.message_allowed(r) WHEN 'profile' THEN archive.profile_allowed(r) WHEN 'event' THEN (SELECT archive.chat_allowed(chat_id) FROM archive.events WHERE id=r) ELSE false END
$$;
CREATE POLICY readable ON archive.search_chunks FOR SELECT TO archive_agent USING(archive.search_record_allowed(kind,record_id));
CREATE FUNCTION archive.index_text(k text,r uuid,v integer,t text) RETURNS void LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
DECLARE p integer:=1; n integer:=0;
BEGIN
 WHILE p<=length(t) LOOP
  INSERT INTO archive.search_chunks(kind,record_id,version,part,content) VALUES(k,r,v,n,substring(t FROM p FOR 8000)) ON CONFLICT DO NOTHING;
  p:=p+6500; n:=n+1;
 END LOOP;
END $$;
REVOKE ALL ON FUNCTION archive.index_text(text,uuid,integer,text) FROM PUBLIC;
CREATE FUNCTION archive.searchable_text(v jsonb,depth integer DEFAULT 0) RETURNS text LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog,archive AS $$
DECLARE item record; val jsonb; s text; result text:=''; candidate text;
BEGIN
 IF depth>12 THEN RETURN v::text; END IF;
 CASE jsonb_typeof(v)
  WHEN 'object' THEN FOR item IN SELECT key,value FROM jsonb_each(v) LOOP result:=result||item.key||E'\n'||archive.searchable_text(item.value,depth+1)||E'\n'; END LOOP;
  WHEN 'array' THEN FOR val IN SELECT value FROM jsonb_array_elements(v) LOOP result:=result||archive.searchable_text(val,depth+1)||E'\n'; END LOOP;
  WHEN 'string' THEN
   s:=v#>>'{}'; IF s LIKE 'data:%;base64,%' AND length(s)>1000 THEN RETURN '[binary data]'; END IF;
   result:=s; candidate:=trim(regexp_replace(s,'^data:\s*',''));
   IF left(candidate,1) IN ('{','[') THEN BEGIN val:=candidate::jsonb; IF jsonb_typeof(val) IN ('object','array') THEN result:=result||E'\n'||archive.searchable_text(val,depth+1); END IF; EXCEPTION WHEN invalid_text_representation OR untranslatable_character THEN NULL; END; END IF;
  ELSE result:=v::text;
 END CASE;
 RETURN result;
END $$;
CREATE FUNCTION archive.index_insert() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
BEGIN
 CASE TG_TABLE_NAME
  WHEN 'messages' THEN PERFORM archive.index_text('message',NEW.id,0,NEW.text);
  WHEN 'message_edits' THEN PERFORM archive.index_text('message',NEW.message_id,NEW.version,NEW.text);
  WHEN 'events' THEN PERFORM archive.index_text('event',NEW.id,0,archive.searchable_text(NEW.payload));
  WHEN 'profile_records' THEN PERFORM archive.index_text('profile',NEW.id,0,NEW.text);
  WHEN 'profile_edits' THEN PERFORM archive.index_text('profile',NEW.record_id,NEW.version,NEW.text);
 END CASE;
 RETURN NEW;
END $$;
REVOKE ALL ON FUNCTION archive.index_insert() FROM PUBLIC;
CREATE TRIGGER index_message AFTER INSERT ON archive.messages FOR EACH ROW EXECUTE FUNCTION archive.index_insert();
CREATE TRIGGER index_message_edit AFTER INSERT ON archive.message_edits FOR EACH ROW EXECUTE FUNCTION archive.index_insert();
CREATE TRIGGER index_event AFTER INSERT ON archive.events FOR EACH ROW EXECUTE FUNCTION archive.index_insert();
CREATE TRIGGER index_profile AFTER INSERT ON archive.profile_records FOR EACH ROW EXECUTE FUNCTION archive.index_insert();
CREATE TRIGGER index_profile_edit AFTER INSERT ON archive.profile_edits FOR EACH ROW EXECUTE FUNCTION archive.index_insert();
DO $$ DECLARE r record; BEGIN
 FOR r IN SELECT id,text FROM archive.messages LOOP PERFORM archive.index_text('message',r.id,0,r.text); END LOOP;
 FOR r IN SELECT message_id,version,text FROM archive.message_edits LOOP PERFORM archive.index_text('message',r.message_id,r.version,r.text); END LOOP;
 FOR r IN SELECT id,payload FROM archive.events LOOP PERFORM archive.index_text('event',r.id,0,archive.searchable_text(r.payload)); END LOOP;
 FOR r IN SELECT id,text FROM archive.profile_records LOOP PERFORM archive.index_text('profile',r.id,0,r.text); END LOOP;
 FOR r IN SELECT record_id,version,text FROM archive.profile_edits LOOP PERFORM archive.index_text('profile',r.record_id,r.version,r.text); END LOOP;
END $$;
UPDATE archive.profile_records SET derived_from_chats=true WHERE kind IN ('trace','source-observation');
