using System.Text.Json;

namespace Alexish.Archive;

internal sealed record ModelScheduleEdit(Guid ModelId,string Task,int IntervalMinutes,int MinimumParts,bool Confirmed,string? ReviewStamp);
internal sealed record ModelSchedule(Guid Id,Guid ModelId,string Task,string ReviewStamp,int MinimumParts);

public sealed partial class ArchiveStore
{
    internal async Task<JsonElement[]> ModelSchedules()
    {
        await using var db=await Open(Human);
        return await db.Rows("""
            SELECT jsonb_build_object('id',id,'modelId',model_id,'task',task,'enabled',enabled,
                'intervalMinutes',interval_minutes,'minimumParts',minimum_parts,'nextAt',next_at,'lastAt',last_at,
                'lastJob',last_job,'status',status) FROM archive.model_schedules ORDER BY next_at,id
            """);
    }

    internal async Task<Guid> SaveModelSchedule(ArchiveModel scope,ModelScheduleEdit edit)
    {
        await using var db=await Open(Human);
        var id=await db.Scalar<Guid>("""
            INSERT INTO archive.model_schedules(id,model_id,task,review_stamp,interval_minutes,minimum_parts,next_at)
            VALUES($1,$2,$3,$4,$5,$6,clock_timestamp()+make_interval(mins=>$5))
            ON CONFLICT(model_id,task) DO UPDATE SET review_stamp=excluded.review_stamp,enabled=true,
                interval_minutes=excluded.interval_minutes,minimum_parts=excluded.minimum_parts,next_at=excluded.next_at,status='waiting'
            RETURNING id
            """,Guid.NewGuid(),scope.Id,edit.Task,scope.ReviewStamp,edit.IntervalMinutes,edit.MinimumParts);
        await db.Commit();return id;
    }

    internal async Task<Guid[]> DisableModelSchedule(Guid id)
    {
        await using var db=await Open(Human);
        await db.Exec("UPDATE archive.model_schedules SET enabled=false,status='waiting' WHERE id=$1",id);
        var paused=await db.Rows("""
            WITH changed AS (
                UPDATE archive.model_jobs SET state='paused',error='Расписание выключено.',changed_at=clock_timestamp()
                WHERE schedule_id=$1 AND state IN ('queued','running') RETURNING id
            ) SELECT to_jsonb(id) FROM changed
            """,id);
        await db.Commit();
        return paused.Select(row=>row.GetGuid()).ToArray();
    }

    internal async Task<ModelSchedule[]> DueModelSchedules()
    {
        await using var db=await Open(Human);
        var rows=await db.Rows("""
            SELECT jsonb_build_object('id',id,'modelId',model_id,'task',task,'reviewStamp',review_stamp,'minimumParts',minimum_parts)
            FROM archive.model_schedules WHERE enabled AND next_at<=clock_timestamp() ORDER BY next_at LIMIT 12
            """);
        return rows.Select(row=>row.Deserialize<ModelSchedule>(Settings.Json)!).ToArray();
    }

    internal async Task HoldModelSchedule(Guid id)
    {
        await using var db=await Open(Human);
        await db.Exec("""
            UPDATE archive.model_schedules SET status='error',next_at=clock_timestamp()+make_interval(mins=>interval_minutes)
            WHERE id=$1 AND enabled AND next_at<=clock_timestamp()
            """,id);
        await db.Commit();
    }

    internal async Task RunModelSchedule(ModelSchedule schedule,ArchiveModel? scope)
    {
        await using var db=await Open(Human);
        var due=await db.Scalar<int>("""
            SELECT coalesce((SELECT interval_minutes FROM archive.model_schedules WHERE id=$1 AND enabled AND review_stamp=$2
                AND minimum_parts=$3 AND next_at<=clock_timestamp() FOR UPDATE SKIP LOCKED),0)
            """,schedule.Id,schedule.ReviewStamp,schedule.MinimumParts);
        if(due==0)return;
        var valid=scope?.ReviewStamp==schedule.ReviewStamp;
        var status="review";
        Guid? job=null;
        if(valid && scope is not null)
        {
            var count=await db.Scalar<long>($"""
                WITH {ModelReadable} SELECT count(*) FROM (SELECT 1 FROM ({JobCandidates(schedule.Task)}) candidates LIMIT $6) bounded
                """,scope.Collections,scope.Sources,scope.Types,scope.Id,schedule.Task,schedule.MinimumParts);
            if(count<schedule.MinimumParts)status="no_data";
            else
            {
                job=await QueueModelJob(db,scope,schedule.Task,schedule.Id);
                status=job is null?"busy":"queued";
            }
        }
        await db.Exec("""
            UPDATE archive.model_schedules SET last_at=clock_timestamp(),next_at=clock_timestamp()+make_interval(mins=>$2),
                status=$3,enabled=$4,last_job=coalesce($5::uuid,last_job) WHERE id=$1
            """,schedule.Id,due,status,valid,job);
        await db.Commit();
    }

    internal async Task<bool> ModelScheduleAllows(Guid schedule,string? stamp)
    {
        await using var db=await Open(Human);
        return await db.Scalar<bool>("SELECT EXISTS(SELECT 1 FROM archive.model_schedules WHERE id=$1 AND enabled AND review_stamp=$2)",schedule,stamp);
    }
}
