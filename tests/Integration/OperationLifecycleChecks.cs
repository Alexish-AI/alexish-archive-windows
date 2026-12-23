using System.Text.Json;
using Alexish.Archive;

internal static class OperationLifecycleChecks
{
    private static void Check(bool value,string name)
    {
        if(!value)throw new Exception("FAILED: "+name);
        Console.WriteLine("PASS "+name);
    }

    internal static async Task Run()
    {
        // A cancel request inside Run does not change the factual result when
        // the action returns success after its last cancellation check.
        var center=new WorkspaceOperations();
        var successId=Guid.NewGuid();
        var tokenCancelled=false;
        var value=await center.Run(successId,"search",progress=>
        {
            var request=center.CancelWithState(successId);
            Check(request is {Accepted:true,State:"cancelling"},"отмена внутри Run сначала оставляет состояние cancelling, а не cancelled");
            tokenCancelled=progress!.Token.IsCancellationRequested;
            return Task.FromResult("ok");
        });
        var afterSuccess=center.Snapshot();
        Check(value=="ok"&&tokenCancelled,"успешное действие после запроса отмены возвращает фактический результат вызывающему коду");
        Check(afterSuccess.Active.Count==0&&afterSuccess.Recent.Any(item=>item.Id==successId.ToString()&&item.State=="completed"),
            "успех после Cancel(id) внутри Run фиксируется как completed, а не cancelled");

        var cancelledId=Guid.NewGuid();
        var interrupted=false;
        try
        {
            await center.Run(cancelledId,"search",async progress=>
            {
                Check(center.Cancel(cancelledId)==true,"запрос отмены активной операции принимается");
                await Task.Yield();
                progress!.Token.ThrowIfCancellationRequested();
                return 1;
            });
        }
        catch(OperationCanceledException) { interrupted=true; }
        Check(interrupted&&center.Snapshot().Recent.Any(item=>item.Id==cancelledId.ToString()&&item.State=="cancelled"),
            "реально прерванное действие с OperationCanceledException фиксируется как cancelled");

        var thrownId=Guid.NewGuid();
        try
        {
            await center.Run<bool>(thrownId,"search",_=>Task.FromException<bool>(new OperationCanceledException("synthetic")));
        }
        catch(OperationCanceledException) { }
        Check(center.Snapshot().Recent.Any(item=>item.Id==thrownId.ToString()&&item.State=="cancelled"),
            "брошенное действием OperationCanceledException фиксируется как cancelled, а не failed");

        var failedId=Guid.NewGuid();
        try
        {
            await center.Run<bool>(failedId,"search",async progress=>
            {
                center.Cancel(failedId);
                await Task.Yield();
                throw new InvalidOperationException("synthetic");
            });
        }
        catch(InvalidOperationException) { }
        Check(center.Snapshot().Recent.Any(item=>item.Id==failedId.ToString()&&item.State=="failed"),
            "ошибка после запроса отмены остаётся ошибкой (failed), а не подменяется на cancelled");

        // MarkNonCancellable means the work now owns its outcome: a parent
        // request abort must neither cancel its token nor change its state.
        using(var parent=new CancellationTokenSource())
        {
            var restoreCenter=new WorkspaceOperations();
            var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken operationToken=default;
            var restore=restoreCenter.Run(null,"restore",async progress=>
            {
                operationToken=progress!.Token;
                progress.MarkNonCancellable();
                started.SetResult();
                await release.Task;
                return true;
            },parent:parent.Token);
            await started.Task;
            var activeId=Guid.Parse(restoreCenter.Snapshot().Active.Single().Id);
            parent.Cancel();
            await Task.Delay(100);
            var stillRunning=restoreCenter.Get(activeId);
            Check(!operationToken.IsCancellationRequested&&stillRunning is {State:"running",CanCancel:false,Cancel:null},
                "MarkNonCancellable отвязывает операцию от родительского токена запроса");
            release.SetResult(true);
            await restore;
            Check(restoreCenter.Snapshot().Recent.Any(item=>item.Id==activeId.ToString()&&item.State=="completed"),
                "после MarkNonCancellable → parent.Cancel → успешного возврата итог completed, а не cancelled");
        }

        // Before the child starts, parent cancellation still works normally.
        using(var parent=new CancellationTokenSource())
        {
            var beforeStart=new WorkspaceOperations();
            var task=beforeStart.Run(null,"restore",async progress=>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan,progress!.Token);
                return true;
            },parent:parent.Token);
            await Task.Delay(50);
            parent.Cancel();
            var cancelled=false;
            try { await task; }
            catch(OperationCanceledException) { cancelled=true; }
            Check(cancelled&&beforeStart.Snapshot().Recent.Any(item=>item.Kind=="restore"&&item.State=="cancelled"),
                "отмена до запуска дочернего процесса по-прежнему прерывает восстановление");
        }

        // Restore longer than the HTTP wait: the operation stays active after
        // the request is gone and is completed by the factual outcome tracker.
        {
            var timeoutCenter=new WorkspaceOperations();
            using var request=new CancellationTokenSource();
            var operation=timeoutCenter.Begin(Guid.NewGuid(),"restore",request.Token);
            operation.Report("restoring");
            operation.MarkNonCancellable();
            var outcome=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var monitor=WorkspaceOperations.TrackCompletion(timeoutCenter,operation,async()=>await outcome.Task);
            var id=Guid.Parse(timeoutCenter.Snapshot().Active.Single().Id);
            // Simulate the HTTP 202/timeout and then a dropped browser connection.
            request.Cancel();
            await Task.Delay(150);
            var afterTimeout=timeoutCenter.Get(id);
            Check(afterTimeout is {State:"running",CanCancel:false},"таймаут/обрыв HTTP после запуска restore не завершает операцию и не делает её cancelled");
            outcome.SetResult(true);
            await monitor;
            Check(timeoutCenter.Snapshot().Recent.Any(item=>item.Id==id.ToString()&&item.State=="completed"),
                "фоновое отслеживание restore завершает операцию по фактическому успеху и после таймаута");

            var failed=timeoutCenter.Begin(Guid.NewGuid(),"restore");
            failed.MarkNonCancellable();
            var failedOutcome=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var failedMonitor=WorkspaceOperations.TrackCompletion(timeoutCenter,failed,async()=>await failedOutcome.Task);
            failedOutcome.SetResult(false);
            await failedMonitor;
            Check(timeoutCenter.Snapshot().Recent.Any(item=>item.Id==failed.Id.ToString()&&item.State=="failed"),
                "фоновое отслеживание restore фиксирует failed, если дочерний результат не достигнут");
        }
        {
            var readyDirectory=Path.Combine(Path.GetTempPath(),"alexish-ops-ready-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(readyDirectory);
            try
            {
                Check(!Alexish.Archive.Program.RestoreInstanceReady(readyDirectory),"restore не считается готовым до появления корректного instance.json");
                File.WriteAllText(Path.Combine(readyDirectory,"instance.json"),"{\"url\":\"http://127.0.0.1:1\",\"pid\":12345}");
                Check(Alexish.Archive.Program.RestoreInstanceReady(readyDirectory),"restore распознаёт готовый экземпляр по корректному instance.json");
                File.WriteAllText(Path.Combine(readyDirectory,"instance.json"),"{");
                Check(!Alexish.Archive.Program.RestoreInstanceReady(readyDirectory),"частично записанный instance.json не даёт ложного завершения restore");
            }
            finally { Directory.Delete(readyDirectory,true); }
        }

        // Automatic backup must observe the application stop token.
        {
            var backupCenter=new WorkspaceOperations();
            using var stop=new CancellationTokenSource();
            var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var observedCancellation=false;
            var backup=Backups.RunAutomatic<int>(backupCenter,stop.Token,"backup",async (token,progress)=>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan,token);
                    return 1;
                }
                catch(OperationCanceledException)
                {
                    observedCancellation=true;
                    throw;
                }
            });
            await started.Task;
            await Task.Delay(50);
            var activeBackup=backupCenter.Snapshot().Active.Single(item=>item.Kind=="backup");
            Check(activeBackup.State=="running"&&activeBackup.CanCancel,"автоматическая копия регистрируется в диспетчере активной во время работы");
            stop.Cancel();
            var stopped=false;
            try { await backup; }
            catch(OperationCanceledException) { stopped=true; }
            Check(stopped&&observedCancellation,"CancellationToken остановки приложения доходит до автоматического резервного копирования");
            Check(backupCenter.Snapshot().Recent.Any(item=>item.Id==activeBackup.Id&&item.State=="cancelled"),
                "остановка приложения отменяет автоматическую копию, а не оставляет её выполняться без stop-токена");
            using var directStop=new CancellationTokenSource();
            CancellationToken passed=default;
            var direct=Backups.RunAutomatic<int>(null,directStop.Token,"backup",(token,_)=>
            {
                passed=token;
                return Task.FromResult(1);
            });
            await direct;
            Check(passed==directStop.Token,"без диспетчера автоматическая копия получает тот же stop-токен приложения");
        }

        // Paused/queued LLM tasks have no current speed or ETA. For running
        // tasks only the server-provided secondsRemaining is trusted.
        var now=DateTimeOffset.UtcNow;
        var paused=OperationFeed.LlmView(JsonSerializer.SerializeToElement(new
        {
            id=Guid.NewGuid().ToString(),state="paused",task="memory",processed=50,total=120,
            created=now.AddSeconds(-30),partsPerMinute=60.0,secondsRemaining=12.0
        }),now);
        Check(paused is {State:"paused",PerSecond:null,SecondsRemaining:null,EstimatedCompletion:null,Percent:>41 and <42},
            "приостановленная LLM-задача не показывает устаревшие скорость, ETA и прогноз завершения");
        var queuedLlm=OperationFeed.LlmView(JsonSerializer.SerializeToElement(new
        {
            id=Guid.NewGuid().ToString(),state="queued",task="projects",processed=50,total=120,
            created=now,partsPerMinute=60.0,secondsRemaining=12.0
        }),now);
        Check(queuedLlm is {State:"queued",PerSecond:null,SecondsRemaining:null,EstimatedCompletion:null},
            "LLM-задача в очереди не показывает скорость и ETA от прошлого активного времени");
        var runningNoEta=OperationFeed.LlmView(JsonSerializer.SerializeToElement(new
        {
            id=Guid.NewGuid().ToString(),state="running",task="memory",processed=50,total=120,
            created=now.AddSeconds(-10),partsPerMinute=60.0
        }),now);
        Check(runningNoEta is {State:"running",SecondsRemaining:null,EstimatedCompletion:null}&&runningNoEta.PerSecond>0,
            "для выполняющейся LLM-задачи ETA берётся только из серверного secondsRemaining, без локального домысливания");

        // Import byte counters are shown only for stages where they mean real
        // input consumption. The saving/handling stage is indeterminate.
        var saving=OperationFeed.ImportView(JsonSerializer.SerializeToElement(new
        {
            id=Guid.NewGuid().ToString(),state="running",source="ChatGPT",account="synthetic",
            created_at=now.AddSeconds(-4),progress=new{Phase="saving",ProcessedBytes=100L,InputBytes=100L,
                BytesPerSecond=50.0,SecondsRemaining=3.0}
        }),now);
        Check(saving is {Stage:"saving",Done:0,Total:0,Percent:null,PerSecond:null,SecondsRemaining:null,EstimatedCompletion:null},
            "на стадии saving импорт не выдаёт весь объём входа за обработанные байты, скорость и ETA");
        var checking=OperationFeed.ImportView(JsonSerializer.SerializeToElement(new
        {
            id=Guid.NewGuid().ToString(),state="running",source="ChatGPT",account="synthetic",
            created_at=now.AddSeconds(-4),progress=new{Phase="records",ProcessedBytes=40L,InputBytes=100L,
                BytesPerSecond=10.0,SecondsRemaining=6.0}
        }),now);
        Check(checking is {Stage:"records",Done:40,Total:100,Percent:40,PerSecond:10.0}&&checking.SecondsRemaining is >=5.9 and <=6.1,
            "на измеримых стадиях checksum/checking/records импорт сохраняет достоверные байты, скорость и ETA");

        // A failed import query must not prevent LLM jobs from being projected.
        var activeList=new List<OperationView>();
        var llmJob=JsonSerializer.SerializeToElement(new
        {
            id=Guid.NewGuid().ToString(),state="running",task="memory",processed=1,total=5,
            created=now.AddSeconds(-2),partsPerMinute=12.0,secondsRemaining=20.0
        });
        await OperationFeed.AppendPersistent(activeList,now,CancellationToken.None,
            ()=>Task.FromException<JsonElement[]>(new InvalidOperationException("synthetic import failure")),
            ()=>Task.FromResult(new[]{llmJob}));
        Check(activeList.Any(item=>item.Kind=="llm"&&item.State=="running"),
            "при сбое запроса импорта активные LLM-задачи всё равно попадают в ленту операций");
        var importJob=JsonSerializer.SerializeToElement(new
        {
            id=Guid.NewGuid().ToString(),state="running",source="ChatGPT",account="synthetic",
            created_at=now.AddSeconds(-2),progress=new{Phase="records",ProcessedBytes=1L,InputBytes=2L}
        });
        var secondList=new List<OperationView>();
        await OperationFeed.AppendPersistent(secondList,now,CancellationToken.None,
            ()=>Task.FromResult(new[]{importJob}),
            ()=>Task.FromException<JsonElement[]>(new InvalidOperationException("synthetic model failure")));
        Check(secondList.Any(item=>item.Kind=="import"),
            "сбой запроса LLM-задач не скрывает активный импорт");
        Console.WriteLine("ALL OPERATION LIFECYCLE CHECKS PASSED");
    }

    internal static async Task RunDatabase(ArchiveStore store,string root,Action<bool,string> check)
    {
        var now=DateTimeOffset.UtcNow;

        // A missing blob must not contribute its declared size to verification
        // progress. Only bytes actually read from existing files are counted.
        var missingHash=new string('a',64);
        var missingId=Guid.NewGuid();
        await using(var db=await store.Open(ArchiveStore.Human))
        {
            await db.Exec("""
                INSERT INTO archive.source_files(id,source,account,name,mime,sha256,size)
                VALUES($1,'Kimi','lifecycle-probe','missing.bin','application/octet-stream',$2,4096)
                """,missingId,missingHash);
            await db.Commit();
        }
        var samples=new List<(long Done,long Total)>();
        var verified=await store.WorkspaceVerifyFiles(CancellationToken.None,(done,total)=>samples.Add((done,total)));
        var last=samples[^1];
        check(verified.GetProperty("missing").GetInt32()>=1&&last.Total>=4096&&last.Total-last.Done>=4096,
            "проверка файлов не прибавляет полный размер отсутствующего файла к обработанным байтам");
        check(samples.All(sample=>sample.Done>=0&&sample.Done<=sample.Total),"прогресс проверки файлов не превышает фактически известный объём");

        // An active model job older than more than 100 newer completed jobs
        // must still be present in ModelJobs and in the dispatcher feed.
        var activeModelId=Guid.NewGuid();
        var completedIds=new List<Guid>();
        await using(var db=await store.Open(ArchiveStore.Human))
        {
            await db.Exec("""
                INSERT INTO archive.model_jobs(id,model_id,task,state,total,processed,created_at,changed_at)
                VALUES($1,$2,'memory','running',10,1,$3,$3)
                """,activeModelId,Guid.NewGuid(),now.AddDays(-1));
            for(var i=0;i<101;i++)
            {
                var id=Guid.NewGuid();
                completedIds.Add(id);
                await db.Exec("""
                    INSERT INTO archive.model_jobs(id,model_id,task,state,total,processed,created_at,changed_at)
                    VALUES($1,$2,'memory','complete',10,10,$3,$3)
                    """,id,Guid.NewGuid(),now.AddSeconds(i+1));
            }
            await db.Commit();
        }
        try
        {
            var jobs=await store.ModelJobs();
            check(jobs.Any(job=>job.GetProperty("id").GetGuid()==activeModelId)&&jobs.Length<=100,
                "активная LLM-задача старше 100 более новых завершённых не выпадает из ModelJobs из-за SQL LIMIT");
            var feed=new OperationFeed(store,new WorkspaceOperations(),null,new StorageLocation(root));
            var snapshot=JsonSerializer.SerializeToElement(await feed.Snapshot());
            check(snapshot.GetProperty("active").EnumerateArray().Any(item=>
                    item.GetProperty("id").GetString()==activeModelId.ToString()&&item.GetProperty("kind").GetString()=="llm"),
                "старая активная LLM-задача видна в общем диспетчере рядом с более новыми завершёнными");
        }
        finally
        {
            await using var db=await store.Open(ArchiveStore.Human);
            // archive_human has SELECT/INSERT/UPDATE but not DELETE on model_jobs.
            await db.Exec("UPDATE archive.model_jobs SET state='stopped',changed_at=now() WHERE id=$1",activeModelId);
            await db.Exec("UPDATE archive.model_jobs SET state='stopped',changed_at=now() WHERE id=ANY($1::uuid[])",completedIds.ToArray());
            await db.Commit();
        }

        // Raw progress returned to the imports UI is normalized the same way:
        // the saving phase cannot claim all input bytes were already processed.
        var file=await store.PutSourceFile("Kimi","lifecycle-probe","saving-progress.json","application/json",
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes("[]")),CancellationToken.None);
        var import=await store.QueueImport(file,"Kimi","lifecycle-probe");
        try
        {
            await store.ImportProgress(import,"running",new{Phase="saving",ProcessedBytes=100L,InputBytes=100L,
                BytesPerSecond=50.0,SecondsRemaining=3.0});
            var listed=(await store.Imports()).Single(job=>job.GetProperty("id").GetGuid()==import);
            var progress=listed.GetProperty("progress");
            check(progress.GetProperty("Phase").GetString()=="saving"&&
                  progress.GetProperty("ProcessedBytes").GetInt64()==0&&progress.GetProperty("InputBytes").GetInt64()==0&&
                  progress.GetProperty("BytesPerSecond").ValueKind==JsonValueKind.Null&&
                  progress.GetProperty("SecondsRemaining").ValueKind==JsonValueKind.Null,
                "сохранённый прогресс импорта на стадии saving не отдаёт ложные 100%, скорость и ETA");
            var active=(await store.ActiveImports()).Single(job=>job.GetProperty("id").GetGuid()==import);
            check(active.GetProperty("progress").GetProperty("ProcessedBytes").GetInt64()==0&&
                  active.GetProperty("progress").GetProperty("InputBytes").GetInt64()==0,
                "активные импорты в ленте диспетчера используют ту же нормализацию стадий");
            await using var db=await store.Open(ArchiveStore.Human);
            await db.Exec("UPDATE archive.import_runs SET progress=progress||'{\"Phase\":\"records\"}'::jsonb WHERE id=$1",import);
            await db.Commit();
            var measured=(await store.ActiveImports()).Single(job=>job.GetProperty("id").GetGuid()==import);
            check(measured.GetProperty("progress").GetProperty("InputBytes").GetInt64()==100&&
                  measured.GetProperty("progress").GetProperty("ProcessedBytes").GetInt64()==100,
                "нормализация не затрагивает измеримые стадии импорта");
        }
        finally
        {
            await using var db=await store.Open(ArchiveStore.Human);
            await db.Exec("DELETE FROM archive.import_runs WHERE id=$1",import);
            await db.Exec("DELETE FROM archive.source_files WHERE id=$1",file);
            await db.Exec("DELETE FROM archive.source_files WHERE id=$1",missingId);
            await db.Commit();
        }
        Console.WriteLine("ALL OPERATION LIFECYCLE DB CHECKS PASSED");
    }
}
