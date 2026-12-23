using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Alexish.Archive;

internal sealed record Installation(string? Anchor,string Language,string[] Aliases,string? PreviousApp=null,
    string? PreviousData=null,string? Recovery=null,string? OriginalStamp=null);
internal sealed record ProgramSwap(string Target,string Incoming,string? Parked,Installation Next,Installation? Before);

internal sealed class Deployment
{
    internal const string ModeFile=".alexish-mode";
    internal const string Marker=".alexish-installation";
    internal const string Executable="Alexish.Archive.exe";
    internal static readonly string DefaultData=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Alexish AI","Archive");
    internal static readonly string AppPath=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    internal static readonly bool Portable=File.Exists(Path.Combine(AppPath,ModeFile))&&File.ReadAllText(Path.Combine(AppPath,ModeFile))=="portable";
    internal static readonly bool Installed=File.Exists(Path.Combine(AppPath,ModeFile));
    internal static readonly Deployment Current=new(AppPath,Portable);
    private readonly string target;
    private readonly bool portable;
    private readonly ReadOnlyFolderGuard readOnly;
    internal readonly string State;
    internal string Journal=>State+".pending";
    internal string Draft=>State+".draft";
    internal Installation? Load()=>File.Exists(State)?StorageLocation.Read<Installation>(State):null;
    internal static bool Same(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    internal static string Normal(string input)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
    internal static string MutexName(string root)=>"Local\\AlexishArchive-"+Ids.Hash(Normal(root).ToLowerInvariant())[..20];
    internal static string StopName(string root)=>MutexName(root)+"-exit";
    internal static bool Overlap(string a,string b)=>StorageLocation.Inside(a,b)||StorageLocation.Inside(b,a);
    internal Deployment(string folder,bool isolated,ReadOnlyFolderGuard? guard=null)
    {
        target=Normal(folder);portable=isolated;
        State=portable?target+".alexish.json":Path.Combine(Path.GetDirectoryName(DefaultData)!,"Archive-launch.json");
        readOnly=guard??ProtectedDownloads.Current;
    }

    internal static bool Command(string[] args)
    {
        var remove=args.Contains("--check-remove");
        var dest=remove?AppPath:Program.Option(args,"--deploy");
        if(dest==null)return false;
        var language=NativeText.InstallerLanguage(Program.Option(args,"--language"));
        bool quiet=args.Contains("--quiet");
        ApplicationConfiguration.Initialize();
        var house=new Deployment(dest,remove?Portable:args.Contains("--portable"));
        try
        {
            using var busy=new Mutex(true,MutexName(house.State)+"-deploy",out var locked);
            if(!locked)throw new IOException("Другой установщик уже работает. / Another setup is running.");
            if(remove)
            {
                if(File.Exists(house.Journal))throw new IOException();
                VerifyProgram(AppPath,false).GetAwaiter().GetResult();
                house.WaitForExit(house.Load()?.Anchor,language,quiet);
            }
            else house.Install(args,language,quiet);
        }
        catch(Exception ex)
        {
            Environment.ExitCode=1;
            var stage=ex.GetType().Name;
            try{if(File.Exists(house.State+".status"))stage+=" · "+StorageLocation.Read<JsonElement>(house.State+".status").GetProperty("stage").GetString();}
            catch(Exception){}
            var generic=NativeText.Get(language,
                "Закрой приложение и проверь доступность хранилища, свободное место и права. После прерывания запусти установщик повторно.",
                "Close the application and check storage, disk space and permissions. If interrupted, run Setup again.");
            var message=ex is InvalidDataException or InvalidOperationException or ArgumentException &&
                NativeText.IsKnownError(ex.Message) ? NativeText.Error(language,ex.Message,generic) : generic;
            // Keep the failure diagnostics for both silent and interactive
            // setup: the UI only shows a short localized message, while the
            // status record retains the failing stage and the actual cause.
            try{StorageLocation.Write(house.State+".status",new{stage,failed=true,error=ex.HResult,message=ex.Message});}
            catch(Exception){}
            if(!quiet)MessageBox.Show(message,"Alexish Archive",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            else Console.Error.WriteLine(stage+": "+ex.Message);
        }
        return true;
    }

    internal static string? ScriptData(string script)
    {
        // Read a literal relative folder from a legacy launcher. Never evaluate script code.
        if(!File.Exists(script)||new FileInfo(script).Length>262144)return null;
        var pattern=@"(?im)^\s*\$archiveRoot\s*=\s*Join-Path\s+\$PSScriptRoot\s+'([^'\\/:]+)'\s*$";
        var scriptText=File.ReadAllText(script);
        var match=Regex.Matches(scriptText,pattern);
        return match.Count==1 && scriptText.Contains("--data")?
            Normal(Path.Combine(Path.GetDirectoryName(script)!,match[0].Groups[1].Value)):null;
    }
    private static string? Flag(string text,string name)
    {
        var m=Regex.Match(text,"(?:^|\\s)"+Regex.Escape(name)+"\\s+(?:\"([^\"]+)\"|(\\S+))",RegexOptions.IgnoreCase);
        return m.Success?(m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Value):null;
    }
    private string? Discover(bool existing,string language,bool quiet)
    {
        if(portable)return null;
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknown=false;
        if(Directory.Exists(DefaultData)&&Directory.EnumerateFileSystemEntries(DefaultData).Any())paths.Add(DefaultData);
        using var run=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if(run?.GetValue("AlexishArchive") is string command)
        {
            if(Flag(command,"--data") is string path)paths.Add(Normal(path));
            else unknown=true;
        }
        var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),"Alexish AI");
        if(Directory.Exists(dir))
        {
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            foreach(var file in Directory.GetFiles(dir,"*.lnk"))
            {
                dynamic shortcut=shell.CreateShortcut(file);
                string exe=shortcut.TargetPath,options=shortcut.Arguments;
                if(Same(exe,Path.Combine(target,Executable)))
                {
                    if(Flag(options,"--data") is string data)paths.Add(Normal(data));
                }
                else if(Flag(options,"-File") is string script)
                {
                    if(ScriptData(script) is string found)paths.Add(found);else unknown=true;
                }
            }
        }
        if(!unknown && paths.Count==1)return paths.Single();
        if(!existing&&!unknown&&paths.Count==0)return null;
        if(!quiet)
        {
            var selected=NativeFolderDialog.Pick("existing-archive",NativeText.Get(language,"Выбери папку существующего архива","Select the existing archive folder"),null);
            if(selected is not null)return Normal(selected);
        }
        throw new InvalidOperationException("Не удалось однозначно определить хранилище. / Select the existing storage folder.");
    }

    private void WaitForExit(string? anchor,string language,bool quiet)
    {
        var requestedStop=false;
        if(anchor!=null && EventWaitHandle.TryOpenExisting(StopName(anchor),out var signal))
            using(signal)requestedStop=signal.Set();
        var timeout=Stopwatch.StartNew();
        while(true)
        {
            bool open=false;
            foreach(var process in Process.GetProcessesByName("Alexish.Archive"))
            {
                using(process)try
                {
                    if(process.Id!=Environment.ProcessId && Same(process.MainModule?.FileName,Path.Combine(target,Executable)))open=true;
                }
                catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
            }
            if(!open)return;
            if(timeout.Elapsed.TotalSeconds<(requestedStop?60:4)){Thread.Sleep(250);continue;}
            if(quiet||MessageBox.Show(NativeText.Get(language,"Выбери «Выход» в трее работающего архива и нажми «Повторить».","Exit the running archive from the tray, then select Retry."),"Alexish Archive",
                MessageBoxButtons.RetryCancel,MessageBoxIcon.Information)!=DialogResult.Retry)
                throw new InvalidOperationException("Ожидается выход из архива. / Exit the archive first.");
            timeout.Restart();
        }
    }

    private static async Task VerifyProgram(string folder,bool hashes,WorkspaceOperations.Operation? progress=null)
    {
        StorageLocation.CheckLocalPath(new DirectoryInfo(folder));
        if(File.ReadAllText(Path.Combine(folder,Marker))!="AlexishArchive-v1")throw new InvalidDataException("Invalid installation marker");
        var list=StorageLocation.Read<BackupFile[]>(Path.Combine(folder,"build-manifest.json"));
        var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in list)
        {
            var path=Normal(Path.Combine(folder,file.File));
            if(Path.IsPathRooted(file.File)||!StorageLocation.Inside(folder,path)||!files.Add(path)||!BackupFile.ValidHash(file.Sha256))
                throw new InvalidDataException("Invalid program manifest");
        }
        if(!files.Contains(Path.Combine(folder,Executable))||!files.Contains(Path.Combine(folder,"Alexish.Archive.dll")))
            throw new InvalidDataException("Incomplete program manifest");
        foreach(var extra in new[]{Marker,ModeFile,"Uninstall.exe","build-manifest.json"})files.Add(Path.Combine(folder,extra));
        var queue=new Stack<DirectoryInfo>();queue.Push(new DirectoryInfo(folder));
        while(queue.TryPop(out var dir))foreach(var entry in dir.EnumerateFileSystemInfos())
        {
            if((entry.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Invalid program path");
            if(entry is DirectoryInfo child)queue.Push(child);
            else if(!files.Contains(entry.FullName))throw new InvalidDataException("В папке программы есть посторонние файлы. / Unexpected files in the application folder.");
        }
        if(!hashes)return;
        long checkedBytes=0,total=list.Sum(f=>f.Size);
        foreach(var file in list)
        {
            await file.Verify(folder);
            progress?.Report("install",checkedBytes+=file.Size,total);
        }
    }

    private async Task<string> Stage(WorkspaceOperations.Operation op)
    {
        const string operation="подготовка файлов программы";
        op.Report("install");
        var parentPath=Path.GetDirectoryName(target)??throw new InvalidDataException();
        var siblingName=Path.GetFileName(target)+".incoming-"+Guid.NewGuid().ToString("N");
        string sibling;
        using(var parent=GuardedDirectory.PinOrCreate(parentPath,operation,readOnly))
        using(var staging=parent.CreateNewDirectory(siblingName,operation))
        {
            foreach(var input in Directory.EnumerateFiles(AppPath,"*",SearchOption.AllDirectories))
            {
                var relative=Path.GetRelativePath(AppPath,input);
                var directory=Path.GetDirectoryName(relative);
                if(!string.IsNullOrEmpty(directory))staging.EnsureRelativeDirectory(directory,operation);
                staging.CopyFileFrom(input,relative,operation);
            }
            staging.WriteAllText(Marker,"AlexishArchive-v1",operation);
            staging.WriteAllText(ModeFile,portable?"portable":"standard",operation);
            sibling=staging.FullPath;
        }
        await VerifyProgram(sibling,true,op);
        return sibling;
    }
    internal static void SelfContained(string path,string app)
    {
        if(Overlap(path,app))throw new InvalidOperationException("Раздели папки программы и данных. / Choose separate application and storage folders.");
    }

    private bool SavedApp(string path,string kind)=>path.StartsWith(target+"."+kind+"-",StringComparison.OrdinalIgnoreCase)
        && Guid.TryParseExact(path[(target.Length+kind.Length+2)..],"N",out _);
    // Keep an on-disk intent over the two same-volume renames. Only an
    // interrupted switch can leave a missing program folder. Data never move.
    internal void Repair()
    {
        if(!File.Exists(Journal))return;
        var pending=StorageLocation.Read<ProgramSwap>(Journal);
        if(!Same(target,pending.Target) || pending.Parked!=null&&!SavedApp(pending.Parked,"previous") ||
            !SavedApp(pending.Incoming,"incoming")&&!SavedApp(pending.Incoming,"previous"))throw new InvalidDataException();
        const string operation="восстановление установки программы";
        var targetName=Path.GetFileName(target);
        var incomingName=Path.GetFileName(pending.Incoming);
        var parkedName=pending.Parked is null?null:Path.GetFileName(pending.Parked);
        using var stateDirectory=GuardedDirectory.Pin(Path.GetDirectoryName(State)!,operation,readOnly);
        if(Directory.Exists(pending.Incoming))
        {
            using var parent=GuardedDirectory.Pin(Path.GetDirectoryName(target)!,operation,readOnly);
            if(parkedName!=null&&Directory.Exists(pending.Parked))
            {
                if(Directory.Exists(target))
                {
                    using var existing=parent.OpenExistingDirectory(targetName,true,operation);
                    existing.DeleteEmpty(operation);
                }
                parent.RenameDirectory(parkedName,targetName,false,operation);
            }
            if(pending.Before!=null)StorageLocation.Write(State,pending.Before,readOnly);
        }
        else
        {
            if(!File.Exists(Path.Combine(target,Marker)))throw new InvalidDataException();
            StorageLocation.Write(State,pending.Next,readOnly);
        }
        _=stateDirectory.TryDeleteFile(Path.GetFileName(Journal),operation);
    }
    internal void Switch(ProgramSwap pending)
    {
        const string operation="переключение версии программы";
        StorageLocation.Write(Journal,pending,readOnly);
        try
        {
            using var parent=GuardedDirectory.Pin(Path.GetDirectoryName(target)!,operation,readOnly);
            using var stateDirectory=GuardedDirectory.Pin(Path.GetDirectoryName(State)!,operation,readOnly);
            var targetName=Path.GetFileName(target);
            var incomingName=Path.GetFileName(pending.Incoming);
            var parkedName=pending.Parked is null?null:Path.GetFileName(pending.Parked);
            if(parkedName!=null)parent.RenameDirectory(targetName,parkedName,false,operation);
            else if(Directory.Exists(target))
            {
                using var existing=parent.OpenExistingDirectory(targetName,true,operation);
                existing.DeleteEmpty(operation);
            }
            parent.RenameDirectory(incomingName,targetName,false,operation);
            StorageLocation.Write(State,pending.Next,readOnly);
            _=stateDirectory.TryDeleteFile(Path.GetFileName(Journal),operation);
        }
        catch{Repair();throw;}
    }

    private void Install(string[] args,string language,bool quiet)
    {
        if(!Path.IsPathFullyQualified(target)||target.Length>150||target.StartsWith(@"\\")||
           new DirectoryInfo(target).Parent==null||new DriveInfo(Path.GetPathRoot(target)!).DriveType!=DriveType.Fixed)
            throw new InvalidOperationException("Выбери другую локальную папку. / Choose a local folder with a shorter path.");
        readOnly.EnsureWritable(target,"папка программы");
        StorageLocation.CheckLocalPath(new DirectoryInfo(target));
        SelfContained(target,AppPath);
        using var reg=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\AlexishArchive");
        if(reg?.GetValue("InstallLocation") is string registered && !string.IsNullOrEmpty(registered) &&
            (portable?Overlap(target,Normal(registered)):!Same(Normal(registered),target)))
            throw new InvalidOperationException("Обновление возможно в каталоге установленной программы. / Use the existing installation folder.");
        using(var stateDirectory=GuardedDirectory.PinOrCreate(Path.GetDirectoryName(State)!,"установка программы",readOnly)){ }
        using(var targetParent=GuardedDirectory.PinOrCreate(Path.GetDirectoryName(target)!,"установка программы",readOnly)){ }
        Repair();
        var existing=Directory.Exists(target)&&Directory.EnumerateFileSystemEntries(target).Any();
        var mode=Path.Combine(target,ModeFile);
        var modern=File.Exists(mode);
        if(existing)
        {
            if(!File.Exists(Path.Combine(target,Marker))||modern&&(File.ReadAllText(mode)=="portable")!=portable)
                throw new InvalidDataException("Выбери пустую папку. / Choose an empty folder.");
            var version=FileVersionInfo.GetVersionInfo(Path.Combine(target,"Alexish.Archive.dll")).ProductVersion?.Split('+')[0];
            if(ReleaseOrder.IsNewer(version,ThisVersion))throw new InvalidOperationException("Понижение версии запрещено. / Downgrade is not allowed.");
        }
        var previous=Load();
        if(modern&&previous==null)throw new InvalidDataException("Отсутствует указатель на архив. / Missing archive location.");
        var supplied=Program.Option(args,"--data");
        var rollback=args.Contains("--rollback");
        var archive=previous?.Anchor??supplied??Discover(existing&&!modern,language,quiet);
        if(supplied!=null&&previous?.Anchor!=null&&!Same(Normal(supplied),previous.Anchor))
            throw new InvalidOperationException("Путь к архиву не совпадает. / Storage path mismatch.");
        if(existing&&!modern && archive==null)
            throw new InvalidDataException("Укажи папку существующего архива. / Existing storage is required.");
        if(archive!=null)
        {
            archive=Upgrade.Existing(archive);
            SelfContained(archive,target);
            SelfContained(StorageLocation.ActiveRoot(archive),target);
        }
        if(!quiet&&archive!=null)
        {
            string label=rollback?NativeText.Get(language,"Вернуть предыдущую программу и архив? Более новые данные останутся в отдельной папке.","Return to the previous version and archive? Newer data will remain in a separate folder."):
                NativeText.Get(language,"Продолжить с этим архивом? Сначала заверши работу старой версии.","Continue with this archive? Exit the old version first.");
            var chosen=rollback?previous?.PreviousData:StorageLocation.ActiveRoot(archive);
            if(MessageBox.Show(label+"\n\n"+chosen,"Alexish Archive",MessageBoxButtons.OKCancel,MessageBoxIcon.Information)!=DialogResult.OK)
                throw new OperationCanceledException();
        }
        WaitForExit(archive,language,quiet);
        using var service=archive==null?null:Acquire(archive);
        using var physical=archive==null?null:AcquirePhysical(StorageLocation.ActiveRoot(archive));
        var parked=existing?target+".previous-"+Guid.NewGuid().ToString("N"):null;
        Maintenance.Run(language,quiet,async op=>{
            if(existing){op.Report("programCheck");await VerifyProgram(target,true);}
            if(rollback)
            {
                if(previous?.PreviousApp is not string old || previous.PreviousData is not string oldRoot ||
                   !SavedApp(old,"previous") || !existing)throw new InvalidOperationException("Нет версии для отката. / No previous version.");
                await VerifyProgram(old,true);
                var original=Upgrade.Existing(oldRoot);
                if(previous.OriginalStamp==null||Upgrade.Stamp(original)!=previous.OriginalStamp)
                    throw new InvalidDataException("Старое хранилище изменено. Откат остановлен. / Original storage has changed. Rollback stopped.");
                op.Report("switch");
                Switch(new(target,old,parked,new(original,previous.Language,[]),previous));
                return true;
            }
            // Run native database tools from the verified destination volume. NSIS
            // private temp folders may deny access to a restricted PostgreSQL child.
            var next=await Stage(op);
            var installed=previous??new Installation(null,language,[]);
            if(archive!=null)
            {
                // Every update of an existing or explicitly supplied archive
                // uses the same verified preparation, independent of the
                // schema version or whether the previous pointer already
                // contains an anchor. The source archive never changes.
                var job=new Upgrade(Path.Combine(next,"runtime","postgres","bin"),op);
                var stamp=Upgrade.Stamp(archive);
                var prepared=await job.Prepare(archive);
                installed=new(prepared,NativeText.Language(prepared),[archive,StorageLocation.ActiveRoot(archive)],parked,archive,job.Backup,stamp);
                if(stamp!=Upgrade.Stamp(archive))throw new IOException();
            }
            op.Report("switch");
            Switch(new(target,next,parked,installed,previous));
            return true;
        },State+".status");
    }
    internal static string ThisVersion=>typeof(Deployment).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute),false)
        .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion.Split('+')[0];

    internal static Mutex Acquire(string anchor)
    {
        var handle=new Mutex(true,MutexName(anchor)+"-service",out var acquired);
        if(acquired)return handle;
        handle.Dispose();
        throw new InvalidOperationException("Служба ещё работает. / The service is still running.");
    }
    internal static Mutex AcquirePhysical(string active)
    {
        var handle=new Mutex(true,@"Global\AlexishActive-"+Ids.Hash(Normal(active).ToUpperInvariant())[..32],out var acquired);
        if(acquired)return handle;
        handle.Dispose();
        throw new InvalidOperationException("Хранилище занято. / The archive is in use.");
    }
}
