using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Alexish.Archive;

public sealed partial class ArchiveStore(PostgresRuntime runtime, string root, string database = "alexish_archive") : IAsyncDisposable
{
    private readonly Dictionary<string, NpgsqlDataSource> pools = new[] { "human", "collector", "agent" }.ToDictionary(k => k, k => NpgsqlDataSource.Create(runtime.Connection(k, database)));
    public SemaphoreSlim WriteGate { get; } = new(1, 1);
    public string BlobDirectory { get; } = Path.Combine(root, "blobs");
    private string RootDirectory { get; } = root;
    public static readonly Access Human = new("human");
    public async Task<Session> Open(Access access)
    {
        var c = await pools[access.Kind].OpenConnectionAsync();
        try
        {
            var tx = await c.BeginTransactionAsync();
            var s = new Session(c, tx);
            await s.Exec("SELECT set_config('archive.profile',$1,true)", access.Profile?.ToString() ?? "");
            return s;
        }
        catch { await c.DisposeAsync(); throw; }
    }
    public async Task Seed()
    {
        GuardedFiles.EnsureDirectory(BlobDirectory,"подготовка папки файлов архива");
        await using var s = await Open(Human);
        foreach (var name in new[] { "ChatGPT", "Claude", "Gemini", "Grok", "Kimi", "DeepSeek", "Codex", "Локальные", "DeepSeek Harness" })
            await s.Exec("INSERT INTO archive.collections(id,name) VALUES($1,$2) ON CONFLICT DO NOTHING", Ids.Stable("collection", name), name);
        await s.Commit();
    }
    public async Task<JsonElement[]> Collections(Access a)
    { await using var s=await Open(a); return await s.Rows("SELECT to_jsonb(c) FROM archive.collections c ORDER BY name"); }
    public async Task<Access> InternalCollector()
    {
        var id=Ids.Stable("internal-collector","Codex");await using var s=await Open(Human);
        await s.Exec("INSERT INTO archive.profiles(id,name,kind,token_hash) VALUES($1,'Сборщик Codex (локальный)','collector',$2) ON CONFLICT(id) DO UPDATE SET enabled=true,token_hash=excluded.token_hash",id,Ids.Hash(Ids.Token()));
        await s.Exec("INSERT INTO archive.profile_collections VALUES($1,$2,true,true) ON CONFLICT DO NOTHING",id,Ids.Stable("collection","Codex"));
        await s.Commit();return new Access("collector",id);
    }
    public async Task<(Guid Id, string Token)> CreateProfile(ProfileRequest p)
    {
        if (p.Kind is not ("collector" or "agent") || string.IsNullOrWhiteSpace(p.Name)) throw new ArgumentException("Неверный профиль");
        var id=Guid.NewGuid(); var token=Ids.Token(); await using var s=await Open(Human);
        await s.Exec("INSERT INTO archive.profiles(id,name,kind,token_hash) VALUES($1,$2,$3,$4)",id,p.Name,p.Kind,Ids.Hash(token));
        foreach(var cid in p.ReadCollections.Union(p.WriteCollection is Guid w ? [w] : Array.Empty<Guid>()))
            await s.Exec("INSERT INTO archive.profile_collections VALUES($1,$2,$3,$4)",id,cid,p.ReadCollections.Contains(cid),p.WriteCollection==cid);
        await s.Commit(); return(id,token);
    }
    public async Task<Access?> Authenticate(string token)
    {
        await using var s=await Open(Human); var rows=await s.Rows("SELECT jsonb_build_object('id',id,'kind',kind) FROM archive.profiles WHERE enabled AND token_hash=$1",Ids.Hash(token));
        return rows.Length==1 ? new Access(rows[0].GetProperty("kind").GetString()!,rows[0].GetProperty("id").GetGuid()) : null;
    }
    public async Task<JsonElement[]> Profiles()
    {
        await using var s=await Open(Human); return await s.Rows("SELECT jsonb_build_object('id',p.id,'name',p.name,'kind',p.kind,'enabled',p.enabled,'collections',coalesce((SELECT jsonb_agg(to_jsonb(pc)-'profile_id') FROM archive.profile_collections pc WHERE pc.profile_id=p.id),'[]')) FROM archive.profiles p ORDER BY name");
    }
    public async Task DisableProfile(Guid id)
    { await using var s=await Open(Human); await s.Exec("UPDATE archive.profiles SET enabled=false WHERE id=$1",id); await s.Commit(); }
    public Task<Guid> Ingest(Access a, Guid collection, IncomingChat chat, bool modelAccess=true)
        => IngestCore(a,collection,chat,modelAccess,null,null);

    internal async Task<Guid> IngestCore(Access a, Guid collection, IncomingChat chat, bool modelAccess,
        ImportMerge? merge,DateTimeOffset? updated)
    {
        if (chat.Messages.Count > 10000 || chat.Events?.Count > 10000 || string.IsNullOrWhiteSpace(chat.Id) || string.IsNullOrWhiteSpace(chat.Source)) throw new ArgumentException("Неверный пакет чата");
        var cid=Ids.Stable("chat",chat.Source,chat.Account,chat.Id);
        await WriteGate.WaitAsync();
        try
        {
            await using var s=await Open(a);
            // created_at stays as before for older readers. The explicit columns
            // below never receive a message-derived date.
            var addedChat=await s.Insert("INSERT INTO archive.chats(id,collection_id,source,account,external_id,title,url,model,model_access,created_at,source_updated_at,source_created_at,exported_at,archive_added_at) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,coalesce($10::timestamptz,now()),$11,$10,$12,now()) ON CONFLICT DO NOTHING",cid,collection,chat.Source,chat.Account,chat.Id,chat.Title,chat.Url,chat.Model,modelAccess,chat.CreatedAt?.ToUniversalTime(),chat.UpdatedAt?.ToUniversalTime(),chat.ExportedAt?.ToUniversalTime());
            var scope=await s.Rows("SELECT jsonb_build_object('collection',collection_id,'hidden',hidden) FROM archive.chats WHERE id=$1",cid);
            if(scope.Length==0 || scope[0].GetProperty("collection").GetGuid()!=collection) throw new UnauthorizedAccessException("Чат недоступен");
            // Re-import fills metadata that a previous observation did not carry.
            // update_time is monotonic; creation/export dates are filled only when absent.
            // Collectors may only INSERT, so existing-row metadata updates are
            // reserved for the owner role (imports and local collection).
            if(a.Kind=="human" && (chat.CreatedAt is not null || chat.ExportedAt is not null||chat.UpdatedAt is not null))
                await s.Exec("UPDATE archive.chats SET source_created_at=coalesce(source_created_at,$2::timestamptz),exported_at=coalesce(exported_at,$4::timestamptz),source_updated_at=greatest(source_updated_at,$3::timestamptz) WHERE id=$1",cid,chat.CreatedAt?.ToUniversalTime(),chat.UpdatedAt?.ToUniversalTime(),chat.ExportedAt?.ToUniversalTime());
            if(merge==null&&a.Kind=="human"&&chat.UpdatedAt is not null)
                await s.Exec("UPDATE archive.chats SET source_updated_at=greatest(source_updated_at,$2::timestamptz) WHERE id=$1",cid,chat.UpdatedAt.Value.ToUniversalTime());
            if(merge!=null)
            {
                // created_at on an imported chat must not depend on scan order.
                // Prefer the conversation's own creation date; fall back to the
                // first message only when the export has no reliable chat date.
                var first=chat.Messages.Count>0?chat.Messages.Min(m=>m.Time)?.ToUniversalTime():null;
                var created=chat.CreatedAt?.ToUniversalTime()??first;
                await s.Exec("""
                    UPDATE archive.chats SET created_at=CASE WHEN $5::timestamptz IS NOT NULL THEN $5::timestamptz
                            ELSE least(created_at,$2::timestamptz) END,
                        source_created_at=coalesce($5::timestamptz,source_created_at),
                        exported_at=coalesce($6::timestamptz,exported_at),
                        model=CASE WHEN nullif($3::text,'') IS NOT NULL AND
                            (nullif(model,'') IS NULL OR EXISTS (SELECT FROM archive.import_heads h
                                WHERE h.entity='chat' AND h.object_id=$1 AND h.source_at<$4::timestamptz))
                            THEN $3 ELSE model END WHERE id=$1
                    """,cid,created,chat.Model,updated?.ToUniversalTime(),chat.CreatedAt?.ToUniversalTime(),chat.ExportedAt?.ToUniversalTime());
                await merge.Load(s,cid);
                var hash=ImportIdentity.Hash(chat.Title,null,chat.Model,updated?.ToString("O"));
                await merge.Observe(s,new("chat",cid,chat.Title,hash,updated,SourceUpdatedAt:chat.UpdatedAt?.ToUniversalTime(),
                    SourceCreatedAt:chat.CreatedAt?.ToUniversalTime(),ExportedAt:chat.ExportedAt?.ToUniversalTime()),addedChat);
            }
            // New observations are retained even for hidden chats. No incoming operation unhides them.
            var position=await s.Scalar<long>("SELECT coalesce(max(position),0) FROM archive.messages WHERE chat_id=$1",cid);
            foreach(var m in chat.Messages.OrderBy(m=>m.Time??DateTimeOffset.MaxValue))
            {
                var mid=Ids.Stable("message",cid.ToString(),m.Id); var hash=Ids.Hash(m.Text); var raw=m.Raw?.GetRawText()??"{}";
                var edition=merge==null?null:new ImportMerge.Edition("message",mid,m.Text,
                    ImportIdentity.Hash(m.Text,m.Raw,m.Role,m.ParentId),ImportIdentity.Updated(m.Raw)??updated??m.Time?.ToUniversalTime(),m.Raw,
                    SourceCreatedAt:m.Time?.ToUniversalTime(),SourceUpdatedAt:m.UpdatedAt?.ToUniversalTime()??ImportIdentity.Updated(m.Raw),
                    ExportedAt:(m.ExportedAt??chat.ExportedAt)?.ToUniversalTime());
                if(edition!=null && merge!.Unchanged(edition,updated))
                {
                    if(a.Kind=="human")await RefreshMessageSourceDates(s,mid,m,chat.ExportedAt);
                    await AddReferences(s,mid,m);
                    continue;
                }
                var addedMessage=await s.Insert("INSERT INTO archive.messages(id,chat_id,external_id,role,text,raw,parent_id,source_time,hash,position,source_created_at,source_updated_at,exported_at,archive_added_at) VALUES($1,$2,$3,$4,$5,$6::jsonb,$7,$8,$9,$10,$8,$11,$12,now()) ON CONFLICT DO NOTHING",mid,cid,m.Id,m.Role,m.Text,raw,m.ParentId,m.Time?.ToUniversalTime(),hash,++position,m.UpdatedAt?.ToUniversalTime(),(m.ExportedAt??chat.ExportedAt)?.ToUniversalTime());
                if(a.Kind=="human")await RefreshMessageSourceDates(s,mid,m,chat.ExportedAt);
                if(edition!=null) await merge!.Observe(s,edition,addedMessage);
                else
                {
                    var variantHash=Ids.Hash(m.Text+"\n"+raw);
                    await s.Exec("INSERT INTO archive.message_variants(id,message_id,text,raw,hash) SELECT $1,$2,$3,$4::jsonb,$5 WHERE EXISTS(SELECT 1 FROM archive.messages WHERE id=$2 AND (text<>$3 OR raw<>$4::jsonb)) ON CONFLICT DO NOTHING",Ids.Stable("variant",mid.ToString(),variantHash),mid,m.Text,raw,variantHash);
                }
                await AddReferences(s,mid,m);
            }
            if(merge!=null)await merge.Confirm(s,updated);
            var versionedEvents=string.Equals(chat.Source,DshSource,StringComparison.Ordinal);
            var eventPosition=versionedEvents?0:await s.Scalar<long>("SELECT coalesce(max(position),0) FROM archive.events WHERE chat_id=$1",cid);
            foreach(var e in chat.Events??[])
            {
                if(versionedEvents)
                    // The original row stays untouched. The checked database
                    // function appends a revision only when kind, full payload
                    // or source_time differs from the current accepted one.
                    await s.Scalar<int>("SELECT archive.record_event_version($1::uuid,$2::uuid,$3::text,$4::jsonb,$5::timestamptz)",
                        Ids.Stable("event",cid.ToString(),e.Id),cid,e.Kind,e.Payload.GetRawText(),e.Time?.ToUniversalTime());
                else
                {
                    var eid=Ids.Stable("event",cid.ToString(),e.Id);
                    await s.Exec("INSERT INTO archive.event_originals(id,chat_id,kind,payload,source_time,position,source_created_at,source_updated_at,exported_at,archive_added_at) VALUES($1,$2,$3,$4::jsonb,$5,$6,$5,$7,$8,now()) ON CONFLICT DO NOTHING",eid,cid,e.Kind,e.Payload.GetRawText(),e.Time?.ToUniversalTime(),++eventPosition,e.UpdatedAt?.ToUniversalTime(),(e.ExportedAt??chat.ExportedAt)?.ToUniversalTime());
                    if(a.Kind=="human")
                        await s.Exec("UPDATE archive.event_originals SET source_created_at=coalesce(source_created_at,$2::timestamptz),source_updated_at=greatest(source_updated_at,$3::timestamptz),exported_at=coalesce(exported_at,$4::timestamptz) WHERE id=$1",eid,e.Time?.ToUniversalTime(),e.UpdatedAt?.ToUniversalTime(),(e.ExportedAt??chat.ExportedAt)?.ToUniversalTime());
                }
            }
            await s.Commit();
            if(merge==null && (chat.RefreshTitle || chat.RefreshModel))
                await RefreshChatMetadata(a,cid,chat);
            return cid;
        }
        finally { WriteGate.Release(); }
    }
    private async Task RefreshChatMetadata(Access a,Guid cid,IncomingChat chat)
    {
        if(a.Kind!="collector" || a.Profile is not { } profile)return;
        // The collector role intentionally has no read policy on owner title
        // edits. Run this small metadata update as the owner role, but only
        // inside the narrow trust boundary of a collector writing DeepSeek
        // Harness into the collection it is already allowed to write. This is
        // not exposed to agents and not available for other archive sources.
        await using var s=await Open(Human);
        await s.Exec("""
            UPDATE archive.chats c SET
                title=CASE WHEN $3::boolean AND nullif($4::text,'') IS NOT NULL AND
                    NOT EXISTS(SELECT 1 FROM archive.chat_edits e WHERE e.chat_id=c.id) THEN $4 ELSE c.title END,
                model=CASE WHEN $5::boolean AND nullif($6::text,'') IS NOT NULL THEN $6 ELSE c.model END
            WHERE c.id=$1 AND EXISTS(
                SELECT 1 FROM archive.profile_collections pc JOIN archive.profiles p ON p.id=pc.profile_id
                WHERE p.id=$2 AND p.enabled AND p.kind='collector'
                  AND pc.collection_id=c.collection_id AND pc.can_write)
                AND c.source='DeepSeek Harness'
                AND (
                    ($3::boolean AND nullif($4::text,'') IS NOT NULL AND
                        NOT EXISTS(SELECT 1 FROM archive.chat_edits e WHERE e.chat_id=c.id) AND
                        c.title IS DISTINCT FROM $4)
                    OR
                    ($5::boolean AND nullif($6::text,'') IS NOT NULL AND
                        c.model IS DISTINCT FROM $6)
                )
            """,cid,profile,chat.RefreshTitle,chat.Title,chat.RefreshModel,chat.Model);
        await s.Commit();
    }
    // Source metadata stays separate from received_at (archive added). A
    // re-import fills absent fields and advances only the own update date.
    private static async Task RefreshMessageSourceDates(Session s,Guid mid,IncomingMessage m,DateTimeOffset? exported)
    {
        await s.Exec("""
            UPDATE archive.messages SET source_created_at=coalesce(source_created_at,$2::timestamptz),
                source_updated_at=greatest(source_updated_at,$3::timestamptz),
                exported_at=coalesce(exported_at,$4::timestamptz)
            WHERE id=$1
            """,mid,m.Time?.ToUniversalTime(),m.UpdatedAt?.ToUniversalTime(),(m.ExportedAt??exported)?.ToUniversalTime());
    }
    private static async Task AddReferences(Session s,Guid mid,IncomingMessage m)
    {
        foreach(var f in m.Attachments??[])await s.Exec("INSERT INTO archive.attachment_refs(id,message_id,external_id,name,mime,raw) VALUES($1,$2,$3,$4,$5,$6::jsonb) ON CONFLICT DO NOTHING",Ids.Stable("attachment-ref",mid.ToString(),f.Id),mid,f.Id,f.Name,f.Mime,f.Raw?.GetRawText()??"{}");
    }
    public async Task<Dictionary<string,string[]>> MissingAttachments(Access a,Guid chat,List<IncomingMessage> messages)
    {
        var ids=messages.Where(m=>m.Attachments is {Count:>0}).Select(m=>m.Id).Distinct().ToArray();
        if(ids.Length==0)return new Dictionary<string,string[]>();
        await using var s=await Open(a);
        var rows=await s.Rows("""
            SELECT jsonb_build_object('message',m.external_id,'attachment',r.external_id,
                'present',EXISTS(SELECT 1 FROM archive.attachments f WHERE f.message_id=m.id AND f.external_id=r.external_id))
            FROM archive.messages m JOIN archive.attachment_refs r ON r.message_id=m.id
            WHERE m.chat_id=$1 AND m.external_id=ANY($2)
            """,chat,ids);
        var missing=new Dictionary<string,List<string>>();
        foreach(var row in rows)
        {
            if(row.GetProperty("present").GetBoolean())continue;
            var message=row.GetProperty("message").GetString()!;
            if(!missing.TryGetValue(message,out var list))missing[message]=list=new List<string>();
            list.Add(row.GetProperty("attachment").GetString()!);
        }
        return missing.ToDictionary(pair=>pair.Key,pair=>pair.Value.ToArray());
    }

    public Task IngestProfile(Access a,Guid collection,IncomingProfile p)
        => IngestProfileCore(a,collection,p,null);

    internal async Task IngestProfileCore(Access a,Guid collection,IncomingProfile p,ImportMerge? merge)
    {
        if(a.Kind=="agent") throw new UnauthorizedAccessException();
        var rid=Ids.Stable("profile",p.Source,p.Account,p.Id); var raw=p.Raw?.GetRawText()??"{}";
        await WriteGate.WaitAsync();
        try
        {
            await using var s=await Open(a);
            var added=await s.Insert("INSERT INTO archive.profile_records(id,collection_id,source,account,external_id,kind,text,raw,origin_chat_id,derived_from_chats,source_time,source_created_at,source_updated_at,exported_at,archive_added_at) VALUES($1,$2,$3,$4,$5,$6,$7,$8::jsonb,$9,$10,$11,$12,$13,$14,now()) ON CONFLICT DO NOTHING",rid,collection,p.Source,p.Account,p.Id,p.Kind,p.Text,raw,p.OriginChat,p.DerivedFromChats||p.Kind.Contains("memory",StringComparison.OrdinalIgnoreCase),p.SourceTime?.ToUniversalTime(),p.CreatedAt?.ToUniversalTime(),p.UpdatedAt?.ToUniversalTime(),p.ExportedAt?.ToUniversalTime());
            var scope=await s.Rows("SELECT jsonb_build_object('collection',collection_id) FROM archive.profile_records WHERE id=$1",rid);
            if(scope.Length==0 || scope[0].GetProperty("collection").GetGuid()!=collection) throw new UnauthorizedAccessException();
            if(a.Kind=="human" && (p.CreatedAt is not null||p.UpdatedAt is not null||p.ExportedAt is not null))
                await s.Exec("UPDATE archive.profile_records SET source_created_at=coalesce(source_created_at,$2::timestamptz),source_updated_at=greatest(source_updated_at,$3::timestamptz),exported_at=coalesce(exported_at,$4::timestamptz) WHERE id=$1",rid,p.CreatedAt?.ToUniversalTime(),p.UpdatedAt?.ToUniversalTime(),p.ExportedAt?.ToUniversalTime());
            if(merge==null&&a.Kind=="human"&&p.SourceTime is not null)
                await s.Exec("UPDATE archive.profile_records SET source_time=greatest(source_time,$2::timestamptz) WHERE id=$1",rid,p.SourceTime.Value.ToUniversalTime());
            if(merge!=null)
            {
                var stamp=ImportIdentity.Updated(p.Raw)??(p.Raw is {} data ? ExportNormalizer.Time(data,"created_at") : null)??p.SourceTime;
                await merge.Observe(s,new("profile",rid,p.Text,ImportIdentity.Hash(p.Text,p.Raw,p.Kind),stamp,p.Raw,
                    SourceCreatedAt:p.CreatedAt?.ToUniversalTime(),SourceUpdatedAt:p.UpdatedAt?.ToUniversalTime()??ImportIdentity.Updated(p.Raw),
                    ExportedAt:p.ExportedAt?.ToUniversalTime()),added);
                await s.Commit();
                return;
            }
            var hash=Ids.Hash(p.Text+"\n"+raw);
            await s.Exec("INSERT INTO archive.profile_variants(id,record_id,text,raw,hash) SELECT $1,$2,$3,$4::jsonb,$5 WHERE EXISTS(SELECT 1 FROM archive.profile_records WHERE id=$2 AND (text<>$3 OR raw<>$4::jsonb)) ON CONFLICT DO NOTHING",Ids.Stable("profile-variant",rid.ToString(),hash),rid,p.Text,raw,hash);
            await s.Commit();
        }
        finally { WriteGate.Release(); }
    }
    public async Task<JsonElement[]> Chats(Access a,string? query=null,string mode="words",int offset=0,int limit=200,bool hidden=false,string[]? sources=null)
    {
        await using var s=await Open(a);
        sources=CleanSources(sources);
        if(offset<0||limit<1||limit>500||(hidden&&a.Kind!="human"))throw new ArgumentException("Неверная страница списка");
        if(string.IsNullOrWhiteSpace(query)) return await s.Rows("SELECT to_jsonb(c)||jsonb_build_object('original_title',c.title,'title',coalesce((SELECT title FROM archive.chat_edits WHERE chat_id=c.id ORDER BY version DESC LIMIT 1),c.title),'title_version',coalesce((SELECT max(version) FROM archive.chat_edits WHERE chat_id=c.id),0),'message_count',(SELECT count(*) FROM archive.messages m WHERE m.chat_id=c.id),'file_count',(SELECT count(*) FROM archive.attachments f JOIN archive.messages m ON m.id=f.message_id WHERE m.chat_id=c.id),'coverage','unknown') FROM archive.chats c WHERE c.hidden=$1 AND ($4::text[] IS NULL OR c.source=ANY($4)) ORDER BY created_at DESC,id LIMIT $2 OFFSET $3",hidden,limit,offset,sources);
        if(query.Length>1000)throw new ArgumentException("Запрос слишком длинный");var match=mode=="literal"?LiteralMatch(query,4):"d.search @@ archive.fts_query($4)";
        return await s.Rows($"WITH matched AS(SELECT DISTINCT m.chat_id FROM archive.search_chunks d JOIN archive.messages m ON m.id=d.record_id WHERE d.kind='message' AND {match} AND d.version=coalesce((SELECT max(version) FROM archive.message_edits WHERE message_id=m.id),0)) SELECT to_jsonb(c)||jsonb_build_object('title',coalesce((SELECT title FROM archive.chat_edits WHERE chat_id=c.id ORDER BY version DESC LIMIT 1),c.title),'coverage','unknown') FROM archive.chats c WHERE c.hidden=$1 AND c.id IN(SELECT chat_id FROM matched) AND ($5::text[] IS NULL OR c.source=ANY($5)) ORDER BY created_at DESC,id LIMIT $2 OFFSET $3",hidden,limit,offset,query,sources);
    }
    private static string[]? CleanSources(string[]? sources)
    {
        if(sources is null)return null;
        var clean=sources.Where(value=>!string.IsNullOrWhiteSpace(value)).Select(value=>value.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if(clean.Length>100)throw new ArgumentException("Слишком много источников");
        return clean.Length==0?null:clean;
    }
    public async Task<JsonElement?> Chat(Access a,Guid id,bool hidden=false)
    {
        await using var s=await Open(a); var rows=await s.Rows("""
          SELECT to_jsonb(c)||jsonb_build_object('coverage','unknown','original_title',c.title,'title',coalesce((SELECT title FROM archive.chat_edits WHERE chat_id=c.id ORDER BY version DESC LIMIT 1),c.title),'title_version',coalesce((SELECT max(version) FROM archive.chat_edits WHERE chat_id=c.id),0),'title_edits',coalesce((SELECT jsonb_agg(to_jsonb(e) ORDER BY version) FROM archive.chat_edits e WHERE e.chat_id=c.id),'[]'),
           'messages',coalesce((SELECT jsonb_agg(v ORDER BY coalesce(v->>'source_time',v->>'received_at'),(v->>'position')::bigint) FROM (
             SELECT CASE WHEN archive.agent_chat_raw_allowed(m.chat_id) THEN to_jsonb(m)-'search'
                         ELSE to_jsonb(m)-ARRAY['search','raw','hash'] END
              ||jsonb_build_object('original_text',m.text,'text',coalesce(e.text,m.text),'version',coalesce(e.version,0),
              'variants',CASE WHEN archive.agent_chat_raw_allowed(m.chat_id) THEN coalesce((SELECT jsonb_agg(to_jsonb(v)) FROM archive.message_variants v WHERE v.message_id=m.id),'[]') ELSE '[]'::jsonb END,
              'edits',coalesce((SELECT jsonb_agg(to_jsonb(ee)-'search' ORDER BY ee.version DESC) FROM archive.message_edits ee WHERE ee.message_id=m.id),'[]'),
              'attachments',coalesce((SELECT jsonb_agg(to_jsonb(f)) FROM archive.attachments f WHERE f.message_id=m.id),'[]'),
              'expected_attachments',CASE WHEN archive.agent_chat_raw_allowed(m.chat_id) THEN coalesce((SELECT jsonb_agg(to_jsonb(f)||jsonb_build_object('saved',EXISTS(SELECT 1 FROM archive.attachments a WHERE a.message_id=f.message_id AND a.external_id=f.external_id))) FROM archive.attachment_refs f WHERE f.message_id=m.id),'[]') ELSE '[]'::jsonb END) v
             FROM archive.messages m LEFT JOIN LATERAL (SELECT text,version FROM archive.message_edits e WHERE e.message_id=m.id ORDER BY version DESC LIMIT 1) e ON true WHERE m.chat_id=c.id) x),'[]'),
           'events',coalesce((SELECT jsonb_agg(v ORDER BY coalesce(v->>'source_time',v->>'received_at'),(v->>'position')::bigint) FROM (
             SELECT to_jsonb(e)||jsonb_build_object('kind',coalesce(ev.kind,e.kind),'payload',coalesce(ev.payload,e.payload),
               'source_time',CASE WHEN ev.version IS NOT NULL THEN ev.source_time ELSE e.source_time END,
               'version',coalesce(ev.version,0),'original_kind',e.kind) v
             FROM archive.events e LEFT JOIN LATERAL (SELECT version,kind,payload,source_time FROM archive.event_versions WHERE event_id=e.id ORDER BY version DESC LIMIT 1) ev ON true
             WHERE e.chat_id=c.id) x),'[]'))
          FROM archive.chats c WHERE c.id=$1 AND (NOT c.hidden OR $2)
          """,id,hidden&&a.Kind=="human");
        return rows.Length==1?rows[0]:null;
    }
    // LIKE allows a trigram index scan and rechecks the exact case-sensitive
    // pattern. Use a single explicit escape so backslashes always stay literal.
    // Without a usable trigram a direct substring scan avoids scanning all of GIN.
    private static string LiteralMatch(string term, int parameter)
    {
        var run = 0;
        foreach (var ch in term)
        {
            run = char.IsLetterOrDigit(ch) ? run + 1 : 0;
            if (run >= 3)
                return $"d.content LIKE '%' || replace(replace(replace(${parameter},'!','!!'),'%','!%'),'_','!_') || '%' ESCAPE '!'";
        }
        return $"strpos(d.content,${parameter})>0";
    }

    private static string LiteralSnippet(int parameter) => $"""
        archive.snippet_text(substring(d.content FROM greatest(1,strpos(d.content,${parameter})-100)
            FOR least(100,strpos(d.content,${parameter})-1))) || '⟦' || archive.snippet_text(${parameter}) || '⟧'
        || archive.snippet_text(substring(d.content FROM strpos(d.content,${parameter})+length(${parameter}) FOR 480))
        """;

    public async Task<JsonElement[]> Search(Access a,string query,string mode,int offset=0,int limit=100,string[]? sources=null)
    {
        sources=CleanSources(sources);
        if(query.Length>1000||offset<0||limit<1||limit>200) throw new ArgumentException("Неверный запрос поиска");
        await using var s=await Open(a);
        var match=mode=="literal"?LiteralMatch(query,1):"d.search @@ archive.fts_query($1)";
        // Marker strings are text, never trusted HTML. The browser builds highlight spans itself.
        var snippet=mode=="literal"?"substring(d.content FROM greatest(1,strpos(d.content,$1)-100) FOR 700)":"archive.fts_headline(d.content,$1)";
        var rank=mode=="literal"?"1.0":"ts_rank_cd(d.search,archive.fts_query($1))";
        var order=mode=="literal"?"h.record_id":"h.rank DESC,h.record_id";
        return await s.Rows($"""
          WITH hits AS (
              SELECT d.record_id,d.version,min(d.part) part,max({rank}) rank
              FROM archive.search_chunks d WHERE d.kind='message' AND {match} GROUP BY d.record_id,d.version
          ), page AS MATERIALIZED (
              SELECT h.*,m.chat_id,c.title FROM hits h JOIN archive.messages m ON m.id=h.record_id
              JOIN archive.chats c ON c.id=m.chat_id
              WHERE NOT c.hidden AND ($4::text[] IS NULL OR c.source=ANY($4)) AND h.version=coalesce((SELECT max(version) FROM archive.message_edits WHERE message_id=m.id),0)
              ORDER BY {order} LIMIT $2 OFFSET $3
          )
          SELECT jsonb_build_object('id',h.record_id,'chat_id',h.chat_id,'title',
              coalesce((SELECT title FROM archive.chat_edits WHERE chat_id=h.chat_id ORDER BY version DESC LIMIT 1),h.title),
              'snippet',{snippet},'rank',h.rank)
          FROM page h JOIN archive.search_chunks d ON d.kind='message' AND d.record_id=h.record_id AND d.version=h.version AND d.part=h.part
          ORDER BY {order}
        """,query,limit,offset,sources);
    }
    public async Task Toggle(Guid id,bool allowed,bool profile=false)
    {
        await using var s=await Open(Human);
        await s.Exec(profile?"UPDATE archive.profile_records SET model_access=$2 WHERE id=$1":"UPDATE archive.chats SET model_access=$2 WHERE id=$1",id,allowed);
        await s.Exec("INSERT INTO archive.audit(action,target,payload) VALUES($1,$2,$3::jsonb)",profile?"profile-access":"chat-access",id,JsonSerializer.Serialize(new {allowed}));
        await s.Commit();
    }
    public async Task Hide(Guid id)
    { await using var s=await Open(Human); await s.Exec("UPDATE archive.chats SET hidden=true,model_access=false,archived_at=coalesce(archived_at,clock_timestamp()),archive_modified_at=clock_timestamp() WHERE id=$1",id); await s.Exec("INSERT INTO archive.audit(action,target,payload) VALUES('hide-chat',$1,'{}')",id); await s.Commit(); }
    public async Task Edit(Guid id,EditRequest edit,bool profile=false)
    {
        await using var s=await Open(Human);
        var table=profile?"profile_records":"messages"; var editTable=profile?"profile_edits":"message_edits"; var key=profile?"record_id":"message_id";
        var found=await s.Rows($"SELECT jsonb_build_object('id',id) FROM archive.{table} WHERE id=$1 FOR UPDATE",id);
        if(found.Length==0) throw new KeyNotFoundException();
        var version=await s.Scalar<int>($"SELECT coalesce(max(version),0) FROM archive.{editTable} WHERE {key}=$1",id);
        if(version!=edit.ExpectedVersion) throw new InvalidOperationException("Запись уже изменена. Обнови страницу перед сохранением.");
        await s.Exec($"INSERT INTO archive.{editTable}({key},version,text) VALUES($1,$2,$3)",id,version+1,edit.Text);
        await s.Exec($"UPDATE archive.{table} SET archive_modified_at=clock_timestamp() WHERE id=$1",id);
        await s.Exec("INSERT INTO archive.audit(action,target,payload) VALUES($1,$2,$3::jsonb)",profile?"edit-profile":"edit-message",id,JsonSerializer.Serialize(new {version=version+1}));
        await s.Commit();
    }
    public async Task<JsonElement[]> Memories(Access a)
    {
        await using var s=await Open(a);
        return await s.Rows("SELECT to_jsonb(r)-'search'||jsonb_build_object('original_text',r.text,'text',coalesce(e.text,r.text),'version',coalesce(e.version,0),'variants',coalesce((SELECT jsonb_agg(to_jsonb(v)) FROM archive.profile_variants v WHERE v.record_id=r.id),'[]'),'edits',coalesce((SELECT jsonb_agg(to_jsonb(ee)-'search' ORDER BY version DESC) FROM archive.profile_edits ee WHERE ee.record_id=r.id),'[]')) FROM archive.profile_records r LEFT JOIN LATERAL (SELECT text,version FROM archive.profile_edits WHERE record_id=r.id ORDER BY version DESC LIMIT 1) e ON true ORDER BY coalesce(r.source_updated_at,r.source_created_at) DESC NULLS LAST,r.archive_added_at DESC NULLS LAST,r.id");
    }
    public async Task<AttachmentInfo?> FileInfo(Access a,Guid id)
    {
        await using var s=await Open(a); var rows=await s.Rows("SELECT to_jsonb(f) FROM archive.attachments f WHERE id=$1",id);
        if(rows.Length!=1)return null; var f=rows[0]; return new(id,f.GetProperty("message_id").GetGuid(),f.GetProperty("name").GetString()!,f.GetProperty("mime").GetString()!,f.GetProperty("size").GetInt64(),f.GetProperty("sha256").GetString()!);
    }
    public async Task<Guid> PutFile(Access a,Guid message,string external,string name,string mime,Stream stream,CancellationToken token=default,
        DateTimeOffset? sourceCreatedAt=null,DateTimeOffset? sourceUpdatedAt=null,DateTimeOffset? exportedAt=null,DateTimeOffset? linkedMessageTime=null)
    {
        const string operation="сохранение вложения";
        var tempName=".incoming-"+Guid.NewGuid();
        await WriteGate.WaitAsync(token);
        try
        {
            using var blobs=GuardedDirectory.PinOrCreate(BlobDirectory,operation);
            await using var s=await Open(a);
            if(await s.Scalar<int>("SELECT count(*)::int FROM archive.messages WHERE id=$1",message)!=1) throw new UnauthorizedAccessException();
            using var sha=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            long size=0; var buffer=new byte[65536];
            await using(var output=blobs.OpenNewFile(tempName,FileShare.None,operation))
            { int n; while((n=await stream.ReadAsync(buffer,token))>0) { size+=n; if(size>4L*1024*1024*1024)throw new InvalidDataException("Файл больше 4 ГБ"); sha.AppendData(buffer,0,n); await output.WriteAsync(buffer.AsMemory(0,n),token); } output.Flush(true); }
            var hash=Convert.ToHexStringLower(sha.GetHashAndReset()); var dest=Path.Combine(BlobDirectory,hash);
            string? marker=null;
            if(!File.Exists(dest)) marker=PublishBlob(blobs,tempName,hash,operation);
            else
            {
                await using var existing=blobs.OpenExistingFile(hash,FileAccess.Read,FileShare.Read,operation);
                if(existing.Length!=size || Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(existing))!=hash)throw new InvalidDataException("Сохранённый файл повреждён. Автоматическая перезапись запрещена.");
                _=blobs.TryDeleteFile(tempName,operation);
            }
            var id=Ids.Stable("attachment",message.ToString(),external,hash);
            // The attachment's own source dates come only from its own metadata.
            // The parent message's date is stored separately as linked_message_time.
            var added=await s.Insert("INSERT INTO archive.attachments(id,message_id,external_id,name,mime,sha256,size,source_created_at,source_updated_at,exported_at,archive_added_at,linked_message_time) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,now(),coalesce($11::timestamptz,(SELECT coalesce(source_created_at,source_time) FROM archive.messages WHERE id=$2))) ON CONFLICT DO NOTHING",id,message,external,Path.GetFileName(name.Replace('\\','/')),mime,hash,size,sourceCreatedAt?.ToUniversalTime(),sourceUpdatedAt?.ToUniversalTime(),exportedAt?.ToUniversalTime(),linkedMessageTime?.ToUniversalTime());
            if(a.Kind=="human")
                await s.Exec("UPDATE archive.attachments SET source_created_at=coalesce(source_created_at,$2::timestamptz),source_updated_at=greatest(source_updated_at,$3::timestamptz),exported_at=coalesce(exported_at,$4::timestamptz),linked_message_time=coalesce(linked_message_time,$5::timestamptz) WHERE id=$1",id,sourceCreatedAt?.ToUniversalTime(),sourceUpdatedAt?.ToUniversalTime(),exportedAt?.ToUniversalTime(),linkedMessageTime?.ToUniversalTime());
            if(added && a.Kind=="human")
            {
                // A different digest is a new physical version of the same logical
                // attachment. Carry restrictions forward before it can be read.
                await s.Exec("""
                    UPDATE archive.attachments SET archived_at=now() WHERE id=$1 AND EXISTS(
                        SELECT FROM archive.attachments a LEFT JOIN archive.import_removals d
                          ON d.entity='file' AND d.object_id=a.id
                        WHERE a.message_id=$2 AND a.external_id=$3 AND a.id<>$1
                          AND (a.archived_at IS NOT NULL OR d.object_id IS NOT NULL))
                    """,id,message,external);
                await s.Exec("""
                    INSERT INTO archive.agent_material_denials(profile_id,file_id)
                    SELECT DISTINCT d.profile_id,$1 FROM archive.agent_material_denials d
                    JOIN archive.attachments a ON a.id=d.file_id
                    WHERE a.message_id=$2 AND a.external_id=$3 AND a.id<>$1 ON CONFLICT DO NOTHING
                    """,id,message,external);
            }
            await s.Commit(); Published(marker); return id;
        }
        finally
        {
            try{using var cleanup=GuardedDirectory.Pin(BlobDirectory,operation);_=cleanup.TryDeleteFile(tempName,operation);}
            catch(IOException){}catch(UnauthorizedAccessException){}
            WriteGate.Release();
        }
    }
    public async Task<(string Identity,long Position,string Anchor)?> Offset(string path)
    {
        await using var s=await Open(Human);var rows=await s.Rows("SELECT to_jsonb(o) FROM archive.collector_offsets o WHERE path=$1 AND parser_version=2",path);
        if(rows.Length==0)return null;var r=rows[0];return(r.GetProperty("identity").GetString()!,r.GetProperty("position").GetInt64(),r.GetProperty("anchor").GetString()!);
    }
    public async Task SaveOffset(string path,string identity,long position,string anchor)
    {await using var s=await Open(Human);await s.Exec("INSERT INTO archive.collector_offsets(path,identity,position,anchor,parser_version) VALUES($1,$2,$3,$4,2) ON CONFLICT(path) DO UPDATE SET identity=excluded.identity,position=excluded.position,anchor=excluded.anchor,parser_version=2,updated_at=now()",path,identity,position,anchor);await s.Commit();}
    public async ValueTask DisposeAsync(){foreach(var p in pools.Values)await p.DisposeAsync();WriteGate.Dispose();ImportGate.Dispose();MaintenanceGate.Dispose();}
    public sealed class Session(NpgsqlConnection c,NpgsqlTransaction tx):IAsyncDisposable
    {
        internal async Task<bool> Insert(string sql,params object?[] values)
        {
            await using var cmd=Command(sql,values);
            return await cmd.ExecuteNonQueryAsync()==1;
        }
        public async Task Exec(string sql,params object?[] values){await using var cmd=Command(sql,values);await cmd.ExecuteNonQueryAsync();}
        public async Task<T> Scalar<T>(string sql,params object?[] values){await using var cmd=Command(sql,values);return (T)(await cmd.ExecuteScalarAsync()??throw new InvalidDataException());}
        public async Task<JsonElement[]> Rows(string sql,params object?[] values)
            => await RowsCancelable(sql,CancellationToken.None,values);
        public async Task<JsonElement[]> RowsCancelable(string sql,CancellationToken cancellationToken,params object?[] values)
        {
            await using var cmd=Command(sql,values);
            await using var reader=await cmd.ExecuteReaderAsync(cancellationToken);
            var result=new List<JsonElement>();
            while(await reader.ReadAsync(cancellationToken))
            {
                using var document=JsonDocument.Parse(reader.GetString(0));
                result.Add(document.RootElement.Clone());
            }
            return result.ToArray();
        }
        private NpgsqlCommand Command(string sql,object?[] values)
        {var cmd=new NpgsqlCommand(sql,c,tx);foreach(var v in values){var p=new NpgsqlParameter {Value=v??DBNull.Value};if(v is null)p.NpgsqlDbType=NpgsqlDbType.Unknown;cmd.Parameters.Add(p);}return cmd;}
        public Task Commit()=>tx.CommitAsync();
        public async ValueTask DisposeAsync(){await tx.DisposeAsync();await c.DisposeAsync();}
    }
}
