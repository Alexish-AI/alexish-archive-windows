using System.Text.Json;
namespace Alexish.Archive;

public sealed partial class ArchiveStore
{
    public async Task<JsonElement?> ChatPage(Access a,Guid id,int offset=0,int limit=50,int eventOffset=0,int eventLimit=50)
    {
        if(offset<0||eventOffset<0||limit<1||limit>200||eventLimit<0||eventLimit>200)throw new ArgumentException("Неверная страница");
        await using var s=await Open(a);
        var rows=await s.Rows("SELECT to_jsonb(c)||jsonb_build_object('title',coalesce((SELECT title FROM archive.chat_edits WHERE chat_id=c.id ORDER BY version DESC LIMIT 1),c.title),'message_count',(SELECT count(*) FROM archive.messages WHERE chat_id=c.id),'event_count',(SELECT count(*) FROM archive.events WHERE chat_id=c.id)) FROM archive.chats c WHERE id=$1 AND NOT hidden",id);if(rows.Length==0)return null;
        var messages=await s.Rows("SELECT jsonb_build_object('id',m.id,'external_id',m.external_id,'role',m.role,'parent_id',m.parent_id,'time',m.source_created_at,'source_created_at',m.source_created_at,'source_updated_at',m.source_updated_at,'exported_at',m.exported_at,'archive_added_at',m.archive_added_at,'archive_modified_at',m.archive_modified_at,'received_at',m.received_at,'text',left(coalesce(e.text,m.text),6000),'text_length',length(coalesce(e.text,m.text)),'attachments',(SELECT coalesce(jsonb_agg(to_jsonb(f)),'[]') FROM archive.attachments f WHERE message_id=m.id)) FROM archive.messages m LEFT JOIN LATERAL(SELECT text FROM archive.message_edits WHERE message_id=m.id ORDER BY version DESC LIMIT 1)e ON true WHERE chat_id=$1 ORDER BY m.source_created_at ASC NULLS LAST,m.position LIMIT $2 OFFSET $3",id,limit,offset);
        var events=await s.Rows("""
            SELECT jsonb_build_object('id',e.id,'kind',coalesce(v.kind,e.kind),
                'time',CASE WHEN v.version IS NOT NULL THEN v.source_time ELSE coalesce(e.source_created_at,e.source_time) END,
                'source_time',CASE WHEN v.version IS NOT NULL THEN v.source_time ELSE coalesce(e.source_created_at,e.source_time) END,
                'source_created_at',CASE WHEN v.version IS NOT NULL THEN v.source_time ELSE coalesce(e.source_created_at,e.source_time) END,
                'source_updated_at',e.source_updated_at,'exported_at',e.exported_at,
                'archive_added_at',coalesce(e.archive_added_at,e.received_at),
                'archive_modified_at',CASE WHEN v.version IS NOT NULL THEN greatest(e.archive_modified_at,v.created_at) ELSE e.archive_modified_at END,
                'payload_text',left(coalesce(v.payload,e.payload)::text,6000),
                'payload_length',length(coalesce(v.payload,e.payload)::text),'version',coalesce(v.version,0))
            FROM archive.events e LEFT JOIN LATERAL (
                SELECT version,kind,payload,source_time,created_at FROM archive.event_versions WHERE event_id=e.id ORDER BY version DESC LIMIT 1
            ) v ON true
            WHERE e.chat_id=$1
            ORDER BY CASE WHEN v.version IS NOT NULL THEN coalesce(v.source_time,e.received_at) ELSE coalesce(e.source_created_at,e.source_time,e.received_at) END,e.position
            LIMIT $2 OFFSET $3
            """,id,eventLimit,eventOffset);
        return JsonSerializer.SerializeToElement(new{chat=rows[0],messages,events,offset,limit,eventOffset,eventLimit});
    }
    public async Task<JsonElement?> ReadRecord(Access a,string kind,Guid id,int offset=0,int length=6000,bool raw=false)
    {
        if(offset<0||length<1||length>30000)throw new ArgumentException("Неверный фрагмент");await using var s=await Open(a);JsonElement[] rows;
        if(kind=="message")rows=await s.Rows("""
            SELECT jsonb_build_object('id',m.id,'chat_id',m.chat_id,'role',m.role,
                'text',substring(coalesce(e.text,m.text) FROM $2 FOR $3),'length',length(coalesce(e.text,m.text)),
                'raw_text',CASE WHEN $4 AND allowed.raw THEN substring(m.raw::text FROM $2 FOR $3) END,
                'raw_length',CASE WHEN allowed.raw THEN length(m.raw::text) END)
            FROM archive.messages m
            CROSS JOIN LATERAL (SELECT archive.agent_chat_raw_allowed(m.chat_id) AS raw) allowed
            LEFT JOIN LATERAL(SELECT text FROM archive.message_edits WHERE message_id=m.id ORDER BY version DESC LIMIT 1)e ON true
            WHERE m.id=$1
            """,id,offset+1,length,raw);
        else if(kind=="event")rows=await s.Rows("""
            SELECT jsonb_build_object('id',e.id,'chat_id',e.chat_id,'kind',coalesce(v.kind,e.kind),
                'source_time',CASE WHEN v.version IS NOT NULL THEN v.source_time ELSE coalesce(e.source_created_at,e.source_time) END,
                'source_created_at',CASE WHEN v.version IS NOT NULL THEN v.source_time ELSE coalesce(e.source_created_at,e.source_time) END,
                'source_updated_at',e.source_updated_at,'exported_at',e.exported_at,'archive_added_at',coalesce(e.archive_added_at,e.received_at),
                'archive_modified_at',CASE WHEN v.version IS NOT NULL THEN coalesce(v.created_at,e.archive_modified_at) ELSE e.archive_modified_at END,
                'version',coalesce(v.version,0),
                'text',substring(coalesce(v.payload,e.payload)::text FROM $2 FOR $3),
                'length',length(coalesce(v.payload,e.payload)::text))
            FROM archive.events e LEFT JOIN LATERAL (
                SELECT version,kind,payload,source_time,created_at FROM archive.event_versions WHERE event_id=e.id ORDER BY version DESC LIMIT 1
            ) v ON true
            WHERE e.id=$1
            """,id,offset+1,length);
        else if(kind=="memory")rows=await s.Rows($"""
            SELECT jsonb_build_object('id',r.id,'kind',r.kind,'source',r.source,'name',{WorkspaceMemoryName},
                'text',substring(coalesce(e.text,r.text) FROM $2 FOR $3),'length',length(coalesce(e.text,r.text)),
                'raw_text',CASE WHEN $4 AND allowed.raw THEN substring(r.raw::text FROM $2 FOR $3) END,
                'raw_length',CASE WHEN allowed.raw THEN length(r.raw::text) END)
            FROM archive.profile_records r
            CROSS JOIN LATERAL (SELECT r.origin_chat_id IS NULL OR archive.agent_chat_raw_allowed(r.origin_chat_id) AS raw) allowed
            LEFT JOIN LATERAL(SELECT text FROM archive.profile_edits WHERE record_id=r.id ORDER BY version DESC LIMIT 1)e ON true
            WHERE r.id=$1
            """,id,offset+1,length,raw);
        else throw new ArgumentException("Неизвестный вид записи");return rows.Length==1?rows[0]:null;
    }
    public async Task<JsonElement[]> MemorySearch(Access a,string? query,int offset=0,int limit=50,bool literal=false,string[]? sources=null)
    {
        if(offset<0||limit<1||limit>200||query?.Length>1000)throw new ArgumentException("Неверный поиск памяти");await using var s=await Open(a);
        sources=CleanSources(sources);
        var match=literal?LiteralMatch(query??"",1):"d.search @@ archive.fts_query($1)";
        return await s.Rows($"""
            SELECT jsonb_build_object('id',r.id,'source',r.source,'kind',r.kind,'name',{WorkspaceMemoryName},'text',left(coalesce(d.content,e.text,r.text),3000),'length',length(coalesce(e.text,r.text))) FROM archive.profile_records r LEFT JOIN LATERAL(SELECT text,version FROM archive.profile_edits WHERE record_id=r.id ORDER BY version DESC LIMIT 1)e ON true LEFT JOIN LATERAL(SELECT content FROM archive.search_chunks d WHERE d.kind='profile' AND d.record_id=r.id AND d.version=coalesce(e.version,0) AND ($1='' OR {match}) ORDER BY part LIMIT 1)d ON true WHERE ($1='' OR d.content IS NOT NULL) AND ($4::text[] IS NULL OR r.source=ANY($4)) ORDER BY r.source,r.kind,r.id LIMIT $2 OFFSET $3
            """,query??"",limit,offset,sources);
    }
    public async Task<JsonElement[]> EventSearch(Access a,string query,bool literal=false,int offset=0,int limit=100,string[]? sources=null)
    {
        if(query.Length>1000||offset<0||limit<1||limit>200)throw new ArgumentException("Неверный запрос поиска");await using var s=await Open(a);var match=literal?LiteralMatch(query??"",1):"d.search @@ archive.fts_query($1)";var rank=literal?"1.0":"ts_rank_cd(d.search,archive.fts_query($1))";var snippet=literal?"substring(d.content FROM greatest(1,strpos(d.content,$1)-100) FOR 700)":"archive.fts_headline(d.content,$1)";
        sources=CleanSources(sources);
        return await s.Rows($"""
            WITH hits AS (
                SELECT d.record_id,d.version,min(d.part) part,max({rank}) rank
                FROM archive.search_chunks d WHERE d.kind='event' AND {match}
                GROUP BY d.record_id,d.version
            ), current_events AS (
                SELECT e.id,coalesce(v.kind,e.kind) AS kind,
                    CASE WHEN v.version IS NOT NULL THEN v.source_time ELSE e.source_time END AS source_time,
                    e.received_at,c.id AS chat_id,c.source,coalesce(v.version,0) AS version
                FROM archive.events e JOIN archive.chats c ON c.id=e.chat_id
                LEFT JOIN LATERAL (
                    SELECT version,kind,source_time FROM archive.event_versions WHERE event_id=e.id ORDER BY version DESC LIMIT 1
                ) v ON true
            )
            SELECT jsonb_build_object('id',e.id,'chat_id',c.id,'kind',e.kind,'version',e.version,
                'title',coalesce((SELECT title FROM archive.chat_edits WHERE chat_id=c.id ORDER BY version DESC LIMIT 1),c.title),
                'snippet',{snippet},'rank',h.rank)
            FROM hits h JOIN current_events e ON e.id=h.record_id AND e.version=h.version
            JOIN archive.search_chunks d ON d.kind='event' AND d.record_id=h.record_id AND d.version=h.version AND d.part=h.part
            JOIN archive.chats c ON c.id=e.chat_id
            WHERE NOT c.hidden AND ($4::text[] IS NULL OR c.source=ANY($4))
            ORDER BY coalesce(e.source_time,e.received_at) DESC,e.id LIMIT $2 OFFSET $3
            """,query,limit,offset,sources);
    }
}
