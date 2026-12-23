using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alexish.Archive;
using Npgsql;

namespace Integration;

// Round 7: an already-bound, current-schema archive must use the same
// Upgrade.Prepare path as older-schema migrations. These checks exercise the
// real Deployment.Command entry point with synthetic archives only.
internal static class DeploymentUpdateChecks
{
    private sealed record ProcessResult(int Code,string Output);
    private sealed record CurrentFixture(UpgradeFlowChecks.Fixture Fixture,string BlobPath,string TreeDigest);
    private static string? newApp;
    private static string ExpectNewApp()=>newApp??throw new InvalidOperationException("New app folder is not prepared.");

    private static string FileDigest(string path)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var input=File.OpenRead(path);
        var buffer=new byte[512*1024];int read;
        while((read=input.Read(buffer))>0)hash.AppendData(buffer,0,read);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
    private static void CopyDirectory(string source,string destination)
    {
        Directory.CreateDirectory(destination);
        foreach(var file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories))
        {
            var relative=Path.GetRelativePath(source,file);
            var target=Path.Combine(destination,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file,target,true);
        }
    }
    private static BackupFile[] BuildManifest(string folder)
    {
        var list=new List<BackupFile>();
        foreach(var file in Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories))
        {
            var relative=Path.GetRelativePath(folder,file);
            if(relative is ".alexish-installation" or ".alexish-mode" or "build-manifest.json" or "Uninstall.exe")continue;
            list.Add(new BackupFile(relative,FileDigest(file),new FileInfo(file).Length));
        }
        return list.OrderBy(item=>item.File,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private static void PrepareNewApp(string pgBin,string destination)
    {
        var source=AppContext.BaseDirectory;
        Directory.CreateDirectory(destination);
        foreach(var file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories))
        {
            var relative=Path.GetRelativePath(source,file);
            var top=relative.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)[0];
            if(top.StartsWith("Integration.",StringComparison.OrdinalIgnoreCase))continue;
            if(relative is ".alexish-installation" or ".alexish-mode" or "build-manifest.json" or "Uninstall.exe")continue;
            var target=Path.Combine(destination,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file,target,true);
        }
        var pgRoot=Directory.GetParent(Path.TrimEndingDirectorySeparator(pgBin))?.FullName
            ??throw new InvalidOperationException("PostgreSQL bin directory has no parent.");
        CopyDirectory(pgRoot,Path.Combine(destination,"runtime","postgres"));
        File.WriteAllText(Path.Combine(destination,"build-manifest.json"),JsonSerializer.Serialize(BuildManifest(destination),Settings.Json));
        newApp=destination;
    }
    private static void WriteInstallation(string target,Installation state)
    {
        Directory.CreateDirectory(target);
        foreach(var name in new[]{"Alexish.Archive.exe","Alexish.Archive.dll"})
            File.Copy(Path.Combine(ExpectNewApp(),name),Path.Combine(target,name),true);
        File.WriteAllText(Path.Combine(target,Deployment.Marker),"AlexishArchive-v1");
        File.WriteAllText(Path.Combine(target,Deployment.ModeFile),"portable");
        var only=BuildManifest(target);
        File.WriteAllText(Path.Combine(target,"build-manifest.json"),JsonSerializer.Serialize(only,Settings.Json));
        File.WriteAllText(target+".alexish.json",JsonSerializer.Serialize(state,Settings.Json));
    }
    private static async Task<ProcessResult> RunInstaller(string appFolder,string host,string target,string? data,string? mode,int timeoutSeconds=300)
    {
        var isDotnet=Path.GetFileNameWithoutExtension(host).Equals("dotnet",StringComparison.OrdinalIgnoreCase);
        var info=new ProcessStartInfo(isDotnet?host:Path.Combine(appFolder,"Alexish.Archive.exe")){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true,WorkingDirectory=appFolder};
        if(isDotnet)info.ArgumentList.Add(Path.Combine(appFolder,"Alexish.Archive.dll"));
        info.ArgumentList.Add("--deploy");info.ArgumentList.Add(target);info.ArgumentList.Add("--portable");info.ArgumentList.Add("--quiet");
        if(mode is not null)info.ArgumentList.Add("--"+mode);
        if(data is not null){info.ArgumentList.Add("--data");info.ArgumentList.Add(data);}
        using var process=Process.Start(info)??throw new IOException("Could not start installer process.");
        var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try{await process.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){try{process.Kill(entireProcessTree:true);}catch{}throw new TimeoutException("Installer process timed out: "+await stderr);}
        return new ProcessResult(process.ExitCode,(await stdout)+(await stderr));
    }
    private static async Task<CurrentFixture> CreateCurrentFixture(string root,string pgBin)
    {
        var fixture=await UpgradeFlowChecks.CreateFixture(root,pgBin,true);
        var settings=Settings.Load(root);var secrets=settings.Secrets();
        await using(var pg=new PostgresRuntime(root,pgBin,settings,secrets))await pg.Start(requireExisting:true);
        NpgsqlConnection.ClearAllPools();
        if(File.ReadAllText(Path.Combine(root,"schema.version")).Trim()!=PostgresRuntime.CurrentSchema.ToString())
            throw new InvalidDataException("Current-schema fixture was not migrated to 36.");
        var blobSha=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("abc")));
        var blob=Path.Combine(root,"blobs",blobSha);
        if(!File.Exists(blob))throw new InvalidDataException("Synthetic attachment blob is missing.");
        return new(fixture,blob,UpgradeFlowChecks.TreeDigest(root));
    }
    private static async Task StartNewAppAndShutdown(string target,string host,string prepared,Action<bool,string> check)
    {
        var isDotnet=Path.GetFileNameWithoutExtension(host).Equals("dotnet",StringComparison.OrdinalIgnoreCase);
        var info=new ProcessStartInfo(isDotnet?host:Path.Combine(target,"Alexish.Archive.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        info.WorkingDirectory=target;
        if(isDotnet)info.ArgumentList.Add(Path.Combine(target,"Alexish.Archive.dll"));
        info.ArgumentList.Add("--headless");info.ArgumentList.Add("--no-collector");info.ArgumentList.Add("--data");info.ArgumentList.Add(prepared);
        using var app=Process.Start(info)??throw new IOException("Could not start updated app.");
        var stdout=app.StandardOutput.ReadToEndAsync();var stderr=app.StandardError.ReadToEndAsync();
        string? baseUrl=null;
        var deadline=DateTime.UtcNow.AddSeconds(75);
        while(DateTime.UtcNow<deadline)
        {
            if(app.HasExited)throw new Exception("Updated application exited before startup. "+(await stdout)+(await stderr));
            var instance=Path.Combine(prepared,"instance.json");
            if(File.Exists(instance))
            {
                try
                {
                    using var doc=JsonDocument.Parse(await File.ReadAllTextAsync(instance));
                    var candidate=doc.RootElement.GetProperty("url").GetString();
                    if(!string.IsNullOrWhiteSpace(candidate)){baseUrl=candidate;break;}
                }
                catch(IOException){}catch(JsonException){}
            }
            await Task.Delay(250);
        }
        if(baseUrl is null)throw new Exception("Updated application did not publish instance.json.");
        var open=File.ReadAllLines(Path.Combine(prepared,"owner-open.url")).Single(line=>line.StartsWith("URL=",StringComparison.Ordinal))[4..];
        var token=open[(open.IndexOf("#token=",StringComparison.Ordinal)+7)..];
        using var handler=new HttpClientHandler{UseProxy=false,UseCookies=true,CookieContainer=new CookieContainer()};
        using var http=new HttpClient(handler){BaseAddress=new Uri(baseUrl+"/")};
        var session=await http.PostAsync("api/session",new StringContent(JsonSerializer.Serialize(new{token}),Encoding.UTF8,"application/json"));
        check(session.IsSuccessStatusCode,"установленная обновлённая программа принимает owner-сессию");
        using var statusDoc=JsonDocument.Parse(await http.GetStringAsync("api/status"));
        var expected=typeof(ArchiveStore).Assembly.GetName().Version!.ToString(3);
        check(statusDoc.RootElement.GetProperty("version").GetString()==expected,
            $"обновлённая программа сообщает версию {expected} после фактического запуска");
        using var shutdown=new HttpRequestMessage(HttpMethod.Post,"api/shutdown");
        shutdown.Headers.Add("X-Archive-UI","1");shutdown.Content=new StringContent("");
        var response=await http.SendAsync(shutdown);
        check(response.IsSuccessStatusCode,"обновлённая программа штатно завершает работу");
        using var exitTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(75));
        await app.WaitForExitAsync(exitTimeout.Token);
        check(app.ExitCode==0,"обновлённая программа завершилась с кодом 0: "+(await stdout)+(await stderr));
    }
    private static async Task AddPostLaunchData(string prepared,string pgBin,Guid collection)
    {
        var settings=Settings.Load(prepared);
        await using var pg=new PostgresRuntime(prepared,pgBin,settings,settings.Secrets());
        await pg.Start(requireExisting:true);
        await using(var store=new ArchiveStore(pg,prepared))
        {
            await store.Ingest(ArchiveStore.Human,collection,
                new IncomingChat("ChatGPT","deployment-update","post-launch-chat","Post launch synthetic chat",null,null,
                    [new("post-launch-message","user","PostLaunchMarker081")]));
        }
        await pg.StopVerified();
        NpgsqlConnection.ClearAllPools();
    }
    private static void CheckFailurePreserves(string statePath,string stateBefore,string programBefore,string archiveBefore,string target,string archiveRoot,string label,ProcessResult result,Action<bool,string> check,int expectedParked=0)
    {
        check(result.Code!=0,label+": установщик вернул ошибку: "+result.Output);
        using var status=JsonDocument.Parse(File.ReadAllText(statePath+".status"));
        var message=status.RootElement.GetProperty("message").GetString()!;
        check(status.RootElement.GetProperty("failed").GetBoolean()&&
              (message.Contains("Повреждены оригиналы",StringComparison.Ordinal)||
               message.Contains("Контрольная сумма",StringComparison.Ordinal)||
               message.Contains("Недостаточно места",StringComparison.Ordinal)||
               message.Contains("Не найден файл",StringComparison.Ordinal)||
               message.Contains("Отсутствует файл вложения",StringComparison.Ordinal)),
            label+": причина отказа — повреждение/нехватка места: "+message);
        check(File.ReadAllText(statePath)==stateBefore&&UpgradeFlowChecks.TreeDigest(target)==programBefore&&
              UpgradeFlowChecks.TreeDigest(archiveRoot)==archiveBefore&&
              File.ReadAllText(Path.Combine(archiveRoot,"schema.version")).Trim()==PostgresRuntime.CurrentSchema.ToString(),
            label+": программа, указатель и исходный архив побайтово сохранены");
        check(Directory.EnumerateDirectories(Path.GetDirectoryName(target)!,Path.GetFileName(target)+".previous-*",SearchOption.TopDirectoryOnly).Count()==expectedParked,
            label+": незавершённое обновление не переключило программу на новую версию");
    }

    public static async Task Run(string freshRoot,string pgBin,Action<bool,string> check)
    {
        var host=Environment.ProcessPath??throw new InvalidOperationException("Current executable path is unavailable.");
        var appFolder=Path.Combine(freshRoot,"newapp");
        PrepareNewApp(pgBin,appFolder);
        check(File.Exists(Path.Combine(appFolder,"build-manifest.json"))&&File.Exists(Path.Combine(appFolder,"runtime","postgres","bin","pg_ctl.exe")),
            "deployment fixture: synthetic new application package and PostgreSQL runtime are complete");

        // 1. Already-bound current-schema archive: same-length damaged
        // attachment must stop before switching, then retry succeeds.
        var damagedRoot=Path.Combine(freshRoot,"bound-damaged-archive");
        var damagedTarget=Path.Combine(freshRoot,"bound-damaged-app");
        var damagedFixture=await CreateCurrentFixture(damagedRoot,pgBin);
        File.WriteAllBytes(damagedFixture.BlobPath,Encoding.UTF8.GetBytes("xyz"));
        var damagedTree=UpgradeFlowChecks.TreeDigest(damagedRoot);
        WriteInstallation(damagedTarget,new Installation(damagedRoot,"ru",[]));
        var damagedState=damagedTarget+".alexish.json";
        var damagedStateBefore=File.ReadAllText(damagedState);var damagedProgramBefore=UpgradeFlowChecks.TreeDigest(damagedTarget);
        var damagedRun=await RunInstaller(appFolder,host,damagedTarget,null,null);
        CheckFailurePreserves(damagedState,damagedStateBefore,damagedProgramBefore,damagedTree,damagedTarget,damagedRoot,
            "повреждённое вложение той же длины на схеме 36 без /DATA",damagedRun,check);
        File.WriteAllBytes(damagedFixture.BlobPath,Encoding.UTF8.GetBytes("abc"));
        var damagedHealthyTree=UpgradeFlowChecks.TreeDigest(damagedRoot);
        var damagedRetry=await RunInstaller(appFolder,host,damagedTarget,null,null);
        check(damagedRetry.Code==0,"повторное обновление после восстановления байтов вложения успешно: "+damagedRetry.Output);
        var damagedInstalled=StorageLocation.Read<Installation>(damagedState);
        check(damagedInstalled.Anchor!=null&&damagedInstalled.Anchor!=damagedRoot&&Directory.Exists(damagedInstalled.Anchor)&&
              damagedInstalled.PreviousData==damagedRoot&&damagedInstalled.PreviousApp!=null&&Directory.Exists(damagedInstalled.PreviousApp)&&
              damagedInstalled.Recovery!=null&&Directory.Exists(damagedInstalled.Recovery)&&
              damagedInstalled.OriginalStamp==Upgrade.Stamp(damagedRoot)&&
              File.Exists(Path.Combine(Path.GetDirectoryName(damagedInstalled.Anchor)!, "verified.json")),
            "успешное обновление привязанного архива создало проверенную копию, recovery-копию и штатную пару отката");
        check(UpgradeFlowChecks.TreeDigest(damagedRoot)==damagedHealthyTree&&
              File.ReadAllText(Path.Combine(damagedRoot,"schema.version")).Trim()==PostgresRuntime.CurrentSchema.ToString(),
            "исходный архив схемы 36 остался побайтово неизменным после подготовки и запуска обновления");
        var damagedPrepared=damagedInstalled.Anchor??throw new InvalidDataException("No prepared anchor after retry.");
        var preparedDigest=UpgradeFlowChecks.TreeDigest(damagedPrepared);
        var preRollback=await RunInstaller(appFolder,host,damagedTarget,null,"rollback");
        var rolledState=StorageLocation.Read<Installation>(damagedState);
        check(preRollback.Code==0&&rolledState.Anchor==damagedRoot&&
              UpgradeFlowChecks.TreeDigest(damagedTarget)==damagedProgramBefore&&
              UpgradeFlowChecks.TreeDigest(damagedRoot)==damagedHealthyTree&&
              Directory.Exists(damagedPrepared)&&UpgradeFlowChecks.TreeDigest(damagedPrepared)==preparedDigest,
            "откат до первого запуска вернул прежнюю программу и исходный архив, сохранив новую копию: "+preRollback.Output);

        // 2. Missing attachment must also refuse safely, and retry succeeds.
        var missingRoot=Path.Combine(freshRoot,"bound-missing-archive");
        var missingTarget=Path.Combine(freshRoot,"bound-missing-app");
        var missingFixture=await CreateCurrentFixture(missingRoot,pgBin);
        File.Delete(missingFixture.BlobPath);
        var missingTree=UpgradeFlowChecks.TreeDigest(missingRoot);
        WriteInstallation(missingTarget,new Installation(missingRoot,"ru",[]));
        var missingState=missingTarget+".alexish.json";var missingStateBefore=File.ReadAllText(missingState);
        var missingProgramBefore=UpgradeFlowChecks.TreeDigest(missingTarget);
        var missingRun=await RunInstaller(appFolder,host,missingTarget,null,null);
        CheckFailurePreserves(missingState,missingStateBefore,missingProgramBefore,missingTree,missingTarget,missingRoot,
            "отсутствующее вложение на схеме 36 без /DATA",missingRun,check);
        File.WriteAllBytes(missingFixture.BlobPath,Encoding.UTF8.GetBytes("abc"));
        var missingRetry=await RunInstaller(appFolder,host,missingTarget,null,null);
        check(missingRetry.Code==0&&StorageLocation.Read<Installation>(missingState).PreviousData==missingRoot,
            "повторное обновление после восстановления отсутствующего вложения успешно и создало пару отката: "+missingRetry.Output);

        // 3. Update after the new program has run and data has been added;
        // rollback must preserve both consistent archives.
        var launchRoot=Path.Combine(freshRoot,"launch-rollback-archive");
        var launchTarget=Path.Combine(freshRoot,"launch-rollback-app");
        var launchFixture=await CreateCurrentFixture(launchRoot,pgBin);
        WriteInstallation(launchTarget,new Installation(launchRoot,"ru",[]));
        var launchStatePath=launchTarget+".alexish.json";
        var launchProgramBefore=UpgradeFlowChecks.TreeDigest(launchTarget);
        var launchOldTree=launchFixture.TreeDigest;
        var launchInstall=await RunInstaller(appFolder,host,launchTarget,null,null);
        check(launchInstall.Code==0,"подготовка обновления для отката после запуска успешна: "+launchInstall.Output);
        var launchState=StorageLocation.Read<Installation>(launchStatePath);
        var launchPrepared=launchState.Anchor??throw new InvalidDataException("No prepared anchor for launch rollback.");
        await StartNewAppAndShutdown(launchTarget,host,launchPrepared,check);
        await AddPostLaunchData(launchPrepared,pgBin,launchFixture.Fixture.CollectionId);
        var newDataTree=UpgradeFlowChecks.TreeDigest(launchPrepared);
        check(newDataTree!=launchOldTree&&UpgradeFlowChecks.TreeDigest(launchRoot)==launchOldTree,
            "после запуска новые данные записаны только в новую копию архива; исходный архив не изменён");
        var launchRollback=await RunInstaller(appFolder,host,launchTarget,null,"rollback");
        var launchRolled=StorageLocation.Read<Installation>(launchStatePath);
        check(launchRollback.Code==0&&launchRolled.Anchor==launchRoot&&
              UpgradeFlowChecks.TreeDigest(launchTarget)==launchProgramBefore&&
              UpgradeFlowChecks.TreeDigest(launchRoot)==launchOldTree&&
              Directory.Exists(launchPrepared)&&UpgradeFlowChecks.TreeDigest(launchPrepared)==newDataTree,
            "откат после запуска и новых данных вернул прежнюю программу и исходный архив, сохранив новую копию с данными: "+launchRollback.Output);

        // 4. Explicit /DATA on a modern install without an anchor.
        var explicitRoot=Path.Combine(freshRoot,"explicit-data-archive");
        var explicitTarget=Path.Combine(freshRoot,"explicit-data-app");
        var explicitFixture=await CreateCurrentFixture(explicitRoot,pgBin);
        WriteInstallation(explicitTarget,new Installation(null,"ru",[]));
        var explicitStatePath=explicitTarget+".alexish.json";
        var explicitRun=await RunInstaller(appFolder,host,explicitTarget,explicitRoot,null);
        var explicitState=StorageLocation.Read<Installation>(explicitStatePath);
        check(explicitRun.Code==0&&explicitState.Anchor!=null&&explicitState.Anchor!=explicitRoot&&
              explicitState.PreviousData==explicitRoot&&explicitState.PreviousApp!=null&&
              explicitState.OriginalStamp==Upgrade.Stamp(explicitRoot)&&explicitState.Recovery!=null&&
              UpgradeFlowChecks.TreeDigest(explicitRoot)==explicitFixture.TreeDigest,
            "обновление с явным /DATA на схеме 36 использует подготовленную копию и сохраняет исходник: "+explicitRun.Output);

        // 5. An installation that already has previous-update metadata and
        // rollback materials: a failed next update must keep all of them.
        var chainRoot=Path.Combine(freshRoot,"chain-archive");
        var chainTarget=Path.Combine(freshRoot,"chain-app");
        var chainFixture=await CreateCurrentFixture(chainRoot,pgBin);
        WriteInstallation(chainTarget,new Installation(chainRoot,"ru",[]));
        var chainStatePath=chainTarget+".alexish.json";
        var first=await RunInstaller(appFolder,host,chainTarget,null,null);
        check(first.Code==0,"первое обновление для цепочки предыдущих материалов успешно: "+first.Output);
        var state1=StorageLocation.Read<Installation>(chainStatePath);
        var prepared1=state1.Anchor??throw new InvalidDataException();
        var previousApp1=state1.PreviousApp??throw new InvalidDataException();
        var recovery1=state1.Recovery??throw new InvalidDataException();
        var oldProgram1=UpgradeFlowChecks.TreeDigest(previousApp1);
        var oldRecovery1=UpgradeFlowChecks.TreeDigest(recovery1);
        var state1Bytes=File.ReadAllText(chainStatePath);
        var targetAfter1=UpgradeFlowChecks.TreeDigest(chainTarget);
        var blob1=Path.Combine(prepared1,"blobs",Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("abc"))));
        File.WriteAllBytes(blob1,Encoding.UTF8.GetBytes("xyz"));
        var prepared1Damaged=UpgradeFlowChecks.TreeDigest(prepared1);
        var chainFailure=await RunInstaller(appFolder,host,chainTarget,null,null);
        CheckFailurePreserves(chainStatePath,state1Bytes,targetAfter1,prepared1Damaged,chainTarget,prepared1,
            "неудачное повторное обновление при наличии прежних материалов отката",chainFailure,check,1);
        check(Directory.Exists(previousApp1)&&Directory.Exists(recovery1)&&Directory.Exists(chainRoot)&&
              UpgradeFlowChecks.TreeDigest(previousApp1)==oldProgram1&&
              UpgradeFlowChecks.TreeDigest(recovery1)==oldRecovery1&&
              UpgradeFlowChecks.TreeDigest(chainRoot)==chainFixture.TreeDigest,
            "неудачное повторное обновление сохранило прежнюю программу, recovery и исходный архив предыдущего обновления");
        File.WriteAllBytes(blob1,Encoding.UTF8.GetBytes("abc"));
        var prepared1Healthy=UpgradeFlowChecks.TreeDigest(prepared1);
        var second=await RunInstaller(appFolder,host,chainTarget,null,null);
        var state2=StorageLocation.Read<Installation>(chainStatePath);
        check(second.Code==0&&state2.Anchor!=null&&state2.Anchor!=prepared1&&state2.PreviousData==prepared1&&
              state2.PreviousApp!=null&&state2.PreviousApp!=previousApp1&&Directory.Exists(state2.PreviousApp)&&
              state2.Recovery!=null&&state2.Recovery!=recovery1&&Directory.Exists(state2.Recovery)&&
              state2.OriginalStamp==Upgrade.Stamp(prepared1),
            "обновление установки с прежними сведениями отката создало новую пару предыдущей программы и её архива: "+second.Output);
        check(Directory.Exists(previousApp1)&&Directory.Exists(recovery1)&&Directory.Exists(chainRoot)&&
              Directory.Exists(prepared1)&&UpgradeFlowChecks.TreeDigest(prepared1)==prepared1Healthy&&
              UpgradeFlowChecks.TreeDigest(previousApp1)==oldProgram1&&UpgradeFlowChecks.TreeDigest(recovery1)==oldRecovery1&&
              UpgradeFlowChecks.TreeDigest(chainRoot)==chainFixture.TreeDigest,
            "успешное повторное обновление сохранило материалы и архивы предыдущего обновления");

        // The explicit capacity guard is unchanged and runs before any copy.
        var capacityRejected=false;
        try{Upgrade.Capacity(128L<<20,1L<<20);}catch(InvalidOperationException){capacityRejected=true;}
        check(capacityRejected,"проверка нехватки свободного места по-прежнему отклоняет подготовку до копирования");
    }
}
