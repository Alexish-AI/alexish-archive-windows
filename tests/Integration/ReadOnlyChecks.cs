using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alexish.Archive;

internal static class ReadOnlyChecks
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

    private static bool Blocks(Action action)
    {
        try{action();return false;}
        catch(UnauthorizedAccessException){return true;}
    }

    private static bool Rejects(Action action)
    {
        try{action();return false;}
        catch(ArgumentException){return true;}
    }

    internal static async Task Run(ArchiveStore store,string home,Action<bool,string> check)
    {
        var baseDir=Directory.CreateDirectory(Path.Combine(home,"readonly-"+Guid.NewGuid().ToString("N")[..10])).FullName;
        var protectedDir=Directory.CreateDirectory(Path.Combine(baseDir,"protected")).FullName;
        var outside=Directory.CreateDirectory(Path.Combine(baseDir,"outside")).FullName;
        var target=Directory.CreateDirectory(Path.Combine(baseDir,"managed")).FullName;
        var linkToProtected=Path.Combine(baseDir,"link-to-protected");
        var linkInsideProtected=Path.Combine(protectedDir,"link-to-outside");
        var systemDownloads=ExportWatch.Downloads();
        var guard=new ReadOnlyFolderGuard(protectedDir);
        try
        {
            check(guard.Contains(protectedDir),"защита «Загрузок»: корневая папка");
            check(guard.Contains(Path.Combine(protectedDir,"nested","file.txt")),
                "защита «Загрузок»: вложенный отсутствующий путь");
            check(guard.Contains(Path.Combine(protectedDir,"nested","..","other.txt")),
                "защита «Загрузок»: нормализованный путь с ..");
            check(guard.Contains(@"\\?\"+Path.Combine(protectedDir,"extended.txt")),
                "защита «Загрузок»: расширенный путь \\\\?\\");
            check(!guard.Contains(outside),"защита «Загрузок»: посторонняя папка не защищена");
            check(Blocks(()=>guard.EnsureWritable(Path.Combine(protectedDir,"new.txt"),"test")),
                "защита «Загрузок»: запись в корень запрещена");

            Junction(linkToProtected,protectedDir);
            check(guard.Contains(Path.Combine(linkToProtected,"new.txt")),
                "защита «Загрузок»: junction снаружи к защищённой папке распознан");
            check(Blocks(()=>guard.EnsureWritable(Path.Combine(linkToProtected,"new.txt"),"test")),
                "защита «Загрузок»: запись через junction к защищённой папке запрещена");

            Junction(linkInsideProtected,outside);
            check(guard.Contains(Path.Combine(linkInsideProtected,"new.txt")),
                "защита «Загрузок»: путь внутри защищённой папки через junction наружу запрещён");
            check(Blocks(()=>guard.EnsureWritable(Path.Combine(linkInsideProtected,"new.txt"),"test")),
                "защита «Загрузок»: запись через внутренний junction запрещена");

            if(!string.IsNullOrWhiteSpace(systemDownloads))
            {
                var systemGuard=new ReadOnlyFolderGuard(systemDownloads);
                check(systemGuard.Contains(Path.Combine(systemDownloads,"alexish-readonly-probe","file.txt")),
                    "защита системных «Загрузок»: вложенный путь запрещён для записи");
                check(systemGuard.Contains(@"\\?\"+Path.Combine(systemDownloads,"alexish-readonly-probe","file.txt")),
                    "защита системных «Загрузок»: расширенный путь запрещён для записи");
                var newStorage=Path.Combine(systemDownloads,"alexish-readonly-probe-"+Guid.NewGuid().ToString("N"));
                check(Blocks(()=>StorageLocation.NewTarget(store.ImportRoot,store.ImportRoot,newStorage)),
                    "«Загрузки» нельзя использовать как каталог нового хранилища");
            }

            var protectedWatch=new ExportWatch(store,()=>protectedDir,TimeSpan.Zero,guard);
            check(Rejects(()=>protectedWatch.Save(new ImportSettings(
                    [new ImportFolder(protectedDir,"readonly-check")],Enabled:true,Paused:true,Action:"move",Destination:target))),
                "настройки: перемещение из «Загрузок» недоступно");
            check(Rejects(()=>protectedWatch.Save(new ImportSettings(
                    [new ImportFolder(outside,"readonly-check")],Enabled:true,Paused:true,Action:"copy",Destination:protectedDir))),
                "настройки: «Загрузки» недоступны как место назначения");
            protectedWatch.Save(new ImportSettings(
                [new ImportFolder(protectedDir,"readonly-check")],Enabled:true,Paused:true,Action:"copy",Destination:target));
            check(protectedWatch.SettingsSnapshot.Action=="copy",
                "настройки: копирование из «Загрузок» разрешено");

            var json=Encoding.UTF8.GetBytes("""
                [{"id":"readonly-probe","title":"Readonly probe","mapping":{"node":{"id":"m","parent":null,
                "message":{"id":"m","author":{"role":"user"},"content":{"parts":["Readonly probe"]},"update_time":10.0}}}}]
                """);
            var sourcePath=Path.Combine(protectedDir,"protected-export.json");
            await File.WriteAllBytesAsync(sourcePath,json);
            var info=new FileInfo(sourcePath);
            var digest=Convert.ToHexStringLower(SHA256.HashData(json));
            async Task<Guid> Queue(WatchTicket ticket,string handling)
            {
                var (_,id)=await store.StageImport("ChatGPT","readonly-check","protected-export.json","application/json",
                    new MemoryStream(json),default,JsonSerializer.Serialize(ticket),handling);
                return id;
            }
            var service=new ImportService(store,new Health(),protectedWatch);

            var moveTicket=new WatchTicket(sourcePath,json.Length,info.LastWriteTimeUtc.Ticks,"readonly-test",digest,
                Manual:true,Force:true,Action:"move",Destination:target);
            var moveId=await Queue(moveTicket,"move");
            var moved=await service.Process(moveId,default)??throw new Exception("Safe queued move failed");
            check(moved.Action=="copy"&&moved.Notice=="readonly-source"&&File.Exists(sourcePath)&&
                File.Exists(Path.Combine(target,digest+".json")),
                "очередь: перемещение из «Загрузок» стало копированием, оригинал сохранён");

            var badDestination=new WatchTicket(sourcePath,json.Length,info.LastWriteTimeUtc.Ticks,"readonly-test",digest,
                Manual:true,Force:true,Action:"move",Destination:protectedDir);
            var badId=await Queue(badDestination,"move");
            var kept=await service.Process(badId,default)??throw new Exception("Protected destination job failed");
            check(kept.Action=="leave"&&kept.Notice=="readonly-destination"&&File.Exists(sourcePath)&&
                !File.Exists(Path.Combine(protectedDir,digest+".json")),
                "очередь: защищённое место назначения оставлено без записи");

            var copyTicket=new WatchTicket(sourcePath,json.Length,info.LastWriteTimeUtc.Ticks,"readonly-test",digest,
                Manual:true,Force:true,Action:"copy",Destination:target);
            var copyId=await Queue(copyTicket,"copy");
            var copied=await service.Process(copyId,default)??throw new Exception("Protected source copy failed");
            check(copied.Action=="copy"&&copied.Notice is null&&File.Exists(sourcePath),
                "очередь: чтение и копирование из «Загрузок» разрешены");

            var legacy=JsonSerializer.Serialize(new ImportSettings(
                [new ImportFolder(protectedDir,"readonly-check")],Enabled:true,Paused:false,Action:"move",Destination:target),Settings.Json);
            await File.WriteAllTextAsync(Path.Combine(store.ImportRoot,"import-watch.json"),legacy);
            var loaded=new ExportWatch(store,()=>protectedDir,TimeSpan.Zero,guard);
            var state=JsonSerializer.SerializeToElement(loaded.State(),Settings.Json);
            check(loaded.SettingsSnapshot.Action=="leave"&&loaded.SettingsSnapshot.Destination is null&&
                state.GetProperty("problems").EnumerateArray().Any(x=>x.GetProperty("reason").GetString()=="readonly"),
                "загрузка старых настроек: небезопасное перемещение заменено безопасным режимом с сообщением");
        }
        finally
        {
            RemoveLink(linkInsideProtected);
            RemoveLink(linkToProtected);
            if(Directory.Exists(baseDir))Directory.Delete(baseDir,true);
        }
    }
}
