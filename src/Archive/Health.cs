using System.Text.Json.Serialization;

namespace Alexish.Archive;

public sealed record HealthIssue(
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("severity")] string Severity,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("cause")] string Cause,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("route")] string Route,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("since")] DateTimeOffset Since,
    [property: JsonPropertyName("lastSeen")] DateTimeOffset LastSeen);

public sealed record HealthSnapshot(
    [property: JsonPropertyName("color")] string Color,
    [property: JsonPropertyName("lastSave")] DateTimeOffset? LastSave,
    [property: JsonPropertyName("issues")] HealthIssue[] Issues);

public sealed record HealthEvent(
    string Key,string Severity,string Text,string? Cause,string? Action,string? Route,string Event,
    int Count,DateTimeOffset Time);

// One already-computed state transition plus the journal event that describes
// it. Both are written in one database transaction by the store backend.
internal sealed record StoredHealthProblem(string Key,string Severity,string Text,string Cause,string Action,
    string Route,DateTimeOffset FirstSeen,DateTimeOffset LastSeen,int Count);
internal sealed record HealthPersist(StoredHealthProblem? Upsert,string? Remove,HealthEvent? Event);

internal interface IHealthBackend
{
    Task<StoredHealthProblem[]> LoadProblemsAsync(CancellationToken cancel);
    Task ApplyAsync(HealthPersist change,CancellationToken cancel);
}

public sealed class Health
{
    private sealed class Problem
    {
        public required string Key;
        public required string Severity;
        public required string Text;
        public required string Cause;
        public required string Action;
        public required string Route;
        public required DateTimeOffset FirstSeen;
        public DateTimeOffset LastSeen;
        public int Count;
    }

    private readonly object gate=new();
    private readonly Dictionary<string,Problem> issues=new();
    private readonly Queue<HealthEvent> history=new();
    private readonly List<HealthPersist> outbox=new();
    private readonly SemaphoreSlim signal=new(0,1);
    private readonly object pumpGate=new();
    private readonly CancellationTokenSource pumpCancel=new();
    private IHealthBackend? backend;
    private Task? pump;
    private bool needsLoad;
    private bool stopPumpRequested;
    internal TimeSpan RetryBaseDelay { get; set; }=TimeSpan.FromMilliseconds(150);
    internal TimeSpan RetryMaxDelay { get; set; }=TimeSpan.FromSeconds(2);

    public DateTimeOffset? LastSave { get; private set; }
    public Action<string,string,string>? OnIssue { get; set; }
    public Action<HealthEvent>? OnEvent { get; set; }

    internal int PendingCount { get { lock(gate)return outbox.Count; } }

    // Only records the time of a successful save for the status snapshot.
    // It deliberately does not resolve any problem: resolution requires an
    // explicit Resolve/Clear call from the component that proved recovery.
    public void Saved()
    {
        lock(gate)LastSave=DateTimeOffset.UtcNow;
    }

    // PostgreSQL timestamptz stores microseconds. Keeping the in-memory
    // snapshot on the same precision makes persistence round-trips exact.
    private static DateTimeOffset NowMicro() {
        var now=DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.Ticks-now.Ticks%10,TimeSpan.Zero);
    }

    public void Set(string key,string severity,string text,string? cause=null,string? action=null,string? route=null)
    {
        HealthEvent? change=null;
        bool notify=false;
        lock(gate)
        {
            var now=NowMicro();
            var described=Describe(key,text,severity,cause,action,route);
            if(issues.TryGetValue(key,out var current))
            {
                var effectiveChanged=Normal(current.Severity)!=Normal(severity);
                current.Severity=severity;
                current.Text=text;current.Cause=described.Cause;current.Action=described.Action;current.Route=described.Route;
                current.LastSeen=now;current.Count++;
                if(effectiveChanged)
                {
                    change=Event(key,severity,text,current,current.Count,"updated",now);
                    EnqueueStateWithEventLocked(current,change);
                    RememberLocked(change);
                    notify=true;
                }
                else
                {
                    // The same problem seen again: update the snapshot/counter
                    // only. Text changes from another handler of the same area
                    // must not turn one outage into a stream of notifications.
                    EnqueueStateOnlyLocked(current);
                }
            }
            else
            {
                current=new Problem{Key=key,Severity=severity,Text=text,Cause=described.Cause,Action=described.Action,
                    Route=described.Route,FirstSeen=now,LastSeen=now,Count=1};
                issues[key]=current;
                change=Event(key,severity,text,current,1,"raised",now);
                EnqueueStateWithEventLocked(current,change);
                RememberLocked(change);
                notify=true;
            }
        }
        if(change is not null)
        {
            OnEvent?.Invoke(change);
            if(notify)OnIssue?.Invoke(change.Key,change.Severity,change.Text);
        }
        SignalPump();
    }

    // Explicit confirmation from the component that owns the key. The caller
    // must only use this after it has verified that the problem is gone.
    public void Resolve(string key)=>Clear(key);

    public void Clear(string key)
    {
        Problem? removed;
        HealthEvent? value=null;
        lock(gate)
        {
            if(!issues.Remove(key,out removed))return;
            value=Event(key,"resolved","",removed,removed.Count,"resolved",NowMicro());
            outbox.RemoveAll(item=>item.Event is null&&item.Upsert?.Key==key);
            outbox.Add(new HealthPersist(null,key,value));
            RememberLocked(value);
        }
        OnEvent?.Invoke(value);
        OnIssue?.Invoke(key,"resolved","");
        SignalPump();
    }

    // A confirmed successful operation that is not a problem. It is appended
    // to the journal without creating or resolving an active problem.
    public void Record(string key,string text,string? cause=null,string? action=null,string? route=null,
        string severity="info",string eventKind="completed")
    {
        HealthEvent value;
        lock(gate)
        {
            var described=Describe(key,text,severity,cause,action,route);
            value=new HealthEvent(key,severity,text,described.Cause,described.Action,described.Route,eventKind,1,NowMicro());
            outbox.Add(new HealthPersist(null,null,value));
            RememberLocked(value);
        }
        OnEvent?.Invoke(value);
        SignalPump();
    }

    private void EnqueueStateWithEventLocked(Problem problem,HealthEvent change)
    {
        outbox.RemoveAll(item=>item.Event is null&&item.Upsert?.Key==problem.Key);
        outbox.Add(new HealthPersist(Stored(problem),null,change));
    }

    private void EnqueueStateOnlyLocked(Problem problem)
    {
        var stored=Stored(problem);
        // Never replace an event-bearing item that the pump may already be
        // writing. The event belongs to the first observation of this episode
        // and must be appended exactly once. Persist the newer counter in a
        // separate state-only item behind it; this also lets the pump's
        // successful Remove(item) find the exact object it took from the queue.
        outbox.RemoveAll(item=>item.Event is null&&item.Remove is null&&item.Upsert?.Key==stored.Key);
        outbox.Add(new HealthPersist(stored,null,null));
    }

    private static StoredHealthProblem Stored(Problem problem)
        =>new(problem.Key,problem.Severity,problem.Text,problem.Cause,problem.Action,problem.Route,
            problem.FirstSeen,problem.LastSeen,problem.Count);

    private void RememberLocked(HealthEvent value)
    {
        history.Enqueue(value);
        while(history.Count>100)history.Dequeue();
    }

    private static HealthEvent Event(string key,string severity,string text,Problem problem,int count,string kind,DateTimeOffset time)
        =>new(key,severity,text,problem.Cause,problem.Action,problem.Route,kind,count,time);

    public HealthSnapshot Snapshot(string language="ru")
    {
        lock(gate)return new HealthSnapshot(
            issues.Values.Any(x=>Normal(x.Severity)=="red")?"red":issues.Count>0&&issues.Values.Any(x=>Normal(x.Severity)=="yellow")?"yellow":"green",
            LastSave,
            issues.Select(x=>new HealthIssue(x.Key,Normal(x.Value.Severity),NativeText.Health(language,x.Key,x.Value.Text),
                x.Value.Cause,x.Value.Action,x.Value.Route,x.Value.Count,x.Value.FirstSeen,x.Value.LastSeen)).ToArray());
    }

    public string Color()
    {
        lock(gate)return issues.Values.Any(x=>Normal(x.Severity)=="red")?"red":
            issues.Count>0&&issues.Values.Any(x=>Normal(x.Severity)=="yellow")?"yellow":"green";
    }

    public object[] History()
    {
        lock(gate)return history.Reverse().Select(x=>(object)new {key=x.Key.Split(':',2)[0],fullKey=x.Key,
            severity=x.Severity,time=x.Time,count=x.Count,eventKind=x.Event,text=x.Text}).ToArray();
    }

    private static string Normal(string severity)=>severity switch {"red" or "critical"=>"red","yellow" or "warning"=>"yellow",_=>"info"};

    // Human-readable cause/action for active problems and historical events.
    // Data and file names never become part of these catalogue strings.
    internal static (string Cause,string Action,string Route) Describe(string key,string text,string severity,
        string? cause=null,string? action=null,string? route=null)
    {
        var mapped=key switch
        {
            "setup" => ("Первоначальная настройка архива не завершена","Заверши мастер настройки или отложи его в разделе настроек","general"),
            "backup" or "backup-config" or "backup-retention" or "backup-integrity" => ("Резервная копия не завершена или её целостность не подтверждена","Проверь папку копий, свободное место и доступ к диску","backup"),
            "backup-sftp" or "backup-sftp-retention" => ("Отправка или ротация копии по SFTP не завершена","Проверь подключение SFTP, ключ и доступ к каталогу","backup"),
            "verify-files" or "integrity" or "attachment-coverage" => ("Сохранённый файл отсутствует или не прошёл проверку","Восстанови проверенную копию или проверь доступ к хранилищу","storage"),
            "agent-lan" or "pairing" => ("Подключение к архиву требует внимания","Проверь адрес, сертификат или подтверди запрос подключения","connections"),
            "journal" => ("Журнал событий временно недоступен","Проверь базу данных и повтори операцию","journal"),
            "request" => ("Запрос к архиву завершился ошибкой","Повтори действие; если ошибка повторяется, открой журнал","journal"),
            "database" => ("Нет связи с базой данных архива","Проверь, что PostgreSQL запущен и доступен; повтори операцию","journal"),
            "import:queue" => ("Очередь импорта временно недоступна","Проверь базу данных и повтори проверку импорта","imports"),
            "worker" => ("Фоновая служба остановилась","Перезапусти приложение и проверь журнал","tasks"),
            "codex" or "codex-root" or "codex-profiles" or "codex-images" => ("Сбор журналов Codex не завершён","Проверь папку Codex и соответствующий журнал","imports"),
            "model-job" => ("Задача LLM не завершена","Открой текущие задачи, проверь подключение модели и повтори или останови задачу","tasks"),
            "restore" => ("Восстановление архива из резервной копии не завершено","Проверь выбранную копию и свободное место","backup"),
            "storage-move" => ("Перенос или переключение рабочей папки архива не завершены","Проверь доступ к папкам и свободное место","storage"),
            _ when key.StartsWith("model-job:",StringComparison.Ordinal) => ("Задача LLM не завершена","Открой текущие задачи, проверь подключение модели и повтори или останови задачу","tasks"),
            _ when key.StartsWith("request:",StringComparison.Ordinal) => ("Запрос к архиву завершился ошибкой","Повтори действие; если ошибка повторяется, открой журнал","journal"),
            _ when key.StartsWith("import:",StringComparison.Ordinal) => ("Импорт требует проверки","Открой исходные выгрузки и журнал импорта","imports"),
            _ when key.StartsWith("source:",StringComparison.Ordinal) => ("Сборщик не подтвердил получение данных","Проверь подключение источника и его состояние","imports"),
            _ when key.StartsWith("integrity:",StringComparison.Ordinal) => ("Сохранённый файл отсутствует или повреждён","Восстанови файл из проверенной резервной копии","storage"),
            _ when key.StartsWith("codex:",StringComparison.Ordinal) => ("Журнал Codex не сохранён","Проверь доступ к файлу и папку Codex","imports"),
            _ => ("Состояние архива требует внимания","Открой журнал и проверь подробности","journal")
        };
        var level=Normal(severity);
        return (cause??mapped.Item1,action??mapped.Item2,route??mapped.Item3);
    }

    // Stable per-operation key for the Program middleware. A failure is
    // resolved only by a later successful request to this same method+path,
    // including a read request whose documented response succeeded.
    public static string RequestKey(string method,string path)
        =>"request:"+Ids.Hash(method.ToUpperInvariant()+" "+path);

    // Attach a database backend and load the active snapshot before normal
    // operation. Events generated before this call are kept in the outbox and
    // persisted in order after the snapshot has been merged.
    public Task InitializeAsync(ArchiveStore store,CancellationToken cancel=default)
        =>InitializeAsync(new ArchiveHealthBackend(store),cancel);

    internal async Task InitializeAsync(IHealthBackend persistence,CancellationToken cancel=default)
    {
        lock(pumpGate)
        {
            if(backend is not null||pump is not null)throw new InvalidOperationException("Хранилище Health уже подключено.");
            backend=persistence;
        }
        try
        {
            var loaded=await persistence.LoadProblemsAsync(cancel);
            MergeLoaded(loaded);
            bool staleJournal;
            lock(gate)staleJournal=issues.ContainsKey("journal");
            lock(pumpGate)pump=Task.Run(()=>PumpAsync(pumpCancel.Token));
            // The active snapshot was read through the same database path and
            // the pump is now running. A journal problem restored from the
            // previous process is stale; its resolved event is itself retried.
            if(staleJournal)Resolve("journal");
            return;
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw;}
        catch
        {
            // The pump retries loading before writing anything. The journal
            // problem itself is persisted once the database is reachable.
            lock(gate)needsLoad=true;
            MarkJournalFailure();
        }
        lock(pumpGate)pump=Task.Run(()=>PumpAsync(pumpCancel.Token));
    }

    private void MergeLoaded(StoredHealthProblem[] rows)
    {
        lock(gate)
        {
            foreach(var row in rows)
            {
                if(issues.ContainsKey(row.Key))continue;
                // Npgsql/PostgreSQL may render a stored timestamptz with the
                // local session offset. Persisted problems are rewritten as
                // an upsert; Npgsql only accepts DateTimeOffset with offset 0.
                // Normalize the instants once on load so a later Set/clear or
                // restart never leaves the journal pump retrying forever.
                issues[row.Key]=new Problem{Key=row.Key,Severity=row.Severity,Text=row.Text,Cause=row.Cause,
                    Action=row.Action,Route=row.Route,FirstSeen=row.FirstSeen.ToUniversalTime(),
                    LastSeen=row.LastSeen.ToUniversalTime(),Count=row.Count};
            }
            needsLoad=false;
        }
    }

    private void SignalPump()
    {
        if(pump is null)return;
        try{signal.Release();}catch(SemaphoreFullException){}
    }

    private void MarkJournalFailure()
    {
        bool active;
        lock(gate)active=issues.ContainsKey("journal");
        if(!active)
            Set("journal","yellow","Журнал событий временно недоступен. Новые события сохраняются и будут записаны повторно.");
    }

    private async Task PumpAsync(CancellationToken token)
    {
        var delay=RetryBaseDelay;
        while(!token.IsCancellationRequested)
        {
            HealthPersist? item=null;
            bool stop;
            lock(gate){stop=stopPumpRequested;if(outbox.Count>0)item=outbox[0];}
            if(item is null)
            {
                if(stop)return;
                try{await signal.WaitAsync(token);}catch(OperationCanceledException){return;}
                continue;
            }
            try
            {
                if(needsLoad)
                {
                    var loaded=await backend!.LoadProblemsAsync(token);
                    MergeLoaded(loaded);
                }
                await backend!.ApplyAsync(item,token);
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested){return;}
            catch
            {
                MarkJournalFailure();
                try{await Task.Delay(delay,token);}catch(OperationCanceledException){return;}
                var next=delay.TotalMilliseconds*2;
                delay=TimeSpan.FromMilliseconds(Math.Min(next,RetryMaxDelay.TotalMilliseconds));
                continue;
            }
            delay=RetryBaseDelay;
            bool hasJournal;
            lock(gate)
            {
                outbox.Remove(item);
                hasJournal=issues.ContainsKey("journal");
            }
            // A successfully committed write through this same database path
            // is the evidence that the journal itself is available again.
            if(hasJournal)Resolve("journal");
        }
    }

    // Stops accepting new pump work only after the current outbox is flushed.
    // Returns false if the database stayed unavailable for the whole budget.
    public async Task<bool> DrainAsync(TimeSpan? timeout=null,CancellationToken cancel=default)
    {
        Task? running;
        lock(pumpGate)running=pump;
        if(running is null)return true;
        lock(gate)stopPumpRequested=true;
        try{signal.Release();}catch(SemaphoreFullException){}
        var limit=timeout??TimeSpan.FromSeconds(15);
        try
        {
            await running.WaitAsync(limit,cancel);
            return true;
        }
        catch(TimeoutException)
        {
            pumpCancel.Cancel();
            return false;
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested)
        {
            pumpCancel.Cancel();
            return false;
        }
    }
}
