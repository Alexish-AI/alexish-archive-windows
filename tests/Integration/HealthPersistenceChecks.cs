using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Alexish.Archive;

internal static class HealthPersistenceChecks
{
    private const string ProblemText="Проверочная проблема резервной копии (health persistence)";

    private sealed class FakeBackend : IHealthBackend
    {
        private readonly object gate=new();
        private int failuresLeft;
        public int Attempts;
        public readonly List<HealthPersist> Applied=[];
        public Task<bool>? Gate;
        public FakeBackend(int failures=0){failuresLeft=failures;}
        public Task<StoredHealthProblem[]> LoadProblemsAsync(CancellationToken cancel)
            =>Task.FromResult(Array.Empty<StoredHealthProblem>());
        public async Task ApplyAsync(HealthPersist change,CancellationToken cancel)
        {
            Interlocked.Increment(ref Attempts);
            if(Gate is not null)await Gate.WaitAsync(cancel);
            lock(gate)
            {
                if(failuresLeft>0){failuresLeft--;throw new IOException("synthetic database failure");}
                Applied.Add(change);
            }
        }
    }

    private static async Task WaitUntil(Func<bool> condition,string name,int timeout=7000)
    {
        var watch=Stopwatch.StartNew();
        while(!condition())
        {
            if(watch.ElapsedMilliseconds>timeout)throw new Exception("FAILED: timeout waiting for "+name);
            await Task.Delay(15);
        }
    }

    internal static async Task RunMemory(Action<bool,string> check)
    {
        // Repeats merge; only a real new episode or severity change is an event.
        var events=new List<HealthEvent>();
        var notices=new List<(string Key,string Severity,string Text)>();
        var health=new Health();
        health.OnEvent=value=>{lock(events)events.Add(value);};
        health.OnIssue=(key,severity,text)=>{lock(notices)notices.Add((key,severity,text));};
        health.Set("backup","yellow",ProblemText);
        var first=health.Snapshot().Issues.Single();
        health.Set("backup","yellow","Другая формулировка того же сбоя (внутренний обработчик)");
        health.Set("backup","yellow",ProblemText);
        var repeated=health.Snapshot().Issues.Single();
        check(events.Count==1&&events[0].Event=="raised"&&notices.Count==1&&repeated.Count==3&&
              repeated.Since==first.Since&&repeated.LastSeen>=first.LastSeen&&repeated.Text==ProblemText,
            "health: повтор одного ключа увеличивает count/lastSeen без новых событий и уведомлений");
        health.Saved();
        check(health.Snapshot().Issues.Length==1&&events.Count==1&&notices.Count==1,
            "health: Saved() не снимает активную проблему request/backup и не создаёт событие");
        health.Set("backup","red","Критическая проблема резервной копии");
        check(health.Color()=="red"&&events.Count==2&&events[1].Event=="updated"&&events[1].Count==4&&notices.Count==2,
            "health: изменение важности даёт одно updated-событие с накопленным count");
        health.Set("backup","red","Ещё одна формулировка той же критической проблемы");
        check(events.Count==2,"health: повтор после updated не дублирует событие");
        health.Resolve("backup");
        check(health.Snapshot().Issues.Length==0&&events.Count==3&&events[2].Event=="resolved"&&events[2].Count==5,
            "health: explicit Resolve снимает только подтверждённую проблему и сохраняет count в resolved-событии");
        var history=health.History();
        var resolvedHistory=JsonSerializer.SerializeToElement(history[0]);
        check(history.Length==3&&resolvedHistory.GetProperty("eventKind").GetString()=="resolved"&&
              resolvedHistory.GetProperty("count").GetInt32()==5,
            "health: History содержит вид изменения и число повторов независимо от активного состояния");
        health.Set("request","red","Проверочная ошибка запроса");
        health.Saved();
        health.Resolve("backup"); // unrelated key, must not remove request
        check(health.Snapshot().Issues.Any(issue=>issue.Key=="request"),
            "health: Saved и разрешение другого ключа не снимают request");
        health.Resolve("request");
        check(health.Snapshot().Issues.Length==0,"health: request снимается только своим Resolve");
        health.Set("backup","yellow",ProblemText);
        check(events.Any(value=>value.Event=="raised"&&value.Key=="backup"&&value.Count==1)&&health.Snapshot().Issues.Length==1,
            "health: новое возникновение после устранения снова поднимает проблему");
        health.Resolve("backup");
        check(Alexish.Archive.Program.RequestSucceeded("GET",200)&&Alexish.Archive.Program.RequestSucceeded("HEAD",200)&&
              Alexish.Archive.Program.RequestSucceeded("POST",204)&&Alexish.Archive.Program.RequestSucceeded("GET",304)&&
              !Alexish.Archive.Program.RequestSucceeded("GET",400)&&!Alexish.Archive.Program.RequestSucceeded("GET",404)&&
              !Alexish.Archive.Program.RequestSucceeded("POST",500)&&
              Health.RequestKey("GET","/api/status")!=Health.RequestKey("POST","/api/status"),
            "health request: успешный GET подтверждает устранение своей ошибки, но не ошибки другого метода или пути");

        var modelJobKey="model-job:"+Guid.NewGuid();
        check(Health.Describe(modelJobKey,"Задача LLM не завершена","yellow").Route=="tasks"&&
              Health.Describe("model-job","Задача LLM не завершена","yellow").Route=="tasks",
            "health: model-job:<id> и model-job ведут в tasks, а не в journal");

        // Outbox failure/retry and drain on close.
        var backend=new FakeBackend(failures:3);
        var outboxHealth=new Health{RetryBaseDelay=TimeSpan.FromMilliseconds(20),RetryMaxDelay=TimeSpan.FromMilliseconds(50)};
        await outboxHealth.InitializeAsync(backend);
        outboxHealth.Set("backup","yellow","Проверочный сбой записи в журнал");
        outboxHealth.Set("backup","yellow","Проверочный сбой записи в журнал");
        outboxHealth.Resolve("backup");
        outboxHealth.Record(modelJobKey,"Задача LLM завершена.",cause:"Результат сохранён",action:"Открой задачи",route:"tasks");
        var drained=await outboxHealth.DrainAsync(TimeSpan.FromSeconds(10));
        var appliedEvents=backend.Applied.Where(item=>item.Event is not null).Select(item=>item.Event!).ToArray();
        check(drained&&backend.Attempts>=4&&outboxHealth.PendingCount==0&&
              appliedEvents.Any(value=>value.Key=="backup"&&value.Event=="raised"&&value.Count==1)&&
              appliedEvents.Any(value=>value.Key=="backup"&&value.Event=="resolved"&&value.Count==2)&&
              appliedEvents.Any(value=>value.Key==modelJobKey&&value.Event=="completed"&&value.Count==1),
            "health outbox: сбой БД сохраняет событие и повторяет запись до успеха, Drain опустошает очередь");
        check(appliedEvents.Any(value=>value.Key=="journal"&&value.Event=="raised")&&
              appliedEvents.Any(value=>value.Key=="journal"&&value.Event=="resolved")&&
              backend.Applied.Last().Remove=="journal",
            "health outbox: проблема journal поднимается на время сбоя и снимается только после успешной записи");

        // Shutdown waits for an in-flight persist and does not lose the event.
        var gate=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closingBackend=new FakeBackend{Gate=gate.Task};
        var closing=new Health{RetryBaseDelay=TimeSpan.FromMilliseconds(20),RetryMaxDelay=TimeSpan.FromMilliseconds(50)};
        await closing.InitializeAsync(closingBackend);
        closing.Record("backup","Резервная копия создана.",cause:"Копия сохранена",action:"Проверь копию",route:"general");
        var drainTask=closing.DrainAsync(TimeSpan.FromSeconds(5));
        await WaitUntil(()=>closingBackend.Attempts>=1,"in-flight outbox persist");
        check(!drainTask.IsCompleted,"health outbox: Drain ждёт незавершённую запись, а не обрывает её");
        gate.SetResult(true);
        check(await drainTask&&closingBackend.Applied.Any(item=>item.Event?.Event=="completed"&&item.Event.Key=="backup"),
            "health outbox: событие успешной операции записано до завершения Drain");

        // A repeat arriving while the first event is already being written
        // must update the counter in a following state-only row without
        // replacing and re-appending the in-flight event object.
        var repeatGate=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var repeatBackend=new FakeBackend{Gate=repeatGate.Task};
        var repeatHealth=new Health{RetryBaseDelay=TimeSpan.FromMilliseconds(20),RetryMaxDelay=TimeSpan.FromMilliseconds(50)};
        await repeatHealth.InitializeAsync(repeatBackend);
        repeatHealth.Set("backup","yellow",ProblemText);
        await WaitUntil(()=>repeatBackend.Attempts>=1,"first health event in flight");
        repeatHealth.Set("backup","yellow","Повтор при уже начатой записи");
        repeatGate.SetResult(true);
        var repeatDrained=await repeatHealth.DrainAsync(TimeSpan.FromSeconds(10));
        var repeatEvents=repeatBackend.Applied.Where(item=>item.Event is not null).Select(item=>item.Event!).ToArray();
        var repeatUpserts=repeatBackend.Applied.Where(item=>item.Upsert?.Key=="backup").Select(item=>item.Upsert!).ToArray();
        check(repeatDrained&&repeatEvents.Count(value=>value.Key=="backup"&&value.Event=="raised")==1&&
              repeatUpserts.Length>=2&&repeatUpserts[^1].Count==2&&
              repeatHealth.Snapshot().Issues.Single(issue=>issue.Key=="backup").Count==2&&repeatHealth.PendingCount==0,
            "health outbox: повтор во время записи не дублирует raised и сохраняет новый count");

        // Import summary aggregates a whole package and treats conflicts/notice as warning.
        var conflictDone=ImportService.Summarize(new ImportOutcome("done",1,0,2,0,null,null));
        var cleanDone=ImportService.Summarize(new ImportOutcome("done",0,0,0,0,null,null));
        var noticeDone=ImportService.Summarize(new ImportOutcome("done",0,0,0,0,"readonly-source",null));
        var failed=ImportService.Summarize(new ImportOutcome("failed",0,0,0,0,null,"storage"));
        check(conflictDone.Attention&&conflictDone.Changed&&!cleanDone.Attention&&!cleanDone.Changed&&
              noticeDone.Attention&&noticeDone.Changed&&failed.Attention,
            "import: конфликты/notice дают attention даже при state=done, чистый done без уведомления");
        Console.WriteLine("ALL HEALTH MEMORY CHECKS PASSED");
    }

    internal static async Task RunDatabase(ArchiveStore store,string root,Action<bool,string> check)
    {
        var first=new Health();
        await first.InitializeAsync(store);
        first.Set("backup","yellow",ProblemText);
        var initial=first.Snapshot().Issues.Single(issue=>issue.Key=="backup");
        await Task.Delay(25);
        first.Set("backup","yellow","Другая формулировка того же сбоя (повтор)");
        first.Set("backup","yellow",ProblemText);
        check(first.Snapshot().Issues.Single(issue=>issue.Key=="backup").Count==3,
            "health db: до перезапуска count=3");
        check(await first.DrainAsync(TimeSpan.FromSeconds(10)),
            "health db: слив событий первого экземпляра завершён");

        var second=new Health();
        var restartEvents=new List<HealthEvent>();
        second.OnEvent=value=>{lock(restartEvents)restartEvents.Add(value);};
        await second.InitializeAsync(store);
        var restored=second.Snapshot().Issues.SingleOrDefault(issue=>issue.Key=="backup");
        check(restored is not null&&restored.Count==3&&restored.Since==initial.Since&&restored.LastSeen>=initial.LastSeen&&
              restored.Text==ProblemText&&restored.Severity=="yellow"&&second.Color()=="yellow",
            "health db: после перезапуска восстановлены active проблема, firstSeen/lastSeen/count");
        second.Set("backup","yellow",ProblemText);
        check(restartEvents.Count==0&&second.Snapshot().Issues.Single(issue=>issue.Key=="backup").Count==4,
            "health db: повтор после перезапуска продолжает счётчик без нового события");
        var persistedDeadline=DateTime.UtcNow.AddSeconds(10);
        while(second.PendingCount>0&&DateTime.UtcNow<persistedDeadline)await Task.Delay(50);
        await using(var persistedSession=await store.Open(ArchiveStore.Human))
            check(second.PendingCount==0&&second.Snapshot().Issues.All(issue=>issue.Key!="journal")&&
                  await persistedSession.Scalar<int>("SELECT count FROM archive.active_health_problems WHERE key='backup'")==4,
                "health db: после перезапуска повтор Set сохраняет состояние и не оставляет journal в вечном retry");
        second.Saved();
        check(second.Snapshot().Issues.Any(issue=>issue.Key=="backup"),
            "health db: Saved() не снимает активную ошибку копирования");
        second.Resolve("backup");
        check(second.Snapshot().Issues.All(issue=>issue.Key!="backup"),
            "health db: Resolve снимает только явно подтверждённую область");
        var resolvedHistory=JsonSerializer.SerializeToElement(second.History()[0]);
        check(resolvedHistory.GetProperty("eventKind").GetString()=="resolved"&&
              resolvedHistory.GetProperty("count").GetInt32()==4,
            "health db: History отдаёт eventKind/count");
        check(await second.DrainAsync(TimeSpan.FromSeconds(10)),
            "health db: resolved-событие и удаление активной записи слиты");

        var third=new Health();
        await third.InitializeAsync(store);
        check(third.Snapshot().Issues.All(issue=>issue.Key!="backup"),
            "health db: устранённая проблема не возвращается после следующего перезапуска");
        var entries=await store.Journal("all",0,500);
        var backupEntries=entries.Where(entry=>entry.GetProperty("kind").GetString()=="health"&&
            entry.GetProperty("data").TryGetProperty("key",out var key)&&key.GetString()=="backup").ToArray();
        var raised=backupEntries.Where(entry=>entry.GetProperty("eventKind").GetString()=="raised"&&
            entry.GetProperty("title").GetString()==ProblemText).ToArray();
        var resolved=backupEntries.Where(entry=>entry.GetProperty("eventKind").GetString()=="resolved"&&
            entry.GetProperty("count").GetInt32()==4).ToArray();
        check(raised.Length==1&&raised[0].GetProperty("count").GetInt32()==1&&
              raised[0].GetProperty("route").GetString()=="general"&&resolved.Length==1&&
              resolved[0].GetProperty("route").GetString()=="general",
            "health db: журнал независимо от текущего состояния хранит raised/resolved с count, eventKind, route");
        var page1=await store.Journal("health",0,1);
        var page2=await store.Journal("health",1,1);
        check(page1.Length==1&&page2.Length==1&&page1[0].GetProperty("id").GetString()!=page2[0].GetProperty("id").GetString(),
            "journal: offset/limit по-прежнему отдают разные страницы истории");

        var verifyFirst=new Health();
        await verifyFirst.InitializeAsync(store);
        verifyFirst.Set("verify-files","red","Есть отсутствующие или повреждённые сохранённые файлы.");
        verifyFirst.Set("verify-files","red","Есть отсутствующие или повреждённые сохранённые файлы.");
        check(await verifyFirst.DrainAsync(TimeSpan.FromSeconds(10)),
            "health db: повреждение файлов сохраняется в active и постоянном журнале");
        var verifyRestart=new Health();
        await verifyRestart.InitializeAsync(store);
        check(verifyRestart.Snapshot().Issues.Any(issue=>issue.Key=="verify-files"&&issue.Severity=="red"&&issue.Count==2),
            "health db: активное повреждение verify-files переживает перезапуск");
        verifyRestart.Clear("verify-files");
        verifyRestart.Clear("verify-files");
        check(await verifyRestart.DrainAsync(TimeSpan.FromSeconds(10)),
            "health db: восстановление целостности сохраняется в журнале");
        var verifyDone=new Health();
        await verifyDone.InitializeAsync(store);
        check(verifyDone.Snapshot().Issues.All(issue=>issue.Key!="verify-files"&&issue.Key!="journal"),
            "health db: после восстановления и перезапуска нет active verify-files и ложного journal");
        await verifyDone.DrainAsync(TimeSpan.FromSeconds(5));
        var verifyEntries=(await store.Journal("all",0,500)).Where(entry=>
            entry.GetProperty("kind").GetString()=="health"&&
            entry.GetProperty("data").TryGetProperty("key",out var verifyKey)&&verifyKey.GetString()=="verify-files").ToArray();
        var verifyRaised=verifyEntries.Where(entry=>entry.GetProperty("eventKind").GetString()=="raised").ToArray();
        var verifyResolved=verifyEntries.Where(entry=>entry.GetProperty("eventKind").GetString()=="resolved").ToArray();
        check(verifyRaised.Length==1&&verifyRaised[0].GetProperty("severity").GetString()=="red"&&
              verifyRaised[0].GetProperty("route").GetString()=="storage"&&
              verifyResolved.Length==1&&verifyResolved[0].GetProperty("count").GetInt32()==2&&
              verifyResolved[0].GetProperty("route").GetString()=="storage",
            "health db: повторные проверки дают ровно одно raised и одно resolved события verify-files");

        var jobId=Guid.NewGuid();
        var jobKey="model-job:"+jobId;
        third.Record(jobKey,"Задача LLM завершена.",cause:"Результат сохранён",action:"Открой задачи",route:"tasks");
        check(await third.DrainAsync(TimeSpan.FromSeconds(10)),
            "health db: событие успешного завершения LLM сохранено");
        var modelEntry=(await store.Journal("health",0,100)).FirstOrDefault(entry=>
            entry.GetProperty("kind").GetString()=="health"&&
            entry.GetProperty("data").TryGetProperty("key",out var key)&&key.GetString()==jobKey);
        check(modelEntry.ValueKind==JsonValueKind.Object&&
              modelEntry.GetProperty("eventKind").GetString()=="completed"&&
              modelEntry.GetProperty("count").GetInt32()==1&&modelEntry.GetProperty("route").GetString()=="tasks"&&
              modelEntry.GetProperty("severity").GetString()=="info",
            "health db: model-job:<id> завершение имеет route=tasks и eventKind/count в выдаче журнала");

        var file=await store.PutSourceFile("Kimi","health-checks","synthetic.json","application/json",
            new MemoryStream(Encoding.UTF8.GetBytes("[]")),CancellationToken.None);
        var importJob=await store.QueueImport(file,"Kimi","health-checks");
        await using(var session=await store.Open(ArchiveStore.Human))
        {
            await session.Exec("UPDATE archive.import_runs SET state='done',progress=$2::jsonb WHERE id=$1",importJob,
                JsonSerializer.Serialize(new{Added=0,Updated=0,Conflicts=2,Notice="readonly-source"}));
            await session.Commit();
        }
        var outcome=await store.ImportOutcome(importJob);
        check(outcome is {State:"done",Conflicts:2,Notice:"readonly-source"}&&ImportService.Summarize(outcome).Attention,
            "import db: точечный ImportOutcome читает один job и конфликты дают attention при state=done");
        Console.WriteLine("ALL HEALTH DB CHECKS PASSED");
    }
}
