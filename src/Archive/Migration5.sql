-- Collectors need row visibility to append and deduplicate within their write scope.
-- HTTP exposes no reading routes to collector keys; model/agent read permissions are unchanged.
CREATE OR REPLACE FUNCTION archive.chat_allowed(cid uuid,write_access boolean DEFAULT false) RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
 SELECT EXISTS(SELECT 1 FROM archive.chats c WHERE c.id=cid AND (archive.collection_allowed(c.collection_id,write_access) OR (session_user='archive_collector' AND archive.collection_allowed(c.collection_id,true))) AND (session_user='archive_collector' OR (c.model_access AND NOT c.hidden)))
$$;
CREATE OR REPLACE FUNCTION archive.profile_allowed(rid uuid,write_access boolean DEFAULT false) RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
 SELECT (archive.collection_allowed(r.collection_id,write_access) OR (session_user='archive_collector' AND archive.collection_allowed(r.collection_id,true))) AND (session_user='archive_collector' OR (r.model_access AND (r.origin_chat_id IS NULL OR archive.chat_allowed(r.origin_chat_id,write_access)) AND (NOT r.derived_from_chats OR NOT EXISTS(SELECT 1 FROM archive.chats c WHERE c.collection_id=r.collection_id AND c.account=r.account AND (NOT c.model_access OR c.hidden))))) FROM archive.profile_records r WHERE r.id=rid
$$;
CREATE OR REPLACE FUNCTION archive.index_text(k text,r uuid,v integer,t text) RETURNS void LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,archive AS $$
DECLARE p integer:=1; n integer:=0; total integer:=length(t);
BEGIN
 WHILE p<=total LOOP
  INSERT INTO archive.search_chunks(kind,record_id,version,part,content) VALUES(k,r,v,n,substring(t FROM p FOR 8000)) ON CONFLICT DO NOTHING;
  p:=p+6500; n:=n+1;
 END LOOP;
END $$;
REVOKE ALL ON FUNCTION archive.index_text(text,uuid,integer,text) FROM PUBLIC;
