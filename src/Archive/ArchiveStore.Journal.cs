using System.Text.Json;

namespace Alexish.Archive;

internal sealed record ImportOutcome(string State,int Added,int Updated,int Conflicts,int Uncertain,string? Notice,string? Error);
internal sealed record ModelJobOutcome(Guid Id,string State,string? Error,int Processed,int Total,string Task);

public sealed partial class ArchiveStore
{
    internal static Task AppendHealthEventAsync(Session session,HealthEvent value)
        =>session.Exec("INSERT INTO archive.audit(action,payload) VALUES($1,$2::jsonb)","health:"+value.Key,
            JsonSerializer.Serialize(new{severity=value.Severity,text=value.Text,key=value.Key,cause=value.Cause,
                action=value.Action,route=value.Route,@event=value.Event,eventKind=value.Event,count=value.Count,time=value.Time}));

    public async Task AppendJournal(HealthEvent value)
    {
        await using var s=await Open(Human);
        await AppendHealthEventAsync(s,value);
        await s.Commit();
    }

    public Task AppendJournal(string key,string severity,string text)
    {
        var described=Health.Describe(key,text,severity);
        return AppendJournal(new HealthEvent(key,severity,text,described.Cause,described.Action,described.Route,
            "raised",1,DateTimeOffset.UtcNow));
    }

    public async Task<JsonElement[]> Journal(string? filter,int offset=0,int limit=100)
    {
        filter=string.IsNullOrWhiteSpace(filter)?"all":filter;
        if(filter is not ("all" or "important" or "critical" or "errors" or "imports" or "conflicts" or "health" or "actions"))
            throw new ArgumentException("Неизвестный фильтр журнала.");
        if(offset<0||limit<1||limit>500)throw new ArgumentException("Неверная страница журнала.");
        await using var s=await Open(Human);
        return await s.Rows("""
            WITH entries AS (
                SELECT 'import'::text AS kind,'import:'||i.id::text AS id,i.updated_at AS time,
                    CASE WHEN i.error IS NOT NULL OR i.state IN ('failed','error') THEN 'red'
                         WHEN i.state='partial' OR coalesce((i.progress->>'Conflicts')::int,0)>0 THEN 'yellow'
                         ELSE 'info' END AS severity,
                    i.source||' · '||i.account||' · '||f.name AS title,i.error AS detail,
                    NULL::uuid AS target,
                    jsonb_build_object('id',i.id,'state',i.state,'error',i.error,
                        'automatic',(i.discovery IS NOT NULL AND NOT coalesce((i.discovery::jsonb->>'Manual')::boolean,false)),
                        'progress',(i.progress-'MissingRefs')) AS data,
                    CASE WHEN i.error IS NOT NULL OR i.state IN ('failed','error') THEN 'Импорт не завершён или требует проверки'
                         WHEN i.state='partial' OR coalesce((i.progress->>'Conflicts')::int,0)>0 THEN 'Импорт содержит конфликты или неполные данные'
                         ELSE NULL END AS cause,
                    CASE WHEN i.error IS NOT NULL OR i.state IN ('failed','error','partial') OR coalesce((i.progress->>'Conflicts')::int,0)>0
                         THEN 'Открой исходные выгрузки и проверь задание' ELSE NULL END AS action,
                    CASE WHEN i.error IS NOT NULL OR i.state IN ('failed','error','partial') OR coalesce((i.progress->>'Conflicts')::int,0)>0
                         THEN 'imports' ELSE NULL END AS route,
                    1::int AS count,NULL::text AS eventKind
                FROM archive.import_runs i JOIN archive.source_files f ON f.id=i.source_file
                UNION ALL
                SELECT 'conflict','conflict:'||c.id::text,c.created_at,'yellow',
                    c.entity||' · '||c.reason,NULL,c.object_id,
                    jsonb_build_object('id',c.id,'entity',c.entity,'reason',c.reason),
                    'Есть неразрешённое сравнение версий','Открой конфликт и выбери версию или объединение','conflicts',
                    1::int,NULL::text
                FROM archive.import_conflicts c WHERE c.resolution IS NULL
                UNION ALL
                SELECT 'health','audit:'||a.id::text,a.created_at,coalesce(a.payload->>'severity','info'),
                    coalesce(nullif(a.payload->>'text',''),substring(a.action FROM 8)),NULL,NULL,
                    jsonb_build_object('key',substring(a.action FROM 8),
                        'count',coalesce((a.payload->>'count')::int,1),
                        'eventKind',coalesce(a.payload->>'eventKind',a.payload->>'event','raised')),
                    a.payload->>'cause',a.payload->>'action',a.payload->>'route',
                    coalesce((a.payload->>'count')::int,1),
                    coalesce(a.payload->>'eventKind',a.payload->>'event','raised')
                FROM archive.audit a WHERE a.action LIKE 'health:%'
                UNION ALL
                SELECT 'action','audit:'||a.id::text,a.created_at,'info',a.action,NULL,a.target,
                    jsonb_build_object('action',a.action),NULL,NULL,NULL,
                    1::int,NULL::text
                   FROM archive.audit a WHERE a.action NOT LIKE 'health:%' AND a.action <> 'memory-merge-preserve'
            )
            SELECT jsonb_build_object('id',id,'kind',kind,'time',time,'severity',severity,
                'title',title,'detail',detail,'target',target,'data',data,
                'cause',cause,'action',action,'route',route,'count',count,'eventKind',eventKind)
            FROM entries
            WHERE ($1='all'
                OR ($1 IN ('important','errors') AND severity IN ('red','yellow'))
                OR ($1='critical' AND severity='red')
                OR ($1='imports' AND kind='import')
                OR ($1='conflicts' AND kind='conflict')
                OR ($1='health' AND kind='health')
                OR ($1='actions' AND kind='action'))
            ORDER BY time DESC,id
            LIMIT $2 OFFSET $3
            """,filter,limit,offset);
    }

    // One row for the just-finished job; never reads the whole import history.
    internal async Task<ImportOutcome?> ImportOutcome(Guid id)
    {
        await using var s=await Open(Human);
        var rows=await s.Rows("""
            SELECT jsonb_build_object('state',i.state,
                'added',coalesce((i.progress->>'Added')::int,0),
                'updated',coalesce((i.progress->>'Updated')::int,0),
                'conflicts',coalesce((i.progress->>'Conflicts')::int,0),
                'uncertain',coalesce((i.progress->>'Uncertain')::int,0),
                'notice',i.progress->>'Notice','error',i.error)
            FROM archive.import_runs i WHERE i.id=$1
            """,id);
        return rows.Length==0?null:rows[0].Deserialize<ImportOutcome>(Settings.Json);
    }

    // Confirmed final state of one LLM job; used before resolving/announcing it.
    internal async Task<ModelJobOutcome?> ModelJobOutcome(Guid id)
    {
        await using var s=await Open(Human);
        var rows=await s.Rows("""
            SELECT jsonb_build_object('id',id,'state',state,'error',error,'processed',processed,
                'total',total,'task',task)
            FROM archive.model_jobs WHERE id=$1
            """,id);
        return rows.Length==0?null:rows[0].Deserialize<ModelJobOutcome>(Settings.Json);
    }

    // Rebuild only derived search fragments from the original/current text columns.
    // All writes stay inside the caller's transaction: cancellation leaves the old index.
    internal async Task<long> ReindexSearch(CancellationToken cancel,Action<long,long>? progress=null)
    {
        await using var s=await Open(Human);
        // Serialize all source writers with the rebuild. The lock allows
        // concurrent reads but blocks imports, event-version appends and
        // trigger writes until this transaction commits or rolls back, so the
        // snapshot counted below cannot change between OFFSET pages.
        await s.Exec("SELECT archive.lock_search_sources()");
        var total=await s.Scalar<long>("""
            SELECT (SELECT count(*) FROM archive.messages)+(SELECT count(*) FROM archive.message_edits)+
                   (SELECT count(*) FROM archive.events)+(SELECT count(*) FROM archive.event_versions)+(SELECT count(*) FROM archive.profile_records)+
                   (SELECT count(*) FROM archive.profile_edits)
            """);
        cancel.ThrowIfCancellationRequested();
        var deleted=await s.RowsCancelable("""
            WITH deleted AS (DELETE FROM archive.search_chunks RETURNING 1)
            SELECT jsonb_build_array(count(*))::text FROM deleted
            """,cancel);
        cancel.ThrowIfCancellationRequested();
        // Called only after the real DELETE started and completed. A callback
        // cancelling here (or any later page) rolls the whole transaction back.
        progress?.Invoke(0,total);
        long done=0;
        async Task Index(string sourceSql,int limit=500)
        {
            for(var offset=0;;offset+=limit)
            {
                cancel.ThrowIfCancellationRequested();
                var rows=await s.RowsCancelable($"""
                    WITH source AS MATERIALIZED ({sourceSql} ORDER BY 1,2,3 LIMIT $1 OFFSET $2),
                    indexed AS (SELECT archive.index_text(kind,id,version,text) FROM source)
                    SELECT jsonb_build_array(count(*))::text FROM indexed
                    """,cancel,limit,offset);
                var count=rows.Length==0?0:rows[0][0].GetInt64();
                if(count==0)break;
                done+=count;
                progress?.Invoke(done,total);
                if(count<limit)break;
            }
        }
        await Index("SELECT 'message'::text AS kind,m.id,0 AS version,m.text FROM archive.messages m");
        await Index("SELECT 'message'::text AS kind,e.message_id AS id,e.version,e.text FROM archive.message_edits e");
        await Index("SELECT 'event'::text AS kind,e.id,0 AS version,archive.searchable_text(e.payload) AS text FROM archive.events e");
        await Index("SELECT 'event'::text AS kind,v.event_id AS id,v.version,archive.searchable_text(v.payload) AS text FROM archive.event_versions v");
        await Index("SELECT 'profile'::text AS kind,r.id,0 AS version,r.text FROM archive.profile_records r");
        await Index("SELECT 'profile'::text AS kind,e.record_id AS id,e.version,e.text FROM archive.profile_edits e");
        cancel.ThrowIfCancellationRequested();
        await s.Commit();
        return done;
    }
}

// Health persistence lives in the human/owner connection only. Every outbox
// item is one transaction: active snapshot change + append-only journal event.
internal sealed class ArchiveHealthBackend(ArchiveStore store):IHealthBackend
{
    public async Task<StoredHealthProblem[]> LoadProblemsAsync(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        await using var session=await store.Open(ArchiveStore.Human);
        var rows=await session.RowsCancelable("""
            SELECT jsonb_build_object('key',key,'severity',severity,'text',text,'cause',cause,
                'action',action,'route',route,'firstSeen',first_seen,'lastSeen',last_seen,'count',count)
            FROM archive.active_health_problems ORDER BY key
            """,cancel);
        return rows.Select(row=>row.Deserialize<StoredHealthProblem>(Settings.Json)!).ToArray();
    }

    public async Task ApplyAsync(HealthPersist change,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        await using var session=await store.Open(ArchiveStore.Human);
        if(change.Upsert is { } problem)
            await session.Exec("""
                INSERT INTO archive.active_health_problems(key,severity,text,cause,action,route,first_seen,last_seen,count)
                VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9)
                ON CONFLICT(key) DO UPDATE SET severity=excluded.severity,text=excluded.text,cause=excluded.cause,
                    action=excluded.action,route=excluded.route,first_seen=excluded.first_seen,
                    last_seen=excluded.last_seen,count=excluded.count
                """,problem.Key,problem.Severity,problem.Text,problem.Cause,problem.Action,problem.Route,
                problem.FirstSeen.ToUniversalTime(),problem.LastSeen.ToUniversalTime(),problem.Count);
        if(change.Remove is { } key)
            await session.Exec("DELETE FROM archive.active_health_problems WHERE key=$1",key);
        if(change.Event is { } value)
            await ArchiveStore.AppendHealthEventAsync(session,value);
        cancel.ThrowIfCancellationRequested();
        await session.Commit();
    }
}
