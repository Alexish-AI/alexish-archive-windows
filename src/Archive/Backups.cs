using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Alexish.Archive;

public sealed partial class Backups(PostgresRuntime pg,ArchiveStore store,Settings settings,Health health,WorkspacePreferences? workspacePreferences=null,WorkspaceOperations? operations=null,ReadOnlyFolderGuard? guard=null)
{
  private readonly SemaphoreSlim backupGate=new(1,1);
  private readonly ReadOnlyFolderGuard readOnly=guard??ProtectedDownloads.Current;
  internal static void SyncHealth(Settings settings,Health health)
  {
      if(!settings.BackupEnabled)
      {
          health.Resolve("backup-config");health.Resolve("backup");
      }
      else if(settings.BackupIntervalHours>0&&string.IsNullOrWhiteSpace(settings.BackupDirectory))
          health.Set("backup-config","yellow","Автоматическое резервирование включено, но не выбрана папка резервных копий.");
      else health.Resolve("backup-config");
      // A failed previous SFTP upload is a real unresolved delivery fact, not
      // a scheduler warning. Keep it (and its history) when automatic backups
      // are disabled, but describe the schedule state explicitly so the user
      // can tell that no automatic retry is running.
      var sftp=health.Snapshot("ru").Issues.FirstOrDefault(issue=>issue.Key=="backup-sftp");
      if(sftp is not null)
      {
          var desired=settings.BackupEnabled
              ?"Копия сохранена локально. Отправка на SFTP не завершена."
              :"Предыдущая резервная копия сохранена локально, но не отправлена по SFTP. Автоматическое резервирование выключено.";
          if(sftp.Text!=desired||sftp.Route!="backup")
              health.Set("backup-sftp","yellow",desired,
                  cause:settings.BackupEnabled?null:"Последняя отправка SFTP завершилась ошибкой; автоматическое резервирование выключено",
                  action:settings.BackupEnabled?null:"Проверь подключение SFTP; создай копию вручную или включи автоматическое резервирование",
                  route:"backup");
      }
  }

    public static async Task<long?> ListedSize(string directory,CancellationToken cancel)
    {
        try
        {
            var backup=await BackupManifest.Read(directory,cancel);
            var bytes=new FileInfo(Path.Combine(directory,"manifest.json")).Length;
            foreach(var file in backup.Contents()) bytes=checked(bytes+file.Size);
            if(backup.Contents().Any(file=>file.File=="settings-portable.json"))return bytes;
            var preferences=new FileInfo(Path.Combine(directory,"settings-portable.json"));
            return preferences.Exists ? checked(bytes+preferences.Length) : bytes;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or OverflowException)
        {
            return null;
        }
    }

    public async Task<string> Create(string destination)
        => (await CreateConfigured(destination,null,CancellationToken.None)).Path;

    internal async Task<BackupResult> CreateConfigured(string destination,SftpSettings? remote,CancellationToken cancel,
        WorkspaceOperations.Operation? progress=null)
    {
        await backupGate.WaitAsync(cancel);
        try
        {
            if(string.IsNullOrWhiteSpace(destination))throw new ArgumentException("Выбери папку локальных резервных копий.",nameof(destination));
            destination=Path.GetFullPath(destination);
            readOnly.EnsureWritable(destination,"резервная копия архива");
            await store.MaintenanceGate.WaitAsync(cancel);
            string final;
            try{final=await Copy(destination,progress,cancel);}
            finally{store.MaintenanceGate.Release();}
            progress?.Report("retention");
            var keep=settings.BackupRetentionDays;
            if(keep is >0 and <=3650)
            {
                try { await Expire(destination,final,keep);health.Clear("backup-retention"); }
                catch(Exception error) when(error is IOException or UnauthorizedAccessException)
                { health.Set("backup-retention","yellow","Копия сохранена. Не удалось завершить удаление просроченных копий."); }
            }
            else health.Clear("backup-retention");
            if(remote is null)return new(final,null);
            progress?.Report("uploading");
            return new(final,await SendToSftp(remote,final,keep,cancel,progress));
        }
        finally { backupGate.Release(); }
    }

    private async Task<bool> SendToSftp(SftpSettings remote,string path,int days,CancellationToken cancel,WorkspaceOperations.Operation? progress=null)
    {
        var sftp=new SftpBackups(remote,settings.BackupSetId,settings.BackupRecoveryKey);
        try { await sftp.Upload(path,cancel,(done,total)=>progress?.Report("uploading",done,total)); }
        catch(Exception error) when(SftpFailure(error))
        {
            health.Set("backup-sftp","yellow","Копия сохранена локально. Отправка на SFTP не завершена.");
            return false;
        }
        health.Clear("backup-sftp");
        try{await sftp.Expire(Path.GetFileName(path),days,cancel);health.Clear("backup-sftp-retention");}
        catch(Exception error) when(SftpFailure(error))
        {health.Set("backup-sftp-retention","yellow","Копия SFTP сохранена. Не удалось завершить удаление просроченных копий.");}
        return true;
    }

    internal static bool SftpFailure(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or
        Renci.SshNet.Common.SshException or TimeoutException or System.Net.Sockets.SocketException or CryptographicException or JsonException or OverflowException;

    internal static byte[] PortableSettings(Settings settings)=>JsonSerializer.SerializeToUtf8Bytes(
        new PortableSettingsData(1,settings.CodexRoot,settings.BackupDirectory,settings.BackupIntervalHours,
            settings.BackupRetentionDays,settings.Language,settings.OpenOnStartup,settings.NotifyProblems,
            settings.NotifyBackups,settings.CollectionPaused,settings.SetupComplete,settings.ExtensionOrigins,
            settings.BackupSetId,settings.BackupEnabled,true),Settings.Json);

    internal static async Task ApplyPortableSettings(Settings target,string backupDirectory,BackupManifest backup,
        string targetDirectory,CancellationToken cancel=default)
    {
        if(backup.PortableSettings is { } portable)await portable.Verify(backupDirectory,cancel);
        var path=Path.Combine(backupDirectory,"settings-portable.json");
        if(!File.Exists(path))return;
        await using var stream=File.OpenRead(path);
        var data=await JsonSerializer.DeserializeAsync<PortableSettingsData>(stream,Settings.Json,cancel) ??
            throw new InvalidDataException("Файл переносимых настроек повреждён.");
        if(data.Format!=1)throw new InvalidDataException("Версия переносимых настроек не поддерживается.");
        target.CodexRoot=data.CodexRoot;
        target.BackupDirectory=data.BackupDirectory is not null&&!ProtectedDownloads.IsInside(data.BackupDirectory)
            ?data.BackupDirectory:null;
        target.BackupEnabled=data.BackupEnabled??!string.IsNullOrWhiteSpace(target.BackupDirectory);
        if(data.BackupIntervalHours is { } hours)
        {
            if(hours is <0 or >720)throw new InvalidDataException("Интервал резервного копирования вне допустимого диапазона.");
            target.BackupIntervalHours=hours;
        }
        if(data.BackupRetentionDays is { } days)
        {
            if(days is <0 or >3650)throw new InvalidDataException("Срок хранения резервных копий вне допустимого диапазона.");
            target.BackupRetentionDays=days;
        }
        if(data.Language is {Length:>0 and <=16} language)target.Language=InterfaceLanguages.NormalizeStored(language);
        if(data.OpenOnStartup is { } open)target.OpenOnStartup=open;
        if(data.NotifyProblems is { } problems)target.NotifyProblems=problems;
        if(data.NotifyBackups is { } backups)target.NotifyBackups=backups;
        if(data.CollectionPaused is { } paused)target.CollectionPaused=paused;
        if(data.SetupComplete is { } setup)target.SetupComplete=setup;
        if(data.ExtensionOrigins is { } origins)target.ExtensionOrigins=origins;
        if(data.BackupSetId is { } setId && setId!=Guid.Empty)target.BackupSetId=setId;
        else if(backup.BackupSetId is { } backupSet && backupSet!=Guid.Empty)target.BackupSetId=backupSet;
        target.Save(targetDirectory);
    }

    private sealed record PortableSettingsData(int Format,string? CodexRoot=null,string? BackupDirectory=null,
        int? BackupIntervalHours=null,int? BackupRetentionDays=null,string? Language=null,bool? OpenOnStartup=null,
        bool? NotifyProblems=null,bool? NotifyBackups=null,bool? CollectionPaused=null,bool? SetupComplete=null,
        string[]? ExtensionOrigins=null,Guid? BackupSetId=null,bool? BackupEnabled=null,
        bool? ModelConnectionsMustBeReapproved=null);

    internal async Task<string> Copy(string destination,WorkspaceOperations.Operation? progress,CancellationToken cancel=default)
    {
        const string operation="резервная копия архива";
        var created=DateTimeOffset.UtcNow;
        var finalName="archive-"+created.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N")[..6];
        var tempName=finalName+".incomplete";
        await store.WriteGate.WaitAsync();
        GuardedDirectory? destinationDirectory=null,tempDirectory=null;
        try
        {
            destinationDirectory=GuardedDirectory.PinOrCreate(destination,operation,readOnly);
            tempDirectory=destinationDirectory.CreateNewDirectory(tempName,operation);
            var temp=tempDirectory.FullPath;
            cancel.ThrowIfCancellationRequested();
            progress?.Report("database");
            await pg.BackupDatabase(Path.Combine(temp,"archive.dump"));
            cancel.ThrowIfCancellationRequested();
            var files=new List<BackupFile>();
            await using var session=await store.Open(ArchiveStore.Human);
            var expected=await session.Rows("SELECT jsonb_build_object('sha256',sha256,'size',size) FROM (SELECT sha256,size FROM archive.attachments UNION SELECT sha256,size FROM archive.source_files) f GROUP BY sha256,size");
            var total=expected.Sum(entry=>Math.Max(1L,entry.GetProperty("size").GetInt64()));
            long done=0;
            progress?.Report("copying",0,total);
            using(var blobs=tempDirectory.CreateNewDirectory("blobs",operation))
            {
                foreach(var entry in expected)
                {
                    cancel.ThrowIfCancellationRequested();
                    var name=entry.GetProperty("sha256").GetString()!;var file=Path.Combine(store.BlobDirectory,name);
                    if(!File.Exists(file)){health.Set("backup-integrity","red","Не найден файл вложения: полная резервная копия невозможна.");throw new FileNotFoundException("Отсутствует файл вложения",name);}
                    blobs.CopyFileFrom(file,name,operation);
                    await using var stream=blobs.OpenExistingFile(name,FileAccess.Read,FileShare.Read,"проверка резервной копии");
                    var hash=Convert.ToHexStringLower(await SHA256.HashDataAsync(stream));
                    if(hash!=name||stream.Length!=entry.GetProperty("size").GetInt64()){health.Set("backup-integrity","red","Файл вложения повреждён: полная резервная копия невозможна.");throw new InvalidDataException("Контрольная сумма или размер файла не совпали");}
                    files.Add(new("blobs/"+name,hash,stream.Length));
                    done+=Math.Max(1L,stream.Length);
                    progress?.Report("copying",done,total);
                }
            }
            cancel.ThrowIfCancellationRequested();
            progress?.Report("finalizing");
            string dumpHash;long dumpSize;
            await using(var dump=tempDirectory.OpenExistingFile("archive.dump",FileAccess.Read,FileShare.Read,"проверка резервной копии"))
            {
                dumpHash=Convert.ToHexStringLower(await SHA256.HashDataAsync(dump));dumpSize=dump.Length;
            }
            const string workspaceFile = "workspace-ui.json";
            var workspace = JsonSerializer.SerializeToUtf8Bytes(workspacePreferences is null ? [] : await workspacePreferences.Read(),Settings.Json);
            tempDirectory.WriteAllBytes(workspaceFile,workspace,operation);
            var portable=PortableSettings(settings);
            tempDirectory.WriteAllBytes("settings-portable.json",portable,operation);
            var manifest=new BackupManifest(1,created,new("archive.dump",dumpHash,dumpSize),files.ToArray(),
                new(workspaceFile,Convert.ToHexStringLower(SHA256.HashData(workspace)),workspace.LongLength),settings.BackupSetId,false,
                new("settings-portable.json",Convert.ToHexStringLower(SHA256.HashData(portable)),portable.LongLength));
            tempDirectory.WriteAllText("manifest.json",JsonSerializer.Serialize(manifest,Settings.Json),operation);
            cancel.ThrowIfCancellationRequested();
            tempDirectory.RenameTo(finalName,false,operation);
            health.Clear("backup");health.Clear("backup-integrity");
            health.Record("backup","Резервная копия архива создана.",cause:"Копия базы данных и оригиналов сохранена и проверена",
        action:"Храни копию в недоступном для изменений месте",route:"backup",eventKind:"completed");
            return Path.Combine(destination,finalName);
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested)
        {
            try
            {
                if(tempDirectory is not null)
                {
                    tempDirectory.DeleteTree(operation);
                    tempDirectory.DeleteEmpty(operation);
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            throw;
        }
        catch{health.Set("backup","yellow","Резервная копия не завершена");throw;}
        finally
        {
            tempDirectory?.Dispose();
            destinationDirectory?.Dispose();
            store.WriteGate.Release();
        }
    }

    [GeneratedRegex("^archive-[0-9]{8}-[0-9]{6}-[0-9a-f]{6}$",RegexOptions.CultureInvariant)]
    internal static partial Regex ManagedBackupName();

    private async Task Expire(string destination,string newest,int days)
    {
        if(settings.BackupSetId==Guid.Empty || IsRedirected(new DirectoryInfo(destination)))return;
        const string operation="удаление просроченных резервных копий";
        using var destinationDirectory=GuardedDirectory.Pin(destination,operation,readOnly,needDelete:false);
        var deadline=DateTimeOffset.UtcNow.AddDays(-days);
        var newestName=Path.GetFileName(newest);
        foreach(var entry in new DirectoryInfo(destinationDirectory.FullPath).EnumerateDirectories("archive-*"))
        {
            if(entry.Name.Equals(newestName,StringComparison.OrdinalIgnoreCase) || !ManagedBackupName().IsMatch(entry.Name) ||
                (entry.Attributes&FileAttributes.ReparsePoint)!=0)continue;
            BackupManifest manifest;
            try { manifest=await BackupManifest.Read(entry.FullName); }
            catch(Exception error) when(error is IOException or JsonException or InvalidDataException) { continue; }
            if(manifest.BackupSetId!=settings.BackupSetId || !IsExpiredStamp(entry.Name,manifest.Created,deadline))continue;

            var files=manifest.Contents().Select(file=>file.File.Replace('/','\\')).ToHashSet(StringComparer.Ordinal);
            files.Add("manifest.json");files.Add("settings-portable.json");
            var blobs=new DirectoryInfo(Path.Combine(entry.FullName,"blobs"));
            if(!blobs.Exists || (blobs.Attributes&FileAttributes.ReparsePoint)!=0 ||
                !OnlyKnownFiles(entry,entry.FullName,files,blobs.FullName) || !OnlyKnownFiles(blobs,entry.FullName,files,null) || files.Count!=0)
                continue;

            // Claim a complete entry before deleting. Any interruption leaves a visibly incomplete expiration.
            using var claimed=destinationDirectory.OpenExistingDirectory(entry.Name,needDelete:true,operation);
            claimed.RenameTo(entry.Name+".expired",false,operation);
            foreach(var file in manifest.Contents())_=claimed.TryDeleteFile(file.File.Replace('/','\\'),operation);
            claimed.DeleteDirectory("blobs",false,operation);
            _=claimed.TryDeleteFile("settings-portable.json",operation);
            _=claimed.TryDeleteFile("manifest.json",operation);
            claimed.DeleteEmpty(operation);
        }
    }

    private static bool OnlyKnownFiles(DirectoryInfo directory,string root,HashSet<string> expected,string? knownSubdirectory)
    {
        foreach(var entry in directory.EnumerateFileSystemInfos())
        {
            if((entry.Attributes&FileAttributes.ReparsePoint)!=0) return false;
            if(entry.FullName==knownSubdirectory)continue;
            if(entry is not FileInfo || !expected.Remove(Path.GetRelativePath(root,entry.FullName))) return false;
        }
        return true;
    }

    private static bool IsRedirected(DirectoryInfo? directory)
    {
        for(var current=directory;current is not null;current=current.Parent)
            if(current.Exists && (current.Attributes&FileAttributes.ReparsePoint)!=0)return true;
        return false;
    }

    // Automatic work must be linked to the application stop token, not to an
    // independent unlinked operation token. The operation token stays
    // cancellable from the UI as well, but app shutdown now always reaches it.
    internal static Task<T> RunAutomatic<T>(WorkspaceOperations? operations,CancellationToken stop,string kind,
        Func<CancellationToken,WorkspaceOperations.Operation?,Task<T>> action,string? title=null)
    {
        if(operations is null)return action(stop,null);
        return operations.Run(null,kind,progress=>action(progress?.Token??stop,progress),parent:stop,title:title);
    }

    public async Task Run(CancellationToken stop)
    {
        DateTimeOffset last=DateTimeOffset.MinValue;
        DateTimeOffset lastSftp=DateTimeOffset.MinValue;
        while(!stop.IsCancellationRequested)
        {
            if(settings.BackupEnabled && settings.BackupDirectory is string path && settings.BackupIntervalHours>0)
            {
                var now=DateTimeOffset.UtcNow;
                var latest=LatestBackup(path);
                var remote=settings.BackupSftp;
                if(now-last >= TimeSpan.FromMinutes(10) && now-latest.Time >= TimeSpan.FromHours(settings.BackupIntervalHours))
                {
                    last=now;
                    lastSftp=now;
                    try
                    {
                        await RunAutomatic<BackupResult>(operations,stop,"backup",(cancel,progress)=>CreateConfigured(path,remote,cancel,progress));
                    }
                    catch(OperationCanceledException) when(stop.IsCancellationRequested){return;}
                    catch(OperationCanceledException){continue;}
                    catch(Exception error)
                    {
                        var reason=error switch
                        {
                            UnauthorizedAccessException=>"Нет доступа к папке резервных копий.",
                            IOException=>"Не удалось записать резервную копию. Проверь свободное место и доступ к папке.",
                            _=>"Автоматическое резервирование не завершено. Проверь папку копий и журнал."
                        };
                        health.Set("backup","yellow",reason);
                    }
                }
                else if(remote is not null && latest.Path is string latestPath && now-lastSftp >= TimeSpan.FromMinutes(10))
                {
                    lastSftp=now;
                    try
                    {
                        await backupGate.WaitAsync(stop);
                        try
                        {
                            var manifest=await BackupManifest.Read(latestPath,stop);
                            if(manifest.BackupSetId==settings.BackupSetId && ManagedBackupName().IsMatch(Path.GetFileName(latestPath)))
                                await RunAutomatic<bool>(operations,stop,"backup",(cancel,progress)=>SendToSftp(remote,latestPath,
                                    settings.BackupRetentionDays,cancel,progress),title:"Отправка копии по SFTP");
                        }
                        finally { backupGate.Release(); }
                    }
                    catch(OperationCanceledException) when(stop.IsCancellationRequested){return;}
                    catch(OperationCanceledException){continue;}
                    catch(Exception error) when(SftpFailure(error))
                    {health.Set("backup-sftp","yellow","Автоматическая отправка SFTP будет повторена.");}
                }
            }
            try{await Task.Delay(TimeSpan.FromMinutes(1),stop);}catch(OperationCanceledException){return;}
        }
    }

    private static (string? Path,DateTimeOffset Time) LatestBackup(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return (null,DateTimeOffset.MinValue);
            return Directory.EnumerateDirectories(path,"archive-*")
                .Where(IsListed)
                .Select(directory => (Path:(string?)directory,Time:new DateTimeOffset(File.GetLastWriteTimeUtc(Path.Combine(directory,"manifest.json")))))
                .OrderByDescending(entry=>entry.Time).FirstOrDefault();
        }
        catch(IOException) { return (null,DateTimeOffset.MinValue); }
        catch(UnauthorizedAccessException) { return (null,DateTimeOffset.MinValue); }
    }

    internal static bool IsListed(string directory) => !directory.EndsWith(".incomplete",StringComparison.OrdinalIgnoreCase) &&
        !directory.EndsWith(".expired",StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(directory,"manifest.json"));

    internal static bool IsExpiredStamp(string name,DateTimeOffset created,DateTimeOffset deadline) =>
        created<deadline && ManagedBackupName().IsMatch(name) &&
        created.UtcDateTime.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)==name.Substring(8,15);
}

internal sealed record BackupResult(string Path,bool? SftpUploaded);
