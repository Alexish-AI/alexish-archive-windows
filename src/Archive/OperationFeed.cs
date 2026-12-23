using System.Text.Json;

namespace Alexish.Archive;

// Projects persistent background work (import queue, folder scan, model queue,
// storage hand-off) into the same OperationView contract as in-process tasks.
internal sealed class OperationFeed(ArchiveStore store,WorkspaceOperations operations,ExportWatch? watch,StorageLocation storage)
{
    private static long Long(JsonElement value,string name)
    {
        if(value.ValueKind!=JsonValueKind.Object||!value.TryGetProperty(name,out var field))return 0;
        return field.ValueKind==JsonValueKind.Number&&field.TryGetInt64(out var number)?number:0;
    }
    private static double? Number(JsonElement value,string name)
    {
        if(value.ValueKind!=JsonValueKind.Object||!value.TryGetProperty(name,out var field)||field.ValueKind!=JsonValueKind.Number||
           !field.TryGetDouble(out var number))return null;
        return number;
    }
    private static string? Text(JsonElement value,string name)
        =>value.ValueKind==JsonValueKind.Object&&value.TryGetProperty(name,out var field)&&field.ValueKind==JsonValueKind.String
            ?field.GetString():null;
    private static DateTimeOffset? Time(JsonElement value,string name)
        =>value.ValueKind==JsonValueKind.Object&&value.TryGetProperty(name,out var field)&&field.ValueKind==JsonValueKind.String&&
          field.TryGetDateTimeOffset(out var stamp)?stamp:null;

    private static (long Done,long Total,string Unit,double? Percent,double? Rate,double? Remaining) Measure(long done,long total,string unit,double? rate=null)
    {
        done=Math.Max(0,done);total=Math.Max(0,total);
        var percent=total>0?Math.Clamp(100d*done/total,0,100):(double?)null;
        double? remaining=rate is >0&&total>done?(total-done)/rate.Value:null;
        return (done,total,unit,percent,rate,remaining);
    }

    // Kept as small pure projections so each persistent source is covered by a
    // synthetic check without needing a multi-gigabyte live scan or model call.
    internal static OperationView? WatchView(JsonElement state,DateTimeOffset now)
    {
        if(state.ValueKind!=JsonValueKind.Object||!state.TryGetProperty("running",out var running)||running.ValueKind!=JsonValueKind.True)
            return null;
        var started=Time(state,"startedAt");
        var done=Long(state,"filesDone");var total=Long(state,"filesTotal");
        var elapsed=started is { } since?Math.Max(0,(now-since).TotalSeconds):(double?)null;
        double? rate=done>0&&elapsed is >0.5?done/elapsed.Value:null;
        var (d,t,unit,percent,perSecond,remaining)=Measure(done,total,"files",rate);
        var eta=remaining is >0?remaining:null;
        return new OperationView("watch:scan","scan","Проверка папок импорта",null,
            Text(state,"checking") is null?"scanning":"checking","running",d,t,unit,percent,rate,elapsed,eta,
            eta is >0?now.AddSeconds(eta.Value):null,started,null,true,new OperationCancel("POST","/import-watch/stop"),null);
    }

    internal static OperationView? ImportView(JsonElement job,DateTimeOffset now)
    {
        var state=Text(job,"state");
        if(state is not ("queued" or "running" or "handling"))return null;
        var id=Text(job,"id")??throw new InvalidDataException();
        var progress=job.TryGetProperty("progress",out var value)?value:default;
        var phase=Text(progress,"Phase")??(state=="queued"?"queued":"preparing");
        // Byte counters describe real input consumption only during checksum,
        // archive preflight and record parsing. During "saving"/"handling" the
        // importer reports the whole input as processed before files are handled.
        var measuredPhase=state=="running"&&(phase is "checksum" or "checking" or "records");
        long done=0,total=0;double? rate=null;double? eta=null;
        if(measuredPhase)
        {
            done=Long(progress,"ProcessedBytes");total=Long(progress,"InputBytes");
            var speed=Number(progress,"BytesPerSecond");speed=speed is >0?speed:null;
            var measured=Measure(done,total,"bytes",speed);
            rate=measured.Rate;
            var serverEta=Number(progress,"SecondsRemaining");
            eta=serverEta is >0?serverEta:measured.Remaining;
        }
        var (d,t,unit,percent,perSecond,remaining)=Measure(done,total,"bytes",rate);
        if(!measuredPhase||state!="running"){rate=null;eta=null;perSecond=null;}
        var created=Time(job,"created_at");
        var elapsed=created is { } at?Math.Max(0,(now-at).TotalSeconds):(double?)null;
        var cancelable=state is "queued" or "running";
        var source=Text(job,"source")??"";
        var account=Text(job,"account")??"";
        return new OperationView(id,"import","Импорт выгрузки",string.IsNullOrEmpty(account)?source:source+" · "+account,phase,
            state=="handling"?"running":state,d,t,unit,percent,rate,elapsed,eta,
            eta is >0?now.AddSeconds(eta.Value):null,created,null,cancelable,
            cancelable?new OperationCancel("POST","/imports/"+id+"/cancel"):null,Text(job,"error"));
    }

    internal static OperationView? LlmView(JsonElement job,DateTimeOffset now)
    {
        var state=Text(job,"state");
        if(state is not ("queued" or "running" or "paused"))return null;
        var id=Text(job,"id")??throw new InvalidDataException();
        var done=Long(job,"processed");var total=Long(job,"total");
        // The server measures partsPerMinute and secondsRemaining over active
        // processing time. For paused/queued jobs those historical values are
        // stale, so speed and ETA must stay unknown rather than extrapolate.
        double? rate=null,eta=null;
        if(state=="running")
        {
            var parts=Number(job,"partsPerMinute");rate=parts is >0?parts/60:null;
            var serverEta=Number(job,"secondsRemaining");eta=serverEta is >0?serverEta:null;
        }
        var (d,t,unit,percent,perSecond,remaining)=Measure(done,total,"items",rate);
        if(state!="running"){rate=null;eta=null;}
        var created=Time(job,"created");
        var elapsed=created is { } at?Math.Max(0,(now-at).TotalSeconds):(double?)null;
        return new OperationView(id,"llm","Задача LLM",Text(job,"task"),state=="running"?"processing":state,state,
            d,t,unit,percent,perSecond,elapsed,eta,eta is >0?now.AddSeconds(eta.Value):null,created,null,true,
            new OperationCancel("PUT","/workspace/llm/jobs/"+id,new{action="stop"}),Text(job,"error"));
    }

    public async Task<object> Snapshot(CancellationToken cancel=default)
    {
        var (running,recent)=operations.Snapshot();
        var active=new List<OperationView>(running);
        if(storage.Pending is { } move)
            active.Add(move.Progress.Snapshot() with {Id=move.Id.ToString()});
        if(storage.Pending is null)
        {
            var now=DateTimeOffset.UtcNow;
            try
            {
                if(watch is { } folder && WatchView(JsonSerializer.SerializeToElement(folder.State()),now) is { } watchOperation)
                    active.Add(watchOperation);
            }
            catch(Exception error) when(error is InvalidOperationException or ObjectDisposedException or IOException) { }
            await AppendPersistent(active,now,cancel,()=>store.ActiveImports(),()=>store.ModelJobs());
        }
        return new {active=active.OrderBy(item=>item.StartedAt??DateTimeOffset.MaxValue).ToArray(),recent,serverTime=DateTimeOffset.UtcNow};
    }

    // Each persistent source is read independently: an unavailable import
    // query must not hide LLM jobs (and vice versa). During storage hand-off
    // PostgreSQL may be between shutdown and restart; the in-memory operations
    // and the move snapshot remain usable.
    internal static async Task AppendPersistent(List<OperationView> active,DateTimeOffset now,CancellationToken cancel,
        Func<Task<JsonElement[]>> loadImports,Func<Task<JsonElement[]>> loadModelJobs)
    {
        try
        {
            foreach(var job in await loadImports())
            {
                cancel.ThrowIfCancellationRequested();
                if(ImportView(job,now) is { } importOperation)active.Add(importOperation);
            }
        }
        catch(Exception error) when(error is Npgsql.NpgsqlException or InvalidOperationException or ObjectDisposedException or IOException) { }
        try
        {
            foreach(var job in await loadModelJobs())
            {
                cancel.ThrowIfCancellationRequested();
                if(LlmView(job,now) is { } llmOperation)active.Add(llmOperation);
            }
        }
        catch(Exception error) when(error is Npgsql.NpgsqlException or InvalidOperationException or ObjectDisposedException or IOException) { }
    }
}
