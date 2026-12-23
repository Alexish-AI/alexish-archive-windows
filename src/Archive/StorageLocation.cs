using System.Security.Cryptography;
using System.Text.Json;

namespace Alexish.Archive;

internal sealed record StoragePointer(string Current,string Previous,Guid Operation);
internal sealed record StorageChange(Guid Id,string Destination,bool Rollback)
{
    public WorkspaceOperations.Operation Progress { get; } = new("storage-move",Id,false,CancellationToken.None);
}
internal sealed record StorageChangeStatus(Guid Id,string State,string? Error=null);

internal sealed class StorageLocation(string anchor,ReadOnlyFolderGuard? guard=null)
{
    public const int ReopenExitCode=23;
    private const string LinkFile=".archive-storage-link.json";
    private const string PointerFile=".archive-storage-location.json";
    private const string StatusFile=".archive-storage-status.json";
    private static readonly string[] LocalSettings=["settings.json","workspace-ui.json","import-watch.json","viewer-browser.json","llm-connections.json",".alexish-demo"];
    private readonly object gate=new();
    private readonly ReadOnlyFolderGuard readOnly=guard??ProtectedDownloads.Current;
    private readonly TaskCompletionSource drained=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int requests;
    private bool closing;
    private StorageChange? change;
    private Health? health;

    internal static string AnchorFor(string requested)
    {
        var link=Path.Combine(requested,LinkFile);
        return File.Exists(link) ? Path.GetFullPath(Read<string>(link)) : requested;
    }

    private StoragePointer? Pointer()
    {
        var path=Path.Combine(anchor,PointerFile);
        return File.Exists(path) ? Read<StoragePointer>(path) : null;
    }

    internal static string ActiveRoot(string anchor)
    {
        var path=new StorageLocation(anchor).Pointer()?.Current;
        if(path is null) return anchor;
        EnsureExistingArchive(anchor,path);
        return path;
    }

    public object State(string current,string language="ru")
    {
        var saved=Pointer();
        var statusPath=Path.Combine(anchor,StatusFile);
        var status=File.Exists(statusPath) ? Read<StorageChangeStatus>(statusPath) : null;
        if(status?.State=="working" && status.Id!=Pending?.Id)
            status=status with {State=saved?.Operation==status.Id?"completed":"interrupted"};
        if(status?.Error is string error)status=status with {Error=NativeText.Error(language,error,"The archive could not switch folders.")};
        return new { current, previous=saved?.Previous, status };
    }

    public IDisposable? Enter()
    {
        lock(gate)
        {
            if(closing || change is not null)return null;
            requests++;
            return new Request(this);
        }
    }

    private void Leave()
    {
        lock(gate) if(--requests==0 && closing)drained.TrySetResult();
    }

    private sealed class Request(StorageLocation location):IDisposable
    {
        public void Dispose()=>location.Leave();
    }

    public Task Close()
    {
        lock(gate)
        {
            closing=true;
            if(requests==0)drained.TrySetResult();
            return drained.Task;
        }
    }

    public StorageChange Schedule(string current,string? destination,bool rollback)
    {
        lock(gate)
        {
            if(closing || change is not null)throw new InvalidOperationException("Другая операция с хранилищем уже началась.");
            if(rollback)
            {
                destination=Pointer()?.Previous??throw new InvalidOperationException("Предыдущее хранилище не найдено.");
                EnsureExistingArchive(anchor,destination);
            }
            else destination=NewTarget(anchor,current,destination,readOnly);
            var requested=new StorageChange(Guid.NewGuid(),destination,rollback);
            Write(Path.Combine(anchor,StatusFile),new StorageChangeStatus(requested.Id,"working"),readOnly);
            return change=requested;
        }
    }

    internal sealed record DestinationCheck(string Destination,long RequiredBytes,long AvailableBytes);
    internal DestinationCheck ValidateDestination(string source,string? destination)
    {
        var target=NewTarget(anchor,source,destination,readOnly);
        long total=0;
        foreach(var folder in new[]{"database","blobs"})
        {
            var path=Path.Combine(source,folder);
            if(Directory.Exists(path))
                foreach(var file in new DirectoryInfo(path).EnumerateFiles("*",SearchOption.AllDirectories))
                    total=checked(total+file.Length);
        }
        foreach(var name in LocalSettings)
        {
            var file=new FileInfo(Path.Combine(source,name));
            if(file.Exists)total=checked(total+file.Length);
        }
        var available=new DriveInfo(Path.GetPathRoot(target)!).AvailableFreeSpace;
        CheckCapacity(available,total);
        return new(target,total,available);
    }

    public StorageChange? Pending { get { lock(gate)return change; } }

    public async Task<bool> Recover(string binaries)
    {
        var current=Pointer()?.Current??anchor;
        return await Switch(current,Schedule(current,null,true),binaries);
    }

    public async Task<bool> Switch(string source,StorageChange request,string binaries)
    {
        try
        {
            var target=request.Destination;
            if(request.Rollback) await VerifyArchive(target,binaries,request.Progress);
            else await CopyArchive(source,target,binaries,request.Progress);
            request.Progress.Report("switchingStorage");
            Write(Path.Combine(anchor,PointerFile),new StoragePointer(target,source,request.Id),readOnly);
            return true;
        }
        catch(Exception error) when(error is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or InvalidDataException or
            JsonException or Npgsql.NpgsqlException or System.ComponentModel.Win32Exception or TimeoutException or OperationCanceledException)
        {
            Failed(request,error);
            return false;
        }
    }

    internal void Failed(StorageChange request,Exception error)
    {
        var message=error is InvalidDataException or InvalidOperationException or ArgumentException ? error.Message :
            "Проверь доступ к папке, свободное место и состояние PostgreSQL. Рабочая папка сохранена.";
        Write(Path.Combine(anchor,".archive-storage-diagnostic.json"),new {
            request.Id, type=error.GetType().FullName, stack=error.StackTrace,
            sqlState=(error as Npgsql.PostgresException)?.SqlState,
            inner=error.InnerException?.GetType().FullName
        },readOnly);
        Write(Path.Combine(anchor,StatusFile),new StorageChangeStatus(request.Id,"failed",message),readOnly);
    }

    internal void RevertFailedStart(StoragePointer failed)
    {
        var saved=Pointer();
        if(saved?.Operation!=failed.Operation)return;
        var source=failed.Previous;
        EnsureExistingArchive(anchor,source);
        if(File.Exists(Path.Combine(source,"database","postmaster.pid")))
            throw new InvalidOperationException("Предыдущая копия PostgreSQL уже запущена.");
        Write(Path.Combine(anchor,PointerFile),new StoragePointer(source,failed.Current,Guid.NewGuid()),readOnly);
        Failed(new StorageChange(failed.Operation,failed.Current,false),
            new InvalidOperationException("Не удалось запустить выбранную папку. Открыта прежняя рабочая папка."));
    }

    internal StoragePointer? StartupSwitch()
    {
        var pointer=Pointer();
        var status=Path.Combine(anchor,StatusFile);
        return pointer is not null && File.Exists(status) && Read<StorageChangeStatus>(status) is {State:"working"} operation &&
            operation.Id==pointer.Operation ? pointer:null;
    }

    internal void ConfirmStartup(StoragePointer? started)
    {
        if(started is null)return;
        Write(Path.Combine(anchor,StatusFile),new StorageChangeStatus(started.Operation,"completed"),readOnly);
        // The new location has opened and served its first successful startup.
        // Only now is the move/rollback a confirmed completed operation.
        health?.Record("storage-move","Рабочая папка архива переключена.",
            cause:"Хранилище архива перенесено и проверено",
        action:"Продолжай работу; прежняя папка осталась доступной для возврата",route:"storage",eventKind:"completed");
    }

    // Program attaches the live Health instance once the database is open.
    // StorageLocation itself is created before the archive starts.
    public void Attach(Health value)=>health=value;

    internal async Task CopyArchive(string source,string target,string binaries,WorkspaceOperations.Operation progress,
        Func<string,Task>? upgrade=null)
    {
        const string operation="перенос хранилища архива";
        progress.Report("storageInventory");
        NewTarget(anchor,source,target,readOnly);
        EnsureExistingArchive(anchor,source);
        if(File.Exists(Path.Combine(source,"database","postmaster.pid")))
            throw new InvalidOperationException("PostgreSQL ещё работает. Перенос отменён.");
        var postgresSettings=Path.Combine(source,"database","postgresql.auto.conf");
        if(File.Exists(postgresSettings) && File.ReadLines(postgresSettings).Select(line=>line.TrimStart())
            .Any(line=>line.Length>0 && !line.StartsWith('#')))
            throw new InvalidDataException("Проверь внешние настройки PostgreSQL перед переносом.");
        var sourceInfo=new DirectoryInfo(source);
        CheckLocalPath(sourceInfo);
        var files=new List<FileInfo>();
        var directories=new List<DirectoryInfo>();
        void Inventory(DirectoryInfo directory)
        {
            CheckEntry(directory);
            directories.Add(directory);
            foreach(var entry in directory.EnumerateFileSystemInfos())
            {
                CheckEntry(entry);
                if(entry is DirectoryInfo child)Inventory(child);
                else files.Add((FileInfo)entry);
            }
        }
        Inventory(new DirectoryInfo(Path.Combine(source,"database")));
        Inventory(new DirectoryInfo(Path.Combine(source,"blobs")));
        foreach(var name in LocalSettings)
        {
            var item=new FileInfo(Path.Combine(source,name));
            if(item.Exists) { CheckEntry(item);files.Add(item); }
        }
        var total=files.Sum(file=>file.Length);
        CheckCapacity(new DriveInfo(Path.GetPathRoot(target)!).AvailableFreeSpace,total);
        // Keep the staging path short. PostgreSQL on Windows uses MAX_PATH for some internal paths.
        using var targetParent=GuardedDirectory.PinOrCreate(Path.GetDirectoryName(target)!,operation,readOnly);
        var temporaryName=".alexish-incomplete-"+Guid.NewGuid().ToString("N")[..8];
        using var temporaryDirectory=targetParent.CreateNewDirectory(temporaryName,operation);
        var temporary=temporaryDirectory.FullPath;
        foreach(var directory in directories)
            temporaryDirectory.EnsureRelativeDirectory(Path.GetRelativePath(source,directory.FullName),operation);
        var buffer=new byte[256*1024];
        long copied=0;
        progress.Report("copying",copied,total);
        foreach(var file in files)
        {
            var relative=Path.GetRelativePath(source,file.FullName);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using(var input=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.Read,buffer.Length,FileOptions.Asynchronous|FileOptions.SequentialScan))
            using(var copy=temporaryDirectory.OpenNewFile(relative,FileShare.None,operation))
            {
                int count;
                while((count=await input.ReadAsync(buffer))!=0)
                {
                    hash.AppendData(buffer.AsSpan(0,count));
                    copy.Write(buffer,0,count);
                    progress.Report("copying",copied+=count,total);
                }
                copy.Flush(flushToDisk:true);
            }
            await new BackupFile(relative,Convert.ToHexStringLower(hash.GetHashAndReset()),file.Length).Verify(temporary);
        }
        // Stop and release all handles used for verification before publishing the directory.
        if(upgrade==null)await VerifyArchive(temporary,binaries,progress);
        else await upgrade(temporary);
        progress.Report("switchingStorage");
        if(upgrade==null)temporaryDirectory.WriteAllText(LinkFile,JsonSerializer.Serialize(anchor,Settings.Json),operation);
        NewTarget(anchor,source,target,readOnly);
        var targetName=Path.GetFileName(target);
        try { targetParent.DeleteDirectory(targetName,false,operation); }
        catch(FileNotFoundException){}
        for(var attempt=0;;attempt++)
        {
            try { temporaryDirectory.RenameTo(targetName,false,operation);break; }
            catch(IOException) when(attempt<8) { await Task.Delay(250); }
            catch(UnauthorizedAccessException) when(attempt<8) { await Task.Delay(250); }
        }
    }

    internal static void CheckCapacity(long available,long bytes)
    {
        if(available-bytes<64L*1024*1024)throw new InvalidOperationException("На выбранном диске не хватает свободного места для архива.");
    }

    private static async Task VerifyArchive(string root,string binaries,WorkspaceOperations.Operation progress)
    {
        progress.Report("checkingStorage");
        var settings=Settings.Load(root);
        await using var pg=new PostgresRuntime(root,binaries,settings,settings.Secrets());
        await pg.Start(requireExisting:true);
        JsonElement result;
        await using(var store=new ArchiveStore(pg,root))
            result=await store.WorkspaceVerifyFiles(CancellationToken.None,(done,total)=>progress.Report("verifying",done,total));
        if(result.GetProperty("damaged").GetInt32()!=0 || result.GetProperty("missing").GetInt32()!=0)
            throw new InvalidDataException("Проверка обнаружила повреждённые или отсутствующие оригиналы. Переключение отменено.");
        await pg.StopVerified();
    }

    internal static string NewTarget(string anchor,string source,string? value,ReadOnlyFolderGuard? guard=null)
    {
        const string operation="новое хранилище архива";
        var readOnly=guard??ProtectedDownloads.Current;
        readOnly.EnsureUsable(operation);
        if(string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value))throw new ArgumentException("Укажи полный путь к новой пустой папке.");
        var target=Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        var folder=new DirectoryInfo(target);
        if(folder.Parent is null || folder.FullName.StartsWith("\\\\",StringComparison.Ordinal) ||
            new DriveInfo(folder.Root.FullName).DriveType is not (DriveType.Fixed or DriveType.Removable) ||
            Inside(anchor,target) || Inside(source,target) || Inside(target,anchor) || Inside(target,source))
            throw new ArgumentException("Выбери отдельную папку на локальном диске.");
        readOnly.EnsureWritable(target,operation);
        CheckLocalPath(folder);
        if(File.Exists(target) || folder.Exists && folder.EnumerateFileSystemInfos().Any())throw new ArgumentException("Выбранная папка должна быть пустой.");
        using var parent=GuardedDirectory.PinOrCreate(folder.Parent.FullName,operation,readOnly);
        return target;
    }

    internal static bool Inside(string parent,string child)
    {
        var relative=Path.GetRelativePath(parent,child);
        return !Path.IsPathRooted(relative) && relative!=".." && !relative.StartsWith("..\\",StringComparison.Ordinal);
    }

    internal static void EnsureExistingArchive(string anchor,string root)
    {
        if(!Directory.Exists(root) || !File.Exists(Path.Combine(root,"settings.json")) ||
            !File.Exists(Path.Combine(root,"database","PG_VERSION")) ||
            !root.Equals(anchor,StringComparison.OrdinalIgnoreCase) && !AnchorFor(root).Equals(anchor,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Рабочее хранилище недоступно. Подключи диск или верни предыдущую папку.");
        CheckLocalPath(new DirectoryInfo(root));
    }

    internal static void CheckLocalPath(DirectoryInfo? directory)
    {
        for(var item=directory;item is not null;item=item.Parent)
        {
            try { CheckEntry(item); }
            catch(FileNotFoundException) { }
            catch(DirectoryNotFoundException) { }
        }
    }

    private static void CheckEntry(FileSystemInfo path)
    {
        var attributes=path.Attributes;
        if(attributes!=(FileAttributes)(-1) && (attributes&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("Перенос через символические ссылки и точки подключения не поддерживается.");
    }

    internal static T Read<T>(string file)=>JsonSerializer.Deserialize<T>(File.ReadAllText(file),Settings.Json) ??
        throw new InvalidDataException("Повреждена запись о расположении хранилища.");

    internal static void Write<T>(string file,T value,ReadOnlyFolderGuard? guard=null)
    {
        const string operation="запись данных архива";
        var readOnly=guard??ProtectedDownloads.Current;
        var full=Path.GetFullPath(file);
        var parentPath=Path.GetDirectoryName(full)??throw new IOException("У файла состояния архива нет родительской папки.");
        var name=Path.GetFileName(full);
        var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        using var directory=GuardedDirectory.PinOrCreate(parentPath,operation,readOnly);
        var tempName=Path.GetFileName(temp);
        try
        {
            using(var output=directory.OpenNewFile(tempName,FileShare.None,operation))
            {
                JsonSerializer.Serialize(output,value,Settings.Json);
                output.Flush(flushToDisk:true);
            }
            directory.RenameFile(tempName,name,true,operation);
        }
        finally { _=directory.TryDeleteFile(tempName,operation); }
    }
}
