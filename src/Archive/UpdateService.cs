namespace Alexish.Archive;

internal sealed record UpdateCheckResult(string Status,string? Version,bool Newer,string Directory,DateTimeOffset CheckedAt);
internal sealed record UpdateSettingsEdit(string? Directory,bool? CheckEnabled,int? IntervalHours,bool? NetworkEnabled);
internal sealed record UpdateSettingsView(string? Directory,bool CheckEnabled,int IntervalHours,bool NetworkEnabled,
    bool NetworkAvailable,string CurrentVersion);
internal sealed record UpdateScheduleState(bool Enabled,string? Directory,int IntervalHours);

// Local installer checks, remembered folder, explicit opt-in schedule settings
// and readable journal results. Nothing here downloads or starts an installer:
// the familiar manual NSIS update remains the only installation path.
internal sealed class UpdateService
{
    internal const int MinIntervalHours=1,MaxIntervalHours=720,DefaultIntervalHours=24;
    internal const string JournalKey="update-check";
    private readonly string root;
    private readonly Settings settings;
    private readonly Health health;
    private readonly string currentVersion;
    private readonly Func<DateTimeOffset> clock;
    private readonly UpdateChannelPolicy policy;
    private readonly Func<UpdateChannelPolicy,UpdateChannel>? channelFactory;
    private readonly string networkDownloadDirectory;

    // Called after the remembered folder or schedule consent changes so a
    // running scheduler can re-evaluate its wait without polling.
    internal Action? ScheduleChanged { get; set; }

    internal UpdateService(string root,Settings settings,Health health,string currentVersion,
        Func<DateTimeOffset>? clock=null,UpdateChannelPolicy? policy=null,
        Func<UpdateChannelPolicy,UpdateChannel>? channelFactory=null,string? networkDownloadDirectory=null)
    {
        this.root=root;this.settings=settings;this.health=health;this.currentVersion=currentVersion;
        this.clock=clock??(()=>DateTimeOffset.UtcNow);
        this.policy=policy??UpdateChannelPolicy.Production;
        this.channelFactory=channelFactory;
        this.networkDownloadDirectory=networkDownloadDirectory??Path.Combine(Path.GetTempPath(),"AlexishArchive-updates");
    }

    internal bool NetworkAvailable=>policy.Configured;

    internal UpdateSettingsView View()=>new(settings.UpdateDirectory,settings.UpdateCheckEnabled,
        settings.UpdateCheckIntervalHours,settings.UpdateNetworkEnabled,NetworkAvailable,currentVersion);

    internal UpdateScheduleState ScheduleState()=>new(settings.UpdateCheckEnabled,settings.UpdateDirectory,
        settings.UpdateCheckIntervalHours);

    // The explicit check command. A supplied folder is validated and
    // remembered together with the result; later checks reuse it without a
    // folder dialog. Only the version in the installer name is compared.
    internal UpdateCheckResult Check(string? directory)
    {
        string target;
        try
        {
            var requested=string.IsNullOrWhiteSpace(directory)?settings.UpdateDirectory:directory;
            if(string.IsNullOrWhiteSpace(requested))throw new ArgumentException("Сначала выбери папку с установщиками.");
            target=ReleaseOrder.ValidateFolder(requested);
            if(!string.Equals(settings.UpdateDirectory,target,StringComparison.OrdinalIgnoreCase))Remember(target);
        }
        catch(Exception error) when(error is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            RecordFailure(error);
            throw;
        }
        UpdateCheckResult result;
        try
        {
            var version=ReleaseOrder.FindInstaller(target);
            var newer=version is not null&&ReleaseOrder.IsNewer(version,currentVersion);
            result=new(newer?"newer":version is null?"none":"current",version,newer,target,clock());
        }
        catch(Exception error) when(error is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            RecordFailure(error);
            throw;
        }
        RecordResult(result);
        return result;
    }

    // Scheduled checks exist only after voluntary consent, never run during
    // application start-up and never install anything. Failures are recorded
    // by Check and swallowed here so one unavailable folder cannot stop the
    // schedule loop.
    internal UpdateCheckResult? CheckScheduled(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(!settings.UpdateCheckEnabled||string.IsNullOrWhiteSpace(settings.UpdateDirectory))return null;
        try{return Check(null);}
        catch(Exception error) when(error is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException)
        {return null;}
    }

    internal void SavePreferences(UpdateSettingsEdit edit)
    {
        if(edit.CheckEnabled is not bool enabled||edit.IntervalHours is not int interval||edit.NetworkEnabled is not bool network)
            throw new ArgumentException("Укажи все параметры проверки обновлений.");
        if(interval is <MinIntervalHours or >MaxIntervalHours)
            throw new ArgumentException("Укажи интервал проверки обновлений от 1 до 720 часов.");
        var directory=string.IsNullOrWhiteSpace(edit.Directory)?null:ReleaseOrder.ValidateFolder(edit.Directory);
        if(enabled&&directory is null)throw new ArgumentException("Сначала выбери папку с установщиками.");
        if(network&&!policy.Configured)
            throw new InvalidOperationException("Сетевой канал обновлений не настроен: нет опубликованного HTTPS-источника и закреплённого сертификата подписи.");
        SettingsPersistence.Gate.Wait();
        try
        {
            SettingsPersistence.Update(settings,root,candidate=>
            {
                candidate.UpdateDirectory=directory;
                candidate.UpdateCheckEnabled=enabled;
                candidate.UpdateCheckIntervalHours=interval;
                candidate.UpdateNetworkEnabled=network;
            });
        }
        finally{SettingsPersistence.Gate.Release();}
        ScheduleChanged?.Invoke();
    }

    // Explicit network check. It is unreachable while no trusted source and
    // no pinned TLS/signing public keys are configured (the default), and it
    // only ever returns a verified offer; it never runs the installer.
    internal async Task<UpdateChannelOutcome> CheckNetworkAsync(CancellationToken cancel)
    {
        if(!settings.UpdateNetworkEnabled)throw new InvalidOperationException("Сетевой канал обновлений выключен.");
        if(!policy.Configured)
            throw new InvalidOperationException("Сетевой канал обновлений не настроен: нет опубликованного HTTPS-источника и закреплённого сертификата подписи.");
        var destination=networkDownloadDirectory;
        try
        {
            var channel=channelFactory is null?new UpdateChannel(policy):channelFactory(policy);
            var outcome=await channel.CheckAsync(currentVersion,destination,cancel);
            if(outcome.Status=="newer")
                health.Record(JournalKey,"Проверка обновлений: с доверенного HTTPS-источника проверена версия "+outcome.Version+".",
                    cause:"Доверенный HTTPS-источник",action:"Установи обновление вручную, запустив установщик.",route:"about");
            else
                health.Record(JournalKey,"Проверка обновлений: на доверенном HTTPS-источнике нет более новой версии.",
                    cause:"Доверенный HTTPS-источник",action:"Новая установка не требуется.",route:"about");
            return outcome;
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            RecordFailure(error);
            throw;
        }
    }

    private void Remember(string target)
    {
        SettingsPersistence.Gate.Wait();
        try{SettingsPersistence.Update(settings,root,candidate=>candidate.UpdateDirectory=target);}
        finally{SettingsPersistence.Gate.Release();}
        ScheduleChanged?.Invoke();
    }

    private void RecordResult(UpdateCheckResult result)
    {
        if(result.Status=="newer")
            health.Record(JournalKey,"Проверка обновлений: найден установщик новой версии "+result.Version+".",
                cause:"Локальная папка с установщиками",action:"Установи обновление вручную, запустив установщик.",route:"about");
        else if(result.Status=="current")
            health.Record(JournalKey,"Проверка обновлений: последний установщик в папке — "+result.Version+
                "; установленная версия не старее.",cause:"Локальная папка с установщиками",
                action:"Новая установка не требуется.",route:"about");
        else
            health.Record(JournalKey,"Проверка обновлений: в выбранной папке не найдено установщиков Alexish Archive.",
                cause:"Локальная папка с установщиками",action:"Выбери папку с установщиками Alexish Archive.",route:"about");
    }

    private void RecordFailure(Exception error)
    {
        var message=error.Message;
        if(message.Length>240)message=message[..240];
        health.Record(JournalKey,"Проверка обновлений не выполнена: "+message,
            cause:"Папка с установщиками не задана, недоступна или не читается",
            action:"Проверь папку с установщиками и повтори проверку.",route:"about",severity:"yellow",eventKind:"failed");
    }
}
