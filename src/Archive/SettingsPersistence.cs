using System.Text.Json;

namespace Alexish.Archive;

// One logical settings transaction at a time. Gate covers reading the
// current values, validation, related-file writes and replacing the shared
// Settings instance. Sync only protects the file replacement itself and is
// reentrant so Settings.Save can be called by an already gated operation.
internal static class SettingsPersistence
{
    internal static readonly SemaphoreSlim Gate=new(1,1);
    internal static readonly object Sync=new();
    private sealed class CrossProcessLease(Mutex mutex):IDisposable
    {
        private Mutex? _mutex=mutex;
        public void Dispose()
        {
            var mutex=Interlocked.Exchange(ref _mutex,null);
            if(mutex is null)return;
            try{mutex.ReleaseMutex();}finally{mutex.Dispose();}
        }
    }
    // The archive service and the tray supervisor are separate processes.
    // A per-archive named mutex serializes settings.json and its related
    // viewer-browser.json across both processes as well as across threads.
    // WaitOne is recursive for the owning thread, so nested writes work.
    internal static IDisposable CrossProcess(string root)
    {
        var normalized=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToLowerInvariant();
        var name=@"Local\AlexishArchive-"+Ids.Hash(normalized)[..20]+"-settings";
        var mutex=new Mutex(false,name);
        try
        {
            try{if(!mutex.WaitOne(TimeSpan.FromSeconds(60)))throw new TimeoutException("Не удалось дождаться сохранения настроек другим процессом архива.");}
            catch(AbandonedMutexException){}
            return new CrossProcessLease(mutex);
        }
        catch{mutex.Dispose();throw;}
    }
    internal static string Serialize(Settings settings)=>JsonSerializer.Serialize(settings,Settings.Json);
    internal static Settings Clone(Settings settings)=>
        JsonSerializer.Deserialize<Settings>(Serialize(settings),Settings.Json)
        ??throw new InvalidDataException("Не удалось подготовить копию настроек.");
    internal static void Write(string root,Settings settings)
    {
        using var lease=CrossProcess(root);
        lock(Sync)
            GuardedFiles.WriteAllTextAtomic(Path.Combine(root,"settings.json"),Serialize(settings),"запись настроек архива");
    }
    internal static void Update(Settings settings,string root,Action<Settings> change)
    {
        using var lease=CrossProcess(root);
        var candidate=Clone(settings);
        change(candidate);
        Write(root,candidate);
        settings.ReplaceWith(candidate);
    }
}
