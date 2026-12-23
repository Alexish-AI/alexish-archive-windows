using System.Text.Json;

namespace Alexish.Archive;

internal sealed record ModelEvidence(Guid Id, string Entity, string Name, string Source, string Text, Guid? ChatId,
    string? Type=null, string? Mime=null, long? Size=null, string? Model=null, string? ChatName=null,
    Guid? MatchId=null, DateTimeOffset? Added=null);
internal sealed record ModelSearchRequest(Guid ModelId, string Text, bool Confirmed, Guid? Thread = null,
    WorkspaceQuery? Filters = null, string? ReviewStamp = null);

public sealed partial class ArchiveStore
{
    // The owner chooses scopes, but blocked objects are filtered explicitly even on
    // the owner connection. No raw fields, URLs, accounts, events or file bytes are exported.
    private const string ModelChatVisible = "c.model_access AND NOT c.hidden AND c.archived_at IS NULL";
    private const string ModelReadable = $"""
        model_objects(entity,id,name,source,collection_id,chat_id,document_kind,record_id,version) AS NOT MATERIALIZED (
            SELECT 'chat',c.id,coalesce(title.title,c.title),c.source,c.collection_id,c.id,'message',m.id,coalesce(rev.version,0)
            FROM archive.chats c JOIN archive.messages m ON m.chat_id=c.id AND m.role IN ('user','human','assistant')
            LEFT JOIN LATERAL (SELECT title FROM archive.chat_edits WHERE chat_id=c.id ORDER BY version DESC LIMIT 1) title ON true
            LEFT JOIN LATERAL (SELECT version FROM archive.message_edits WHERE message_id=m.id ORDER BY version DESC LIMIT 1) rev ON true
            WHERE {ModelChatVisible}
            UNION ALL
            SELECT 'file',f.id,f.name,c.source,c.collection_id,c.id,NULL,NULL,0
            FROM archive.attachments f JOIN archive.messages m ON m.id=f.message_id JOIN archive.chats c ON c.id=m.chat_id
            WHERE {ModelChatVisible} AND f.archived_at IS NULL
            UNION ALL
            SELECT 'memory',r.id,{WorkspaceMemoryName},r.source,
                r.collection_id,r.origin_chat_id,'profile',r.id,coalesce(rev.version,0)
            FROM archive.profile_records r
            LEFT JOIN archive.chats c ON c.id=r.origin_chat_id
            LEFT JOIN LATERAL (SELECT version FROM archive.profile_edits WHERE record_id=r.id ORDER BY version DESC LIMIT 1) rev ON true
            WHERE r.model_access AND r.archived_at IS NULL AND (r.origin_chat_id IS NULL OR ({ModelChatVisible}))
                AND (NOT r.derived_from_chats OR NOT EXISTS (
                    SELECT 1 FROM archive.chats locked WHERE locked.collection_id=r.collection_id AND locked.account=r.account
                        AND (NOT locked.model_access OR locked.hidden OR locked.archived_at IS NOT NULL)
                ))
        ),
        allowed AS NOT MATERIALIZED (
            SELECT * FROM model_objects WHERE collection_id=ANY($1::uuid[]) AND source=ANY($2::text[]) AND entity=ANY($3::text[])
        )
        """;

    private static string ModelImageScope => $"""
        {ModelChatVisible} AND f.archived_at IS NULL
        AND c.collection_id=ANY($1::uuid[]) AND c.source=ANY($2::text[]) AND 'file'=ANY($3::text[])
        AND f.size BETWEEN 1 AND {WorkspaceThumbnails.MaxInput}
        AND f.mime IN ('image/png','image/jpeg','image/gif','image/webp')
        """;

    internal async Task<AttachmentInfo?> ModelImage(ArchiveModel model,Guid id,CancellationToken cancel)
    {
        await using var db=await Open(Human);
        var rows=await db.RowsCancelable($"""
            SELECT jsonb_build_object('id',f.id,'messageId',f.message_id,'name',f.name,'mime',f.mime,'size',f.size,'sha256',f.sha256)
            FROM archive.attachments f JOIN archive.messages m ON m.id=f.message_id JOIN archive.chats c ON c.id=m.chat_id
            WHERE f.id=$4 AND {ModelImageScope}
            """,cancel,model.Collections,model.Sources,model.Types,id);
        return rows.Length==1?rows[0].Deserialize<AttachmentInfo>(Settings.Json):null;
    }

    internal async Task<ModelEvidence[]> ModelSearch(ArchiveModel model,string text,string mode,WorkspaceQuery? filters,CancellationToken cancel)
    {
        await using var session=await Open(Human);
        var terms=mode=="literal" ? LiteralMatch(text,4) : "d.search @@ archive.fts_query($4)";
        var matchedName=mode=="literal" ? "strpos(a.name,$4)>0" : """
            strpos(lower(a.name COLLATE archive.unicode),lower($4 COLLATE archive.unicode))>0 OR
            archive.fts_vector(left(a.name,1000)) @@ archive.fts_query($4)
            """;
        var (filterSql,filterValue)=ModelFilter(filters);
        var rows=await session.RowsCancelable($"""
            WITH {WorkspaceSources},{ModelReadable},
            matched AS (
                SELECT a.*,d.content,CASE WHEN d.content IS NULL THEN 0 ELSE 1 END AS rank
                FROM allowed a LEFT JOIN archive.search_chunks d
                    ON d.kind=a.document_kind AND d.record_id=a.record_id AND d.version=a.version AND ({terms})
                WHERE (d.content IS NOT NULL OR ({matchedName}))
            ), one AS (
                SELECT DISTINCT ON (entity,id) entity,id,name,source,content,chat_id,rank FROM matched
                ORDER BY entity,id,rank DESC,record_id
            ), qualified AS (
                SELECT o.*,f.message_id,f.mime,f.size,f.archive_added_at AS file_added,
                    r.archive_added_at AS memory_added,
                    c.archive_added_at AS chat_added,c.title AS chat_title,
                    CASE WHEN o.entity='memory' THEN CASE WHEN jsonb_typeof(r.raw->'model')='string' THEN nullif(r.raw->>'model','') END ELSE c.model END AS item_model,
                    CASE WHEN f.id IS NOT NULL THEN classified.type
                        WHEN r.kind ILIKE '%instruction%' THEN 'instruction' ELSE o.entity END AS type,
                    coalesce(classified.size,CASE WHEN r.id IS NOT NULL THEN octet_length(coalesce(revision.text,r.text))::bigint END) AS item_size,
                    classified.extension,coalesce(classified.archive_added_at,r.archive_added_at,c.archive_added_at) AS item_added,
                    CASE WHEN r.id IS NOT NULL THEN r.archive_modified_at
                        WHEN f.id IS NOT NULL THEN f.archive_modified_at
                        WHEN o.entity='chat' THEN c.archive_modified_at END AS item_changed
                FROM one o
                LEFT JOIN archive.attachments f ON o.entity='file' AND f.id=o.id
                LEFT JOIN LATERAL (SELECT classified.type,classified.extension,classified.size,classified.received_at,classified.archive_added_at FROM ({WorkspaceFiles}) classified
                    WHERE classified.id=f.id) classified ON true
                LEFT JOIN archive.profile_records r ON o.entity='memory' AND r.id=o.id
                LEFT JOIN LATERAL (SELECT created_at,text FROM archive.profile_edits WHERE record_id=r.id ORDER BY version DESC LIMIT 1) revision ON r.id IS NOT NULL
                LEFT JOIN archive.chats c ON c.id=o.chat_id
                LEFT JOIN chat_names chat_label ON chat_label.id=c.id AND o.entity='chat'
            )
            SELECT jsonb_build_object('id',o.id,'entity',o.entity,'name',left(o.name,220),'source',left(o.source,80),'chatId',o.chat_id,
                'chatName',CASE WHEN o.entity<>'chat' THEN left(o.chat_title,220) END,
                'matchId',o.message_id,'mime',o.mime,'size',o.item_size,'model',o.item_model,
                'added',o.item_added,'type',o.type,
                'text',CASE WHEN content IS NULL THEN '' ELSE left(substring(content FROM
                    CASE WHEN $5 THEN greatest(1,strpos(content,$4)-100) ELSE 1 END),1050) END)
            FROM qualified o
            WHERE ({filterSql})
            ORDER BY rank DESC,o.name COLLATE archive.unicode,o.entity,o.id LIMIT 10
            """,cancel,model.Collections,model.Sources,model.Types,text,mode=="literal",filterValue);
        return rows.Select(row=>row.Deserialize<ModelEvidence>(Settings.Json)!).ToArray();
    }

    private static (string Sql,string Value) ModelFilter(WorkspaceQuery? filters)
    {
        filters ??= new();
        if (filters.Types?.Any(type=>!WorkspaceTypes.Contains(type))==true)
            throw new ArgumentException("Неизвестный тип объекта.");
        if (filters.Types?.Contains("project")==true && !filters.Types.Any(type=>type!="project")) return ("$6::text='never'","");
        var query=filters with {Types=filters.Types?.Where(type=>type!="project").ToArray()};
        var rule=NormalizeLibraryRule(query,true);
        return ("""
            (archive.library_matches($6::jsonb,o.type,o.entity,o.id,o.name,o.source,o.item_model,o.extension,o.item_size,o.item_added,o.item_changed)
             OR (o.type='instruction' AND ($6::jsonb->'types' ? 'memory') AND
                 archive.library_matches($6::jsonb,'memory',o.entity,o.id,o.name,o.source,o.item_model,o.extension,o.item_size,o.item_added,o.item_changed)))
            """,rule);
    }

    internal async Task<ModelEvidence[]> ModelAllowedReferences(ArchiveModel model, ModelEvidence[] items, CancellationToken cancel)
    {
        if (items.Length == 0) return [];
        await using var session=await Open(Human);
        var allowed=await session.RowsCancelable($"""
            WITH {ModelReadable}
            SELECT DISTINCT jsonb_build_object('entity',a.entity,'id',a.id)
            FROM allowed a JOIN unnest($4::text[],$5::uuid[]) i(entity,id) ON i.entity=a.entity AND i.id=a.id
            """,cancel,model.Collections,model.Sources,model.Types,items.Select(item=>item.Entity).ToArray(),items.Select(item=>item.Id).ToArray());
        var permitted=allowed.Select(row=>(row.GetProperty("entity").GetString(),row.GetProperty("id").GetGuid())).ToHashSet();
        return items.Where(item=>permitted.Contains((item.Entity,item.Id))).ToArray();
    }

    internal async Task<ModelPart[]> ModelMemoryContext(ArchiveModel model,ModelPart[] parts,CancellationToken cancel)
    {
        var result=new List<ModelPart>();
        foreach (var part in parts.Take(3))
        {
            var text=part.Text ?? "";
            if (text.Length==0) continue;
            await using var session=await Open(Human);
            var similar=await session.RowsCancelable($"""
                WITH {ModelReadable},
                terms AS (SELECT plainto_tsquery('russian',archive.fts_input(lower(left($4,200) COLLATE archive.unicode))) AS q)
                SELECT jsonb_build_object('position',0,'id',a.id,'entity',a.entity,'name',left(a.name,170),
                    'source',left(a.source,80),'text',left(d.content,430),'chatId',a.chat_id,'added',r.archive_added_at)
                FROM allowed a JOIN archive.search_chunks d ON d.kind=a.document_kind AND d.record_id=a.record_id AND d.version=a.version
                JOIN archive.profile_records r ON r.id=a.id CROSS JOIN terms
                WHERE a.entity='memory' AND a.id<>ALL($5::uuid[]) AND
                    (d.search @@ terms.q OR lower(a.name COLLATE archive.unicode)=lower($6 COLLATE archive.unicode))
                ORDER BY ts_rank_cd(d.search,terms.q) DESC,a.id,d.part LIMIT 2
                """,cancel,model.Collections,model.Sources,model.Types,text,parts.Select(item=>item.Id).Distinct().ToArray(),part.Name);
            result.AddRange(similar.Select(row=>row.Deserialize<ModelPart>(Settings.Json)!));
        }
        return result.DistinctBy(item=>item.Id).Take(4).ToArray();
    }

    internal async Task<Guid> ReserveModelUsage(ArchiveModel model,int input,int output)
    {
        await using var session=await Open(Human);
        await session.Exec("SELECT pg_advisory_xact_lock(hashtextextended($1,31291))",model.Id.ToString());
        var totals=(await session.Rows("""
            SELECT jsonb_build_object(
                'dayTokens',coalesce(sum(input_tokens::bigint+output_tokens) FILTER(WHERE started_at>=date_trunc('day',now() AT TIME ZONE 'UTC') AT TIME ZONE 'UTC'),0),
                'monthTokens',coalesce(sum(input_tokens::bigint+output_tokens),0),
                'dayUsd',coalesce(sum(usd) FILTER(WHERE started_at>=date_trunc('day',now() AT TIME ZONE 'UTC') AT TIME ZONE 'UTC'),0),
                'monthUsd',coalesce(sum(usd),0)
            ) FROM archive.model_usage
            WHERE model_id=$1 AND started_at>=date_trunc('month',now() AT TIME ZONE 'UTC') AT TIME ZONE 'UTC'
            """,model.Id))[0];
        var cost=model.Cost(input,output);
        if (totals.GetProperty("dayTokens").GetInt64()+input+output>model.DayTokens ||
            totals.GetProperty("monthTokens").GetInt64()+input+output>model.MonthTokens ||
            model.DayUsd is decimal day && totals.GetProperty("dayUsd").GetDecimal()+(cost ?? 0)>day ||
            model.MonthUsd is decimal month && totals.GetProperty("monthUsd").GetDecimal()+(cost ?? 0)>month)
            throw new InvalidOperationException("Достигнут лимит модели для этого запроса.");
        var id=Guid.NewGuid();
        await session.Exec("INSERT INTO archive.model_usage(id,model_id,input_tokens,output_tokens,usd) VALUES($1,$2,$3,$4,$5)",id,model.Id,input,output,cost);
        await session.Commit();
        return id;
    }

    internal async Task FinishModelUsage(Guid id,ArchiveModel model,int input,int output)
    {
        await using var session=await Open(Human);
        await session.Exec("UPDATE archive.model_usage SET input_tokens=$2,output_tokens=$3,usd=$4,estimated=false WHERE id=$1",
            id,input,output,model.Cost(input,output));
        await session.Commit();
    }

    internal async Task<JsonElement[]> ModelUsage()
    {
        await using var session=await Open(Human);
        return await session.Rows("""
            SELECT jsonb_build_object('id',model_id,'inputTokens',sum(input_tokens::bigint),'outputTokens',sum(output_tokens::bigint),
                'estimated',bool_or(estimated),'usd',CASE WHEN count(usd)=count(*) THEN sum(usd) END)
            FROM archive.model_usage
            WHERE started_at>=date_trunc('month',now() AT TIME ZONE 'UTC') AT TIME ZONE 'UTC'
            GROUP BY model_id
            """);
    }

    internal async Task<JsonElement[]> ModelThread(Guid thread,Guid model)
    {
        await using var session=await Open(Human);
        var found=await session.Scalar<bool>("SELECT EXISTS(SELECT 1 FROM archive.model_threads WHERE id=$1 AND model_id=$2)",thread,model);
        if (!found) throw new KeyNotFoundException();
        return await session.Rows("""
            SELECT jsonb_build_object('role',m.role,'text',left(coalesce(e.text,m.text),2500))
            FROM archive.messages m JOIN archive.chats c ON c.id=m.chat_id AND NOT c.hidden AND c.archived_at IS NULL
            LEFT JOIN LATERAL (SELECT text FROM archive.message_edits WHERE message_id=m.id ORDER BY version DESC LIMIT 1) e ON true
            WHERE m.chat_id=$1 AND m.role='user' ORDER BY m.position DESC LIMIT 1
            """,Ids.Stable("chat","Alexish Archive","model-search",thread.ToString()));
    }

    internal async Task<(Guid Thread,Guid Chat)> SaveModelSearch(ArchiveModel model, Guid? thread, string text, string answer, ModelEvidence[] sources)
    {
        var id=thread ?? Guid.NewGuid();
        await using (var session=await Open(Human))
        {
            await session.Exec("INSERT INTO archive.model_threads(id,model_id) VALUES($1,$2) ON CONFLICT DO NOTHING",id,model.Id);
            await session.Commit();
        }
        var turn=Guid.NewGuid().ToString();
        var chat=await Ingest(Human,Ids.Stable("collection","Локальные"),new IncomingChat(
            "Alexish Archive","model-search",id.ToString(),text[..Math.Min(text.Length,110)],null,model.Name,
            [
                new(turn+":request","user",text),
                new(turn+":answer","assistant",answer,JsonSerializer.SerializeToElement(new { archiveSources=sources.Select(item=>new{item.Id,item.Entity,item.Name}) }))
            ]),modelAccess:false);
        return (id,chat);
    }
}
