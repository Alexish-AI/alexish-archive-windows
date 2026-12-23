using System.Text.Json;

namespace Alexish.Archive;

public sealed record ModelJobStart(Guid ModelId,string Task,bool Confirmed=false,string? ReviewStamp=null);
public sealed record ModelJobChange(string Action);
internal sealed record ModelPart(int Position,Guid Id,string Entity,string? Name,string? Source,string? Text, Guid? ChatId,
    DateTimeOffset? Added,string? Mime=null,long? Size=null);
internal sealed record ModelJob(Guid Id,Guid ModelId,string Task,string State,int Progress,int Total,string? ReviewStamp,Guid? ScheduleId=null);
internal sealed record ModelFinding(string Name,string Description,ModelEvidence[] Items,string? Category=null);

public sealed partial class ArchiveStore
{
    // Re-evaluate the exact revision and current allowlists before presenting each part.
    // Saved queue rows contain only identifiers. Manual edits remain independent.
    private const int ModelPartLength=680;
    private static string ModelPartCandidates => $"""
        SELECT a.entity,a.id,coalesce(a.record_id,a.id) AS record_id,a.version,coalesce(d.part,-1) AS part,offsets.slice
        FROM allowed a
        LEFT JOIN archive.search_chunks d ON d.kind=a.document_kind AND d.record_id=a.record_id AND d.version=a.version
        CROSS JOIN LATERAL generate_series(0,greatest(0,(least(length(d.content),6500)-1)/{ModelPartLength})) offsets(slice)
        WHERE NOT EXISTS (
            SELECT 1 FROM archive.model_processed p
            WHERE p.model_id=$4 AND p.task=$5 AND p.entity=a.entity AND p.object_id=a.id
                AND p.record_id=coalesce(a.record_id,a.id) AND p.version=a.version AND p.part=coalesce(d.part,-1) AND p.slice=offsets.slice
        )
        AND ($5<>'classify' OR NOT EXISTS(SELECT 1 FROM archive.memory_categories category WHERE category.record_id=a.id))
        """;

    private static string ModelImageCandidates => $"""
        SELECT 'file' AS entity,f.id,f.id AS record_id,0 AS version,-1 AS part,0 AS slice
        FROM archive.attachments f JOIN archive.messages m ON m.id=f.message_id JOIN archive.chats c ON c.id=m.chat_id
        WHERE {ModelImageScope} AND NOT EXISTS (
            SELECT 1 FROM archive.model_processed p
            WHERE p.model_id=$4 AND p.task=$5 AND p.entity='file' AND p.object_id=f.id
                AND p.record_id=f.id AND p.version=0 AND p.part=-1 AND p.slice=0)
        """;

    private static string JobCandidates(string task) => task switch
    {
        ChatClassificationTask=>ChatClassificationCandidates,
        "vision"=>ModelImageCandidates,
        _=>ModelPartCandidates
    };

    private const string WantedJobParts = """
        wanted AS MATERIALIZED (
            SELECT p.* FROM archive.model_job_parts p JOIN archive.model_jobs j ON j.id=p.job_id
            WHERE p.job_id=$4 AND j.state='running' AND p.position>j.processed AND (j.schedule_id IS NULL OR EXISTS(
                SELECT 1 FROM archive.model_schedules schedule WHERE schedule.id=j.schedule_id AND schedule.enabled
                    AND schedule.review_stamp=j.review_stamp))
            ORDER BY p.position LIMIT $5
        )
        """;

    internal async Task<long> ModelJobCount(ArchiveModel model,string task)
    {
        await using var session=await Open(Human);
        return await session.Scalar<long>($"""
            WITH {ModelReadable} SELECT count(*) FROM ({JobCandidates(task)}) parts
            """,model.Collections,model.Sources,model.Types,model.Id,task);
    }

    internal async Task<Guid> QueueModelJob(ArchiveModel model,string task)
    {
        await using var session=await Open(Human);
        var id=await QueueModelJob(session,model,task);
        await session.Commit();
        return id??throw new InvalidOperationException("Для модели уже есть незавершённая задача этого типа.");
    }

    private static async Task<Guid?> QueueModelJob(Session session,ArchiveModel model,string task,Guid? schedule=null)
    {
        var id=Guid.NewGuid();
        await session.Exec("SELECT pg_advisory_xact_lock(hashtextextended($1,18204))",model.Id.ToString());
        if (await session.Scalar<bool>("SELECT EXISTS(SELECT 1 FROM archive.model_jobs WHERE model_id=$1 AND task=$2 AND state IN ('queued','running','paused','failed'))",model.Id,task))
            return null;
        await session.Exec("INSERT INTO archive.model_jobs(id,model_id,task,state,total,review_stamp,schedule_id) VALUES($1,$2,$3,'queued',0,$4,$5::uuid)",
            id,model.Id,task,model.ReviewStamp,schedule);
        var total=await session.Scalar<int>($"""
            WITH {ModelReadable}, candidates AS ({JobCandidates(task)}), saved AS (
                INSERT INTO archive.model_job_parts(job_id,position,entity,object_id,record_id,version,part,slice)
                SELECT $6,row_number() OVER (ORDER BY entity,id,record_id,version,part,slice)::int,entity,id,record_id,version,part,slice
                FROM candidates RETURNING 1
            ) SELECT count(*)::int FROM saved
            """,model.Collections,model.Sources,model.Types,model.Id,task,id);
        await session.Exec("UPDATE archive.model_jobs SET total=$2,state=CASE WHEN $2=0 THEN 'complete' ELSE state END WHERE id=$1",id,total);
        return id;
    }

    internal async Task<JsonElement[]> ModelJobs()
    {
        await using var session=await Open(Human);
        return await session.Rows("""
            SELECT jsonb_build_object('id',id,'modelId',model_id,'task',task,'state',state,
                'total',total,'processed',processed,'changed',changed_at,'created',created_at,'error',error,'scheduled',schedule_id IS NOT NULL,
                'partsPerMinute',CASE WHEN state='running' AND active_seconds>0 AND timed_parts>0 THEN timed_parts*60.0/active_seconds END,
                'secondsRemaining',CASE WHEN state='running' AND active_seconds>0 AND timed_parts>0 THEN (total-processed)*active_seconds/timed_parts END)
            FROM archive.model_jobs
            ORDER BY (state IN ('queued','running','paused')) DESC, created_at DESC, id DESC
            LIMIT 100
            """);
    }

    internal async Task ModelJobControl(Guid id,string action)
    {
        var (state,from)=action switch
        {
            "pause"=>("paused",new[]{"queued","running"}),
            "resume"=>("queued",new[]{"paused","failed"}),
            "stop"=>("stopped",new[]{"queued","running","paused","failed"}),
            _=>throw new ArgumentException("Неизвестное действие с задачей.")
        };
        await using var session=await Open(Human);
        if(action=="resume" && await session.Scalar<bool>("""
            SELECT EXISTS(SELECT 1 FROM archive.model_jobs j JOIN archive.model_schedules s ON s.id=j.schedule_id
                WHERE j.id=$1 AND (NOT s.enabled OR s.review_stamp IS DISTINCT FROM j.review_stamp))
            """,id))throw new InvalidOperationException("Подтверди расписание с прежней областью доступа или создай новую задачу.");
        await session.Exec("""
            UPDATE archive.model_jobs SET state=$2,error=NULL,changed_at=clock_timestamp()
            WHERE id=$1 AND state=ANY($3)
            """,id,state,from);
        await session.Commit();
    }

    internal async Task PauseInterruptedModelJobs()
    {
        await using var session=await Open(Human);
        await session.Exec("""
            UPDATE archive.model_jobs SET state='paused',error='Сеанс прерван. Можно продолжить.',changed_at=clock_timestamp()
            WHERE state IN ('running','queued')
            """);
        await session.Commit();
    }

    internal async Task<ModelJob?> TakeModelJob()
    {
        await using var session=await Open(Human);
        var rows=await session.Rows("""
            WITH next AS (SELECT id FROM archive.model_jobs WHERE state='queued' ORDER BY created_at LIMIT 1 FOR UPDATE SKIP LOCKED),
            started AS (
                UPDATE archive.model_jobs SET state='running',changed_at=clock_timestamp()
                WHERE id IN (SELECT id FROM next) RETURNING *
            ) SELECT jsonb_build_object('id',id,'modelId',model_id,'task',task,'state',state,'progress',processed,'total',total,
                'reviewStamp',review_stamp,'scheduleId',schedule_id) FROM started
            """);
        await session.Commit();
        return rows.Length==0?null:rows[0].Deserialize<ModelJob>(Settings.Json);
    }

    internal async Task<ModelPart[]> ModelJobBatch(ArchiveModel model,ModelJob job,CancellationToken cancel=default)
    {
        if (job.Task==ChatClassificationTask) return await ChatClassificationBatch(model,job,cancel);
        await using var session=await Open(Human);
        var rows=await session.RowsCancelable($"""
            WITH {ModelReadable}, {WantedJobParts}
            SELECT jsonb_build_object('position',p.position,'id',p.object_id,'entity',p.entity,
                'name',left(visible.name,170),'source',left(visible.source,80),'chatId',visible.chat_id,
                'mime',f.mime,'size',f.size,
                'added',coalesce(m.source_time,r.source_time,r.received_at,m.received_at,c.created_at,f.source_time,f.received_at),
                'text',CASE WHEN visible.id IS NOT NULL AND p.part=-1 THEN ''
                    WHEN visible.id IS NOT NULL THEN substring(d.content FROM p.slice*{ModelPartLength}+1 FOR {ModelPartLength}) END)
            FROM wanted p
            LEFT JOIN allowed visible ON visible.id=p.object_id AND visible.entity=p.entity AND visible.version=p.version
                AND coalesce(visible.record_id,visible.id)=p.record_id
                AND ($6<>'classify' OR NOT EXISTS(SELECT 1 FROM archive.memory_categories category WHERE category.record_id=p.object_id))
            LEFT JOIN archive.search_chunks d ON d.kind=visible.document_kind AND d.record_id=visible.record_id AND d.version=p.version AND d.part=p.part
            LEFT JOIN archive.messages m ON visible.document_kind='message' AND m.id=p.record_id
            LEFT JOIN archive.profile_records r ON visible.entity='memory' AND r.id=p.object_id
            LEFT JOIN archive.chats c ON visible.entity='chat' AND c.id=p.object_id
            LEFT JOIN archive.attachments f ON visible.entity='file' AND f.id=p.object_id
            ORDER BY p.position
            """,cancel,model.Collections,model.Sources,model.Types,job.Id,job.Task is "classify" or "vision"?1:Math.Clamp((model.ContextCharacters-1250)/1000,1,16),job.Task);
        return rows.Select(row=>row.Deserialize<ModelPart>(Settings.Json)!).ToArray();
    }

    internal async Task<bool> FinishModelBatch(ModelJob job,ModelPart[] parts,int position,ModelFinding? finding,double seconds=0)
    {
        await using var session=await Open(Human);
        var changed=await session.Scalar<bool>("""
            WITH updated AS (
                UPDATE archive.model_jobs SET processed=$2,state=CASE WHEN total=$2 THEN 'complete' ELSE 'running' END,
                    timed_parts=timed_parts+CASE WHEN $3>0 THEN $2-processed ELSE 0 END,
                    active_seconds=active_seconds+$3,changed_at=clock_timestamp() WHERE id=$1 AND state='running' AND processed<$2 RETURNING 1
            ) SELECT EXISTS(SELECT 1 FROM updated)
            """,job.Id,position,seconds);
        if (!changed) return false;
        if (finding is not null)
            await session.Exec("""
                INSERT INTO archive.model_findings(id,job_id,position,finding) VALUES($1,$2,$3,$4::jsonb) ON CONFLICT DO NOTHING
                """,Guid.NewGuid(),job.Id,position,JsonSerializer.Serialize(finding,Settings.Json));
        await session.Exec("""
            INSERT INTO archive.model_processed(model_id,task,entity,object_id,record_id,version,part,slice)
            SELECT $2,$3,entity,object_id,record_id,version,part,slice FROM archive.model_job_parts
            WHERE job_id=$1 AND position=ANY($4) ON CONFLICT DO NOTHING
            """,job.Id,job.ModelId,job.Task,parts.Where(item=>item.Name is not null).Select(item=>item.Position).ToArray());
        await session.Commit();
        return position<job.Total;
    }

    internal async Task FailModelJob(Guid id,string reason)
    {
        await using var session=await Open(Human);
        await session.Exec("""
            UPDATE archive.model_jobs SET state='failed',error=$2,changed_at=clock_timestamp() WHERE id=$1 AND state='running'
            """,id,reason);
        await session.Commit();
    }

    internal async Task PauseForSchedule(Guid id)
    {
        await using var session=await Open(Human);
        await session.Exec("""
            UPDATE archive.model_jobs SET state='paused',error='Для задачи нужно подтвердить расписание.',changed_at=clock_timestamp()
            WHERE id=$1 AND state='running'
            """,id);
        await session.Commit();
    }

    internal async Task<JsonElement[]> ModelFindings(string task,int offset,Guid? job=null)
    {
        if (task is not ("projects" or "memory" or "classify" or "vision" or ChatClassificationTask) || offset<0)
            throw new ArgumentException("Неверный список результатов анализа.");
        await using var session=await Open(Human);
        return await session.Rows("""
            SELECT f.finding||jsonb_build_object('id',f.id,'resolved',f.resolved,'created',f.created_at)
            FROM archive.model_findings f JOIN archive.model_jobs j ON j.id=f.job_id
            WHERE j.task=$1 AND NOT f.resolved AND ($3::uuid IS NULL OR j.id=$3)
                AND ($1<>$4 OR NOT EXISTS(
                    SELECT 1 FROM archive.model_job_parts p JOIN archive.chat_categories c ON c.chat_id=p.object_id
                    WHERE p.job_id=f.job_id AND p.position=f.position))
            ORDER BY f.created_at DESC,f.id LIMIT 40 OFFSET $2
            """,task,offset,job,ChatClassificationTask);
    }

    internal async Task ResolveModelFinding(Guid id,bool apply,ArchiveModels models,CancellationToken cancel)
    {
        await using var session=await Open(Human);
        var rows=await session.Rows("""
            SELECT f.finding||jsonb_build_object('task',j.task,'modelId',j.model_id,'reviewStamp',j.review_stamp) FROM archive.model_findings f
            JOIN archive.model_jobs j ON j.id=f.job_id WHERE f.id=$1 AND NOT f.resolved FOR UPDATE OF f
            """,id);
        if (rows.Length==0) throw new KeyNotFoundException();
        if (apply)
        {
            var task=rows[0].GetProperty("task").GetString();
            if(task is not ("projects" or "classify" or ChatClassificationTask))
                throw new ArgumentException("Текст записей памяти меняется только вручную.");
            var finding=rows[0].Deserialize<ModelFinding>(Settings.Json)!;
            var model=await models.Get(rows[0].GetProperty("modelId").GetGuid());
            ModelWork.Permit(model,task);
            var scope=task=="classify"?model.MemoryOnly():model;
            if (rows[0].GetProperty("reviewStamp").GetString()!=scope.ReviewStamp)
                throw new InvalidOperationException("Область доступа модели изменилась. Выполни анализ заново.");
            if(task==ChatClassificationTask)
            {
                if(finding.Items is not [{Entity:"chat"} chat] || finding.Category is null || !ChatCategories.Contains(finding.Category))
                    throw new InvalidOperationException("Категория предложения больше недоступна.");
                if(!await ApplyChatCategory(session,chat.Id,finding.Category,scope))
                    throw new InvalidOperationException("Владелец уже выбрал категорию чата или доступ изменился.");
                await session.Exec("UPDATE archive.model_findings SET resolved=true WHERE id=$1",id);
                await session.Commit();return;
            }
            var allowed=await ModelAllowedReferences(scope,finding.Items,cancel);
            if (allowed.Length==0) throw new InvalidOperationException("Связанные записи больше недоступны модели.");
            if(task=="classify")
            {
                if(allowed is not [{Entity:"memory"} evidence] || finding.Category is null || !MemoryCategories.Contains(finding.Category))
                    throw new InvalidOperationException("Категория предложения больше недоступна.");
                var inserted=await session.Scalar<bool>("""
                    WITH added AS (INSERT INTO archive.memory_categories(record_id,category)
                    SELECT id,$2 FROM archive.profile_records WHERE id=$1 AND model_access AND archived_at IS NULL
                    ON CONFLICT(record_id) DO NOTHING RETURNING 1) SELECT EXISTS(SELECT 1 FROM added)
                    """,evidence.Id,finding.Category);
                if(!inserted)throw new InvalidOperationException("Для записи уже выбрана категория или доступ изменился.");
                await session.Exec("UPDATE archive.model_findings SET resolved=true WHERE id=$1",id);
                await session.Commit();return;
            }
            await session.Exec("SELECT pg_advisory_xact_lock(hashtextextended(lower($1 COLLATE archive.unicode),19248))",finding.Name);
            var match=await session.Rows("""
                SELECT jsonb_build_object('id',id,'archived',archived_at IS NOT NULL) FROM archive.projects
                WHERE lower(name COLLATE archive.unicode)=lower($1 COLLATE archive.unicode) ORDER BY created_at,id LIMIT 2
                """,finding.Name);
            if (match.Length>1 || match.Length==1 && match[0].GetProperty("archived").GetBoolean())
                throw new InvalidOperationException("Существующий проект с таким именем неоднозначен или в архиве.");
            var project=match.Length==1 ? match[0].GetProperty("id").GetGuid() : Guid.NewGuid();
            if (match.Length==0)
                await session.Exec("INSERT INTO archive.projects(id,name,description) VALUES($1,$2,$3)",project,finding.Name,finding.Description);
            await session.Exec("""
                INSERT INTO archive.project_links(project_id,chat_id,file_id,memory_id,included)
                SELECT $1,c.id,f.id,r.id,true FROM unnest($2::text[],$3::uuid[]) i(entity,id)
                LEFT JOIN archive.chats c ON i.entity='chat' AND c.id=i.id AND NOT c.hidden AND c.model_access
                LEFT JOIN archive.attachments f ON i.entity='file' AND f.id=i.id AND f.archived_at IS NULL
                    AND EXISTS (SELECT 1 FROM archive.messages m JOIN archive.chats parent ON parent.id=m.chat_id
                        WHERE m.id=f.message_id AND NOT parent.hidden AND parent.model_access)
                LEFT JOIN archive.profile_records r ON i.entity='memory' AND r.id=i.id AND r.archived_at IS NULL AND r.model_access
                    AND (r.origin_chat_id IS NULL OR EXISTS (SELECT 1 FROM archive.chats parent WHERE parent.id=r.origin_chat_id AND NOT parent.hidden AND parent.model_access))
                WHERE coalesce(c.id,f.id,r.id) IS NOT NULL
                ON CONFLICT(project_id,entity,object_id) DO NOTHING
                """,project,allowed.Select(item=>item.Entity).ToArray(),allowed.Select(item=>item.Id).ToArray());
        }
        await session.Exec("UPDATE archive.model_findings SET resolved=true WHERE id=$1",id);
        await session.Commit();
    }
}
