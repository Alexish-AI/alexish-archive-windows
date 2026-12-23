using System.Text.Json;
using Alexish.Archive;

internal static class OperationChecks
{
    private static void Check(bool value,string name)
    {
        if(!value)throw new Exception("FAILED: "+name);
        Console.WriteLine("PASS "+name);
    }

    internal static async Task Run()
    {
        // Shared operation shape: measurable progress is shown only while the
        // measurement is current; unknown totals stay indeterminate.
        var center=new WorkspaceOperations();
        var gateA=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateB=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var taskA=center.Run(null,"backup",async progress=>
        {
            progress!.Report("copying",0,100);
            await Task.Delay(550);
            progress.Report("copying",25,100);
            await gateA.Task;
            return true;
        });
        var taskB=center.Run(null,"search",async progress=>
        {
            progress!.Report("search");
            await gateB.Task.WaitAsync(progress.Token);
            return true;
        });
        await Task.Delay(200);
        var both=center.Snapshot().Active;
        Check(both.Count==2&&both.Select(item=>item.Kind).Order().SequenceEqual(new[]{"backup","search"})&&both.Any(item=>item.Percent is null),
            "несколько операций одновременно видны в едином реестре, неизвестный объём не получает процент");
        var backup=both.Single(item=>item.Kind=="backup");
        await Task.Delay(450);
        var measured=JsonSerializer.SerializeToElement(center.Get(Guid.Parse(backup.Id))!);
        var snapshot=measured.Deserialize<OperationView>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Check(measured.GetProperty("kind").GetString()=="backup"&&measured.GetProperty("stage").GetString()=="copying"&&
              measured.GetProperty("done").GetInt64()==25&&measured.GetProperty("total").GetInt64()==100&&
              measured.GetProperty("percent").GetDouble()==25&&measured.GetProperty("perSecond").GetDouble()>0&&
              measured.GetProperty("secondsRemaining").GetDouble()>0&&measured.GetProperty("estimatedCompletion").ValueKind==JsonValueKind.String&&
              measured.GetProperty("elapsedSeconds").GetDouble()>0,
            "общий снимок операции содержит этап, объём, процент, скорость, прошедшее и оставшееся время и расчётное завершение");
        Check(snapshot.Total==100&&snapshot.Unit=="bytes"&&snapshot.CanCancel&&snapshot.Cancel is not null,
            "операция с безопасной отменой содержит действие отмены в общем снимке");
        // Within the freshness window repeated polls keep the same absolute
        // estimate. After no progress for longer than a second, speed and ETA
        // must disappear instead of becoming an ever-moving completion time.
        await Task.Delay(200);
        var fresh=center.Get(Guid.Parse(backup.Id))!;
        Check(fresh.Done==25&&fresh.Percent==25&&fresh.PerSecond==snapshot.PerSecond&&
              fresh.SecondsRemaining==snapshot.SecondsRemaining&&fresh.EstimatedCompletion==snapshot.EstimatedCompletion,
            "без нового продвижения в пределах окна свежести скорость и абсолютное ETA не сдвигаются");
        await Task.Delay(950);
        var stalled=center.Get(Guid.Parse(backup.Id))!;
        Check(stalled.Done==25&&stalled.Percent==25&&stalled.PerSecond is null&&
              stalled.SecondsRemaining is null&&stalled.EstimatedCompletion is null&&stalled.ElapsedSeconds>snapshot.ElapsedSeconds,
            "при остановке продвижения устаревшие скорость, оставшееся время и расчётное завершение скрыты");
        gateA.SetResult(true);
        await taskA;
        var afterA=center.Snapshot();
        Check(afterA.Active.Count==1&&afterA.Active[0].Kind=="search"&&afterA.Recent.Any(item=>item.Id==backup.Id&&item.State=="completed"),
            "успешное завершение убирает операцию из активных, а длительная остаётся в недавних");
        Check(center.Get(Guid.Parse(snapshot.Id)) is null,"завершённая операция больше не считается активной");
        var searchId=Guid.Parse(center.Snapshot().Active.Single().Id);
        Check(center.Cancel(searchId)==true,"отмена второй операции не зависит от первой");
        gateB.SetResult(true);
        try { await taskB; } catch(OperationCanceledException) { }
        var afterCancel=center.Snapshot();
        Check(afterCancel.Active.Count==0&&afterCancel.Recent.Any(item=>item.Kind=="search"&&item.State=="cancelled"),
            "отменённая операция получает состояние cancelled и удаляется из активных");
        var failedId=Guid.Empty;
        try
        {
            await center.Run<bool>(null,"integrity",progress=>{failedId=progress!.Id;throw new InvalidOperationException("synthetic");});
        }
        catch(InvalidOperationException) { }
        var failed=center.Snapshot().Recent.Single(item=>item.Id==failedId.ToString());
        Check(failed.State=="failed"&&failed.Error=="Операция не завершена."&&!failed.CanCancel,
            "ошибка операции остаётся в недавних с безопасным сообщением без текста исключения");
        var unopen=center.Track(null,"search");
        unopen.Report("search");
        unopen.MarkNonCancellable();
        Check(!unopen.Snapshot().CanCancel&&unopen.Snapshot().Cancel is null,
            "операцию, для которой отмена небезопасна, нельзя отменить через общий центр");
        unopen.Complete();

        // Health is the source of active problems. Repeats merge into one active
        // item; resolving removes it while both events stay in the journal feed.
        var events=new List<HealthEvent>();
        var legacy=new List<(string Key,string Severity,string Text)>();
        var health=new Health();
        health.OnEvent=value=>events.Add(value);
        health.OnIssue=(key,severity,text)=>legacy.Add((key,severity,text));
        health.Set("backup","yellow","Проверочная проблема");
        health.Set("backup","yellow","Проверочная проблема");
        health.Set("backup","yellow","Проверочная проблема");
        var activeHealth=health.Snapshot();
        Check(health.Color()=="yellow"&&activeHealth.Issues.Length==1&&activeHealth.Issues[0].Count==3&&
              activeHealth.Issues[0].Cause.Length>0&&activeHealth.Issues[0].Action.Length>0&&activeHealth.Issues[0].Route=="backup",
            "повторяющиеся предупреждения объединяются в одну активную запись со счётчиком и причиной/действием");
        Check(events.Count==1&&legacy.Count==1&&events[0].Event=="raised",
            "повтор не создаёт отдельных событий журнала и отдельных всплывающих уведомлений");
        health.Clear("backup");
        health.Set("database","red","Нет связи с базой");
        Check(health.Color()=="red"&&health.Snapshot().Issues.Length==1&&events.Any(item=>item.Event=="resolved"&&item.Key=="backup"&&item.Count==3),
            "устранённая проблема исчезает из активных, остаётся в истории с числом повторов, цвет следует активной критической проблеме");
        health.Clear("database");
        Check(health.Color()=="green"&&health.Snapshot().Issues.Length==0&&events.Any(item=>item.Key=="database"&&item.Event=="resolved"),
            "после устранения всех проблем цвет состояния возвращается к зелёному");
        var extra=health.Snapshot();
        Check(extra.Color=="green"&&extra.Issues.Length==0,"снимок состояния сериализует согласованный цвет и активные проблемы");

        var now=DateTimeOffset.UtcNow;
        var watch=OperationFeed.WatchView(JsonSerializer.SerializeToElement(new{running=true,startedAt=now.AddSeconds(-4),
            filesDone=1L,filesTotal=5L,checking=(string?)null}),now);
        Check(watch is {Kind:"scan",Done:1,Total:5,Unit:"files",CanCancel:true,Percent:20}&&watch.Cancel?.Path=="/import-watch/stop"&&
              watch.ElapsedSeconds is >=3.9 and <=4.1&&watch.PerSecond is >=0.24 and <=0.26&&
              watch.SecondsRemaining is >=15.9 and <=16.1,
            "сканирование папок проецируется в общий снимок с числом файлов, скоростью, ETA и отменой");
        var importId=Guid.NewGuid();
        var importJob=JsonSerializer.SerializeToElement(new{id=importId.ToString(),state="running",source="ChatGPT",account="synthetic",
            created_at=now.AddSeconds(-3),progress=new{Phase="records",ProcessedBytes=25L,InputBytes=100L,BytesPerSecond=10.0,SecondsRemaining=7.5}});
        var import=OperationFeed.ImportView(importJob,now);
        Check(import is {Kind:"import",State:"running",Stage:"records",Done:25,Total:100,Percent:25,PerSecond:10,CanCancel:true}&&
              import.Cancel?.Path=="/imports/"+importId+"/cancel"&&import.SecondsRemaining is >=7.4 and <=7.6,
            "выполняющийся импорт проецируется в общий снимок с байтами, скоростью, ETA и отменой");
        var queuedJob=JsonSerializer.SerializeToElement(new{id=Guid.NewGuid().ToString(),state="queued",source="Claude",account="synthetic"});
        var queuedView=OperationFeed.ImportView(queuedJob,now);
        Check(queuedView is {Kind:"import",State:"queued",Total:0,Percent:null}&&queuedView.CanCancel&&queuedView.Cancel?.Method=="POST",
            "импорт в очереди остаётся неопределённым по объёму, пока известен только факт ожидания");
        Check(OperationFeed.ImportView(JsonSerializer.SerializeToElement(new{id=Guid.NewGuid().ToString(),state="done"}),now) is null,
            "завершённый импорт не остаётся в активных операциях");
        var modelId=Guid.NewGuid();
        var model=OperationFeed.LlmView(JsonSerializer.SerializeToElement(new{id=modelId.ToString(),state="running",task="memory",processed=5,total=20,
            created=now.AddSeconds(-5),partsPerMinute=12.0,secondsRemaining=40}),now);
        Check(model is {Kind:"llm",Done:5,Total:20,Percent:25,CanCancel:true}&&Math.Abs((model.PerSecond??0)-0.2)<0.0001&&
              model.Cancel?.Method=="PUT"&&model.Cancel?.Path=="/workspace/llm/jobs/"+modelId&&
              JsonSerializer.SerializeToElement(model.Cancel.Body).GetProperty("action").GetString()=="stop"&&
              model.Subject=="memory"&&model.SecondsRemaining is >=39.9,
            "фоновая задача LLM проецируется в общий снимок с элементами, скоростью, ETA и остановкой");
        var paused=OperationFeed.LlmView(JsonSerializer.SerializeToElement(new{id=Guid.NewGuid().ToString(),state="paused",task="projects",processed=2,total=10}),now);
        Check(paused is {Kind:"llm",State:"paused",CanCancel:true},"приостановленная задача LLM видна до явной остановки или продолжения");
        await OperationLifecycleChecks.Run();
        Console.WriteLine("ALL OPERATION CHECKS PASSED");
    }

    internal static async Task RunDatabase(ArchiveStore store,string root,Action<bool,string> check)
    {
        var collection=Ids.Stable("collection","Kimi");
        await store.Ingest(ArchiveStore.Human,collection,new IncomingChat("Kimi","ops-test","ops-chat","Operations probe",null,
            null,[new("m1","user","ops-needle-9281 unique search token")],
            [new("e1","tool",JsonSerializer.SerializeToElement(new{tool="ops-needle-9281"}))]));
        await store.IngestProfile(ArchiveStore.Human,collection,new("Kimi","ops-test","memory-ops","memory","ops-needle-9281 memory"));
        await using(var wipe=await store.Open(ArchiveStore.Human))
        {
            await wipe.Exec("DELETE FROM archive.search_chunks");
            await wipe.Commit();
        }
        check((await store.Search(ArchiveStore.Human,"ops-needle-9281","literal")).Length==0,
            "подготовка проверки индексации: пропавшие поисковые фрагменты не находятся");
        var indexed=await store.ReindexSearch(CancellationToken.None);
        check(indexed>0&&(await store.Search(ArchiveStore.Human,"ops-needle-9281","literal")).Length>=1,
            "индексация через общий механизм восстанавливает поисковые фрагменты из исходных текстов");
        using(var cancel=new CancellationTokenSource())
        {
            var cancelled=false;
            try { await store.ReindexSearch(cancel.Token,(done,_)=>{if(done==0)cancel.Cancel();}); }
            catch(OperationCanceledException) { cancelled=true; }
            check(cancelled&&(await store.Search(ArchiveStore.Human,"ops-needle-9281","literal")).Length>=1,
                "отмена после фактического DELETE откатывает транзакцию и сохраняет прежний поисковый индекс");
        }
        await store.ReindexSearch(CancellationToken.None);

        await store.AppendJournal(new HealthEvent("backup","red","Проверочное критическое событие","Проверочная причина","Проверочное действие","general","raised",2,DateTimeOffset.UtcNow));
        await store.AppendJournal(new HealthEvent("backup-sftp","yellow","Проверочное важное событие","Причина SFTP","Проверить SFTP","general","raised",1,DateTimeOffset.UtcNow));
        var important=await store.Journal("important");
        var critical=await store.Journal("critical");
        check(important.Any(entry=>entry.GetProperty("title").GetString()=="Проверочное важное событие")&&
              critical.Any(entry=>entry.GetProperty("title").GetString()=="Проверочное критическое событие")&&
              critical.All(entry=>entry.GetProperty("severity").GetString()=="red")&&
              important.All(entry=>entry.GetProperty("severity").GetString() is "red" or "yellow")&&
              critical.First(entry=>entry.GetProperty("title").GetString()=="Проверочное критическое событие").GetProperty("cause").GetString()=="Проверочная причина"&&
              critical.First(entry=>entry.GetProperty("title").GetString()=="Проверочное критическое событие").GetProperty("action").GetString()=="Проверочное действие",
            "журнал разделяет важные и критические события и хранит причину и возможное действие");

        var file=await store.PutSourceFile("Kimi","ops-feed","feed-fixture.json","application/json",
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes("[]")),CancellationToken.None);
        var job=await store.QueueImport(file,"Kimi","ops-feed");
        var feed=new OperationFeed(store,new WorkspaceOperations(),null,new StorageLocation(root));
        var before=JsonSerializer.SerializeToElement(await feed.Snapshot());
        var match=before.GetProperty("active").EnumerateArray().FirstOrDefault(item=>
            item.GetProperty("id").GetString()==job.ToString());
        check(match.ValueKind==JsonValueKind.Object&&match.GetProperty("kind").GetString()=="import"&&
              match.GetProperty("state").GetString()=="queued"&&match.GetProperty("canCancel").GetBoolean()&&
              match.GetProperty("cancel").GetProperty("path").GetString()=="/imports/"+job+"/cancel",
            "фоновая очередь импорта отображается в общем снимке операций и имеет безопасную отмену");
        await new ImportService(store,new Health()).Cancel(job);
        var after=JsonSerializer.SerializeToElement(await feed.Snapshot());
        check(!after.GetProperty("active").EnumerateArray().Any(item=>item.GetProperty("id").GetString()==job.ToString()),
            "отменённое фоновое задание исчезает из активных операций");
        await OperationLifecycleChecks.RunDatabase(store,root,check);
        Console.WriteLine("ALL OPERATION DB CHECKS PASSED");
    }
}
