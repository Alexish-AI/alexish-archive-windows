using System.Text;
using System.Text.Json;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Alexish.Archive;

// Round 5: the wizard's four files and autostart are one transaction. These
// checks use a fresh synthetic PostgreSQL archive only because ExportWatch
// needs a real ArchiveStore for its ImportRoot; no personal data is read.
internal static class WizardTransactionChecks
{
    [DllImport("advapi32.dll",SetLastError=true)]
    private static extern int RegOverridePredefKey(IntPtr hKey,IntPtr hNewHive);
    private static readonly IntPtr HKEY_CURRENT_USER=new(unchecked((int)0x80000001));
    private const string RunSubKey=@"Software\Microsoft\Windows\CurrentVersion\Run";

    private static readonly string[] Files=["settings.json","workspace-ui.json","import-watch.json","llm-connections.json"];
    private static readonly UTF8Encoding Utf8=new(false);

    private sealed record Fixture(string Root,string Backup,string Import,Settings Settings,SetupPlan Plan,
        ExportWatch Watch,WorkspacePreferences Preferences,ArchiveModels Models);

    private static byte[]? ReadOrNull(string path)=>File.Exists(path)?File.ReadAllBytes(path):null;
    private static bool Same(byte[]? left,byte[]? right)=>left is null?right is null:right is not null&&left.AsSpan().SequenceEqual(right);

    private static async Task<Fixture> Create(ArchiveStore store,Settings template,string name)
    {
        var root=store.ImportRoot;
        foreach(var file in Files.Skip(1))File.Delete(Path.Combine(root,file));
        var parent=Path.GetDirectoryName(root)!;
        var backup=Path.Combine(parent,"backup-"+name);
        var import=Path.Combine(parent,"import-"+name);
        Directory.CreateDirectory(backup);Directory.CreateDirectory(import);
        var baseline=SettingsPersistence.Clone(template);
        baseline.BackupDirectory=backup;baseline.BackupEnabled=false;baseline.BackupIntervalHours=48;
        baseline.BackupRetentionDays=67;baseline.BackupDecisionRevision=2;baseline.SetupComplete=false;
        baseline.Language="ru";baseline.CollectionPaused=false;baseline.Autostart=false;baseline.BackupSftp=null;
        baseline.DialogPaths.Clear();
        SettingsPersistence.Write(root,baseline);
        var settings=Settings.Load(root);
        var prefs=JsonSerializer.Serialize(new Dictionary<string,object>{["general"]=new{fontSize=15}},Settings.Json);
        File.WriteAllText(Path.Combine(root,"workspace-ui.json"),prefs,Utf8);
        var watching=JsonSerializer.Serialize(new ImportSettings([],false,false,30,true,"leave",null),Settings.Json);
        File.WriteAllText(Path.Combine(root,"import-watch.json"),watching,Utf8);
        File.WriteAllText(Path.Combine(root,"llm-connections.json"),"[]",Utf8);
        var plan=new SetupPlan{
            Language="ru",Theme="dark",Mode=1,Folder=root,ChangeAppearance=true,
            ChangeWatch=true,Watch=new ImportSettings([new ImportFolder(import,"",true)],true,false,30,true,"leave",null),
            ChangeBackup=true,AutoBackup=true,Destination=backup,Hours=48,Days=67,Notify=true,BackupRevision=2,
            ModelType=1,Endpoint="http://127.0.0.1:9/v1",Model="Synthetic wizard model",
            DialogPaths=new(StringComparer.OrdinalIgnoreCase)
        };
        return new(root,backup,import,settings,plan,new ExportWatch(store),new WorkspacePreferences(root),new ArchiveModels(root));
    }

    private static async Task<Exception?> Fail(Fixture fx)=>
        await Task.Run(async()=>{
            try{await SetupWizard.Apply(fx.Plan,fx.Root,fx.Root,fx.Settings,fx.Watch,fx.Preferences,fx.Models,false);return null;}
            catch(Exception error){return error;}
        });

    internal static async Task Run(string freshRoot,string pgBin,Action<bool,string> check)
    {
        var root=Path.GetFullPath(freshRoot);
        Directory.CreateDirectory(root);
        var settings=Settings.Load(root);
        await using var pg=new PostgresRuntime(root,Path.GetFullPath(pgBin),settings,settings.Secrets());
        await pg.Start();
        await using var store=new ArchiveStore(pg,root);
        await store.Seed();

        // Every one of the four files is made unwritable in turn. The wizard
        // changes all four; a failure must restore files and all live objects.
        var index=0;
        foreach(var target in Files)
        {
            var fx=await Create(store,settings,"fail-"+(++index));
            var originals=Files.Select(file=>ReadOrNull(Path.Combine(fx.Root,file))).ToArray();
            Exception? error;
            using(var held=new FileStream(Path.Combine(fx.Root,target),FileMode.Open,FileAccess.Read,FileShare.Read))
                error=await Fail(fx);
            check(error is IOException or UnauthorizedAccessException,
                $"отказ записи {target}: мастер вернул ошибку, а не частичный успех");
            check(!fx.Settings.BackupEnabled&&fx.Settings.BackupIntervalHours==48&&fx.Settings.BackupDecisionRevision==2&&
                  !fx.Settings.SetupComplete&&!fx.Settings.CollectionPaused&&fx.Watch.SettingsSnapshot.Enabled==false&&
                  Files.Select((file,i)=>Same(ReadOrNull(Path.Combine(fx.Root,file)),originals[i])).All(value=>value),
                $"отказ записи {target}: сразу после ошибки прежние память и все четыре файла");
            var failurePrefs=await fx.Preferences.Read();
            check((await fx.Models.List()).Length==0&&failurePrefs.TryGetValue("general",out var failureGeneral)&&
                  failureGeneral.GetProperty("fontSize").GetInt32()==15&&!failureGeneral.TryGetProperty("theme",out _),
                $"отказ записи {target}: подключения моделей и тема мастера не появились");
            // A later save of another section must not carry rejected changes.
            SettingsPersistence.Gate.Wait();
            try{SettingsPersistence.Update(fx.Settings,fx.Root,candidate=>candidate.CollectionPaused=true);}
            finally{SettingsPersistence.Gate.Release();}
            check(!fx.Settings.BackupEnabled&&fx.Settings.BackupDecisionRevision==2&&!fx.Settings.SetupComplete&&
                  fx.Settings.CollectionPaused&&fx.Watch.SettingsSnapshot.Enabled==false&&
                  Same(ReadOrNull(Path.Combine(fx.Root,"workspace-ui.json")),originals[1])&&
                  Same(ReadOrNull(Path.Combine(fx.Root,"llm-connections.json")),originals[3])&&
                  Same(ReadOrNull(Path.Combine(fx.Root,"import-watch.json")),originals[2]),
                $"отказ записи {target}: постороннее сохранение паузы не закрепляет настройки мастера");
            var restarted=Settings.Load(fx.Root);
            var restartedPrefs=await new WorkspacePreferences(fx.Root).Read();
            var restartedModels=await new ArchiveModels(fx.Root).List();
            var restartedWatch=new ExportWatch(store);
            check(restarted.CollectionPaused&&!restarted.BackupEnabled&&restarted.BackupDecisionRevision==2&&
                  !restarted.SetupComplete&&restartedPrefs.TryGetValue("general",out var general)&&
                  general.GetProperty("fontSize").GetInt32()==15&&!general.TryGetProperty("theme",out _)&&
                  restartedModels.Length==0&&!restartedWatch.SettingsSnapshot.Enabled,
                $"отказ записи {target}: после перезапуска сохранены исходные тема, импорт, модели и резервное решение");
        }

        // The failed attempt and a successful retry must add exactly one model.
        {
            var fx=await Create(store,settings,"retry");
            var originals=Files.Select(file=>ReadOrNull(Path.Combine(fx.Root,file))).ToArray();
            using(var held=new FileStream(Path.Combine(fx.Root,"import-watch.json"),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var error=await Fail(fx);
                check(error is IOException or UnauthorizedAccessException,
                    "повтор: первая попытка завершается ошибкой записи import-watch.json");
            }
            check((await fx.Models.List()).Length==0&&Same(ReadOrNull(Path.Combine(fx.Root,"llm-connections.json")),originals[3]),
                "повтор: модель, уже записанная до отказа, удалена при откате");
            await SetupWizard.Apply(fx.Plan,fx.Root,fx.Root,fx.Settings,fx.Watch,fx.Preferences,fx.Models,false);
            var modelsAfter=await fx.Models.List();
            var prefsAfter=await fx.Preferences.Read();
            check(modelsAfter.Length==1&&modelsAfter[0].Name=="Synthetic wizard model"&&fx.Settings.BackupEnabled&&
                  fx.Settings.BackupIntervalHours==48&&fx.Settings.BackupDecisionRevision==3&&fx.Settings.SetupComplete&&
                  fx.Watch.SettingsSnapshot.Enabled&&fx.Watch.SettingsSnapshot.Folders.Single().Path==fx.Import&&
                  prefsAfter["general"].GetProperty("theme").GetString()=="dark"&&
                  prefsAfter["general"].GetProperty("fontSize").GetInt32()==15,
                "повтор: успешное завершение применяет тему, импорт, резервное решение и ровно одну модель");
            var restarted=Settings.Load(fx.Root);
            var restartedModels=await new ArchiveModels(fx.Root).List();
            var restartedPrefs=await new WorkspacePreferences(fx.Root).Read();
            var restartedWatch=new ExportWatch(store);
            check(restarted.BackupEnabled&&restarted.SetupComplete&&restarted.BackupDecisionRevision==3&&
                  restartedModels.Length==1&&restartedModels[0].Name=="Synthetic wizard model"&&
                  restartedPrefs["general"].GetProperty("theme").GetString()=="dark"&&
                  restartedWatch.SettingsSnapshot.Enabled,
                "повтор: после перезапуска ровно одна модель и все четыре файла согласованы");
        }

        // A preference request waiting behind the wizard is applied after its
        // rollback and is not lost. The wizard fails on the last file.
        {
            var fx=await Create(store,settings,"concurrent-pref");
            var originals=Files.Select(file=>ReadOrNull(Path.Combine(fx.Root,file))).ToArray();
            var modelsBlock=await fx.Models.BeginTransactionAsync();
            Exception? failure=null;
            using var held=new FileStream(Path.Combine(fx.Root,"import-watch.json"),FileMode.Open,FileAccess.Read,FileShare.Read);
            var apply=Task.Run(async()=>{failure=await Fail(fx);});
            await Task.Delay(250);
            var prefValue=JsonSerializer.SerializeToElement(new Dictionary<string,object>{["fontSize"]=27});
            var independent=fx.Preferences.Update("general",prefValue);
            await Task.Delay(150);
            var waited=!independent.IsCompleted&&!File.ReadAllText(Path.Combine(fx.Root,"workspace-ui.json")).Contains("27",StringComparison.Ordinal);
            modelsBlock.Dispose();
            await Task.WhenAll(apply,independent);
            var prefs=await fx.Preferences.Read();
            check(failure is IOException or UnauthorizedAccessException&&waited&&
                  prefs["general"].GetProperty("fontSize").GetInt32()==27&&!prefs["general"].TryGetProperty("theme",out _)&&
                  (await fx.Models.List()).Length==0&&!fx.Settings.BackupEnabled&&
                  Same(ReadOrNull(Path.Combine(fx.Root,"import-watch.json")),originals[2]),
                "конкурентное сохранение «Общих» ждёт откат мастера и сохраняет fontSize=27 без темы dark");
            var restartedPrefs=await new WorkspacePreferences(fx.Root).Read();
            check(restartedPrefs["general"].GetProperty("fontSize").GetInt32()==27&&
                  !restartedPrefs["general"].TryGetProperty("theme",out _)&&
                  !Settings.Load(fx.Root).BackupEnabled&&(await new ArchiveModels(fx.Root).List()).Length==0,
                "конкурентное сохранение «Общих»: после перезапуска откат не уничтожил подтверждённую правку");
        }

        // A model saved independently while the wizard waits on another
        // component survives the wizard rollback and is not replaced by the
        // wizard model.
        {
            var fx=await Create(store,settings,"concurrent-model");
            var prefBlock=await fx.Preferences.BeginTransactionAsync();
            using var held=new FileStream(Path.Combine(fx.Root,"import-watch.json"),FileMode.Open,FileAccess.Read,FileShare.Read);
            var apply=Task.Run(async()=>{ _=await Fail(fx); });
            await Task.Delay(250);
            var independentEdit=new ArchiveModelEdit("Independent model","openai-compatible","http://127.0.0.1:9/v2","ind-model",null,[],[],[],[]);
            var independentId=await fx.Models.Save(null,independentEdit);
            prefBlock.Dispose();
            await apply;
            var models=await fx.Models.List();
            check(models.Length==1&&models[0].Id==independentId&&models[0].Name=="Independent model"&&
                  !fx.Settings.BackupEnabled&&!fx.Watch.SettingsSnapshot.Enabled&&
                  (await fx.Preferences.Read())["general"].GetProperty("fontSize").GetInt32()==15,
                "конкурентное сохранение модели: независимая модель сохранилась, тема/импорт мастера откатились");
            var restartedModels=await new ArchiveModels(fx.Root).List();
            check(restartedModels.Length==1&&restartedModels[0].Id==independentId&&!Settings.Load(fx.Root).BackupEnabled,
                "конкурентное сохранение модели: после перезапуска осталась только независимая модель");
        }

        // A watch save completed while the wizard waits on models is not
        // undone by the failed wizard.
        {
            var fx=await Create(store,settings,"concurrent-watch");
            var originals=Files.Select(file=>ReadOrNull(Path.Combine(fx.Root,file))).ToArray();
            var modelsBlock=await fx.Models.BeginTransactionAsync();
            using var held=new FileStream(Path.Combine(fx.Root,"settings.json"),FileMode.Open,FileAccess.Read,FileShare.Read);
            var apply=Task.Run(async()=>{ _=await Fail(fx); });
            await Task.Delay(250);
            var independent=new ImportSettings([new ImportFolder(fx.Import,"",true)],false,false,25,true,"leave",null);
            fx.Watch.Save(independent);
            var savedWatch=fx.Watch.SettingsSnapshot;
            modelsBlock.Dispose();
            await apply;
            var restartedWatch=new ExportWatch(store);
            check(savedWatch.Enabled==false&&savedWatch.Minutes==25&&restartedWatch.SettingsSnapshot.Minutes==25&&
                  restartedWatch.SettingsSnapshot.Folders.Single().Path==fx.Import&&!savedWatch.Enabled&&
                  Same(ReadOrNull(Path.Combine(fx.Root,"settings.json")),originals[0])&&
                  Same(ReadOrNull(Path.Combine(fx.Root,"workspace-ui.json")),originals[1])&&
                  Same(ReadOrNull(Path.Combine(fx.Root,"llm-connections.json")),originals[3]),
                "конкурентное сохранение автоимпорта: независимые параметры сохранены после отказа и перезапуска");
        }
        RunAutostartChecks(store,settings,check).GetAwaiter().GetResult();
    }

    private static void SetRunValue(RegistryKey isolatedRoot,string? value)
    {
        using var run=isolatedRoot.CreateSubKey(RunSubKey);
        if(value is null)run.DeleteValue("AlexishArchive",false);
        else run.SetValue("AlexishArchive",value);
    }

    private static string? GetRunValue(RegistryKey isolatedRoot)
    {
        using var run=isolatedRoot.OpenSubKey(RunSubKey);
        return run?.GetValue("AlexishArchive") as string;
    }

    private static async Task RunAutostartChecks(ArchiveStore store,Settings template,Action<bool,string> check)
    {
        if(Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("SKIP autostart transaction checks: run Integration.exe so ConfigureRun receives a non-dotnet executable name");
            return;
        }
        var preset=Environment.GetEnvironmentVariable("ALEXISH_TEST_REGISTRY_KEY");
        var owns=string.IsNullOrWhiteSpace(preset);
        var keyName=preset??(@"Software\AlexishArchive-Round6-Tests-"+Guid.NewGuid().ToString("N"));
        RegistryKey? isolatedRoot=null;
        var overridden=false;
        try
        {
            try
            {
                isolatedRoot=owns?Registry.CurrentUser.CreateSubKey(keyName):Registry.CurrentUser.OpenSubKey(preset!,true);
                if(isolatedRoot is null)throw new UnauthorizedAccessException("Тестовый ключ HKCU недоступен для записи.");
                var handle=isolatedRoot.Handle.DangerousGetHandle();
                if(RegOverridePredefKey(HKEY_CURRENT_USER,handle)!=0)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                overridden=true;
                using(var probe=Registry.CurrentUser.CreateSubKey(@"Software\AlexishArchive-Round6-Probe"))probe.SetValue("value","ok");
                var visible=await Task.Run(()=>Registry.CurrentUser.OpenSubKey(@"Software\AlexishArchive-Round6-Probe")?.GetValue("value") as string);
                isolatedRoot.DeleteSubKeyTree(@"Software\AlexishArchive-Round6-Probe",false);
                if(visible!="ok")
                {
                    Console.WriteLine("SKIP autostart transaction checks: HKCU redirection is not visible in the apply thread");
                    return;
                }
                var exe=Environment.ProcessPath!;
                // Both directions: any of the four file failures must restore
                // the exact previous registry value, memory and all files.
                foreach(var enable in new[]{true,false})
                {
                    foreach(var target in Files)
                    {
                        var fx=await Create(store,template,"autostart-"+(enable?"enable":"disable")+"-"+target);
                        RegisterInitialState(fx,enable,enable?$"\"C:\\old\\synthetic.exe\" --old":$"\"{exe}\" --data \"{fx.Root}\"",isolatedRoot);
                        fx.Plan.ChangeStart=true;fx.Plan.Start=enable;
                        var before=GetRunValue(isolatedRoot);
                        var originals=Files.Select(file=>ReadOrNull(Path.Combine(fx.Root,file))).ToArray();
                        Exception? error;
                        using(var held=new FileStream(Path.Combine(fx.Root,target),FileMode.Open,FileAccess.Read,FileShare.Read))
                            error=await Fail(fx);
                        check(error is IOException or UnauthorizedAccessException&&GetRunValue(isolatedRoot)==before&&
                              fx.Settings.Autostart==!enable&&Settings.Load(fx.Root).Autostart==!enable&&
                              Files.Select((file,i)=>Same(ReadOrNull(Path.Combine(fx.Root,file)),originals[i])).All(value=>value),
                            $"автозапуск {(enable?"вкл":"выкл")}, отказ {target}: реестр, память и четыре файла восстановлены точно");
                    }
                }
                // Enable and disable successfully with no unrelated save in
                // between; memory, disk, registry and reload must all agree.
                foreach(var enable in new[]{true,false})
                {
                    var fx=await Create(store,template,"autostart-success-"+(enable?"enable":"disable"));
                    RegisterInitialState(fx,enable,enable?$"\"C:\\old\\synthetic.exe\" --old":$"\"{exe}\" --data \"{fx.Root}\"",isolatedRoot);
                    fx.Plan.ChangeStart=true;fx.Plan.Start=enable;
                    var before=GetRunValue(isolatedRoot);
                    var originals=Files.Select(file=>ReadOrNull(Path.Combine(fx.Root,file))).ToArray();
                    Exception? failure;
                    using(var held=new FileStream(Path.Combine(fx.Root,"workspace-ui.json"),FileMode.Open,FileAccess.Read,FileShare.Read))
                        failure=await Fail(fx);
                    check(failure is IOException or UnauthorizedAccessException&&GetRunValue(isolatedRoot)==before&&
                          fx.Settings.Autostart==!enable&&Settings.Load(fx.Root).Autostart==!enable&&
                          Files.Select((file,i)=>Same(ReadOrNull(Path.Combine(fx.Root,file)),originals[i])).All(value=>value),
                        $"автозапуск {(enable?"вкл":"выкл")}: отказ второго файла откатил реестр, память и файлы");
                    await SetupWizard.Apply(fx.Plan,fx.Root,fx.Root,fx.Settings,fx.Watch,fx.Preferences,fx.Models,false);
                    var expected=enable?$"\"{exe}\" --data \"{fx.Root}\"":null;
                    var json=JsonDocument.Parse(File.ReadAllText(Path.Combine(fx.Root,"settings.json"))).RootElement;
                    var restarted=Settings.Load(fx.Root);
                    check(GetRunValue(isolatedRoot)==expected&&fx.Settings.Autostart==enable&&
                          json.GetProperty("autostart").GetBoolean()==enable&&restarted.Autostart==enable&&
                          fx.Settings.SetupComplete&&restarted.SetupComplete&&
                          (await fx.Models.List()).Length==1&&fx.Watch.SettingsSnapshot.Enabled&&
                          (await fx.Preferences.Read())["general"].GetProperty("theme").GetString()=="dark",
                        $"автозапуск {(enable?"вкл":"выкл")}: успешный повтор после отказа согласовал реестр, память, settings.json и перезагрузку без постороннего сохранения");
                }
            }
            catch(Exception error) when(error is UnauthorizedAccessException or SecurityException or Win32Exception)
            {
                Console.WriteLine("SKIP autostart transaction checks: "+error.GetType().Name+": "+error.Message);
            }
        }
        finally
        {
            if(overridden)_=RegOverridePredefKey(HKEY_CURRENT_USER,IntPtr.Zero);
            isolatedRoot?.Dispose();
            if(owns)try{Registry.CurrentUser.DeleteSubKeyTree(keyName,false);}catch{}
        }
    }

    private static void RegisterInitialState(Fixture fx,bool enable,string initialRegistry,RegistryKey isolatedRoot)
    {
        // enable=true: start from Autostart=false with an unrelated old value.
        // enable=false: start from Autostart=true with the real current command.
        if(!enable)
        {
            SettingsPersistence.Gate.Wait();
            try{SettingsPersistence.Update(fx.Settings,fx.Root,candidate=>candidate.Autostart=true);}
            finally{SettingsPersistence.Gate.Release();}
        }
        SetRunValue(isolatedRoot,initialRegistry);
    }
}
