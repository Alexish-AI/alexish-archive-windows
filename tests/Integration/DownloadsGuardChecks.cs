using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Alexish.Archive;

/// <summary>
/// Section 4 acceptance checks for fail-closed Downloads protection. Every
/// directory used here is synthetic and lives under the system temp folder.
/// The real Downloads folder is only queried as a path string, never opened.
/// </summary>
internal static class DownloadsGuardChecks
{
    private static void Junction(string link,string target)
    {
        var start=new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec")??"cmd.exe")
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
        };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("mklink");
        start.ArgumentList.Add("/J");
        start.ArgumentList.Add(link);
        start.ArgumentList.Add(target);
        using var process=Process.Start(start)??throw new IOException("Cannot start mklink");
        var output=process.StandardOutput.ReadToEnd();
        var error=process.StandardError.ReadToEnd();
        process.WaitForExit();
        if(process.ExitCode!=0)throw new IOException("Cannot create test junction: "+output+error);
    }

    private static void RemoveLink(string link)
    {
        if(Directory.Exists(link)&&(File.GetAttributes(link)&FileAttributes.ReparsePoint)!=0)
            Directory.Delete(link,false);
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool CreateHardLinkW(string newFileName,string existingFileName,IntPtr securityAttributes);

    private static void HardLink(string link,string target)
    {
        if(!CreateHardLinkW(link,target,IntPtr.Zero))
            throw new IOException("Cannot create test hard link: "+Marshal.GetLastWin32Error());
    }

    private static bool SymbolicLink(string link,string target,bool directory)
    {
        var start=new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec")??"cmd.exe")
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
        };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("mklink");
        if(directory)start.ArgumentList.Add("/D");
        start.ArgumentList.Add(link);
        start.ArgumentList.Add(target);
        try
        {
            using var process=Process.Start(start);
            if(process is null)return false;
            var output=process.StandardOutput.ReadToEnd();
            var error=process.StandardError.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode==0&&(File.Exists(link)||Directory.Exists(link));
        }
        catch(IOException){return false;}
    }

    private static bool Blocks(Action action)
    {
        try{action();return false;}
        catch(UnauthorizedAccessException){return true;}
    }

    private static bool Throws<T>(Action action) where T:Exception
    {
        try{action();return false;}
        catch(T){return true;}
    }

    private static async Task<bool> BlocksAsync(Func<Task> action)
    {
        try{await action();return false;}
        catch(UnauthorizedAccessException){return true;}
    }

    private static string[] Snapshot(string directory)=>Directory.EnumerateFileSystemEntries(directory,"*",SearchOption.AllDirectories)
        .OrderBy(path=>path,StringComparer.OrdinalIgnoreCase).ToArray();

    internal static async Task Run(Action<bool,string> check)
    {
        var baseDir=Path.Combine(Path.GetTempPath(),"alexish-downloads-guard-"+Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(baseDir);
        var protectedDir=Directory.CreateDirectory(Path.Combine(baseDir,"protected downloads")).FullName;
        var outside=Directory.CreateDirectory(Path.Combine(baseDir,"outside")).FullName;
        var original=Path.Combine(protectedDir,"original.txt");
        const string originalText="immutable synthetic source";
        await File.WriteAllTextAsync(original,originalText);
        var before=Snapshot(protectedDir);
        var linkToProtected=Path.Combine(baseDir,"link-to-protected");
        string? fileLink=null;
        string? directoryLink=null;
        string? nestedJunction=null;
        try
        {
            var guard=new ReadOnlyFolderGuard(protectedDir);
            check(guard.Available&&guard.Contains(protectedDir)&&guard.Contains(Path.Combine(protectedDir,"nested","new.txt"))&&!guard.Contains(outside),
                "fail-closed: основной и вложенный путь защищённой папки распознаны, внешний путь разрешён");
            check(guard.Contains(Path.Combine(protectedDir,"original.txt:ads"))&&
                Blocks(()=>guard.EnsureWritable(Path.Combine(protectedDir,"original.txt:ads"),"test")),
                "fail-closed: alternate data stream внутри защищённой папки не обходит проверку");
            check(guard.Contains(@"\\localhost\C$\"+protectedDir[3..])&&
                Blocks(()=>guard.EnsureWritable(@"\\localhost\C$\"+protectedDir[3..],"test")),
                "fail-closed: UNC-псевдоним локального диска не обходит проверку");
            check(guard.Contains(Path.GetRelativePath(Environment.CurrentDirectory,Path.Combine(protectedDir,"relative.txt"))),
                "fail-closed: относительный путь к защищённой папке распознан");
            check(Blocks(()=>guard.EnsureWritable(Path.Combine(protectedDir,"trailing.txt. "),"test")),
                "fail-closed: точка и пробел в конце имени не обходят проверку");

            var unknown=ReadOnlyFolderGuard.ForResolver(()=>null);
            var malformed=ReadOnlyFolderGuard.ForResolver(()=>"relative\\Downloads");
            check(!unknown.Available&&!malformed.Available&&unknown.Contains(outside)&&malformed.Contains(outside),
                "fail-closed: неопределённая или некорректная Known Folder не отключает защиту");
            check(Blocks(()=>unknown.EnsureWritable(Path.Combine(outside,"unknown.txt"),"test"))&&
                Blocks(()=>malformed.EnsureWritable(Path.Combine(outside,"malformed.txt"),"test")),
                "fail-closed: при неопределённой папке «Загрузки» запись блокируется с диагностикой");
            var unknownStorage=Path.Combine(outside,"unknown-storage-"+Guid.NewGuid().ToString("N")[..8]);
            check(Blocks(()=>StorageLocation.NewTarget(outside,outside,unknownStorage,unknown))&&!Directory.Exists(unknownStorage),
                "fail-closed: при неопределённой папке нельзя создать новое хранилище");
            var unknownBackups=new Backups(null!,null!,new Settings(),new Health(),guard:unknown);
            check(await BlocksAsync(async()=>await unknownBackups.CreateConfigured(outside,null,CancellationToken.None)),
                "fail-closed: при неопределённой папке резервное копирование блокируется");
            var unknownSftp=new SftpBackups(new("127.0.0.1",1,"synthetic","/backups","SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=","unused"),
                Guid.NewGuid(),()=>new byte[32],unknown);
            check(await BlocksAsync(()=>unknownSftp.Download("archive-20260101-000000-abcdef",Path.Combine(outside,"unknown-sftp"),CancellationToken.None)),
                "fail-closed: при неопределённой папке загрузка SFTP в локальный каталог блокируется");

            Junction(linkToProtected,protectedDir);
            check(guard.Contains(Path.Combine(linkToProtected,"nested.txt"))&&
                Blocks(()=>GuardedDirectory.PinOrCreate(linkToProtected,"test",guard)),
                "TOCTOU: запись через junction, ведущий в защищённую папку, блокируется по открытому пути");
            check(Blocks(()=>StorageLocation.NewTarget(outside,outside,Path.Combine(linkToProtected,"new-storage"),guard))&&
                !Directory.Exists(Path.Combine(protectedDir,"new-storage")),
                "TOCTOU: новое хранилище через junction в «Загрузки» не создаётся");
            var junctionBackups=new Backups(null!,null!,new Settings(),new Health(),guard:guard);
            check(await BlocksAsync(async()=>await junctionBackups.CreateConfigured(linkToProtected,null,CancellationToken.None)),
                "TOCTOU: резервная копия через junction в «Загрузки» блокируется");
            check(Blocks(()=>StorageLocation.NewTarget(outside,outside,Path.Combine(protectedDir,"direct-storage"),guard)),
                "защита записи: StorageLocation.NewTarget запрещает хранилище внутри защищённой папки");
            check(Blocks(()=>StorageLocation.Write(Path.Combine(protectedDir,"state.json"),new{probe=true},guard)),
                "защита записи: атомарная запись StorageLocation не создаёт файл внутри защищённой папки");
            var protectedBackups=new Backups(null!,null!,new Settings(),new Health(),guard:guard);
            check(await BlocksAsync(async()=>await protectedBackups.CreateConfigured(protectedDir,null,CancellationToken.None)),
                "защита записи: резервное копирование непосредственно в «Загрузки» запрещено");
            var protectedSftp=new SftpBackups(new("127.0.0.1",1,"synthetic","/backups","SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=","unused"),
                Guid.NewGuid(),()=>new byte[32],guard);
            check(await BlocksAsync(()=>protectedSftp.Download("archive-20260101-000000-abcdef",Path.Combine(protectedDir,"sftp-stage"),CancellationToken.None)),
                "защита записи: локальная загрузка SFTP в «Загрузки» запрещена до сетевого подключения");

            using(var safe=GuardedDirectory.PinOrCreate(outside,"test",guard))
            {
                safe.WriteAllText("new.txt","external write","test");
                check(File.ReadAllText(Path.Combine(outside,"new.txt"))=="external write",
                    "безопасный внешний путь: защищённый помощник разрешает запись вне «Загрузок»");
                safe.RenameFile("new.txt","renamed.txt",false,"test");
                check(File.Exists(Path.Combine(outside,"renamed.txt"))&&!File.Exists(Path.Combine(outside,"new.txt")),
                    $"безопасный внешний путь: переименование через handle выполняется вне защищённой папки (new={File.Exists(Path.Combine(outside,"renamed.txt"))}, old={File.Exists(Path.Combine(outside,"new.txt"))}, files={string.Join(",",Directory.GetFiles(outside).Select(Path.GetFileName))})");
                check(safe.TryDeleteFile("renamed.txt","test")&&!File.Exists(Path.Combine(outside,"renamed.txt")),
                    "безопасный внешний путь: удаление через handle выполняется вне защищённой папки");
                safe.CopyFileFrom(original,"copy-from-protected.txt","test");
                check(File.ReadAllText(Path.Combine(outside,"copy-from-protected.txt"))==originalText&&File.Exists(original),
                    "чтение и копирование из защищённой папки разрешены, оригинал остаётся на месте");
            }
            StorageLocation.Write(Path.Combine(outside,"state.json"),new{probe=1},guard);
            StorageLocation.Write(Path.Combine(outside,"state.json"),new{probe=2},guard);
            check(File.ReadAllText(Path.Combine(outside,"state.json")).Contains("\"probe\": 2",StringComparison.Ordinal),
                "безопасный внешний путь: атомарная замена файла состояния разрешена вне «Загрузок»");
            var safeTarget=Path.Combine(outside,"safe-new-storage");
            check(StorageLocation.NewTarget(Path.Combine(baseDir,"anchor"),Path.Combine(baseDir,"source"),safeTarget,guard)==safeTarget&&!Directory.Exists(safeTarget),
                "безопасный внешний путь: путь нового хранилища вне «Загрузок» принимается");

            // ---- Hard links -------------------------------------------------
            // A hard link outside Downloads aliases the protected file itself.
            // Reads remain allowed; writes/deletes through any such link fail closed.
            var hard=Path.Combine(outside,"hardlink.txt");
            HardLink(hard,original);
            check(Blocks(()=>{using var safe=GuardedDirectory.PinOrCreate(outside,"test",guard);safe.WriteAllText("hardlink.txt","tampered","test");})&&
                File.ReadAllText(original)==originalText,
                "hard link: перезапись внешней жёсткой ссылки на защищённый файл блокируется, оригинал не изменён");
            check(Blocks(()=>{using var safe=GuardedDirectory.PinOrCreate(outside,"test",guard);_=safe.TryDeleteFile("hardlink.txt","test");})&&
                File.Exists(hard)&&File.ReadAllText(original)==originalText,
                "hard link: удаление внешней жёсткой ссылки на защищённый файл блокируется fail-closed");
            check(Blocks(()=>GuardedFiles.WriteAllText(hard,"tampered","test",guard))&&File.ReadAllText(original)==originalText,
                "hard link: абсолютный guard-помощник не перезаписывает защищённый файл через внешнюю ссылку");
            var hardRead=false;
            using(var safe=GuardedDirectory.PinOrCreate(outside,"test",guard))
            using(var input=safe.OpenExistingFile("hardlink.txt",FileAccess.Read,FileShare.Read,"test"))
            using(var reader=new StreamReader(input))
                hardRead=reader.ReadToEnd()==originalText;
            check(hardRead&&File.ReadAllText(original)==originalText,
                "hard link: обычное чтение внешней ссылки разрешено и не меняет оригинал");
            check(Blocks(()=>{using var safe=GuardedDirectory.PinOrCreate(outside,"test",guard);using var deletion=safe.OpenExistingForDeletion("hardlink.txt","test");})&&
                File.Exists(hard)&&File.ReadAllText(original)==originalText,
                "hard link: handle-удаление пути перемещения ExportWatch блокируется для файла с несколькими ссылками");
            var removable=Path.Combine(outside,"removable.txt");
            File.WriteAllText(removable,"remove me");
            {
                using var safe=GuardedDirectory.PinOrCreate(outside,"test",guard);
                using var deletion=safe.OpenExistingForDeletion("removable.txt","test");
                SafeNative.DeleteHandle(deletion.SafeFileHandle,"test");
            }
            check(!File.Exists(removable),
                "handle-удаление: файл с единственной ссылкой удаляется через открытый handle (путь ExportWatch.Finish)");

            // ---- Symbolic links and nested junctions ------------------------
            fileLink=Path.Combine(baseDir,"link-file.txt");
            if(SymbolicLink(fileLink,original,false))
            {
                var blockedLinkWrite=Blocks(()=>GuardedFiles.WriteAllText(fileLink!,"tampered","test",guard));
                check(blockedLinkWrite&&File.ReadAllText(original)==originalText,
                    "symlink: запись через файловую символическую ссылку в защищённую папку блокируется");
                check(File.ReadAllText(fileLink!)==originalText,
                    "symlink: обычное чтение по файловой символической ссылке разрешено");
                File.Delete(fileLink);fileLink=null;
            }
            else
            {
                fileLink=null;
                check(true,"symlink: среда не разрешила создание файловой символической ссылки; junction и guard handle проверены");
            }
            directoryLink=Path.Combine(baseDir,"link-dir");
            if(SymbolicLink(directoryLink,protectedDir,true))
            {
                check(Blocks(()=>GuardedDirectory.PinOrCreate(Path.Combine(directoryLink!,"nested"),"test",guard))&&
                    !Directory.Exists(Path.Combine(protectedDir,"nested")),
                    "symlink: создание через каталоговую символическую ссылку в защищённую папку блокируется");
                RemoveLink(directoryLink);directoryLink=null;
            }
            else
            {
                directoryLink=null;
                check(true,"symlink: среда не разрешила создание каталоговой символической ссылки; junction проверен");
            }
            nestedJunction=Path.Combine(outside,"jump");
            Junction(nestedJunction,protectedDir);
            var nestedSafe=GuardedDirectory.PinOrCreate(outside,"test",guard);
            try
            {
                check(Blocks(()=>nestedSafe.EnsureRelativeDirectory("jump\\nested","test"))&&!Directory.Exists(Path.Combine(protectedDir,"nested")),
                    "TOCTOU/junction: относительное создание каталога через подставленный junction блокируется по handle");
                check(Blocks(()=>nestedSafe.OpenExistingDirectory("jump",true,"test").Dispose()),
                    "junction: арендованный родитель не открывает дочерний junction ни для чтения, ни для удаления");
            }
            finally { nestedSafe.Dispose(); }
            RemoveLink(nestedJunction);nestedJunction=null;

            // ---- Pinned parent survives substitution attempts ---------------
            var stable=Path.Combine(outside,"stable");
            Directory.CreateDirectory(stable);
            using(var pinned=GuardedDirectory.Pin(stable,"test",guard))
            {
                var renameBlocked=false;
                try{Directory.Move(stable,stable+"-moved");}
                catch(IOException){renameBlocked=true;}
                catch(UnauthorizedAccessException){renameBlocked=true;}
                pinned.WriteAllText("inside.txt","ok","test");
                check(renameBlocked&&Directory.Exists(stable)&&File.ReadAllText(Path.Combine(stable,"inside.txt"))=="ok",
                    "TOCTOU: арендованный родитель нельзя переименовать во время записи; файл создан в исходном каталоге");
            }
            // A staging directory held for its final rename/delete is opened
            // without FILE_SHARE_DELETE. Nested guarded writes in the same
            // process must reuse that verified lease (Settings, schema marker,
            // upgrade callback), while an external rename stays blocked.
            var stagingParent=Directory.CreateDirectory(Path.Combine(outside,"staging-parent")).FullName;
            using(var stagingParentLease=GuardedDirectory.PinOrCreate(stagingParent,"upgrade staging",guard))
            using(var staging=stagingParentLease.CreateNewDirectory("candidate","upgrade staging"))
            {
                using(var nested=GuardedDirectory.PinOrCreate(staging.FullPath,"nested guarded write",guard))
                {
                    nested.WriteAllText("settings.json","{\"nested\": true}","nested guarded write");
                    nested.WriteAllText("schema.version","35","nested guarded write");
                }
                var nestedWritable=File.ReadAllText(Path.Combine(staging.FullPath,"settings.json")).Contains("\"nested\": true");
                var exclusiveRenameBlocked=false;
                try { Directory.Move(staging.FullPath,staging.FullPath+"-external"); }
                catch(IOException){exclusiveRenameBlocked=true;}
                catch(UnauthorizedAccessException){exclusiveRenameBlocked=true;}
                staging.WriteAllText("after.txt","ok","upgrade staging");
                check(nestedWritable&&exclusiveRenameBlocked&&Directory.Exists(staging.FullPath)&&
                      File.ReadAllText(Path.Combine(staging.FullPath,"after.txt"))=="ok",
                    "повторное защищённое открытие каталога подготовки работает внутри процесса, но внешнее переименование по-прежнему заблокировано");
            }
            // Delete requires an explicit delete-capable wrapper and exclusive
            // ownership. A borrowed read/write handle cannot delete, and the
            // owner cannot delete while a nested lease is alive.
            var deleteParent=Directory.CreateDirectory(Path.Combine(outside,"delete-parent")).FullName;
            using(var deleteParentLease=GuardedDirectory.PinOrCreate(deleteParent,"delete ownership",guard))
            {
                var owned=deleteParentLease.CreateNewDirectory("owned","delete ownership");
                var borrowed=GuardedDirectory.Pin(owned.FullPath,"borrowed delete",guard);
                var borrowedDenied=Blocks(()=>borrowed.DeleteEmpty("borrowed delete"));
                var ownerBusy=Throws<IOException>(()=>owned.DeleteEmpty("owned delete"));
                check(borrowedDenied&&ownerBusy&&Directory.Exists(owned.FullPath),
                    "удаление каталога запрещено вложенному дескриптору без права удаления и владельцу при совместном удержании");
                borrowed.Dispose();
                owned.DeleteEmpty("owned delete");
                owned.Dispose();
                check(!Directory.Exists(Path.Combine(deleteParent,"owned")),
                    "после закрытия вложенного дескриптора исключительный владелец может удалить пустой каталог");

                var owned2=deleteParentLease.CreateNewDirectory("owned2","delete ownership");
                var borrowed2=GuardedDirectory.Pin(owned2.FullPath,"borrowed delete 2",guard);
                owned2.Dispose();
                var borrowed2Denied=Blocks(()=>borrowed2.DeleteEmpty("borrowed delete 2"));
                borrowed2.Dispose();
                check(borrowed2Denied&&Directory.Exists(Path.Combine(deleteParent,"owned2")),
                    "закрытие владельца раньше вложенного дескриптора не даёт вложенному удалить каталог");
                using(var cleanup=deleteParentLease.OpenExistingDirectory("owned2",true,"delete cleanup"))
                    cleanup.DeleteEmpty("delete cleanup");
                check(!Directory.Exists(Path.Combine(deleteParent,"owned2")),
                    "каталог, оставшийся после неверного порядка закрытия, удаляется новым исключительным владельцем");
            }
            // A failed RenameTo must restore an identity-checked source lease
            // so the same object can be retried safely after the conflict ends.
            var renameRoot=Directory.CreateDirectory(Path.Combine(outside,"rename-retry")).FullName;
            using(var renameParent=GuardedDirectory.PinOrCreate(renameRoot,"rename retry",guard))
            {
                var source=renameParent.CreateNewDirectory("source","rename retry");
                source.WriteAllText("marker.txt","same-source","rename retry");
                var destination=Path.Combine(renameRoot,"target");
                Directory.CreateDirectory(destination);
                var conflict=Throws<IOException>(()=>source.RenameTo("target",false,"rename retry"));
                var restoredPinned=false;
                try { Directory.Move(source.FullPath,source.FullPath+"-hijack"); }
                catch(IOException){restoredPinned=true;}
                catch(UnauthorizedAccessException){restoredPinned=true;}
                check(conflict&&restoredPinned&&Directory.Exists(source.FullPath)&&
                      File.ReadAllText(Path.Combine(source.FullPath,"marker.txt"))=="same-source",
                    "конфликт имени назначения отклоняет переименование, восстанавливает проверенный исходный каталог и не даёт подменить его");
                Directory.Delete(destination);
                var retried=false;
                try { source.RenameTo("target",false,"rename retry"); retried=true; }
                catch(Exception error) when(error is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
                check(retried&&source.FullPath.EndsWith("target",StringComparison.OrdinalIgnoreCase)&&
                      File.ReadAllText(Path.Combine(source.FullPath,"marker.txt"))=="same-source",
                    "повтор RenameTo на том же объекте после освобождения имени безопасно подтверждает исходник и завершается");
                var secondRename=false;var deleteEmpty=false;
                try
                {
                    source.RenameTo("target-two",false,"rename chain");
                    secondRename=source.FullPath.EndsWith("target-two",StringComparison.OrdinalIgnoreCase)&&
                        File.ReadAllText(Path.Combine(source.FullPath,"marker.txt"))=="same-source";
                    _=source.TryDeleteFile("marker.txt","rename chain");
                    source.DeleteEmpty("rename chain");
                    deleteEmpty=true;
                }
                catch(Exception error) when(error is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
                source.Dispose();
                check(retried&&secondRename&&deleteEmpty&&!Directory.Exists(Path.Combine(renameRoot,"target-two")),
                    "RenameTo → RenameTo → DeleteEmpty: право удаления сохраняется после успешных переименований и пустой каталог удаляется");

                var lockedSource=renameParent.CreateNewDirectory("source-locked","rename retry lock");
                lockedSource.WriteAllText("marker.txt","locked-source","rename retry lock");
                var blockingDestination=renameParent.CreateNewDirectory("target-locked","rename retry lock");
                blockingDestination.WriteAllText("busy.txt","busy","rename retry lock");
                var lockConflict=Throws<IOException>(()=>lockedSource.RenameTo("target-locked",false,"rename retry lock"));
                // Removing the empty name is not possible while it has a
                // child; this exercises a transient busy destination and
                // proves the same source object survives several failures.
                var secondConflict=Throws<IOException>(()=>lockedSource.RenameTo("target-locked",false,"rename retry lock"));
                var stillOriginal=lockConflict&&secondConflict&&Directory.Exists(lockedSource.FullPath)&&
                    File.ReadAllText(Path.Combine(lockedSource.FullPath,"marker.txt"))=="locked-source";
                blockingDestination.DeleteTree("rename retry lock");
                blockingDestination.DeleteEmpty("rename retry lock");
                blockingDestination.Dispose();
                var lockedRetried=false;
                try { lockedSource.RenameTo("target-locked",false,"rename retry lock"); lockedRetried=true; }
                catch(Exception error) when(error is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
                check(stillOriginal&&lockedRetried&&Directory.Exists(lockedSource.FullPath)&&
                      File.ReadAllText(Path.Combine(lockedSource.FullPath,"marker.txt"))=="locked-source",
                    "несколько неудачных попыток из-за занятого имени не разрушают исходный объект, а следующий повтор проходит");
                lockedSource.Dispose();
            }

            // ---- Other guarded helpers --------------------------------------
            GuardedFiles.AppendAllText(Path.Combine(outside,"startup.log"),"a","test",guard);
            GuardedFiles.AppendAllText(Path.Combine(outside,"startup.log"),"b","test",guard);
            check(File.ReadAllText(Path.Combine(outside,"startup.log"))=="ab",
                "GuardedFiles.AppendAllText: журнал вне «Загрузок» дописывается");
            check(Blocks(()=>GuardedFiles.AppendAllText(Path.Combine(protectedDir,"startup-error.log"),"x","test",guard))&&
                !File.Exists(Path.Combine(protectedDir,"startup-error.log")),
                "Program startup-error.log: дописывание в защищённую папку блокируется");
            File.WriteAllText(Path.Combine(outside,"draft.json"),"{}");
            check(GuardedFiles.TryDelete(Path.Combine(outside,"draft.json"),"test",guard)&&!File.Exists(Path.Combine(outside,"draft.json")),
                "GuardedFiles.TryDelete: черновик вне «Загрузок» удаляется");
            check(Blocks(()=>GuardedFiles.TryDelete(original,"test",guard))&&File.Exists(original),
                "GuardedFiles.TryDelete: защищённый оригинал не удаляется");
            check(Blocks(()=>GuardedFiles.WriteAllTextAtomic(Path.Combine(protectedDir,"settings.json"),"{}","test",guard))&&
                !File.Exists(Path.Combine(protectedDir,"settings.json")),
                "Settings/WorkspacePreferences: атомарная запись настроек в «Загрузки» блокируется");
            check(Blocks(()=>GuardedFiles.EnsureDirectory(Path.Combine(protectedDir,"cache"),"test",guard))&&
                !Directory.Exists(Path.Combine(protectedDir,"cache")),
                "GuardedFiles.EnsureDirectory: создание каталога внутри «Загрузок» блокируется");

            // ---- Deployment -------------------------------------------------
            var deployRoot=Path.Combine(baseDir,"deploy");
            var deployTarget=Path.Combine(deployRoot,"app");
            var deployIncoming=deployTarget+".incoming-"+Guid.NewGuid().ToString("N");
            var deployParked=deployTarget+".previous-"+Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(deployTarget);Directory.CreateDirectory(deployIncoming);
            File.WriteAllText(Path.Combine(deployTarget,"marker.txt"),"old");
            File.WriteAllText(Path.Combine(deployIncoming,"marker.txt"),"new");
            var layout=new Deployment(deployTarget,true,guard);
            var next=new Installation(null,"ru",[]);
            var beforeInstall=new Installation(null,"ru",[]);
            layout.Switch(new ProgramSwap(deployTarget,deployIncoming,deployParked,next,beforeInstall));
            check(File.ReadAllText(Path.Combine(deployTarget,"marker.txt"))=="new"&&
                File.ReadAllText(Path.Combine(deployParked,"marker.txt"))=="old"&&!File.Exists(layout.Journal),
                "Deployment.Switch: переключение через handle-relative rename, состояние записано, журнал удалён");
            var repairTarget=Path.Combine(deployRoot,"app-repair");
            var repairIncoming=repairTarget+".incoming-"+Guid.NewGuid().ToString("N");
            var repairParked=repairTarget+".previous-"+Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(repairParked);Directory.CreateDirectory(repairIncoming);
            File.WriteAllText(Path.Combine(repairParked,"marker.txt"),"previous");
            File.WriteAllText(Path.Combine(repairIncoming,"marker.txt"),"incoming");
            var repairLayout=new Deployment(repairTarget,true,guard);
            StorageLocation.Write(repairLayout.Journal,new ProgramSwap(repairTarget,repairIncoming,repairParked,next,beforeInstall),guard);
            repairLayout.Repair();
            check(Directory.Exists(repairTarget)&&File.ReadAllText(Path.Combine(repairTarget,"marker.txt"))=="previous"&&
                !File.Exists(repairLayout.Journal)&&Directory.Exists(repairIncoming),
                "Deployment.Repair: прерванное переключение возвращает прежнюю папку и очищает журнал");
            var protectedApp=Path.Combine(protectedDir,"Program");
            var protectedDeploy=new Deployment(protectedApp,true,guard);
            check(Blocks(()=>protectedDeploy.Switch(new ProgramSwap(protectedApp,protectedApp+".incoming-"+Guid.NewGuid().ToString("N"),null,next,null)))&&
                !Directory.Exists(protectedApp)&&!File.Exists(protectedApp+".alexish.json"),
                "Deployment: переключение в защищённую папку блокируется до изменения файлов");
            var junctionApp=Path.Combine(linkToProtected,"Program");
            var junctionDeploy=new Deployment(junctionApp,true,guard);
            check(Blocks(()=>junctionDeploy.Switch(new ProgramSwap(junctionApp,Path.Combine(deployRoot,"incoming-missing"),null,next,null)))&&
                !Directory.Exists(Path.Combine(protectedDir,"Program")),
                "TOCTOU: Deployment не пишет состояние и не переключает папку через junction в «Загрузки»");
            var unknownApp=Path.Combine(outside,"app-unknown");
            var unknownDeploy=new Deployment(unknownApp,true,unknown);
            check(Blocks(()=>unknownDeploy.Switch(new ProgramSwap(unknownApp,unknownApp+".incoming-"+Guid.NewGuid().ToString("N"),null,next,null))),
                "fail-closed: Deployment при неопределённой папке «Загрузки» блокирует переключение");

            // ---- SetupWizard ------------------------------------------------
            var planTarget=new SetupPlan{Folder=Path.Combine(protectedDir,"new-archive"),Mode=0};
            check(Blocks(()=>SetupWizard.ValidateTarget(planTarget,guard))&&!Directory.Exists(planTarget.Folder),
                "SetupWizard.ValidateTarget: создание архива в защищённой папке запрещено");
            var planJunction=new SetupPlan{Folder=Path.Combine(linkToProtected,"new-archive"),Mode=0};
            check(Blocks(()=>SetupWizard.ValidateTarget(planJunction,guard))&&!Directory.Exists(Path.Combine(protectedDir,"new-archive")),
                "TOCTOU: SetupWizard.ValidateTarget не принимает путь через junction в «Загрузки»");
            var planBackup=new SetupPlan{Folder=Path.Combine(outside,"archive-plan"),Destination=Path.Combine(protectedDir,"backups"),Hours=24};
            check(Blocks(()=>SetupWizard.ValidateBackup(planBackup,guard))&&!Directory.Exists(planBackup.Destination),
                "SetupWizard.ValidateBackup: папка резервных копий в «Загрузки» запрещена");
            check(Blocks(()=>SetupWizard.EnsureBackupFolder(Path.Combine(protectedDir,"backups"),guard))&&!Directory.Exists(Path.Combine(protectedDir,"backups")),
                "SetupWizard.EnsureBackupFolder: создание папки копий в «Загрузки» блокируется guard-помощником");
            var safeBackup=Path.Combine(outside,"setup-backup");
            SetupWizard.EnsureBackupFolder(safeBackup,guard);
            check(Directory.Exists(safeBackup),"SetupWizard.EnsureBackupFolder: внешняя папка копий создаётся");
            check(Blocks(()=>SetupWizard.ValidateTarget(new SetupPlan{Folder=Path.Combine(outside,"unknown-archive"),Mode=0},unknown))&&
                Blocks(()=>SetupWizard.EnsureBackupFolder(Path.Combine(outside,"unknown-setup-backup"),unknown))&&
                !Directory.Exists(Path.Combine(outside,"unknown-setup-backup")),
                "fail-closed: SetupWizard блокирует мастер при неопределённой папке «Загрузки»");

            // ---- ImportService / Program helpers ----------------------------
            check(ImportService.HandlingNotice("move",original,Path.Combine(protectedDir,"out"),guard)=="readonly-destination"&&
                ImportService.HandlingNotice("move",original,outside,guard)=="readonly-source"&&
                ImportService.HandlingNotice("copy",original,outside,guard)==null&&
                ImportService.HandlingNotice("leave",original,null,guard)==null,
                "ImportService.HandlingNotice: защищённый источник и назначение распознаются по guard");
            check(ImportService.HandlingNotice("copy",original,Path.Combine(protectedDir,"out"),unknown)=="readonly-destination"&&
                ImportService.HandlingNotice("move",original,outside,unknown)=="readonly-destination"&&
                ImportService.HandlingNotice("leave",original,null,unknown)==null,
                "fail-closed: ImportService при неопределённой папке помечает назначение как защищённое");
            var configuredBackup=Path.Combine(outside,"settings-backup");
            var archiveRoot=Path.Combine(baseDir,"archive-root");
            check(Alexish.Archive.Program.ConfiguredBackupDirectory(configuredBackup,archiveRoot,guard)==Path.GetFullPath(configuredBackup)&&
                Blocks(()=>Alexish.Archive.Program.ConfiguredBackupDirectory(Path.Combine(protectedDir,"backups"),archiveRoot,guard))&&
                Blocks(()=>Alexish.Archive.Program.ConfiguredBackupDirectory(Path.Combine(linkToProtected,"backups"),archiveRoot,guard))&&
                Blocks(()=>Alexish.Archive.Program.ConfiguredBackupDirectory(configuredBackup,archiveRoot,unknown))&&
                Alexish.Archive.Program.ConfiguredBackupDirectory("",archiveRoot,guard)==null,
                "Program endpoint настроек: backupDirectory в «Загрузки», через junction или при неопределённой папке отклоняется");
            check(Throws<ArgumentException>(()=>Alexish.Archive.Program.ConfiguredBackupDirectory(Path.Combine(archiveRoot,"backups"),archiveRoot,guard)),
                "Program endpoint настроек: папка копий внутри рабочего хранилища отклоняется");

            var after=Snapshot(protectedDir);
            check(before.SequenceEqual(after,StringComparer.OrdinalIgnoreCase)&&File.ReadAllText(original)==originalText,
                "неизменность: искусственная защищённая папка и её содержимое не изменились после всех атак");
        }
        finally
        {
            if(fileLink is not null&&File.Exists(fileLink))File.Delete(fileLink);
            if(directoryLink is not null)RemoveLink(directoryLink);
            if(nestedJunction is not null)RemoveLink(nestedJunction);
            RemoveLink(linkToProtected);
            if(Directory.Exists(baseDir))Directory.Delete(baseDir,true);
        }
    }
}
