using Alexish.Archive;
using Microsoft.Win32;
using System.Windows.Forms;
using System.Text.Json;

internal static class SetupChecks
{
    internal static async Task Run(string root,string binaries,ArchiveStore store,Action<bool,string> check)
    {
        static bool Refused(Action action)
        {
            try{action();return false;}
            catch(Exception e)when(e is IOException or ArgumentException or InvalidOperationException or InvalidDataException){return true;}
        }
        var dir=Path.Combine(Path.GetDirectoryName(root)!,"setup-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var data=Path.Combine(dir,"Данные с пробелами");
        check(Refused(()=>Upgrade.Capacity(128L<<20,1L<<20)),"нехватка места исключает начало обновления");
        check(Refused(()=>Upgrade.Existing(data))&&!Directory.Exists(data),"недоступная база не создаётся заново");
        check(Refused(()=>SetupWizard.ValidateTarget(new(){Folder=root})),"запрет пустого архива поверх непустого");
        check(Refused(()=>Deployment.SelfContained(data,Path.Combine(data,"app"))),"запрет программы внутри базы");
        var script=Path.Combine(dir,"legacy.ps1");
        await File.WriteAllTextAsync(script,"$archiveRoot=Join-Path $PSScriptRoot 'Данные с пробелами'\n$args='--data'\nthrow 'never evaluate'");
        check(Deployment.ScriptData(script)==data,"определён путь из старого ярлыка без выполнения скрипта");
        var app=Path.Combine(dir,"Application");
        var d=new Deployment(app,true);
        var incoming=app+".incoming-"+Guid.NewGuid().ToString("N");
        var original=app+".previous-"+Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(app);Directory.CreateDirectory(incoming);
        File.WriteAllText(Path.Combine(app,Deployment.Marker),"AlexishArchive-v1");
        File.WriteAllText(Path.Combine(app,"test"),"old");
        File.WriteAllText(Path.Combine(incoming,Deployment.Marker),"AlexishArchive-v1");
        var plan=new ProgramSwap(app,incoming,original,new(root,"en",[]),new(data,"ru",[]));
        StorageLocation.Write(d.Journal,plan);
        Directory.Move(app,original);
        d.Repair();
        check(File.Exists(Path.Combine(app,"test"))&&d.Load()!.Anchor==data&&!File.Exists(d.Journal),"перезапуск между переименованиями возвращает старую версию");
        StorageLocation.Write(d.Journal,plan);
        Directory.Move(app,original);Directory.Move(incoming,app);
        d.Repair();
        check(d.Load()!.Anchor==root&&File.Exists(Path.Combine(original,"test"))&&!File.Exists(d.Journal),"после переключения завершается запись указателя");
        var bad=new ProgramSwap(app,Path.Combine(dir,"missing"),original,plan.Next,null);
        StorageLocation.Write(d.Journal,bad);
        check(Refused(d.Repair)&&Directory.Exists(app),"отклонён посторонний путь в журнале");
        var flag=Path.Combine(dir,".draft");
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            try
            {
                static Button Button(Form f,string name)=>(Button)f.Controls.Find(name,true).Single();
                static void Click(Form f,string name){Button(f,name).PerformClick();Application.DoEvents();}
                static void Open(Form f){f.ShowInTaskbar=false;f.Opacity=0;f.Show();Application.DoEvents();}
                var command=new SetupPlan{Folder=data,Language="ru",Secret="synthetic-unused-key"};
                using(var wizard=new SetupWizard(command,flag,false))
                {
                    Open(wizard);
                    check(Button(wizard,"Next").Text=="Далее","русский мастер");
                    Click(wizard,"Later");Click(wizard,"Next");
                    check(command.Page==2,"новая отдельная папка");
                    Click(wizard,"Back");wizard.Close();
                }
                check(StorageLocation.Read<SetupPlan>(flag).Page==1&&!File.ReadAllText(flag).Contains("synthetic-unused-key"),
                    "возврат, продолжение и отсутствие ключа в черновике");
                using(var wizard=new SetupWizard(new(),flag,false))
                {
                    Open(wizard);
                    check(!Button(wizard,"Later").Visible,"восстановлен обязательный этап");
                    Click(wizard,"Next");
                    check(!((CheckBox)wizard.Controls.Find("AutoImport",true).Single()).Checked,"нет согласия на автоимпорт");
                    for(int i=0;i<4;i++)Click(wizard,"Later");
                    Click(wizard,"Next");
                    check(wizard.DialogResult==DialogResult.OK,"пропуск необязательных шагов без модели");
                }
                var existing=new SetupPlan{Folder=root,Language="en",Theme="dark",Start=true,Hours=48,Days=90,
                    Watch=new([new ImportFolder(data,"synthetic")],true,Minutes:15)};
                using(var wizard=new SetupWizard(existing,flag+".en",true))
                {
                    Open(wizard);
                    check(Button(wizard,"Next").Text=="Next","английский мастер");
                    Click(wizard,"Later");Click(wizard,"Next");for(int i=0;i<4;i++)Click(wizard,"Later");
                    Click(wizard,"Next");
                    check(wizard.DialogResult==DialogResult.OK&&existing.Start&&existing.Watch.Folders[0].Account=="synthetic"&&
                        existing.Hours==48&&existing.Days==90&&!existing.ChangeBackup&&!existing.ChangeStart&&!existing.ChangeWatch,
                        "повторное открытие и пропуск не сбрасывают выбор");
                }
                using var stop=new CancellationTokenSource();
                using var tray=new SupervisorTray(root,new Health(),stop,Environment.ProcessId,false,()=>false);
                using var timer=new System.Windows.Forms.Timer{Interval=200};
                timer.Tick+=(_,_)=>{timer.Stop();tray.ExitThread();};
                timer.Start();
                Application.Run(tray);
                check(stop.IsCancellationRequested,"выход из контекста системного трея");
                ready.SetResult();
            }
            catch(Exception e){ready.SetException(e);}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(60));
        var first=new Deployment(Path.Combine(dir,"FirstApp"),true);
        var firstPlan=new SetupPlan{Folder=Path.Combine(dir,"Первый Ω"),Language="en",Theme="dark"};
        // Exercise the real modal first-run loop, including the progress form.
        // Set the synthetic path before showing any page. Never accept the
        // operating system's default archive location in a fixture.
        StorageLocation.Write(first.Draft,firstPlan);
        var created=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstThread=new Thread(()=>{
            try
            {
                using var driver=new System.Windows.Forms.Timer{Interval=100};
                int page=0;
                driver.Tick+=(_,_)=>{
                    foreach(var form in Application.OpenForms.Cast<Form>().ToArray())
                    {
                        if(!form.Visible)continue;
                        form.Opacity=0;form.ShowInTaskbar=false;
                        if(form is not SetupWizard dialog)continue;
                        if(page>6||page==1&&dialog.Controls.Find("Folder",true).Single().Text!=firstPlan.Folder)
                        {
                            dialog.Close();
                            return;
                        }
                        var action=page is 1 or 6?"Next":"Later";
                        page++;
                        ((Button)dialog.Controls.Find(action,true).Single()).PerformClick();
                    }
                };
                driver.Start();
                var result=SetupWizard.First(first,new(null,"en",[]),binaries);
                if(page!=7||result!=firstPlan.Folder)throw new InvalidOperationException("Unexpected first-run selection");
                created.SetResult(result);
            }
            catch(Exception e){created.SetException(e);}
        }){IsBackground=true};
        firstThread.SetApartmentState(ApartmentState.STA);firstThread.Start();
        var firstRoot=await created.Task.WaitAsync(TimeSpan.FromMinutes(3));
        check(!File.Exists(first.Draft),"полный первый запуск через модальный мастер и окно прогресса");
        var actual=Settings.Load(firstRoot);
        check(actual.SetupComplete&&actual.Language=="en"&&first.Load()?.Anchor==firstRoot&&!actual.Autostart&&
            !File.Exists(Path.Combine(firstRoot,"database","postmaster.pid"))&&!File.Exists(Path.Combine(firstRoot,"llm-connections.json")),
            "создание и закрытие базы мастером без подключения модели");
        var before=Upgrade.Stamp(firstRoot);
        var attach=new SetupPlan{Folder=firstRoot,Mode=1};
        var connected=await Task.Run(()=>SetupWizard.Provision(attach,first,new(null,"ru",[]),binaries,true));
        check(firstRoot==connected&&Settings.Load(firstRoot).Language=="en"&&before!=Upgrade.Stamp(firstRoot),
            "подключение базы сохраняет выбор и обнаруживается проверкой перед откатом");
        var keyName=@"Software\AlexishArchive-Tests-"+Guid.NewGuid().ToString("N");
        var presetKey=Environment.GetEnvironmentVariable("ALEXISH_TEST_REGISTRY_KEY");
        var ownsKey=string.IsNullOrWhiteSpace(presetKey);
        RegistryKey? isolatedKey=null;
        try
        {
            // Some isolated runners can open a pre-created HKCU test key but
            // cannot create new keys. The caller then supplies its own
            // disposable key through ALEXISH_TEST_REGISTRY_KEY.
            isolatedKey=ownsKey
                ?Registry.CurrentUser.CreateSubKey(keyName)
                :Registry.CurrentUser.OpenSubKey(presetKey!,true)??throw new UnauthorizedAccessException("Изолированный тестовый ключ реестра недоступен для записи.");
            var exe=Path.Combine(app,Deployment.Executable);
            ProgramRun(isolatedKey,exe,data,true);
            check((string?)isolatedKey.GetValue("AlexishArchive")== $"\"{exe}\" --data \"{data}\"","автозапуск и кавычки в изолированном ключе");
            ProgramRun(isolatedKey,exe,data,false);
            check(isolatedKey.GetValue("AlexishArchive")==null,"отключение автозапуска в изолированном ключе");
        }
        finally
        {
            isolatedKey?.Dispose();
            if(ownsKey)Registry.CurrentUser.DeleteSubKey(keyName,false);
        }
        var template=new IncomingChat("Kimi","synthetic","u","Test",null,null,[new("m","user","safe")]);
        await store.Ingest(ArchiveStore.Human,Ids.Stable("collection","Kimi"),template);
        await store.PutFile(ArchiveStore.Human,Ids.Stable("message",Ids.Stable("chat","Kimi","synthetic","u").ToString(),"m"),
            "att","check.txt","text/plain",new MemoryStream("fake"u8.ToArray()));
        var backup=new Backups(new PostgresRuntime(root,binaries,Settings.Load(root),Settings.Load(root).Secrets()),store,Settings.Load(root),new Health());
        var source=await backup.Copy(Path.Combine(dir,"valid"),null);
        var restored=new SetupPlan{Folder=Path.Combine(dir,"Восстановленный"),Mode=2,Backup=source};
        var destination=await Task.Run(()=>SetupWizard.Provision(restored,first,new(null,"en",[]),binaries,true));
        check(first.Load()?.Anchor==destination&&File.ReadAllText(Path.Combine(destination,"blobs",Ids.Hash("fake")))=="fake"&&
            Directory.Exists(firstRoot),"восстановление мастером в новую папку с проверкой вложений");
        var corrupt=Path.Combine(store.BlobDirectory,Ids.Hash("fake"));
        File.WriteAllText(corrupt,"wrong");
        var stopped=false;
        try{await backup.Copy(Path.Combine(dir,"recovery"),null);}
        catch(InvalidDataException){stopped=true;}
        check(stopped&&!Directory.EnumerateDirectories(Path.Combine(dir,"recovery")).Any(Backups.IsListed),"ошибка резервирования не публикует повреждённую копию");
    }

    private static void ProgramRun(RegistryKey key,string exe,string data,bool enabled)
        =>Alexish.Archive.Program.ConfigureRun(key,enabled,data,exe);
}
