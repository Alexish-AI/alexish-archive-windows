using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Alexish.Archive;

public sealed record ImportFolder(string Path,string Account="",bool Enabled=true);
public sealed record ImportSettings(ImportFolder[] Folders,bool Enabled=false,bool Paused=false,
    int Minutes=30,bool Notify=true,string Action="leave",string? Destination=null);
internal sealed record WatchTicket(string Path,long Length,long Ticks,string Rule,string Digest,
    bool Manual=false,bool Force=false,string? Action=null,string? Destination=null)
{
    internal static WatchTicket Parse(string value)
    {
        using var doc=JsonDocument.Parse(value);
        var root=doc.RootElement;
        return new(
            root.GetProperty("Path").GetString()!,
            root.GetProperty("Length").GetInt64(),
            root.GetProperty("Ticks").GetInt64(),
            root.GetProperty("Rule").GetString()!,
            root.GetProperty("Digest").GetString()!,
            root.TryGetProperty("Manual",out var manual)&&manual.ValueKind==JsonValueKind.True,
            root.TryGetProperty("Force",out var force)&&force.ValueKind==JsonValueKind.True,
            root.TryGetProperty("Action",out var action)&&action.ValueKind==JsonValueKind.String?action.GetString():null,
            root.TryGetProperty("Destination",out var destination)&&destination.ValueKind==JsonValueKind.String
                ?destination.GetString():null);
    }
}
internal sealed record ImportMarker(bool Manual=true,bool Force=false);
internal sealed record WatchProblem(string File,string Reason);
internal sealed record WatchFinishResult(string Action,string? Notice);
public sealed record ManualScanResult(string State,int Found,int NewImports,int AlreadyImported,string? Reason=null);
// Thrown only when parsing/recognition itself proved that an unchanged
// package is not a supported import. Storage and integrity failures during
// staging are deliberately not this type and must never populate the
// negative format cache.
internal sealed class ExportFormatException(string message,Exception inner):IOException(message,inner);

public sealed class ExportWatch
{
    private readonly ArchiveStore store;
    private readonly string config;
    private readonly TimeSpan stable;
    private readonly object gate=new();
    private ImportSettings current=new([]);
    private readonly SemaphoreSlim wake=new(0,1);
    private readonly SemaphoreSlim scanning=new(1,1);
    private int manual;
    private WatchProblem[] problems=[];
    private string? checking;
    private long checkedBytes,totalBytes;
    private int scanFilesTotal,scanFilesDone;
    private readonly System.Diagnostics.Stopwatch measuring=new();
    private DateTimeOffset? scanStarted;
    private DateTimeOffset? last;
    private CancellationTokenSource? active;
    private bool activeManual;
    // One notice per failure episode. The tray consumes the file asynchronously;
    // rewriting it on every 1.5 s retry would pop a new balloon each time.
    private bool failureNotified;
    private ImportSettings? manualRequest;
    private TaskCompletionSource<ManualScanResult>? manualWait;
    private ManualScanResult? lastManual;
    private readonly Dictionary<string,string> cache=new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string?> downloads;
    private readonly ReadOnlyFolderGuard readOnly;

    public ExportWatch(ArchiveStore store):this(store,Downloads,TimeSpan.FromSeconds(5)){}
    internal ExportWatch(ArchiveStore store,Func<string?> downloads,TimeSpan stable,ReadOnlyFolderGuard? readOnly=null)
    {
        this.store=store;this.downloads=downloads;this.stable=stable;
        this.readOnly=readOnly??ProtectedDownloads.Current;
        config=Path.Combine(store.ImportRoot,"import-watch.json");
        if(File.Exists(config))
        {
            try
            {
                var stored=JsonSerializer.Deserialize<ImportSettings>(File.ReadAllText(config),Settings.Json)!;
                current=Validate(stored,false);
                if(stored.Action is "move" or "copy"&&current.Action=="leave")
                    problems=[new("import-watch.json","readonly")];
            }
            catch(Exception){problems=[new("import-watch.json","settings")];}
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid folder,uint flags,IntPtr token,out IntPtr path);
    internal static string? Downloads()
    {
        var id=new Guid("374DE290-123F-4565-9164-39C4925E467B");
        // KF_FLAG_DONT_VERIFY. Merely suggesting the shell location must not
        // access the contents, create a folder or cause a network connection.
        var hr=SHGetKnownFolderPath(id,0x4000,IntPtr.Zero,out var ptr);
        try
        {
            var path=hr==0?Marshal.PtrToStringUni(ptr):null;
            return string.IsNullOrWhiteSpace(path)?null:Path.TrimEndingDirectorySeparator(path);
        }
        finally{Marshal.FreeCoTaskMem(ptr);}
    }

    internal static string Local(string path,bool mustExist=true)
    {
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||!char.IsAsciiLetter(path[0])||
            path[1]!=':'||path.AsSpan(2).Contains(':')||path.Contains(".."+Path.DirectorySeparatorChar))
            throw new ArgumentException("Выбери локальную папку.");
        path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var drive=new DriveInfo(Path.GetPathRoot(path)!);
        if(drive.DriveType!=DriveType.Fixed||path.Length<=3)throw new ArgumentException("Выбери папку на локальном диске.");
        if(mustExist)
        {
            var chain=new Stack<DirectoryInfo>();
            for(var d=new DirectoryInfo(path);d!=null;d=d.Parent)chain.Push(d);
            foreach(var d in chain)
                if(!d.Exists||(d.Attributes&FileAttributes.ReparsePoint)!=0)
                    throw new ArgumentException("Папка недоступна или содержит ссылку.");
        }
        return path;
    }
    private ImportSettings Validate(ImportSettings value,bool verify)
    {
        if(value?.Folders==null||value.Folders.Length>32||value.Minutes is <1 or >1440||
            value.Action is not ("leave" or "copy" or "move"))
            throw new ArgumentException("Проверь параметры наблюдения.");
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(store.ImportRoot));
        string Folder(string p,bool enabled)
        {
            p=Local(p,verify&&enabled);
            if(!paths.Add(p)||p.Equals(root,StringComparison.OrdinalIgnoreCase)||
                p.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase)||root.StartsWith(p+"\\",StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Выбери разные папки вне хранилища архива.");
            return p;
        }
        var folders=value.Folders.Select(f=>f?.Account==null||f.Account.Length>256?
            throw new ArgumentException("Проверь аккаунт."):f with{Path=Folder(f.Path,f.Enabled),Account=f.Account.Trim()}).ToArray();
        if(value.Enabled&&!folders.Any(f=>f.Enabled))throw new ArgumentException("Выбери папку для проверки.");
        var protectedSource=folders.Any(f=>f.Enabled&&readOnly.Contains(f.Path));
        if(value.Action=="move"&&protectedSource)
        {
            if(verify)throw new ArgumentException("Папка «Загрузки» доступна только для чтения: перемещение исходников запрещено. Выбери «оставить на месте» или «копировать».");
            value=value with{Action="leave",Destination=null};
        }
        var destination=value.Action=="leave"?null:Folder(value.Destination??"",true);
        if(destination is not null&&readOnly.Contains(destination))
        {
            if(verify)throw new ArgumentException("Папку «Загрузки» нельзя использовать как место назначения. Выбери папку вне «Загрузок».");
            value=value with{Action="leave",Destination=null};
            destination=null;
        }
        return value with {Folders=folders,Destination=destination};
    }
    public void Save(ImportSettings settings)
    {
        var validated=Validate(settings,true);
        lock(gate)
        {
            var temp=config+".tmp";
            using var root=GuardedDirectory.Pin(store.ImportRoot,"сохранение настроек наблюдения",readOnly);
            root.WriteAllText(Path.GetFileName(temp),JsonSerializer.Serialize(validated,Settings.Json),"сохранение настроек наблюдения");
            root.RenameFile(Path.GetFileName(temp),Path.GetFileName(config),true,"сохранение настроек наблюдения");
            current=validated;
            // Automatic rescans follow the saved settings. A one-time manual
            // check is a separate request and must finish even if settings
            // change while it is running.
            if(active!=null&&!activeManual)active.Cancel();
        }
        Wake();
    }
    internal string FilePath => config;
    internal ImportSettings Prepare(ImportSettings settings) => Validate(settings,true);
    internal string SerializePrepared(ImportSettings validated) => JsonSerializer.Serialize(validated,Settings.Json);
    internal IDisposable LockForTransaction()
    {
        Monitor.Enter(gate);
        return new TransactionGate(gate);
    }
    // Called while the transaction still owns the same monitor. The live
    // watcher state and wake-up are deliberately separated: a failed wizard
    // must not cancel a running scan or start a new automatic import.
    internal void CommitPrepared(ImportSettings validated)
    {
        current=validated;
        if(active!=null&&!activeManual)active.Cancel();
    }
    internal void WakeAfterCommit() => Wake();
    private sealed class TransactionGate(object monitor):IDisposable
    {
        public void Dispose() => Monitor.Exit(monitor);
    }
    internal ImportSettings SettingsSnapshot{get{lock(gate)return current;}}
    internal bool Paused=>SettingsSnapshot is not {Enabled:true,Paused:false};
    internal async Task<bool> Manual(Guid id)
    {
        await using var db=await store.Open(ArchiveStore.Human);
        var value=await db.Scalar<string>("SELECT discovery FROM archive.import_runs WHERE id=$1",id);
        var ticket=WatchTicket.Parse(value);
        var rule=SettingsSnapshot;
        return rule.Folders.Any(folder=>folder.Enabled && ticket.Rule==Ids.Hash(JsonSerializer.Serialize(
            new{folder,rule.Action,rule.Destination,requested=true})));
    }
    public object State()
    {
        lock(gate)
        {
            var seconds=measuring.Elapsed.TotalSeconds;
            var speed=active!=null&&seconds>0.3?checkedBytes/seconds:0;
            return new {settings=current,suggested=downloads(),last,lastManual,checking,checkedBytes,totalBytes,speed,startedAt=scanStarted,
                filesDone=scanFilesDone,filesTotal=scanFilesTotal,
                remaining=speed>0?(totalBytes-checkedBytes)/speed:0,running=active!=null,problems};
        }
    }
    private void Wake()
    {
        try{wake.Release();}catch(SemaphoreFullException){}
    }
    public void Request()
    {
        lock(gate)
        {
            if(!current.Folders.Any(f=>f.Enabled))throw new InvalidOperationException("Сначала выбери папку импорта.");
            // Capture the folder list, account labels and file action at the
            // moment the owner asks for a one-time check. Later settings
            // changes belong to automatic scanning and must not cancel it.
            manualRequest=current;
        }
        Interlocked.Exchange(ref manual,1);Wake();
    }
    public async Task<ManualScanResult> CheckAsync(CancellationToken cancel=default)
    {
        Task<ManualScanResult> pending;
        lock(gate)
        {
            if(!current.Folders.Any(f=>f.Enabled))
                return new ManualScanResult("no-folder",0,0,0);
            if(manualWait is not null)throw new InvalidOperationException("Проверка загрузок уже выполняется.");
            manualWait=new TaskCompletionSource<ManualScanResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            manualRequest=current;pending=manualWait.Task;
        }
        Interlocked.Exchange(ref manual,1);Wake();
        using var registration=cancel.Register(()=>{
            lock(gate){manualWait?.TrySetCanceled(cancel);manualWait=null;}
        });
        return await pending;
    }
    public void StopScan(){lock(gate)active?.Cancel();}
    internal void Notify(bool problem)
    {
        if(!SettingsSnapshot.Notify)return;
        try
        {
            var path=Path.Combine(store.ImportRoot,"import-notice.txt");
            if(problem || !File.Exists(path))
            {
                using var root=GuardedDirectory.Pin(store.ImportRoot,"запись уведомления наблюдения",readOnly);
                root.WriteAllText("import-notice.txt",problem?"attention":"saved","запись уведомления наблюдения");
            }
        }
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
    internal void NotifySummary(bool attention)
    {
        if(!SettingsSnapshot.Notify)return;
        try
        {
            var path=Path.Combine(store.ImportRoot,"import-notice.txt");
            if(attention || !File.Exists(path))
            {
                using var root=GuardedDirectory.Pin(store.ImportRoot,"запись уведомления наблюдения",readOnly);
                root.WriteAllText("import-notice.txt",attention?"attention":"saved","запись уведомления наблюдения");
            }
        }
        catch(IOException){}catch(UnauthorizedAccessException){}
    }

    internal async Task Run(CancellationToken stop)
    {
        while(!stop.IsCancellationRequested)
        {
            var rule=SettingsSnapshot;
            var watchers=new List<FileSystemWatcher>();
            try
            {
                if(rule.Enabled&&!rule.Paused)
                    foreach(var f in rule.Folders.Where(f=>f.Enabled))
                    {
                        try
                        {
                            var watcher=new FileSystemWatcher(Local(f.Path)){NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite|NotifyFilters.Size};
                            watchers.Add(watcher);
                            watcher.Created+=(_,_)=>Wake();
                            watcher.Renamed+=(_,_)=>Wake();
                            watcher.Changed+=(_,_)=>Wake();
                            watcher.Error+=(_,_)=>Wake();
                            watcher.EnableRaisingEvents=true;
                        }
                        catch(Exception e)when(e is IOException or ArgumentException or UnauthorizedAccessException){}
                    }
                var explicitScan=Interlocked.Exchange(ref manual,0)!=0;
                ImportSettings scanRule=rule;
                if(explicitScan)lock(gate){scanRule=manualRequest??rule;manualRequest=null;}
                if(explicitScan||rule.Enabled&&!rule.Paused)
                {
                    var outcome=await Scan(explicitScan,scanRule,stop);
                    if(explicitScan)
                    {
                        TaskCompletionSource<ManualScanResult>? waiter;
                        lock(gate){waiter=manualWait;manualWait=null;}
                        waiter?.TrySetResult(outcome??new ManualScanResult("error",0,0,0,"interrupted"));
                    }
                }
                lock(gate)failureNotified=false;
                await wake.WaitAsync(TimeSpan.FromMinutes(rule.Minutes),stop);
            }
            catch(OperationCanceledException)when(stop.IsCancellationRequested){return;}
            catch(Exception error)
            {
                lock(gate){manualWait?.TrySetException(error);manualWait=null;}
                bool first;
                lock(gate)
                {
                    problems=[new("","failed")];
                    first=!failureNotified;
                    failureNotified=true;
                }
                if(first)Notify(true);
                if(!stop.IsCancellationRequested)await Task.Delay(1500,CancellationToken.None);
            }
            finally{foreach(var watcher in watchers)watcher.Dispose();}
        }
    }

    private static bool Candidate(FileInfo info) => info.Exists && info.Length is >0 and <=ExportPackage.MaxFile &&
        (info.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Temporary|FileAttributes.Offline|FileAttributes.System))==0 &&
        !info.Name.StartsWith('.') && !info.Name.StartsWith('~') &&
        info.Extension.ToLowerInvariant() is not (".tmp" or ".crdownload" or ".part" or ".partial" or ".download" or ".opdownload" or ".filepart");

    private async Task<bool> StagePackage(FileStream input,string? provider,ImportFolder folder,ImportSettings rule,
        FileInfo f,bool requested,List<WatchProblem> warnings,CancellationToken token)
    {
        input.Position=0;
        var recognizing=true;
        try
        {
            using var package=new ExportPackage(input,provider);
            lock(gate){checking=f.Name;checkedBytes=0;totalBytes=package.Bytes;measuring.Restart();}
            await package.Inspect(provider,token,n=>{Interlocked.Exchange(ref checkedBytes,n);return Task.CompletedTask;});
            input.Position=0;
            var digest=package.Mixed?"scoped:"+package.ScopeFingerprint():
                Convert.ToHexStringLower(await SHA256.HashDataAsync(input,token));
            var account=folder.Account;
            if(account.Length==0)
            {
                // Takeout activities omit the owner. Never pool unrelated Google
                // accounts under a shared default or infer one from prompts.
                if(package.Identity!=null)account=await store.DiscoverImportAccount(package.Source,package.Identity);
                else if(package.Source=="Gemini")account="takeout-"+Ids.Hash(digest)[..24];
                else throw new InvalidDataException("account");
            }
            var handling=package.Mixed?"leave":rule.Action;
            var ticket=new WatchTicket(f.FullName,f.Length,f.LastWriteTimeUtc.Ticks,
                Ids.Hash(JsonSerializer.Serialize(new{folder,rule.Action,rule.Destination,requested})),digest,
                Manual:requested,Force:requested,Action:handling,Destination:handling=="leave"?null:rule.Destination);
            var discovery=JsonSerializer.Serialize(ticket);
            recognizing=false;
            await using var session=await store.Open(ArchiveStore.Human);
            // A second name or a manual scan must not queue the same archive twice.
            // Copy and move still require the exact verified original ticket.
            var known=await session.Scalar<bool>("""
                SELECT EXISTS(SELECT FROM archive.import_runs i JOIN archive.source_files f ON f.id=i.source_file
                  WHERE i.format_version=$1 AND i.source=$2 AND i.account=$3 AND NOT i.cancelled
                  AND (i.discovery=$4 OR ($5 AND i.state IN ('queued','running','handling','done','partial')
                    AND i.error IS NULL AND (f.sha256=$6 OR i.discovery::jsonb->>'Digest'=$6))))
                """,ImportService.Version,package.Source,account,discovery,handling=="leave",digest);
            if(!known)
            {
                input.Position=0;
                await store.StageImport(package.Source,account,f.Name,package.IsZip?"application/zip":"application/json",
                    input,token,discovery,handling);
                return true;
            }
            return false;
        }
        catch(Exception e) when(recognizing&&e.Message!="account"&&
            (e is InvalidDataException or JsonException or ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException or OverflowException))
        {
            throw new ExportFormatException(e.Message,e);
        }
    }

    internal Task Scan(bool requested,CancellationToken stop)=>Scan(requested,SettingsSnapshot,stop);
    private async Task<ManualScanResult?> Scan(bool requested,ImportSettings rule,CancellationToken stop)
    {
        await scanning.WaitAsync(stop);
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(stop);
        var token=cancel.Token;
        lock(gate){active=cancel;activeManual=requested;scanStarted=DateTimeOffset.UtcNow;checkedBytes=0;totalBytes=0;measuring.Restart();}
        var warnings=new List<WatchProblem>();
        var recognized=0;var added=0;var already=0;
        try
        {
            if(!requested&&(!rule.Enabled||rule.Paused))return null;
            var pending=new List<(ImportFolder Folder,FileInfo File,string Stamp)>();
            var present=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var folder in rule.Folders.Where(f=>f.Enabled))
            {
                try
                {
                    foreach(var f in new DirectoryInfo(Local(folder.Path)).EnumerateFiles())
                    {
                        token.ThrowIfCancellationRequested();
                        if(!Candidate(f))continue;
                        present.Add(f.FullName);
                        var stamp=Ids.Hash(JsonSerializer.Serialize(new{f.Length,f.LastWriteTimeUtc,f.CreationTimeUtc,folder,rule.Action,rule.Destination}));
                        if(requested||cache.GetValueOrDefault(f.FullName)!=stamp)pending.Add((folder,f,stamp));
                    }
                }
                catch(Exception e)when(e is IOException or ArgumentException or UnauthorizedAccessException)
                {warnings.Add(new(folder.Path,"folder"));}
            }
            foreach(var path in cache.Keys.Where(p=>!present.Contains(p)).ToList()) cache.Remove(path);
            lock(gate){scanFilesTotal=pending.Count;scanFilesDone=0;}
            if(pending.Count>0)await Task.Delay(stable,token);
            foreach(var (folder,f,stamp) in pending)
            {
                // Yield between packages so a queued backup or import can start.
                await store.MaintenanceGate.WaitAsync(token);
                try
                {
                    Local(folder.Path);
                    var info=new FileInfo(f.FullName);
                    if(!Candidate(info))continue;
                    if(info.Length!=f.Length||info.LastWriteTimeUtc!=f.LastWriteTimeUtc)
                    { Wake(); continue; }
                    if(info.LastWriteTimeUtc>DateTime.UtcNow-stable)
                    { if(info.LastWriteTimeUtc<=DateTime.UtcNow)Wake(); continue; }
                    await using var input=new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true);
                    if(!ExportPackage.Potential(input)){cache[f.FullName]=stamp;continue;}
                    if(!ExportPackage.HasImportData(input)){cache[f.FullName]=stamp;continue;}
                    input.Position=0;
                    var providers=input.ReadByte()=='P'?ExportPackage.AvailableProviders(input):Array.Empty<string>();
                    input.Position=0;
                    if(providers.Length>1)
                    {
                        var complete=true;
                        var cacheable=true;
                        foreach(var provider in providers)
                        {
                            try
                            {
                                var providerAdded=await StagePackage(input,provider,folder,rule,f,requested,warnings,token);
                                recognized++;
                                if(providerAdded)added++;else already++;
                            }
                            catch(OperationCanceledException){throw;}
                            catch(ExportFormatException)
                            {
                                complete=false;
                                if(warnings.Count<100)warnings.Add(new(f.Name,"format"));
                            }
                            catch(InvalidDataException e) when(e.Message=="account")
                            {
                                complete=false;cacheable=false;
                                if(warnings.Count<100)warnings.Add(new(f.Name,"account"));
                            }
                            catch(Exception e)when(e is InvalidDataException or JsonException or ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException or OverflowException)
                            {
                                complete=false;cacheable=false;
                                if(warnings.Count<100)warnings.Add(new(f.Name,"storage"));
                            }
                            catch(Exception e)when(e is IOException or UnauthorizedAccessException)
                            {
                                complete=false;
                                cacheable=false;
                                if(warnings.Count<100)warnings.Add(new(f.Name,"storage"));
                            }
                            finally{input.Position=0;}
                        }
                        if(complete||cacheable)cache[f.FullName]=stamp;
                        continue;
                    }
                    var wasAdded=await StagePackage(input,null,folder,rule,f,requested,warnings,token);
                    recognized++;
                    if(wasAdded)added++;else already++;
                    cache[f.FullName]=stamp;
                }
                catch(OperationCanceledException){throw;}
                catch(ExportFormatException)
                {
                    // Only a confirmed parser/recognition rejection is a
                    // negative format result for unchanged bytes and metadata.
                    cache[f.FullName]=stamp;
                    if(warnings.Count<100)warnings.Add(new(f.Name,"format"));
                }
                catch(InvalidDataException e) when(e.Message=="account")
                {
                    if(warnings.Count<100)warnings.Add(new(f.Name,"account"));
                }
                catch(Exception e)when(e is InvalidDataException or JsonException or ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException or OverflowException)
                {
                    // Integrity/storage/state failures are visible and leave
                    // the file eligible for the next automatic pass.
                    if(warnings.Count<100)warnings.Add(new(f.Name,"storage"));
                }
                catch(Exception e)when(e is IOException or UnauthorizedAccessException)
                {if(warnings.Count<100)warnings.Add(new(f.Name,"storage"));}
                finally{store.MaintenanceGate.Release();Interlocked.Increment(ref scanFilesDone);}
            }
            bool alert;
            lock(gate)
            {
                alert=warnings.Any(w=>w.Reason!="format"&&!problems.Contains(w));
                problems=warnings.ToArray();last=DateTimeOffset.UtcNow;
            }
            ManualScanResult? manualOutcome=null;
            if(requested)
            {
                var serious=warnings.FirstOrDefault(w=>w.Reason!="format");
                manualOutcome=serious is not null
                    ?new ManualScanResult("error",recognized,added,already,serious.Reason)
                    :added>0?new ManualScanResult("new",recognized,added,already)
                    :recognized>0&&already>0?new ManualScanResult("already",recognized,added,already)
                    :new ManualScanResult("empty",recognized,added,already);
                lock(gate)lastManual=manualOutcome;
            }
            if(alert)Notify(true);
            return manualOutcome;
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){return null;}
        finally
        {
            lock(gate){checking=null;active=null;activeManual=false;scanStarted=null;}
            scanning.Release();
        }
    }

    internal async Task<WatchFinishResult> Finish(JsonElement job,AttachmentInfo blob,bool zip,CancellationToken token)
    {
        var ticket=WatchTicket.Parse(job.GetProperty("discovery").GetString()!);
        var handling=job.GetProperty("handling").GetString();
        if(ticket.Digest!=blob.Sha256)throw new IOException();
        if(handling is not ("copy" or "move"))throw new IOException();
        readOnly.EnsureUsable("запись выгрузки");
        var sourceProtected=readOnly.Contains(ticket.Path);
        if(ticket.Destination is not null&&readOnly.Contains(ticket.Destination))
            return new("leave","readonly-destination");
        var notice=sourceProtected&&handling=="move"?"readonly-source":null;
        ImportSettings? currentRule=null;
        string action;
        string? destination;
        if(sourceProtected&&handling=="move")
        {
            // A queued move from Downloads is converted to a copy using the
            // destination captured in its ticket. If no safe destination is
            // available, the original is left in place and the job reports
            // the protected read-only mode instead of deleting anything.
            if(ticket.Destination is null)return new("leave","readonly-source");
            try{destination=Local(ticket.Destination);}
            catch(Exception error)when(error is ArgumentException or IOException or UnauthorizedAccessException)
            {return new("leave","readonly-source");}
            if(readOnly.Contains(destination))return new("leave","readonly-destination");
            action="copy";
        }
        else if(ticket.Manual)
        {
            // A manual one-time check uses the action captured in its ticket.
            // Saving unrelated auto-import settings must not turn a verified
            // copy or move into a skipped operation.
            if(ticket.Action is not ("copy" or "move")||ticket.Destination is null||handling!=ticket.Action)
                throw new IOException();
            var folder=new ImportFolder(Path.GetDirectoryName(ticket.Path)!);
            Local(folder.Path);
            action=ticket.Action;
            destination=ticket.Destination;
        }
        else
        {
            var rule=SettingsSnapshot;
            currentRule=rule;
            var folder=rule.Folders.SingleOrDefault(f=>f.Enabled&&f.Path.Equals(Path.GetDirectoryName(ticket.Path),StringComparison.OrdinalIgnoreCase));
            if(folder==null||rule.Destination==null||rule.Action=="leave"||
                handling!=rule.Action||
                !new[]{true,false}.Any(requested=>ticket.Rule==Ids.Hash(JsonSerializer.Serialize(new{folder,rule.Action,rule.Destination,requested})) &&
                    (requested||rule.Enabled&&!rule.Paused)))throw new IOException();
            Local(folder.Path);
            action=rule.Action;
            destination=rule.Destination;
        }
        var dest=Local(destination);
        if(readOnly.Contains(dest))return new("leave","readonly-destination");
        var outputName=blob.Sha256+(zip?".zip":".json");
        var output=Path.Combine(dest,outputName);
        var temporaryName=".alexish-"+Guid.NewGuid().ToString("N")+".tmp";
        using var targetDirectory=GuardedDirectory.Pin(dest,"запись выгрузки",readOnly,needDelete:false);
        if(!File.Exists(output))
        {
            try
            {
                await using(var source=File.OpenRead(Path.Combine(store.BlobDirectory,blob.Sha256)))
                await using(var target=targetDirectory.OpenNewFile(temporaryName,FileShare.None,"запись выгрузки"))
                {
                    await source.CopyToAsync(target,token);
                    target.Flush(true);
                }
                targetDirectory.RenameFile(temporaryName,outputName,false,"запись выгрузки");
            }
            finally
            {
                try{_=targetDirectory.TryDeleteFile(temporaryName,"запись выгрузки");}
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        await using var copy=targetDirectory.OpenExistingFile(outputName,FileAccess.Read,FileShare.Read,"проверка выгрузки");
        if(copy.Length!=blob.Size||Convert.ToHexStringLower(await SHA256.HashDataAsync(copy,token))!=blob.Sha256)
            throw new InvalidDataException("integrity");
        if(action=="copy")return new("copy",notice);
        if(readOnly.Contains(ticket.Path))return new("copy","readonly-source");
        var info=new FileInfo(ticket.Path);
        if(!Candidate(info)||info.Length!=ticket.Length||info.LastWriteTimeUtc.Ticks!=ticket.Ticks)throw new IOException();
        // Open the source relative to a pinned parent directory, validate the
        // handle itself (reparse points, protected path, hard links) and mark
        // that same handle for deletion. No delete-by-path gap and no
        // overwriting of an existing destination.
        var parentPath=Path.GetDirectoryName(ticket.Path)??throw new IOException();
        using var sourceDirectory=GuardedDirectory.Pin(parentPath,"перемещение исходника",readOnly);
        await using var original=sourceDirectory.OpenExistingForDeletion(Path.GetFileName(ticket.Path),"перемещение исходника");
        if(original.Length!=ticket.Length)throw new IOException();
        if(Convert.ToHexStringLower(await SHA256.HashDataAsync(original,token))!=blob.Sha256)
            throw new InvalidDataException("integrity");
        lock(gate)
        {
            token.ThrowIfCancellationRequested();
            if(currentRule!=null&&current!=currentRule)throw new IOException();
            SafeNative.DeleteHandle(original.SafeFileHandle,"перемещение исходника");
        }
        return new("move",null);
    }
}
